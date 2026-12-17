using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;

namespace InventorAssemblyGen.Core.Mcp
{
    public sealed class ApiDocClass
    {
        public string Name { get; set; }
        public string Kind { get; set; }
        public List<string> Members { get; set; } = new List<string>();
        public int MemberCount { get; set; }
        public bool MembersTruncated { get; set; }
    }

    public sealed class ApiDocMember
    {
        public string DeclaringType { get; set; }
        public string Signature { get; set; }
    }

    public sealed class ApiDocSearchResult
    {
        public List<ApiDocClass> Classes { get; set; } = new List<ApiDocClass>();
        public List<ApiDocMember> Members { get; set; } = new List<ApiDocMember>();
        public string Note { get; set; } = ApiDocIndex.NoteText;
    }

    /// <summary>Reflection-based search over the Inventor interop assembly (signatures only).</summary>
    public sealed class ApiDocIndex
    {
        public const string NoteText = "Signatures only — descriptions are not in the interop assembly; use Autodesk help search for full docs.";

        public const int MaxMembersPerClass = 40;

        private readonly Assembly _interop;
        private readonly Lazy<List<(string Name, string Kind, Type Type)>> _types;
        private readonly Dictionary<Type, List<(string Name, string Signature)>> _memberCache = new Dictionary<Type, List<(string Name, string Signature)>>();
        private readonly object _gate = new object();

        public ApiDocIndex(Assembly interop)
        {
            _interop = interop ?? throw new ArgumentNullException(nameof(interop));
            _types = new Lazy<List<(string Name, string Kind, Type Type)>>(BuildTypeList);
        }

        public ApiDocSearchResult Search(string searchPattern, string apiCategory, string filter, int maxResults = 50)
        {
            Regex regex;
            try
            {
                regex = new Regex(searchPattern ?? "", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5));
            }
            catch (RegexParseException ex)
            {
                throw new ArgumentException("Invalid searchPattern regex: " + ex.Message, nameof(searchPattern), ex);
            }
            if (maxResults < 1) maxResults = 1;
            var category = string.IsNullOrWhiteSpace(apiCategory) ? "all" : apiCategory.Trim().ToLowerInvariant();
            if (category != "class" && category != "member" && category != "all")
                throw new ArgumentException("Unknown apiCategory '" + apiCategory + "'; expected class, member or all.", nameof(apiCategory));
            try
            {
                return SearchCore(regex, category, filter, maxResults);
            }
            catch (RegexMatchTimeoutException ex)
            {
                throw new ArgumentException("searchPattern too expensive: " + ex.Message, nameof(searchPattern), ex);
            }
        }

        private ApiDocSearchResult SearchCore(Regex regex, string category, string filter, int maxResults)
        {
            var result = new ApiDocSearchResult();
            var types = _types.Value;

            if (category == "class" || category == "all")
            {
                foreach (var t in types)
                {
                    if (result.Classes.Count >= maxResults) break;
                    if (!regex.IsMatch(t.Name)) continue;
                    var all = GetMembers(t.Type);
                    result.Classes.Add(new ApiDocClass
                    {
                        Name = t.Name,
                        Kind = t.Kind,
                        Members = all.Take(MaxMembersPerClass).Select(m => m.Signature).ToList(),
                        MemberCount = all.Count,
                        MembersTruncated = all.Count > MaxMembersPerClass,
                    });
                }
            }

            if (category == "member" || category == "all")
            {
                foreach (var t in types)
                {
                    if (result.Members.Count >= maxResults) break;
                    if (!string.IsNullOrEmpty(filter) && !t.Name.StartsWith(filter, StringComparison.OrdinalIgnoreCase)) continue;
                    if (t.Kind == "enum") continue;
                    foreach (var m in GetMembers(t.Type))
                    {
                        if (result.Members.Count >= maxResults) break;
                        if (regex.IsMatch(m.Name))
                            result.Members.Add(new ApiDocMember { DeclaringType = t.Name, Signature = m.Signature });
                    }
                }
            }
            return result;
        }

        private List<(string Name, string Kind, Type Type)> BuildTypeList()
        {
            Type[] all;
            try { all = _interop.GetTypes(); }
            catch (ReflectionTypeLoadException ex) { all = ex.Types.Where(t => t != null).ToArray(); }

            var candidates = all.Where(t => t.IsPublic && t.Namespace == "Inventor"
                && !t.Name.StartsWith("_", StringComparison.Ordinal)
                && !t.Name.EndsWith("_Event", StringComparison.Ordinal)
                && !t.Name.Contains("Sink")).ToList();
            var interfaceNames = new HashSet<string>(candidates.Where(t => t.IsInterface).Select(t => t.Name), StringComparer.Ordinal);

            return candidates
                // COM coclass "FooClass" duplicates interface "Foo"; keep the interface.
                .Where(t => !(t.IsClass && t.Name.EndsWith("Class", StringComparison.Ordinal)
                              && interfaceNames.Contains(t.Name.Substring(0, t.Name.Length - 5))))
                .Select(t => (t.Name, t.IsEnum ? "enum" : t.IsInterface ? "interface" : "class", t))
                .OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        private List<(string Name, string Signature)> GetMembers(Type type)
        {
            lock (_gate)
            {
                if (_memberCache.TryGetValue(type, out var cached)) return cached;
                var list = new List<(string Name, string Signature)>();
                try
                {
                    if (type.IsEnum)
                    {
                        foreach (var f in type.GetFields(BindingFlags.Public | BindingFlags.Static))
                            list.Add((f.Name, f.Name));
                    }
                    else
                    {
                        const BindingFlags flags = BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly;
                        foreach (var p in type.GetProperties(flags))
                        {
                            var idx = p.GetIndexParameters();
                            var name = idx.Length == 0 ? p.Name : p.Name + "[" + string.Join(", ", idx.Select(ParamText)) + "]";
                            var acc = (p.CanRead ? "get; " : "") + (p.CanWrite ? "set; " : "");
                            list.Add((p.Name, ShortName(p.PropertyType) + " " + name + " { " + acc + "}"));
                        }
                        foreach (var m in type.GetMethods(flags))
                        {
                            if (m.IsSpecialName) continue;
                            list.Add((m.Name, ShortName(m.ReturnType) + " " + m.Name + "(" + string.Join(", ", m.GetParameters().Select(ParamText)) + ")"));
                        }
                    }
                }
                catch (Exception) { /* partially loadable type: keep what we have */ }
                _memberCache[type] = list;
                return list;
            }
        }

        private static string ParamText(ParameterInfo p) => ShortName(p.ParameterType) + " " + p.Name;

        private static string ShortName(Type t)
        {
            if (t == null) return "?";
            if (t.IsByRef) return ShortName(t.GetElementType());
            if (t.IsArray) return ShortName(t.GetElementType()) + "[]";
            if (t == typeof(void)) return "void";
            if (t == typeof(string)) return "string";
            if (t == typeof(object)) return "object";
            if (t == typeof(bool)) return "bool";
            if (t == typeof(int)) return "int";
            if (t == typeof(double)) return "double";
            if (t == typeof(float)) return "float";
            if (t == typeof(long)) return "long";
            if (t == typeof(short)) return "short";
            if (t == typeof(byte)) return "byte";
            if (t.IsGenericType)
            {
                var n = t.Name;
                var tick = n.IndexOf('`');
                if (tick >= 0) n = n.Substring(0, tick);
                return n + "<" + string.Join(", ", t.GetGenericArguments().Select(ShortName)) + ">";
            }
            return t.Name;
        }
    }
}

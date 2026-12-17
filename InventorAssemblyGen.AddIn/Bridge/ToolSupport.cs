// Ported from InventorAssemblyGen.Mcp2\ToolSupport.cs. Differences: runs in-process on Inventor's
// main thread (no COM disconnect handling), ToolException carries a bridge error code, and the
// JSON schema builder moved to InventorAssemblyGen.Contracts (BridgeToolCatalog.Definitions.cs).
#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using InventorAssemblyGen.Core.Mcp.Bridge;
using Microsoft.CSharp.RuntimeBinder;
using Inv = Inventor;

namespace InventorAssemblyGen.AddIn.Bridge
{
    /// <summary>An expected failure whose message is shown to the caller as-is, with a bridge error code.</summary>
    internal sealed class ToolException : Exception
    {
        public ToolException(string message, string code = BridgeErrorCodes.InvalidArguments)
            : base(message)
        {
            Code = code;
        }

        public string Code { get; }
    }

    /// <summary>Who is calling and how long they will wait. Built by the bridge per call.</summary>
    internal sealed class CallContext
    {
        public CallContext(string? client, string requestId, System.Threading.CancellationToken cancellation)
        {
            Client = string.IsNullOrWhiteSpace(client) ? "(unnamed client)" : client!;
            RequestId = requestId ?? string.Empty;
            Cancellation = cancellation;
        }

        public string Client { get; }
        public string RequestId { get; }

        /// <summary>Fires when the caller's deadline passes or the connection closes.</summary>
        public System.Threading.CancellationToken Cancellation { get; }
    }

    /// <summary>Reads tool arguments with clear errors.</summary>
    internal static class Args
    {
        public const int MaxPage = 200;

        public static string? Str(JsonObject a, string name)
        {
            JsonNode? node = a[name];
            if (node is null)
                return null;
            if (node is JsonValue v && v.TryGetValue(out string? s))
                return string.IsNullOrWhiteSpace(s) ? null : s.Trim();
            throw new ToolException($"'{name}' must be a string.");
        }

        public static string RequiredStr(JsonObject a, string name) =>
            Str(a, name) ?? throw new ToolException($"'{name}' is required.");

        public static int Int(JsonObject a, string name, int fallback, int min, int max)
        {
            JsonNode? node = a[name];
            if (node is null)
                return fallback;

            int value;
            if (node is JsonValue v && v.TryGetValue(out int i))
                value = i;
            else if (node is JsonValue d && d.TryGetValue(out double dbl) && dbl == Math.Floor(dbl) && Math.Abs(dbl) < int.MaxValue)
                value = (int)dbl;
            else
                throw new ToolException($"'{name}' must be an integer.");

            if (value < min || value > max)
                throw new ToolException($"'{name}' must be between {min} and {max}.");
            return value;
        }

        public static int RequiredInt(JsonObject a, string name, int min, int max)
        {
            if (a[name] is null)
                throw new ToolException($"'{name}' is required.");
            return Int(a, name, 0, min, max);
        }

        public static bool Bool(JsonObject a, string name, bool fallback)
        {
            JsonNode? node = a[name];
            if (node is null)
                return fallback;
            if (node is JsonValue v && v.TryGetValue(out bool b))
                return b;
            throw new ToolException($"'{name}' must be true or false.");
        }

        public static bool RequiredBool(JsonObject a, string name)
        {
            if (a[name] is null)
                throw new ToolException($"'{name}' is required.");
            return Bool(a, name, false);
        }

        public static List<string> StrList(JsonObject a, string name)
        {
            var list = new List<string>();
            if (a[name] is null)
                return list;
            if (a[name] is not JsonArray arr)
                throw new ToolException($"'{name}' must be an array of strings.");
            foreach (JsonNode? item in arr)
            {
                if (item is JsonValue v && v.TryGetValue(out string? s) && !string.IsNullOrWhiteSpace(s))
                    list.Add(s.Trim());
                else
                    throw new ToolException($"'{name}' must contain only non-empty strings.");
            }
            return list;
        }

        /// <summary>offset (0-based) and limit (1..MaxPage, default 50).</summary>
        public static (int Offset, int Limit) Page(JsonObject a) =>
            (Int(a, "offset", 0, 0, int.MaxValue - 1), Int(a, "limit", 50, 1, MaxPage));

        /// <summary>Wildcard (* and ?) or, with regex=true, a .NET regex. Case-insensitive.</summary>
        public static Regex? Pattern(JsonObject a, string name)
        {
            string? pattern = Str(a, name);
            if (pattern is null)
                return null;
            string expr = Bool(a, "regex", false)
                ? pattern
                : "^" + Regex.Escape(pattern).Replace("\\*", ".*").Replace("\\?", ".") + "$";
            try
            {
                return new Regex(expr, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(200));
            }
            catch (ArgumentException ex)
            {
                throw new ToolException($"Invalid pattern '{pattern}': {ex.Message}");
            }
        }
    }

    /// <summary>One level of occurrences (top level or a sub-assembly's children), 1-based like Inventor.</summary>
    internal sealed record OccLevel(string Prefix, int Count, Func<int, Inv.ComponentOccurrence> Item);

    /// <summary>Inventor lookups shared by the tool groups.</summary>
    internal static class InvHelp
    {
        public static T Safe<T>(Func<T> read, T fallback)
        {
            try { return read(); }
            catch (Exception ex) when (ex is COMException or RuntimeBinderException or InvalidCastException
                                           or NullReferenceException or ArgumentException or NotImplementedException)
            {
                return fallback;
            }
        }

        /// <summary>JSON-safe number (NaN/Infinity cannot be serialized).</summary>
        public static JsonNode? Num(double value) => double.IsFinite(value) ? JsonValue.Create(value) : null;

        public static JsonNode? Num(Func<double> read)
        {
            double? v = Safe<double?>(() => read(), null);
            return v.HasValue ? Num(v.Value) : null;
        }

        // ---------- documents ----------

        /// <summary>
        /// Set by batch_apply while it runs an existing write tool: documents of the batch by path,
        /// including new ones that have no file name yet. Main thread only.
        /// </summary>
        [ThreadStatic]
        internal static IReadOnlyDictionary<string, object>? BatchDocuments;

        /// <summary>
        /// Finds a document among everything Inventor has loaded (open windows and referenced files).
        /// Exact full path wins; otherwise a unique file-name or display-name match.
        /// </summary>
        public static Inv._Document ResolveDocument(Inv.Application app, string? name)
        {
            if (name is not null && BatchDocuments is not null && BatchDocuments.TryGetValue(name, out object? batchDoc))
                return (Inv._Document)batchDoc;
            if (name is null)
            {
                Inv._Document? active = Safe(() => (Inv._Document?)app.ActiveDocument, null);
                return active ?? throw new ToolException("Inventor has no active document. Pass 'document'.", BridgeErrorCodes.DocumentNotFound);
            }

            var matches = new List<Inv._Document>();
            foreach (Inv._Document d in app.Documents)
            {
                string full = Safe(() => d.FullFileName, string.Empty) ?? string.Empty;
                if (string.Equals(full, name, StringComparison.OrdinalIgnoreCase))
                    return d;
                if (string.Equals(Path.GetFileName(full), name, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(Safe(() => d.DisplayName, string.Empty), name, StringComparison.OrdinalIgnoreCase))
                    matches.Add(d);
            }

            return matches.Count switch
            {
                1 => matches[0],
                0 => throw new ToolException($"No document named '{name}' is loaded in Inventor. Use list_open_documents.", BridgeErrorCodes.DocumentNotFound),
                _ => throw new ToolException(
                    $"'{name}' matches {matches.Count} loaded documents. Pass the full path. Matches: " +
                    string.Join(", ", matches.Take(10).Select(d => Safe(() => d.FullFileName, "?"))))
            };
        }

        public static bool IsAssembly(Inv._Document d) => d.DocumentType == Inv.DocumentTypeEnum.kAssemblyDocumentObject;
        public static bool IsPart(Inv._Document d) => d.DocumentType == Inv.DocumentTypeEnum.kPartDocumentObject;

        public static Inv.AssemblyDocument RequireAssembly(Inv._Document d) =>
            IsAssembly(d)
                ? (Inv.AssemblyDocument)d
                : throw new ToolException($"'{Safe(() => d.DisplayName, "document")}' is not an assembly ({d.DocumentType}).");

        public static Inv.Parameters GetParameters(Inv._Document d)
        {
            if (IsAssembly(d))
                return ((Inv.AssemblyDocument)d).ComponentDefinition.Parameters;
            if (IsPart(d))
                return ((Inv.PartDocument)d).ComponentDefinition.Parameters;
            throw new ToolException($"Parameters are available for parts and assemblies only, not {d.DocumentType}.");
        }

        public static JsonObject DocSummary(Inv._Document d) => new()
        {
            ["fullFileName"] = Safe(() => d.FullFileName, (string?)null),
            ["displayName"] = Safe(() => d.DisplayName, (string?)null),
            ["type"] = Safe(() => d.DocumentType.ToString(), (string?)null),
            ["dirty"] = Safe(() => (bool?)d.Dirty, null),
            ["notWritableReason"] = Safety.WhyNotWritable(d)
        };

        // ---------- occurrences ----------

        public static OccLevel TopLevel(Inv.AssemblyDocument asm)
        {
            Inv.ComponentOccurrences occs = asm.ComponentDefinition.Occurrences;
            return new OccLevel(string.Empty, occs.Count, i => occs[i]);
        }

        public static OccLevel Children(Inv.ComponentOccurrence parent, string parentPath)
        {
            if (Safe(() => parent.Suppressed, false))
                throw new ToolException($"'{parentPath}' is suppressed; its children are not loaded.");
            Inv.ComponentOccurrencesEnumerator subs = parent.SubOccurrences;
            return new OccLevel(parentPath + "/", subs.Count, i => subs[i]);
        }

        /// <summary>Level to list: the top level, or the children of the occurrence at 'parentPath'.</summary>
        public static OccLevel Level(Inv.AssemblyDocument asm, string? parentPath) =>
            parentPath is null ? TopLevel(asm) : Children(FindOccurrence(asm, parentPath), NormalizePath(parentPath));

        public static string NormalizePath(string path) =>
            string.Join('/', path.Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

        /// <summary>
        /// Resolves "Sub:1/Part:2" (occurrence names separated by '/'). The first segment uses
        /// ComponentOccurrences.ItemByName; deeper segments scan the parent's SubOccurrences.
        /// </summary>
        public static Inv.ComponentOccurrence FindOccurrence(Inv.AssemblyDocument asm, string path)
        {
            string[] parts = NormalizePath(path).Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0)
                throw new ToolException("Occurrence path is empty.");

            Inv.ComponentOccurrence current;
            try
            {
                current = asm.ComponentDefinition.Occurrences.get_ItemByName(parts[0]);
            }
            catch (Exception ex) when (ex is COMException || ex is ArgumentException)
            {
                throw new ToolException($"No top-level occurrence named '{parts[0]}'. Use list_occurrences or find_occurrences_by_name.");
            }

            for (int p = 1; p < parts.Length; p++)
            {
                OccLevel level = Children(current, string.Join('/', parts.Take(p)));
                Inv.ComponentOccurrence? next = null;
                for (int i = 1; i <= level.Count && next is null; i++)
                {
                    Inv.ComponentOccurrence child = level.Item(i);
                    if (string.Equals(child.Name, parts[p], StringComparison.OrdinalIgnoreCase))
                        next = child;
                }
                current = next ?? throw new ToolException($"'{string.Join('/', parts.Take(p))}' has no child named '{parts[p]}'.");
            }
            return current;
        }

        /// <summary>Top-level occurrence only; edits refuse nested paths.</summary>
        public static Inv.ComponentOccurrence FindTopLevelOccurrence(Inv.AssemblyDocument asm, string name)
        {
            if (name.Contains('/'))
            {
                throw new ToolException(
                    $"Edits accept top-level occurrence names only, not paths ('{name}'). To edit inside a sub-assembly, " +
                    "pass the sub-assembly file as 'document' and the occurrence name inside it.");
            }
            return FindOccurrence(asm, name);
        }

        public static string? DefinitionFile(Inv.ComponentOccurrence o) =>
            Safe(() => o.ReferencedDocumentDescriptor.FullDocumentName, (string?)null);

        public static JsonObject OccurrenceBrief(Inv.ComponentOccurrence o, string path)
        {
            bool? suppressed = Safe(() => (bool?)o.Suppressed, null);
            return new JsonObject
            {
                ["name"] = Safe(() => o.Name, (string?)null),
                ["path"] = path,
                ["definitionFile"] = DefinitionFile(o),
                ["suppressed"] = suppressed,
                ["visible"] = suppressed == true ? null : Safe(() => (bool?)o.Visible, null),
                ["grounded"] = Safe(() => (bool?)o.Grounded, null),
                ["referenceMissing"] = Safe(() => (bool?)o.ReferencedDocumentDescriptor.ReferenceMissing, null),
                ["childCount"] = suppressed == true ? null : Safe(() => (int?)o.SubOccurrences.Count, null)
            };
        }

        /// <summary>Rotation (3x3) and translation of the occurrence, in Inventor database units (cm).</summary>
        public static JsonObject? Transform(Inv.ComponentOccurrence o)
        {
            return Safe<JsonObject?>(() =>
            {
                Inv.Matrix m = o.Transformation;
                var rotation = new JsonArray();
                for (int r = 1; r <= 3; r++)
                    rotation.Add(new JsonArray(Num(m.get_Cell(r, 1)), Num(m.get_Cell(r, 2)), Num(m.get_Cell(r, 3))));
                return new JsonObject
                {
                    ["translationCm"] = new JsonArray(Num(m.get_Cell(1, 4)), Num(m.get_Cell(2, 4)), Num(m.get_Cell(3, 4))),
                    ["rotation"] = rotation
                };
            }, null);
        }

        public static JsonObject PageResult(string itemsName, JsonArray items, int offset, int total) => new()
        {
            ["total"] = total,
            ["offset"] = offset,
            ["returned"] = items.Count,
            ["nextOffset"] = offset + items.Count < total ? offset + items.Count : null,
            [itemsName] = items
        };
    }

    /// <summary>Write safety checks.</summary>
    internal static class Safety
    {
        /// <summary>Null when the document may be changed; otherwise the reason it may not.</summary>
        public static string? WhyNotWritable(Inv._Document d)
        {
            string? path = InvHelp.Safe(() => d.FullFileName, (string?)null);
            if (!string.IsNullOrEmpty(path) && File.Exists(path))
            {
                try
                {
                    if (new FileInfo(path).IsReadOnly)
                        return "the file is read-only on disk (for example checked in to Vault, or a library/Content Center file)";
                }
                catch (IOException ex)
                {
                    return "cannot read the file attributes: " + ex.Message;
                }
                catch (UnauthorizedAccessException ex)
                {
                    return "cannot read the file attributes: " + ex.Message;
                }
            }

            // IsModifiable is read late-bound: if this Inventor build lacks it, the check is skipped.
            bool? modifiable = InvHelp.Safe<bool?>(() => (bool)((dynamic)d).IsModifiable, null);
            if (modifiable == false)
                return "Inventor reports the document is not modifiable (IsModifiable = false)";

            return null;
        }

        /// <summary>
        /// Local, fully qualified file path for tool input. Rejects UNC and device paths and reparse
        /// points (bridge-redesign.md section 4). Returns the normalised full path.
        /// </summary>
        public static string RequireLocalFile(string path, string argumentName, params string[] allowedExtensions)
        {
            if (!Path.IsPathFullyQualified(path))
                throw new ToolException($"'{argumentName}' must be a full path.", BridgeErrorCodes.PathNotAllowed);
            if (path.StartsWith(@"\\", StringComparison.Ordinal) || path.StartsWith("//", StringComparison.Ordinal))
                throw new ToolException($"'{argumentName}' must be a local path, not a UNC or device path.", BridgeErrorCodes.PathNotAllowed);

            string full = Path.GetFullPath(path);
            string ext = Path.GetExtension(full).ToLowerInvariant();
            if (allowedExtensions.Length > 0 && !allowedExtensions.Contains(ext))
                throw new ToolException($"'{argumentName}' must be one of: {string.Join(", ", allowedExtensions)}.", BridgeErrorCodes.PathNotAllowed);
            if (!File.Exists(full))
                throw new ToolException($"'{full}' does not exist.", BridgeErrorCodes.InvalidArguments);
            if ((File.GetAttributes(full) & FileAttributes.ReparsePoint) != 0)
                throw new ToolException($"'{full}' is a link (reparse point); pass the real file.", BridgeErrorCodes.PathNotAllowed);
            return full;
        }
    }
}

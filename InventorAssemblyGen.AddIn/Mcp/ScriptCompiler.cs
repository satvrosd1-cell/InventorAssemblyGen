using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;

namespace InventorAssemblyGen.AddIn.Mcp
{
    public sealed class ScriptCompileResult
    {
        public bool Success { get; set; }
        public IReadOnlyList<string> Errors { get; set; } = Array.Empty<string>();
        public byte[] Assembly { get; set; }
        public byte[] Pdb { get; set; }
    }

    /// <summary>
    /// Compiles Inventor scripts with Roslyn. Inventor loads its own, API-incompatible Microsoft.CodeAnalysis into the
    /// default load context (iLogic), so Roslyn must not be bound from here: the compiler lives in
    /// InventorAssemblyGen.ScriptCompiler.dll, which is loaded with its Roslyn dependencies into a private,
    /// process-wide <see cref="AssemblyLoadContext"/> named <see cref="RoslynContextName"/> and called through a
    /// cached delegate. This assembly must never reference a Roslyn or ScriptCompiler type statically.
    /// </summary>
    public static class ScriptCompiler
    {
        /// <summary>Must equal IsolatedCompiler.ScriptFileName in InventorAssemblyGen.ScriptCompiler.</summary>
        internal const string ScriptFileName = "Script.cs";

        internal const string RoslynContextName = "InventorAssemblyGen.Roslyn";
        private const string IsolatedAssemblyName = "InventorAssemblyGen.ScriptCompiler";
        private const string IsolatedCompilerType = "InventorAssemblyGen.ScriptCompiler.IsolatedCompiler";

        private static readonly Lazy<Func<string, string[], object[]>> IsolatedCompile =
            new Lazy<Func<string, string[], object[]>>(
                () => LoadIsolatedCompiler(Path.GetDirectoryName(typeof(ScriptCompiler).Assembly.Location)));

        private static readonly Lazy<string[]> ReferencePaths = new Lazy<string[]>(BuildReferencePaths);

        public static ScriptCompileResult Compile(string source)
        {
            // Shape documented on IsolatedCompiler.Compile: { bool success, string[] errors, byte[] assembly, byte[] pdb }.
            object[] r = IsolatedCompile.Value(source, ReferencePaths.Value);
            return new ScriptCompileResult
            {
                Success = (bool)r[0],
                Errors = (string[])r[1] ?? Array.Empty<string>(),
                Assembly = (byte[])r[2],
                Pdb = (byte[])r[3]
            };
        }

        /// <summary>What scripts may reference: the .NET runtime's assemblies plus the Inventor interop.</summary>
        private static string[] BuildReferencePaths()
        {
            var paths = new List<string>();
            if (AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") is string tpa)
                paths.AddRange(tpa.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries));
            paths.Add(typeof(Inventor.Application).Assembly.Location);
            return paths.Where(p => !string.IsNullOrEmpty(p)).ToArray();
        }

        internal static Func<string, string[], object[]> LoadIsolatedCompiler(string directory, string contextName = RoslynContextName)
        {
            try
            {
                var context = new RoslynLoadContext(directory, contextName);
                Assembly assembly = context.LoadFromAssemblyName(new AssemblyName(IsolatedAssemblyName));
                MethodInfo compile = assembly.GetType(IsolatedCompilerType, throwOnError: true)
                    .GetMethod("Compile", BindingFlags.Public | BindingFlags.Static, new[] { typeof(string), typeof(string[]) });
                if (compile == null || compile.ReturnType != typeof(object[]))
                    throw new MissingMethodException(IsolatedCompilerType, "object[] Compile(string, string[])");
                return compile.CreateDelegate<Func<string, string[], object[]>>();
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException(
                    $"The script compiler ({IsolatedAssemblyName}.dll with Microsoft.CodeAnalysis*.dll) could not be loaded from '{directory}': {ex.Message}", ex);
            }
        }

        /// <summary>
        /// Resolves InventorAssemblyGen.ScriptCompiler and every Microsoft.CodeAnalysis* assembly from the add-in's own
        /// directory; everything else (BCL, System.Collections.Immutable, ...) falls back to the default context.
        /// </summary>
        internal sealed class RoslynLoadContext : AssemblyLoadContext
        {
            private readonly string _directory;

            public RoslynLoadContext(string directory, string contextName = RoslynContextName) : base(contextName, isCollectible: false)
            {
                _directory = directory;
            }

            protected override Assembly Load(AssemblyName assemblyName)
            {
                string name = assemblyName.Name;
                if (name == null) return null;
                if (!string.Equals(name, IsolatedAssemblyName, StringComparison.OrdinalIgnoreCase)
                    && !name.StartsWith("Microsoft.CodeAnalysis", StringComparison.OrdinalIgnoreCase))
                    return null;

                // Satellite resource assemblies sit in a culture sub-folder (none are shipped: diagnostics use the invariant culture).
                string folder = string.IsNullOrEmpty(assemblyName.CultureName)
                    ? _directory
                    : Path.Combine(_directory, assemblyName.CultureName);
                string path = Path.Combine(folder, name + ".dll");
                if (File.Exists(path)) return LoadFromAssemblyPath(path);
                // A missing compiler assembly must fail loudly: returning null would silently fall back to the default
                // context (Inventor's own, incompatible Roslyn). Satellite (culture) lookups may legitimately be absent.
                if (string.IsNullOrEmpty(assemblyName.CultureName))
                    throw new FileNotFoundException($"Required script compiler assembly is missing: {path}", path);
                return null;
            }
        }
    }
}

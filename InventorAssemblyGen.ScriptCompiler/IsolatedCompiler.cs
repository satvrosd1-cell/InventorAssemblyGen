using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Emit;

namespace InventorAssemblyGen.ScriptCompiler
{
    /// <summary>
    /// Roslyn compiler for Inventor scripts, loaded by the add-in into its private "InventorAssemblyGen.Roslyn"
    /// AssemblyLoadContext and called through reflection. Its public surface uses BCL types only.
    /// </summary>
    public static class IsolatedCompiler
    {
        /// <summary>File name diagnostics and PDB sequence points refer to (the add-in's ScriptExecutor matches on it).</summary>
        public const string ScriptFileName = "Script.cs";

        private const string EntryPointError =
            "Script must declare public static class Script with public static object Run(Inventor.Application app) (optionally Run(Inventor.Application app, IReadOnlyDictionary<string,string> args))";

        // The #line directive maps everything after it back to line 1 of the user's script,
        // so diagnostics and PDB sequence points are relative to the user's source.
        private const string Prelude =
            "using System; using System.Collections.Generic; using System.Linq; using System.Globalization; using Inventor;\n#line 1 \"" + ScriptFileName + "\"\n";

        private static readonly object CacheLock = new object();
        private static string _cachedReferenceKey;
        private static IReadOnlyList<MetadataReference> _cachedReferences;

        /// <summary>
        /// Compiles <paramref name="source"/> (Debug, with a portable PDB) against <paramref name="referencePaths"/>.
        /// Returns a 4-element array: <c>[0] bool success</c>, <c>[1] string[] errors</c> ("line:column: message",
        /// relative to the user's script; empty on success), <c>[2] byte[] assembly</c> and <c>[3] byte[] pdb</c>
        /// (both null on failure). A missing <c>public static class Script</c> with
        /// <c>public static object Run(Inventor.Application app)</c> is reported as an error at 1:1.
        /// </summary>
        public static object[] Compile(string source, string[] referencePaths)
        {
            var tree = CSharpSyntaxTree.ParseText(
                Prelude + (source ?? string.Empty),
                new CSharpParseOptions(LanguageVersion.Latest),
                path: ScriptFileName,
                encoding: Encoding.UTF8);

            var compilation = CSharpCompilation.Create(
                "InventorScript_" + Guid.NewGuid().ToString("N"),
                new[] { tree },
                GetReferences(referencePaths ?? Array.Empty<string>()),
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary,
                    optimizationLevel: OptimizationLevel.Debug,
                    allowUnsafe: false));

            var errors = new List<string>();
            foreach (var d in compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error))
                errors.Add(Format(d));
            if (errors.Count == 0 && !HasEntryPoint(compilation))
                errors.Add("1:1: " + EntryPointError);
            if (errors.Count > 0)
                return Failure(errors);

            using var asm = new MemoryStream();
            using var pdb = new MemoryStream();
            var emit = compilation.Emit(asm, pdb,
                options: new EmitOptions(debugInformationFormat: DebugInformationFormat.PortablePdb));
            if (!emit.Success)
            {
                foreach (var d in emit.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error))
                    errors.Add(Format(d));
                return Failure(errors);
            }
            return new object[] { true, Array.Empty<string>(), asm.ToArray(), pdb.ToArray() };
        }

        private static object[] Failure(List<string> errors) => new object[] { false, errors.ToArray(), null, null };

        private static string Format(Diagnostic d)
        {
            var pos = d.Location.GetMappedLineSpan().StartLinePosition;
            return (pos.Line + 1) + ":" + (pos.Character + 1) + ": " + d.GetMessage(CultureInfo.InvariantCulture);
        }

        private static bool HasEntryPoint(CSharpCompilation compilation)
        {
            var type = compilation.GetTypeByMetadataName("Script");
            if (type == null || !type.IsStatic || type.DeclaredAccessibility != Accessibility.Public) return false;
            return type.GetMembers("Run").OfType<IMethodSymbol>().Any(m =>
                m.IsStatic && m.DeclaredAccessibility == Accessibility.Public
                && m.ReturnType.SpecialType == SpecialType.System_Object
                && ((m.Parameters.Length == 1 && m.Parameters[0].Type.ToDisplayString() == "Inventor.Application")
                    || (m.Parameters.Length == 2
                        && m.Parameters[0].Type.ToDisplayString() == "Inventor.Application"
                        && m.Parameters[1].Type.ToDisplayString() == "System.Collections.Generic.IReadOnlyDictionary<string, string>")));
        }

        /// <summary>Metadata references for the given paths; cached while the caller keeps passing the same list.</summary>
        private static IReadOnlyList<MetadataReference> GetReferences(string[] referencePaths)
        {
            string key = string.Join("\n", referencePaths);
            lock (CacheLock)
            {
                if (_cachedReferences != null && string.Equals(key, _cachedReferenceKey, StringComparison.Ordinal))
                    return _cachedReferences;
                _cachedReferences = referencePaths
                    .Where(p => !string.IsNullOrEmpty(p) && File.Exists(p))
                    .GroupBy(p => Path.GetFileName(p), StringComparer.OrdinalIgnoreCase)
                    .Select(g => (MetadataReference)MetadataReference.CreateFromFile(g.First()))
                    .ToList();
                _cachedReferenceKey = key;
                return _cachedReferences;
            }
        }
    }
}

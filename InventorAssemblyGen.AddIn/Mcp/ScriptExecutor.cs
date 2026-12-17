using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;

namespace InventorAssemblyGen.AddIn.Mcp
{
    public sealed class ScriptExecutionResult
    {
        public string Output { get; set; } = string.Empty;
        public string ReturnValue { get; set; }
        public Exception Exception { get; set; }
        public int? ScriptLine { get; set; }
    }

    public static class ScriptExecutor
    {
        private sealed class ScriptLoadContext : AssemblyLoadContext
        {
            public ScriptLoadContext() : base("InventorScript", isCollectible: true) { }

            // Inventor may load the add-in into a non-default ALC; resolve the script's references
            // (Inventor interop, BCL) through the add-in's own context so types are shared with the host.
            protected override Assembly Load(AssemblyName assemblyName)
            {
                var host = GetLoadContext(typeof(ScriptExecutor).Assembly);
                if (host == null || ReferenceEquals(host, this)) return null;
                try { return host.LoadFromAssemblyName(assemblyName); }
                catch (Exception) { return null; }
            }
        }

        public const string SignatureApp = "Run(Application)";
        public const string SignatureAppArgs = "Run(Application, IReadOnlyDictionary<string,string>)";

        private static readonly Type[] AppParams = { typeof(Inventor.Application) };
        private static readonly Type[] AppArgsParams = { typeof(Inventor.Application), typeof(IReadOnlyDictionary<string, string>) };

        /// <summary>Which public static Script.Run overloads the compiled script declares, in <see cref="SignatureApp"/>, <see cref="SignatureAppArgs"/> order.</summary>
        public static IReadOnlyList<string> FindRunSignatures(ScriptCompileResult compiled)
        {
            var found = new List<string>();
            var context = new ScriptLoadContext();
            try
            {
                using var asm = new MemoryStream(compiled.Assembly);
                using var pdb = new MemoryStream(compiled.Pdb);
                var type = context.LoadFromStream(asm, pdb).GetType("Script", throwOnError: true);
                if (type.GetMethod("Run", BindingFlags.Public | BindingFlags.Static, null, AppParams, null) != null) found.Add(SignatureApp);
                if (type.GetMethod("Run", BindingFlags.Public | BindingFlags.Static, null, AppArgsParams, null) != null) found.Add(SignatureAppArgs);
            }
            finally
            {
                context.Unload();
            }
            return found;
        }

        public static ScriptExecutionResult Execute(ScriptCompileResult compiled, Inventor.Application app, IReadOnlyDictionary<string, string> args = null)
        {
            var result = new ScriptExecutionResult();
            var originalOut = Console.Out;
            var writer = new StringWriter();
            var context = new ScriptLoadContext();
            try
            {
                Console.SetOut(writer);
                using var asm = new MemoryStream(compiled.Assembly);
                using var pdb = new MemoryStream(compiled.Pdb);
                var assembly = context.LoadFromStream(asm, pdb);
                var scriptType = assembly.GetType("Script", throwOnError: true);
                MethodInfo oneArg = scriptType.GetMethod("Run", BindingFlags.Public | BindingFlags.Static, null, AppParams, null);
                MethodInfo twoArg = scriptType.GetMethod("Run", BindingFlags.Public | BindingFlags.Static, null, AppArgsParams, null);
                // args supplied -> the two-argument form is required; otherwise prefer the one-argument form.
                MethodInfo run;
                object[] invokeArgs;
                if (args != null)
                {
                    run = twoArg;
                    invokeArgs = new object[] { app, args };
                }
                else if (oneArg != null)
                {
                    run = oneArg;
                    invokeArgs = new object[] { app };
                }
                else
                {
                    run = twoArg;
                    invokeArgs = new object[] { app, new Dictionary<string, string>() };
                }
                if (run == null)
                    throw new MissingMethodException("Script", "Run(Inventor.Application) or Run(Inventor.Application, IReadOnlyDictionary<string,string>)");
                try
                {
                    var value = run.Invoke(null, invokeArgs);
                    result.ReturnValue = value?.ToString();
                }
                catch (TargetInvocationException tie) when (tie.InnerException != null)
                {
                    Capture(result, tie.InnerException);
                }
            }
            catch (Exception ex)
            {
                Capture(result, ex);
            }
            finally
            {
                Console.SetOut(originalOut);
                result.Output = writer.ToString();
                context.Unload();
            }
            return result;
        }

        private static void Capture(ScriptExecutionResult result, Exception ex)
        {
            result.Exception = ex;
            var frame = new StackTrace(ex, true).GetFrames()
                .FirstOrDefault(f => string.Equals(f.GetFileName(), ScriptCompiler.ScriptFileName, StringComparison.OrdinalIgnoreCase)
                    && f.GetFileLineNumber() > 0);
            if (frame != null) result.ScriptLine = frame.GetFileLineNumber();
        }
    }
}

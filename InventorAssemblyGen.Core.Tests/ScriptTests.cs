using System;
using System.IO;
using System.Linq;
using System.Runtime.Loader;
using System.Threading;
using System.Threading.Tasks;
using InventorAssemblyGen.AddIn.Mcp;
using InventorAssemblyGen.Core.Mcp;

namespace InventorAssemblyGen.Core.Tests;

internal static class ScriptTests
{
    private const string Hello = "public static class Script { public static object Run(Inventor.Application app) { Console.WriteLine(\"Ø20 °\"); return 42; } }";

    public static int RunAll()
    {
        int failures = 0;
        var tests = new (string Name, Action Body)[]
        {
            (nameof(Script_CapturesConsoleAndReturnValue), Script_CapturesConsoleAndReturnValue),
            (nameof(Script_ReportsCompileErrorAtUserLine), Script_ReportsCompileErrorAtUserLine),
            (nameof(Script_RejectsMissingEntryPoint), Script_RejectsMissingEntryPoint),
            (nameof(Script_ReportsRuntimeExceptionLine), Script_ReportsRuntimeExceptionLine),
            (nameof(Script_CompilesWithRoslynIsolatedFromDefaultContext), Script_CompilesWithRoslynIsolatedFromDefaultContext),
            (nameof(Script_TwoArgRunReceivesArgs), Script_TwoArgRunReceivesArgs),
            (nameof(Script_TwoArgRunWithoutArgsGetsEmptyDictionary), Script_TwoArgRunWithoutArgsGetsEmptyDictionary),
            (nameof(Script_FindRunSignaturesListsBothForms), Script_FindRunSignaturesListsBothForms),
            (nameof(Script_GlobalizationUsingIsImplicit), Script_GlobalizationUsingIsImplicit),
            (nameof(Script_ZeroParameterRunIsCleanCompileError), Script_ZeroParameterRunIsCleanCompileError),
            (nameof(Tool_CompileOnlyReturnsSignaturesWithoutApp), Tool_CompileOnlyReturnsSignaturesWithoutApp),
            (nameof(Tool_CompileOnlyReportsCompileError), Tool_CompileOnlyReportsCompileError),
            (nameof(Tool_NonStringArgsValueIsInvalidArgs), Tool_NonStringArgsValueIsInvalidArgs),
            (nameof(Tool_ArgsWithOneArgScriptIsInvalidArgs), Tool_ArgsWithOneArgScriptIsInvalidArgs),
            (nameof(Script_MissingRoslynDllThrowsWithPath), Script_MissingRoslynDllThrowsWithPath),
            (nameof(Script_MissingScriptCompilerDllThrowsWithPath), Script_MissingScriptCompilerDllThrowsWithPath),
            (nameof(Invoker_TimesOutThenReportsBusy), Invoker_TimesOutThenReportsBusy),
            (nameof(Invoker_TurnsWorkExceptionIntoInternalError), Invoker_TurnsWorkExceptionIntoInternalError),
            (nameof(Invoker_SkipsWorkThatWouldStartAfterTimeout), Invoker_SkipsWorkThatWouldStartAfterTimeout),
            (nameof(Invoker_SkipsPendingWorkWhenCallerGoesAway), Invoker_SkipsPendingWorkWhenCallerGoesAway),
            (nameof(Invoker_BridgeWriteTimeoutSaysChangeMayStillApply), Invoker_BridgeWriteTimeoutSaysChangeMayStillApply),
        };
        foreach (var (name, body) in tests)
        {
            try
            {
                var task = Task.Run(body);
                if (!task.Wait(TimeSpan.FromSeconds(60))) throw new TimeoutException("test timed out");
                Console.WriteLine($"PASS {name}");
            }
            catch (Exception ex)
            {
                failures++;
                Console.Error.WriteLine($"FAIL {name}: {(ex is AggregateException a ? a.InnerException?.Message : ex.Message)}");
            }
        }
        return failures;
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static void Equal(string expected, string actual)
    {
        if (expected != actual) throw new InvalidOperationException($"expected '{expected}' but was '{actual}'");
    }

    static void Script_CapturesConsoleAndReturnValue()
    {
        var c = ScriptCompiler.Compile(Hello);
        Assert(c.Success, string.Join("\n", c.Errors));
        var r = ScriptExecutor.Execute(c, null);
        Assert(r.Exception == null, r.Exception?.ToString());
        Equal("Ø20 °", r.Output.Trim()); Equal("42", r.ReturnValue);
    }

    // Inventor loads its own, API-incompatible Microsoft.CodeAnalysis into the default load context (iLogic).
    // Our Roslyn must therefore live in its own "InventorAssemblyGen.Roslyn" context, never in Default.
    static void Script_CompilesWithRoslynIsolatedFromDefaultContext()
    {
        var c = ScriptCompiler.Compile(Hello);
        Assert(c.Success, string.Join("\n", c.Errors));
        var roslyn = AssemblyLoadContext.All.Where(ctx => ctx.Name == "InventorAssemblyGen.Roslyn").ToList();
        Assert(roslyn.Count == 1, $"expected exactly one 'InventorAssemblyGen.Roslyn' context, found {roslyn.Count}");
        foreach (string name in new[] { "Microsoft.CodeAnalysis", "Microsoft.CodeAnalysis.CSharp", "InventorAssemblyGen.ScriptCompiler" })
        {
            Assert(roslyn[0].Assemblies.Any(a => a.GetName().Name == name), name + " is not loaded in the Roslyn context");
            Assert(!AssemblyLoadContext.Default.Assemblies.Any(a => a.GetName().Name == name), name + " leaked into the default context");
        }
        Assert(!roslyn[0].IsCollectible, "Roslyn context is process-wide and non-collectible");
        Assert(ScriptCompiler.Compile(Hello).Success && AssemblyLoadContext.All.Count(ctx => ctx.Name == "InventorAssemblyGen.Roslyn") == 1,
            "context is reused across compiles");
    }

    private static string Flatten(Exception ex)
    {
        var sb = new System.Text.StringBuilder();
        for (var e = ex; e != null; e = e.InnerException) sb.AppendLine(e.Message);
        return sb.ToString();
    }

    static void Script_MissingRoslynDllThrowsWithPath()
    {
        string dir = Path.Combine(Path.GetTempPath(), "iag-noroslyn-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            File.Copy(Path.Combine(AppContext.BaseDirectory, "InventorAssemblyGen.ScriptCompiler.dll"),
                Path.Combine(dir, "InventorAssemblyGen.ScriptCompiler.dll"));
            string message = null;
            try
            {
                var compile = ScriptCompiler.LoadIsolatedCompiler(dir, "InventorAssemblyGen.Roslyn.Test");
                compile(Hello, Array.Empty<string>());
            }
            catch (Exception ex) { message = Flatten(ex); }
            Assert(message != null, "expected an exception when Microsoft.CodeAnalysis.dll is missing");
            string expected = Path.Combine(dir, "Microsoft.CodeAnalysis");
            Assert(message.Contains(expected), $"message should contain '{expected}' but was: {message}");
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    static void Script_MissingScriptCompilerDllThrowsWithPath()
    {
        string dir = Path.Combine(Path.GetTempPath(), "iag-nosc-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            InvalidOperationException caught = null;
            try { ScriptCompiler.LoadIsolatedCompiler(dir, "InventorAssemblyGen.Roslyn.Test"); }
            catch (InvalidOperationException ex) { caught = ex; }
            Assert(caught != null, "expected InvalidOperationException when the ScriptCompiler dll is missing");
            Assert(caught.Message.Contains(dir), $"message should contain '{dir}' but was: {caught.Message}");
            Assert(caught.InnerException is FileNotFoundException, $"inner exception should be FileNotFoundException but was: {caught.InnerException?.GetType().Name}");
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    private const string TwoArg = "public static class Script { public static object Run(Inventor.Application app, IReadOnlyDictionary<string,string> args) { return ";

    static void Script_TwoArgRunReceivesArgs()
    {
        var c = ScriptCompiler.Compile(TwoArg + "double.Parse(args[\"w\"], CultureInfo.InvariantCulture) * 2; } }");
        Assert(c.Success, string.Join("\n", c.Errors));
        var old = System.Globalization.CultureInfo.CurrentCulture;
        System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.InvariantCulture;
        try
        {
            var r = ScriptExecutor.Execute(c, null, new System.Collections.Generic.Dictionary<string, string> { ["w"] = "2.5" });
            Assert(r.Exception == null, r.Exception?.ToString());
            Equal("5", r.ReturnValue);
        }
        finally { System.Globalization.CultureInfo.CurrentCulture = old; }
    }

    static void Script_TwoArgRunWithoutArgsGetsEmptyDictionary()
    {
        var c = ScriptCompiler.Compile(TwoArg + "args.Count; } }");
        Assert(c.Success, string.Join("\n", c.Errors));
        var r = ScriptExecutor.Execute(c, null);
        Assert(r.Exception == null, r.Exception?.ToString());
        Equal("0", r.ReturnValue);
    }

    static void Script_FindRunSignaturesListsBothForms()
    {
        var both = ScriptCompiler.Compile("public static class Script {\n public static object Run(Inventor.Application app) { return 1; }\n public static object Run(Inventor.Application app, IReadOnlyDictionary<string,string> args) { return 2; } }");
        Assert(both.Success, string.Join("\n", both.Errors));
        Equal(ScriptExecutor.SignatureApp + "|" + ScriptExecutor.SignatureAppArgs, string.Join("|", ScriptExecutor.FindRunSignatures(both)));
        Equal(ScriptExecutor.SignatureApp, string.Join("|", ScriptExecutor.FindRunSignatures(ScriptCompiler.Compile(Hello))));
    }

    static void Script_GlobalizationUsingIsImplicit()
    {
        var ok = ScriptCompiler.Compile("public static class Script { public static object Run(Inventor.Application app) { return CultureInfo.InvariantCulture.Name; } }");
        Assert(ok.Success, string.Join("\n", ok.Errors));
        var bad = ScriptCompiler.Compile("public static class Script {\n public static object Run(Inventor.Application app) {\n return undefinedThing + CultureInfo.InvariantCulture.Name; } }");
        Assert(!bad.Success && bad.Errors.Any(e => e.StartsWith("3:")), string.Join("\n", bad.Errors));
    }

    static string RunTool(string objectJson)
    {
        using var doc = System.Text.Json.JsonDocument.Parse("{\"featureType\":\"script\",\"object\":" + objectJson + "}");
        var r = new InventorExecuteTools(null).Handle(doc.RootElement);
        return (r.IsError ? "ERR:" : "OK:") + r.Content[0].Text;
    }

    static string Js(string s) => System.Text.Json.JsonSerializer.Serialize(s);

    static void Script_ZeroParameterRunIsCleanCompileError()
    {
        var c = ScriptCompiler.Compile("public static class Script { public static object Run() { return 1; } }");
        Assert(!c.Success && c.Errors.Any(e => e.Contains("public static class Script")), string.Join("\n", c.Errors));
    }

    static void Tool_CompileOnlyReturnsSignaturesWithoutApp()
    {
        string r = RunTool("{\"script\":" + Js(Hello) + ",\"compileOnly\":true}");
        Assert(r.StartsWith("OK:") && r.Contains("\"compiled\":true") && r.Contains("Run(Application)"), r);
    }

    static void Tool_CompileOnlyReportsCompileError()
    {
        string r = RunTool("{\"script\":" + Js("public static class Script { public static object Run(Inventor.Application app) { return nope; } }") + ",\"compileOnly\":true}");
        Assert(r.StartsWith("ERR:") && r.Contains("compile_error"), r);
    }

    static void Tool_NonStringArgsValueIsInvalidArgs()
    {
        try
        {
            RunTool("{\"script\":" + Js(Hello) + ",\"args\":{\"w\":2}}");
            throw new InvalidOperationException("expected ToolArgumentException");
        }
        catch (ToolArgumentException ex) { Assert(ex.Message.Contains("object.args values must be strings"), ex.Message); }
    }

    static void Tool_ArgsWithOneArgScriptIsInvalidArgs()
    {
        // null app: reaching the command check or Execute would throw, so this also proves nothing ran.
        string r = RunTool("{\"script\":" + Js(Hello) + ",\"args\":{\"w\":\"1\"}}");
        Assert(r.StartsWith("ERR:") && r.Contains("invalid_args") && r.Contains("Script does not accept args"), r);
    }

    static void Script_ReportsCompileErrorAtUserLine()
    {
        var c = ScriptCompiler.Compile("public static class Script {\n public static object Run(Inventor.Application app) {\n return undefinedThing; } }");
        Assert(!c.Success && c.Errors.Any(e => e.StartsWith("3:")), string.Join("\n", c.Errors));
    }

    static void Script_RejectsMissingEntryPoint()
    {
        var c = ScriptCompiler.Compile("public static class Other { }");
        Assert(!c.Success && c.Errors.Any(e => e.Contains("public static class Script")), string.Join("\n", c.Errors));
    }

    static void Script_ReportsRuntimeExceptionLine()
    {
        var c = ScriptCompiler.Compile("public static class Script {\n public static object Run(Inventor.Application app) {\n throw new InvalidOperationException(\"boom\"); } }");
        var r = ScriptExecutor.Execute(c, null);
        Assert(r.Exception is InvalidOperationException && r.ScriptLine == 3, $"{r.Exception} line {r.ScriptLine}");
    }

    static void Invoker_TimesOutThenReportsBusy()
    {
        var gate = new ManualResetEventSlim();
        var inv = new UiThreadInvoker(a => new Thread(() => a()).Start());
        var first = inv.Invoke(() => { gate.Wait(); return McpToolResult.Text("late"); }, TimeSpan.FromMilliseconds(200));
        Assert(first.Content[0].Text.StartsWith("[timeout]"), first.Content[0].Text);
        var second = inv.Invoke(() => McpToolResult.Text("x"), TimeSpan.FromSeconds(1));
        Assert(second.Content[0].Text.StartsWith("[busy]"), second.Content[0].Text);
        gate.Set(); Thread.Sleep(100);
        Assert(!inv.Invoke(() => McpToolResult.Text("x"), TimeSpan.FromSeconds(1)).IsError, "free again after work finishes");
    }

    static void Invoker_SkipsWorkThatWouldStartAfterTimeout()
    {
        int posts = 0;
        // The first posted item reaches the "UI thread" only after the caller has given up waiting.
        var inv = new UiThreadInvoker(a =>
        {
            int delay = Interlocked.Increment(ref posts) == 1 ? 500 : 0;
            new Thread(() => { Thread.Sleep(delay); a(); }).Start();
        });
        int executed = 0;
        var first = inv.Invoke(() => { Interlocked.Increment(ref executed); return McpToolResult.Text("late"); }, TimeSpan.FromMilliseconds(100));
        Assert(first.IsError && first.Content[0].Text.StartsWith("[timeout]") && first.Content[0].Text.Contains("will not run"), first.Content[0].Text);

        McpToolResult next = null;
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < deadline)
        {
            next = inv.Invoke(() => McpToolResult.Text("next"), TimeSpan.FromSeconds(2));
            if (!next.Content[0].Text.StartsWith("[busy]")) break;
            Thread.Sleep(50);
        }
        Assert(next != null && !next.IsError && next.Content[0].Text == "next", "invoker free after the abandoned item is skipped: " + next?.Content[0].Text);
        Thread.Sleep(100);
        Assert(Volatile.Read(ref executed) == 0, "abandoned work must never execute");
    }

    static void Invoker_SkipsPendingWorkWhenCallerGoesAway()
    {
        Action queued = null;
        var inv = new UiThreadInvoker(a => queued = a); // the "UI thread" has not reached the item yet
        using var gone = new CancellationTokenSource(200);
        int executed = 0;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var r = inv.Invoke(() => { Interlocked.Increment(ref executed); return McpToolResult.Text("late"); }, TimeSpan.FromSeconds(30), gone.Token);
        Assert(sw.Elapsed < TimeSpan.FromSeconds(10), "returned when the caller went away, not at the timeout");
        Assert(r.IsError && r.Content[0].Text.Contains("will not run"), r.Content[0].Text);
        queued();
        Assert(Volatile.Read(ref executed) == 0, "work abandoned by a gone caller must never execute");
        var again = inv.Invoke(() => McpToolResult.Text("x"), TimeSpan.FromMilliseconds(200));
        Assert(!again.Content[0].Text.StartsWith("[busy]"), "invoker freed once the skipped item ran: " + again.Content[0].Text);
    }

    static void Invoker_BridgeWriteTimeoutSaysChangeMayStillApply()
    {
        var gate = new ManualResetEventSlim();
        try
        {
            var inv = new UiThreadInvoker(a => new Thread(() => a()).Start());
            var r = inv.Invoke(() => { gate.Wait(); return McpToolResult.Text("late"); }, TimeSpan.FromMilliseconds(200),
                CancellationToken.None, ToolRouter.StillRunningMessage("set_parameter"));
            string text = r.Content[0].Text;
            Assert(text.StartsWith("[timeout]") && text.Contains("approved change may still be applying") && text.Contains("audit log")
                && text.Contains("before retrying") && !text.Contains("script"), text);
        }
        finally { gate.Set(); }
        foreach (string tool in new[] { "export_model", "batch_apply", "save_document" })
            Assert(ToolRouter.StillRunningMessage(tool).Contains("approved change"), tool);
        foreach (string tool in new[] { "inventor_execute", "get_mass_properties", "list_sketches", "bridge_get_mass_properties" })
            Assert(ToolRouter.StillRunningMessage(tool).Contains("script may still be running"), tool);
    }

    static void Invoker_TurnsWorkExceptionIntoInternalError()
    {
        var inv = new UiThreadInvoker(a => new Thread(() => a()).Start());
        var r = inv.Invoke(() => throw new InvalidOperationException("kaboom"), TimeSpan.FromSeconds(2));
        Assert(r.IsError && r.Content[0].Text.StartsWith("[internal_error]") && r.Content[0].Text.Contains("kaboom"), r.Content[0].Text);
        Assert(!inv.Invoke(() => McpToolResult.Text("x"), TimeSpan.FromSeconds(1)).IsError, "free after exception");
    }
}

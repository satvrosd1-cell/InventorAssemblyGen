using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using InventorAssemblyGen.Core.Knowledge;
using InventorAssemblyGen.Core.Macros;
using InventorAssemblyGen.Core.Mcp;

namespace InventorAssemblyGen.Core.Tests;

internal static class LocalToolRouterTests
{
    private const string OneArg = "public static class Script { public static object Run(Inventor.Application app) { return 1; } }";
    private const string TwoArg = "public static class Script { public static object Run(Inventor.Application app, IReadOnlyDictionary<string,string> args) { return args[\"w\"]; } }";
    private const string SigOne = "Run(Application)";
    private const string SigTwo = "Run(Application, IReadOnlyDictionary<string,string>)";

    public static int RunAll()
    {
        int failures = 0;
        var tests = new (string Name, Action Body)[]
        {
            (nameof(Router_ForwardsUnownedToolsUntouched), Router_ForwardsUnownedToolsUntouched),
            (nameof(Router_MacroSaveCompileErrorWritesNothing), Router_MacroSaveCompileErrorWritesNothing),
            (nameof(Router_MacroSaveOfflineSavesUnverifiedWithWarning), Router_MacroSaveOfflineSavesUnverifiedWithWarning),
            (nameof(Router_MacroSaveWithParamsNeedsTwoArgRun), Router_MacroSaveWithParamsNeedsTwoArgRun),
            (nameof(Router_MacroSaveSuccessIsVerified), Router_MacroSaveSuccessIsVerified),
            (nameof(Router_MacroSaveInvalidParametersForwardsNothing), Router_MacroSaveInvalidParametersForwardsNothing),
            (nameof(Router_NonBooleanFlagsAreInvalidArgs), Router_NonBooleanFlagsAreInvalidArgs),
            (nameof(Router_MacroSaveOverwriteNeedsConfirmation), Router_MacroSaveOverwriteNeedsConfirmation),
            (nameof(Router_MacroRunForwardsExactExecuteRequest), Router_MacroRunForwardsExactExecuteRequest),
            (nameof(Router_MacroRunInvalidArgsForwardsNothing), Router_MacroRunInvalidArgsForwardsNothing),
            (nameof(Router_MacroRunRecordsAddinUnavailable), Router_MacroRunRecordsAddinUnavailable),
            (nameof(Router_MacroRunAppendsMacroBlockOnSuccess), Router_MacroRunAppendsMacroBlockOnSuccess),
            (nameof(Router_MacroDeleteNeedsConfirmation), Router_MacroDeleteNeedsConfirmation),
            (nameof(Router_MacroListNeverForwards), Router_MacroListNeverForwards),
            (nameof(Router_KnowledgeReadOutsideRootsIsInvalidArgs), Router_KnowledgeReadOutsideRootsIsInvalidArgs),
            (nameof(Router_KnowledgeRangesAreInvalidArgs), Router_KnowledgeRangesAreInvalidArgs),
            (nameof(Router_UnknownOperationIsInvalidArgs), Router_UnknownOperationIsInvalidArgs),
            (nameof(Router_CalculateIsLocalAndBadInputIsInvalidArgs), Router_CalculateIsLocalAndBadInputIsInvalidArgs),
        };
        foreach (var (name, body) in tests)
        {
            try { body(); Console.WriteLine("PASS " + name); }
            catch (Exception ex) { failures++; Console.Error.WriteLine($"FAIL {name}: {ex.Message}"); }
        }
        return failures;
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private sealed class Harness : IDisposable
    {
        public string Root = Path.Combine(Path.GetTempPath(), "lt-router-" + Guid.NewGuid().ToString("N"));
        public string MacrosDir => Path.Combine(Root, "macros");
        public MacroStore Store;
        public LocalToolRouter Router;
        public List<(string Tool, string Args)> Calls = new();
        public Queue<McpToolResult> Scripted = new();

        public Harness(string[] knowledgeFolders = null)
        {
            Directory.CreateDirectory(Root);
            Store = new MacroStore(MacrosDir);
            var cfg = new KnowledgeConfig(knowledgeFolders ?? Array.Empty<string>());
            Router = new LocalToolRouter(Store, new KnowledgeIndex(() => cfg), (tool, args) =>
            {
                Calls.Add((tool, args.ValueKind == JsonValueKind.Undefined ? null : args.GetRawText()));
                return Scripted.Count > 0 ? Scripted.Dequeue() : McpToolResult.Text("{}");
            });
        }

        public McpToolResult Call(string tool, string json)
        {
            using var doc = JsonDocument.Parse(json);
            return Router.Call(tool, doc.RootElement.Clone());
        }

        public void Dispose() { try { Directory.Delete(Root, true); } catch { } }
    }

    private static string Text(McpToolResult r) => r.Content[0].Text;
    private static string Esc(string s) => JsonSerializer.Serialize(s);
    private static McpToolResult Compiled(params string[] sigs) =>
        McpToolResult.Text("{\"compiled\":true,\"signatures\":[" + string.Join(",", sigs.Select(Esc)) + "]}");

    private static void AssertError(McpToolResult r, string code)
    {
        Assert(r.IsError && Text(r).StartsWith("[" + code + "]"), "expected " + code + " but got: " + Text(r));
    }

    private static string SaveJson(string name, string script, string extra = "") =>
        "{\"operation\":\"save\",\"name\":" + Esc(name) + ",\"description\":\"d\",\"script\":" + Esc(script) + extra + "}";

    private static void Router_CalculateIsLocalAndBadInputIsInvalidArgs()
    {
        using var h = new Harness();
        var r = h.Call("inventor_calculate", "{\"calculator\":\"iso286_fit\",\"inputs\":{\"nominal_mm\":25,\"hole\":\"H7\",\"shaft\":\"g6\"}}");
        string text = r.Content.First(c => c.Type == "text").Text;
        Assert(text.Contains("\"clearance\""), "fit result: " + text);
        Assert(h.Calls.Count == 0, "calculator must not reach Inventor");
        AssertError(h.Call("inventor_calculate", "{\"calculator\":\"gearbox\",\"inputs\":{}}"), "invalid_args");
        AssertError(h.Call("inventor_calculate", "{\"calculator\":\"beam\",\"inputs\":{\"support\":\"simple\"}}"), "invalid_args");
        AssertError(h.Call("inventor_calculate", "{\"calculator\":\"beam\"}"), "invalid_args");
    }

    private static void Router_ForwardsUnownedToolsUntouched()
    {
        using var h = new Harness();
        var expected = McpToolResult.Text("hello");
        h.Scripted.Enqueue(expected);
        var r = h.Call("inventor_read", "{\"queryType\":\"x\"}");
        Assert(ReferenceEquals(r, expected), "result object returned unchanged");
        Assert(h.Calls.Count == 1 && h.Calls[0].Tool == "inventor_read" && h.Calls[0].Args == "{\"queryType\":\"x\"}", "forwarded verbatim");
    }

    private static void Router_MacroSaveCompileErrorWritesNothing()
    {
        using var h = new Harness();
        h.Scripted.Enqueue(McpToolResult.Error("compile_error", "1:1: boom"));
        var r = h.Call("inventor_macro", SaveJson("bad", OneArg));
        AssertError(r, "compile_error");
        Assert(!Directory.Exists(h.MacrosDir) || Directory.GetFiles(h.MacrosDir).Length == 0, "nothing written");
        using var sent = JsonDocument.Parse(h.Calls[0].Args);
        Assert(h.Calls[0].Tool == "inventor_execute", "tool");
        Assert(sent.RootElement.GetProperty("featureType").GetString() == "script", "featureType");
        Assert(sent.RootElement.GetProperty("object").GetProperty("compileOnly").GetBoolean(), "compileOnly");
        Assert(sent.RootElement.GetProperty("object").GetProperty("script").GetString() == OneArg, "script");
    }

    private static void Router_MacroSaveOfflineSavesUnverifiedWithWarning()
    {
        using var h = new Harness();
        h.Scripted.Enqueue(McpToolResult.Error("addin_unavailable", "Inventor is not running"));
        var r = h.Call("inventor_macro", SaveJson("offline", OneArg));
        Assert(!r.IsError, Text(r));
        Assert(Text(r).Contains("Inventor add-in not running: the script was saved without being compiled (verified: false)."), Text(r));
        Assert(!h.Store.Get("offline").Verified, "saved unverified");
    }

    private static void Router_MacroSaveWithParamsNeedsTwoArgRun()
    {
        using var h = new Harness();
        h.Scripted.Enqueue(Compiled(SigOne));
        var r = h.Call("inventor_macro", SaveJson("p", OneArg, ",\"parameters\":[{\"name\":\"w\",\"type\":\"number\",\"default\":\"4\"}]"));
        AssertError(r, "invalid_args");
        Assert(Text(r).Contains("Macro declares parameters but the script has no Run(Inventor.Application app, IReadOnlyDictionary<string,string> args)."), Text(r));
        Assert(!File.Exists(Path.Combine(h.MacrosDir, "p.json")), "nothing written");
    }

    private static void Router_MacroSaveSuccessIsVerified()
    {
        using var h = new Harness();
        h.Scripted.Enqueue(Compiled(SigOne, SigTwo));
        var r = h.Call("inventor_macro", SaveJson("box", TwoArg, ",\"parameters\":[{\"name\":\"w\",\"type\":\"number\",\"default\":\"4\"}],\"tags\":[\"part\"]"));
        Assert(!r.IsError, Text(r));
        var m = h.Store.Get("box");
        Assert(m.Verified && m.Parameters.Count == 1 && m.Tags.Contains("part") && m.Script == TwoArg, "saved verified");
        Assert(!Text(r).Contains("public static class"), "result omits script");
    }

    private static void Router_MacroSaveInvalidParametersForwardsNothing()
    {
        using var h = new Harness();
        var r = h.Call("inventor_macro", SaveJson("x", TwoArg, ",\"parameters\":[{\"name\":\"1bad\",\"type\":\"number\"}]"));
        AssertError(r, "invalid_args");
        Assert(h.Calls.Count == 0, "no forward");
        r = h.Call("inventor_macro", SaveJson("Bad Name", TwoArg));
        AssertError(r, "invalid_args");
        Assert(h.Calls.Count == 0, "no forward for bad name");
    }

    private static void Router_NonBooleanFlagsAreInvalidArgs()
    {
        using var h = new Harness();
        AssertError(h.Call("inventor_macro", SaveJson("x", OneArg, ",\"readOnly\":\"true\"")), "invalid_args");
        AssertError(h.Call("inventor_macro", SaveJson("x", OneArg, ",\"overwrite\":1")), "invalid_args");
        AssertError(h.Call("inventor_macro", "{\"operation\":\"delete\",\"name\":\"x\",\"userConfirmedDelete\":\"true\"}"), "invalid_args");
        Assert(h.Calls.Count == 0, "nothing forwarded");
        Assert(!Directory.Exists(h.MacrosDir) || Directory.GetFiles(h.MacrosDir).Length == 0, "nothing written");
        h.Scripted.Enqueue(Compiled(SigOne));
        Assert(!h.Call("inventor_macro", SaveJson("ok", OneArg, ",\"readOnly\":null")).IsError, "null still means absent");
    }

    private static void Router_MacroSaveOverwriteNeedsConfirmation()
    {
        using var h = new Harness();
        h.Scripted.Enqueue(Compiled(SigOne));
        Assert(!h.Call("inventor_macro", SaveJson("dup", OneArg)).IsError, "first save");
        h.Scripted.Enqueue(Compiled(SigOne));
        var r = h.Call("inventor_macro", SaveJson("dup", OneArg + " "));
        AssertError(r, "confirmation_required");
        Assert(h.Store.Get("dup").Script == OneArg, "unchanged");
        h.Scripted.Enqueue(Compiled(SigOne));
        r = h.Call("inventor_macro", SaveJson("dup", OneArg + " ", ",\"overwrite\":true"));
        Assert(!r.IsError, Text(r));
        Assert(h.Store.Get("dup").Script == OneArg + " ", "overwritten");
    }

    private static void SeedMacro(Harness h, string name, string script, bool readOnly = false)
    {
        h.Store.Save(new MacroDefinition
        {
            Name = name, Description = "d", Script = script, ReadOnly = readOnly, Verified = true,
            Parameters = new List<MacroParameter> { new MacroParameter { Name = "w", Type = "number", Default = "4" } },
        }, false);
    }

    private static void Router_MacroRunForwardsExactExecuteRequest()
    {
        using var h = new Harness();
        SeedMacro(h, "box", TwoArg);
        h.Scripted.Enqueue(McpToolResult.Text("ok"));
        var r = h.Call("inventor_macro", "{\"operation\":\"run\",\"name\":\"box\",\"args\":{\"w\":4}}");
        Assert(!r.IsError, Text(r));
        Assert(h.Calls.Count == 1 && h.Calls[0].Tool == "inventor_execute", "one execute call");
        using var actual = JsonDocument.Parse(h.Calls[0].Args);
        using var expected = JsonDocument.Parse("{\"featureType\":\"script\",\"object\":{\"script\":" + Esc(TwoArg) + ",\"args\":{\"w\":\"4\"},\"readOnly\":false}}");
        Assert(Equivalent(expected.RootElement, actual.RootElement), "forwarded: " + h.Calls[0].Args);
        Assert(h.Store.Get("box").LastRun?.Ok == true, "lastRun ok");

        h.Scripted.Enqueue(McpToolResult.Text("ok"));
        h.Call("inventor_macro", "{\"operation\":\"run\",\"name\":\"box\",\"timeoutSeconds\":30}");
        using var second = JsonDocument.Parse(h.Calls[1].Args);
        Assert(second.RootElement.GetProperty("object").GetProperty("timeoutSeconds").GetInt32() == 30, "timeout forwarded");
        Assert(second.RootElement.GetProperty("object").GetProperty("args").GetProperty("w").GetString() == "4", "default applied");
    }

    private static bool Equivalent(JsonElement a, JsonElement b)
    {
        if (a.ValueKind != b.ValueKind) return false;
        switch (a.ValueKind)
        {
            case JsonValueKind.Object:
                var pa = a.EnumerateObject().OrderBy(p => p.Name, StringComparer.Ordinal).ToList();
                var pb = b.EnumerateObject().OrderBy(p => p.Name, StringComparer.Ordinal).ToList();
                return pa.Count == pb.Count && pa.Zip(pb).All(t => t.First.Name == t.Second.Name && Equivalent(t.First.Value, t.Second.Value));
            case JsonValueKind.Array:
                var la = a.EnumerateArray().ToList(); var lb = b.EnumerateArray().ToList();
                return la.Count == lb.Count && la.Zip(lb).All(t => Equivalent(t.First, t.Second));
            case JsonValueKind.String:
                return a.GetString() == b.GetString();
            default:
                return a.GetRawText() == b.GetRawText();
        }
    }

    private static void Router_MacroRunInvalidArgsForwardsNothing()
    {
        using var h = new Harness();
        SeedMacro(h, "box", TwoArg);
        var r = h.Call("inventor_macro", "{\"operation\":\"run\",\"name\":\"box\",\"args\":{\"w\":\"abc\",\"zzz\":1}}");
        AssertError(r, "invalid_args");
        Assert(h.Calls.Count == 0, "nothing forwarded");
        Assert(h.Store.Get("box").LastRun == null, "lastRun untouched");
        AssertError(h.Call("inventor_macro", "{\"operation\":\"run\",\"name\":\"nope\"}"), "invalid_args");
    }

    private static void Router_MacroRunRecordsAddinUnavailable()
    {
        using var h = new Harness();
        SeedMacro(h, "box", TwoArg);
        h.Scripted.Enqueue(McpToolResult.Error("addin_unavailable", "Inventor is not running"));
        var r = h.Call("inventor_macro", "{\"operation\":\"run\",\"name\":\"box\"}");
        AssertError(r, "addin_unavailable");
        var last = h.Store.Get("box").LastRun;
        Assert(last != null && !last.Ok && last.Error.Contains("addin_unavailable"), "lastRun: " + last?.Error);
    }

    private static void Router_MacroRunAppendsMacroBlockOnSuccess()
    {
        using var h = new Harness();
        SeedMacro(h, "box", TwoArg);
        h.Scripted.Enqueue(McpToolResult.Text("result"));
        var r = h.Call("inventor_macro", "{\"operation\":\"run\",\"name\":\"box\",\"args\":{\"w\":2.5}}");
        Assert(r.Content.Count == 2 && r.Content[0].Text == "result", "two blocks");
        using var doc = JsonDocument.Parse(r.Content[1].Text);
        Assert(doc.RootElement.GetProperty("macro").GetString() == "box", "macro name");
        Assert(doc.RootElement.GetProperty("args").GetProperty("w").GetString() == "2.5", "normalised args");
    }

    private static void Router_MacroDeleteNeedsConfirmation()
    {
        using var h = new Harness();
        SeedMacro(h, "box", TwoArg);
        AssertError(h.Call("inventor_macro", "{\"operation\":\"delete\",\"name\":\"box\"}"), "confirmation_required");
        Assert(File.Exists(Path.Combine(h.MacrosDir, "box.json")), "still there");
        var r = h.Call("inventor_macro", "{\"operation\":\"delete\",\"name\":\"box\",\"userConfirmedDelete\":true}");
        Assert(!r.IsError, Text(r));
        Assert(!File.Exists(Path.Combine(h.MacrosDir, "box.json")), "moved");
        Assert(Directory.GetFiles(Path.Combine(h.MacrosDir, ".trash")).Length == 1, "in trash");
    }

    private static void Router_MacroListNeverForwards()
    {
        using var h = new Harness();
        SeedMacro(h, "box", TwoArg);
        var r = h.Call("inventor_macro", "{\"operation\":\"list\"}");
        Assert(!r.IsError && h.Calls.Count == 0, Text(r));
        using var doc = JsonDocument.Parse(Text(r));
        Assert(doc.RootElement.GetProperty("macros").GetArrayLength() == 1, "one macro");
        Assert(doc.RootElement.GetProperty("invalid").GetArrayLength() == 0, "no invalid");
        Assert(!Text(r).Contains("public static class"), "list omits scripts");
    }

    private static void Router_KnowledgeReadOutsideRootsIsInvalidArgs()
    {
        using var h = new Harness();
        var kroot = Path.Combine(h.Root, "kb"); Directory.CreateDirectory(kroot);
        File.WriteAllText(Path.Combine(h.Root, "secret.txt"), "x");
        using var h2 = new Harness(new[] { kroot });
        var r = h2.Call("inventor_knowledge", "{\"operation\":\"read\",\"path\":" + Esc(Path.Combine(h.Root, "secret.txt")) + "}");
        AssertError(r, "invalid_args");
        Assert(Text(r).Contains("outside the configured knowledge folders"), Text(r));
        File.WriteAllText(Path.Combine(kroot, "a.txt"), "hello world");
        r = h2.Call("inventor_knowledge", "{\"operation\":\"read\",\"path\":" + Esc(Path.Combine(kroot, "a.txt")) + "}");
        Assert(!r.IsError && Text(r).Contains("hello world") && Text(r).Contains("\"nextOffset\":null"), Text(r));
    }

    private static void Router_KnowledgeRangesAreInvalidArgs()
    {
        using var h = new Harness();
        var kroot = Path.Combine(h.Root, "kb"); Directory.CreateDirectory(kroot);
        File.WriteAllText(Path.Combine(kroot, "a.txt"), "hello world");
        using var h2 = new Harness(new[] { kroot });
        string p = Esc(Path.Combine(kroot, "a.txt"));
        AssertError(h2.Call("inventor_knowledge", "{\"operation\":\"read\",\"path\":" + p + ",\"maxChars\":100001}"), "invalid_args");
        AssertError(h2.Call("inventor_knowledge", "{\"operation\":\"read\",\"path\":" + p + ",\"maxChars\":0}"), "invalid_args");
        AssertError(h2.Call("inventor_knowledge", "{\"operation\":\"read\",\"path\":" + p + ",\"offset\":-1}"), "invalid_args");
        AssertError(h2.Call("inventor_knowledge", "{\"operation\":\"read\",\"path\":" + p + ",\"offset\":1.5}"), "invalid_args");
        AssertError(h2.Call("inventor_knowledge", "{\"operation\":\"search\",\"query\":\"hello\",\"limit\":101}"), "invalid_args");
        AssertError(h2.Call("inventor_knowledge", "{\"operation\":\"search\",\"query\":\"hello\",\"limit\":0}"), "invalid_args");
        var r = h2.Call("inventor_knowledge", "{\"operation\":\"search\",\"query\":\"hello\"}");
        Assert(!r.IsError && Text(r).Contains("a.txt"), Text(r));
    }

    private static void Router_UnknownOperationIsInvalidArgs()
    {
        using var h = new Harness();
        AssertError(h.Call("inventor_macro", "{\"operation\":\"explode\"}"), "invalid_args");
        AssertError(h.Call("inventor_macro", "{}"), "invalid_args");
        AssertError(h.Call("inventor_knowledge", "{\"operation\":\"explode\"}"), "invalid_args");
        Assert(h.Calls.Count == 0, "nothing forwarded");
    }
}

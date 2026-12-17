using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using InventorAssemblyGen.Core.Mcp;

namespace InventorAssemblyGen.Core.Tests;

internal static class McpTransportTests
{
    public static int RunAll()
    {
        int failures = 0;
        var tests = new (string Name, Action Body)[]
        {
            (nameof(Transport_ReadsNewlineDelimitedMessages), Transport_ReadsNewlineDelimitedMessages),
            (nameof(Transport_WritesSingleLineWithTrailingNewline), Transport_WritesSingleLineWithTrailingNewline),
            (nameof(Handler_IgnoresNotifications), Handler_IgnoresNotifications),
            (nameof(Handler_EchoesNumericAndStringIds), Handler_EchoesNumericAndStringIds),
            (nameof(Handler_InitializeEchoesSupportedProtocolVersion), Handler_InitializeEchoesSupportedProtocolVersion),
            (nameof(Handler_InitializeFallsBackForUnknownProtocolVersion), Handler_InitializeFallsBackForUnknownProtocolVersion),
            (nameof(Handler_UnknownMethodReturnsMinus32601), Handler_UnknownMethodReturnsMinus32601),
            (nameof(Handler_ParseErrorReturnsMinus32700), Handler_ParseErrorReturnsMinus32700),
            (nameof(Catalog_ListsTwentyTwoToolsIncludingNewOnes), Catalog_ListsTwentyTwoToolsIncludingNewOnes),
            (nameof(Catalog_NewToolsHaveFullSchemas), Catalog_NewToolsHaveFullSchemas),
            (nameof(Handler_ToolsListReturnsCatalog), Handler_ToolsListReturnsCatalog),
            (nameof(Handler_ToolsCallForwardsNameArgsAndReturnsResult), Handler_ToolsCallForwardsNameArgsAndReturnsResult),
            (nameof(ToolResult_ErrorFormatsCodeAndMessage), ToolResult_ErrorFormatsCodeAndMessage),
            (nameof(ToolResult_ImageContentSerializesBase64), ToolResult_ImageContentSerializesBase64),
            (nameof(Catalog_DescriptionsDoNotOverpromise), Catalog_DescriptionsDoNotOverpromise),
        };
        foreach (var (name, body) in tests)
        {
            try { body(); Console.WriteLine($"PASS {name}"); }
            catch (Exception ex) { failures++; Console.Error.WriteLine($"FAIL {name}: {ex.Message}"); }
        }
        return failures;
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static void Equal(string expected, string actual)
    {
        if (!StringComparer.OrdinalIgnoreCase.Equals(expected, actual))
            throw new InvalidOperationException($"Expected '{expected}', got '{actual}'.");
    }

    /// <summary>Ordinal, case-sensitive comparison for exact (e.g. Unicode round-trip) checks.</summary>
    private static void EqualExact(string expected, string actual)
    {
        if (!string.Equals(expected, actual, StringComparison.Ordinal))
            throw new InvalidOperationException($"Expected exactly '{expected}', got '{actual}'.");
    }

    private static void Transport_ReadsNewlineDelimitedMessages()
    {
        var r = new StringReader("{\"a\":1}\n\n{\"b\":\"Ø20 °\"}\n");
        Equal("{\"a\":1}", McpStdioTransport.ReadMessage(r));
        EqualExact("{\"b\":\"Ø20 °\"}", McpStdioTransport.ReadMessage(r));
        Assert(McpStdioTransport.ReadMessage(r) == null, "EOF must return null");
    }

    private static void Transport_WritesSingleLineWithTrailingNewline()
    {
        var w = new StringWriter();
        McpStdioTransport.WriteMessage(w, "{\"a\":1}");
        Assert(w.ToString() == "{\"a\":1}\n", w.ToString());
    }

    private static void Handler_IgnoresNotifications()
    {
        var h = new McpRequestHandler((_, _) => McpToolResult.Text("x"));
        Assert(h.HandleLine("{\"jsonrpc\":\"2.0\",\"method\":\"notifications/initialized\"}") == null, "no reply to notification");
    }

    private static void Handler_EchoesNumericAndStringIds()
    {
        var h = new McpRequestHandler((_, _) => McpToolResult.Text("x"));
        Assert(h.HandleLine("{\"jsonrpc\":\"2.0\",\"id\":7,\"method\":\"ping\"}").Contains("\"id\":7"), "numeric id");
        Assert(h.HandleLine("{\"jsonrpc\":\"2.0\",\"id\":\"a\",\"method\":\"ping\"}").Contains("\"id\":\"a\""), "string id");
    }

    private static void Handler_InitializeEchoesSupportedProtocolVersion()
    {
        var h = new McpRequestHandler((_, _) => null);
        var json = h.HandleLine("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"initialize\",\"params\":{\"protocolVersion\":\"2025-03-26\"}}");
        Assert(json.Contains("\"protocolVersion\":\"2025-03-26\""), json);
        Assert(json.Contains("inventor-assemblygen-mcp"), json);
    }

    private static void Handler_InitializeFallsBackForUnknownProtocolVersion()
    {
        var h = new McpRequestHandler((_, _) => null);
        var json = h.HandleLine("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"initialize\",\"params\":{\"protocolVersion\":\"1999-01-01\"}}");
        Assert(json.Contains("\"protocolVersion\":\"2025-06-18\""), json);
    }

    private static void Handler_UnknownMethodReturnsMinus32601()
    {
        var h = new McpRequestHandler((_, _) => null);
        var json = h.HandleLine("{\"jsonrpc\":\"2.0\",\"id\":3,\"method\":\"nope\"}");
        Assert(json.Contains("-32601") && json.Contains("\"id\":3"), json);
    }

    private static void Handler_ParseErrorReturnsMinus32700()
    {
        var h = new McpRequestHandler((_, _) => null);
        var json = h.HandleLine("{not json");
        Assert(json.Contains("-32700"), json);
    }

    private static void Catalog_ListsTwentyTwoToolsIncludingNewOnes()
    {
        // 22 connector tools + the 53 Bridge tools (45 ported + 7 sheet metal + create_drawing + 2 fastener tools); every tool carries a title and hints.
        var names = McpToolCatalog.All.Where(t => !t.IsBridge).Select(t => t.Name).ToList();
        foreach (var t in McpToolCatalog.All)
        {
            Assert(t.Annotations != null && !string.IsNullOrWhiteSpace(t.Annotations.Title), "title for " + t.Name);
            Assert(!(t.Annotations.ReadOnlyHint && t.Annotations.DestructiveHint), "read-only and destructive: " + t.Name);
        }
        Assert(McpToolCatalog.All.Single(t => t.Name == "inventor_read").Annotations.ReadOnlyHint, "inventor_read read-only");
        Assert(McpToolCatalog.All.Single(t => t.Name == "inventor_execute").Annotations.DestructiveHint, "inventor_execute destructive");
        Assert(names.Count == 23, $"expected 23, got {names.Count}");
        Assert(McpToolCatalog.All.Count == 23 + InventorAssemblyGen.Core.Mcp.Bridge.BridgeToolCatalog.All.Count, $"total {McpToolCatalog.All.Count}");
        foreach (var n in new[] { "inventor_read", "inventor_update", "inventor_execute", "inspect_assembly", "cad_add_extrusion", "inventor_macro", "inventor_knowledge", "inventor_calculate" })
            Assert(names.Contains(n), n);
    }

    private static void Catalog_NewToolsHaveFullSchemas()
    {
        var read = McpToolCatalog.All.Single(t => t.Name == "inventor_read").InputSchema;
        Assert(read.GetProperty("required").EnumerateArray().Any(e => e.GetString() == "queryType"), "queryType required");
        Assert(read.GetProperty("properties").GetProperty("queryType").GetProperty("enum").GetArrayLength() == 5, "queryType enum");
        var exec = McpToolCatalog.All.Single(t => t.Name == "inventor_execute").InputSchema;
        Assert(exec.GetProperty("properties").GetProperty("object").GetProperty("properties").TryGetProperty("userConfirmedSaveAndClose", out _), "execute object props");
        var upd = McpToolCatalog.All.Single(t => t.Name == "inventor_update").InputSchema;
        Assert(upd.GetProperty("properties").GetProperty("featureType").GetProperty("enum").GetArrayLength() == 2, "undo/redo");
    }

    private static void Handler_ToolsListReturnsCatalog()
    {
        var h = new McpRequestHandler((_, _) => null);
        using var doc = JsonDocument.Parse(h.HandleLine("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"tools/list\"}"));
        Assert(doc.RootElement.GetProperty("result").GetProperty("tools").GetArrayLength() == McpToolCatalog.All.Count && McpToolCatalog.All.Count == 98, "23 connector + 75 Bridge tools");
    }

    private static void Handler_ToolsCallForwardsNameArgsAndReturnsResult()
    {
        string seenName = null; string seenArg = null;
        var h = new McpRequestHandler((n, a) => { seenName = n; seenArg = a.GetProperty("queryType").GetString(); return McpToolResult.Text("ok"); });
        var json = h.HandleLine("{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"tools/call\",\"params\":{\"name\":\"inventor_read\",\"arguments\":{\"queryType\":\"status\"}}}");
        Equal("inventor_read", seenName); Equal("status", seenArg);
        Assert(json.Contains("\"text\":\"ok\"") && json.Contains("\"isError\":false"), json);
    }

    private static void ToolResult_ErrorFormatsCodeAndMessage()
    {
        var r = McpToolResult.Error("timeout", "too slow");
        Assert(r.IsError && r.Content[0].Text == "[timeout] too slow", r.Content[0].Text);
    }

    private static void Catalog_DescriptionsDoNotOverpromise()
    {
        string D(string name) => McpToolCatalog.All.Single(t => t.Name == name).Description;
        const string legacyNote = "Only when the user explicitly asks. Prefer inventor_execute featureType=document, which enforces save/discard confirmation.";
        Assert(D("inventor_save_document").EndsWith(legacyNote), D("inventor_save_document"));
        Assert(D("inventor_close_document").EndsWith(legacyNote), D("inventor_close_document"));
        Assert(D("inventor_save_document").StartsWith("Save the currently active Inventor document."), "legacy text kept");

        string exec = D("inventor_execute");
        foreach (var phrase in new[] { "Save", "SaveAs", "Close", "Documents.Add", "featureType 'document'", "ONLY the active document",
                                       "not rolled back", "otherDocumentsChanged", "dirtyBefore" })
            Assert(exec.Contains(phrase), "execute description mentions: " + phrase);

        string update = D("inventor_update");
        Assert(!update.Contains("Each successful inventor_execute script is a single undo step"), "no unconditional undo-step promise");
        Assert(update.Contains("no active document"), "update description qualifies the undo step");
    }

    private static void ToolResult_ImageContentSerializesBase64()
    {
        var h = new McpRequestHandler((_, _) => new McpToolResult { Content = { McpContent.FromImage(new byte[] { 1, 2, 3 }) } });
        var json = h.HandleLine("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"tools/call\",\"params\":{\"name\":\"x\",\"arguments\":{}}}");
        Assert(json.Contains("\"type\":\"image\"") && json.Contains("\"data\":\"AQID\"") && json.Contains("\"mimeType\":\"image/png\"") && !json.Contains("\"text\""), json);
    }
}

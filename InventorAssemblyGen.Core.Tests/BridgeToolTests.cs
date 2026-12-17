using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using InventorAssemblyGen.AddIn.Bridge;
using InventorAssemblyGen.AddIn.Mcp;
using InventorAssemblyGen.Core.Mcp;
using InventorAssemblyGen.Core.Mcp.Bridge;
using ToolException = InventorAssemblyGen.AddIn.Bridge.ToolException;

namespace InventorAssemblyGen.Core.Tests;

/// <summary>The Bridge tools ported from the merge copy: catalog, collisions, routing, error mapping, safety helpers.</summary>
internal static class BridgeToolTests
{
    private static readonly string[] ExpectedBridgeTools =
    {
        "list_open_documents", "get_document_info", "list_occurrences", "get_occurrence_tree", "find_occurrences_by_name",
        "list_parameters", "list_features", "get_mass_properties", "find_interferences",
        "set_parameter", "suppress_occurrence", "unsuppress_occurrence", "set_occurrence_visibility",
        "replace_occurrence_definition", "add_constraint", "save_document",
        "list_sketches", "list_work_planes", "get_sketch_geometry", "get_iproperties", "list_constraints",
        "list_library_generators", "list_content_center", "weld_report",
        "create_document", "open_document", "save_document_as", "close_document",
        "create_sketch", "add_sketch_entities", "add_sketch_constraints", "add_sketch_dimensions",
        "extrude", "revolve", "hole", "fillet", "chamfer", "create_work_plane",
        "set_user_parameters", "set_iproperties", "add_occurrence", "place_content_center_part",
        "batch_apply", "export_model", "export_drawing", "undo_last_bridge_operation",
        "sheet_metal_convert", "sheet_metal_face", "sheet_metal_contour_flange", "sheet_metal_flange", "sheet_metal_cut", "sheet_metal_corner_round", "sheet_metal_flat_pattern", "create_drawing", "insert_fastener", "add_bolted_connection", "convert_to_weldment", "add_fillet_weld", "add_welding_symbol", "add_frame_member", "frame_end_cut", "add_pipe_run", "add_parallel_key", "create_shaft", "create_spring", "create_spur_gear", "add_spline", "create_cam", "create_belt_drive", "add_o_ring", "create_bevel_gear", "create_worm_drive", "create_cylindrical_cam",
        "list_content_libraries", "configure_content_library", "publish_to_content_center"
    };

    public static int RunAll()
    {
        int failures = 0;
        var tests = new (string Name, Action Body)[]
        {
            (nameof(Bridge_CatalogHasAllMergeCopyTools), Bridge_CatalogHasAllMergeCopyTools),
            (nameof(Bridge_ConnectorCatalogListsEveryBridgeToolUnchanged), Bridge_ConnectorCatalogListsEveryBridgeToolUnchanged),
            (nameof(Bridge_CollisionsAreExactlyTheDocumentedOnes), Bridge_CollisionsAreExactlyTheDocumentedOnes),
            (nameof(Bridge_CollisionKeepsConnectorToolAndRenamesBridgeTool), Bridge_CollisionKeepsConnectorToolAndRenamesBridgeTool),
            (nameof(Bridge_ConnectorToolNamesAreUnique), Bridge_ConnectorToolNamesAreUnique),
            (nameof(Bridge_RegistryHasHandlerForEveryTool), Bridge_RegistryHasHandlerForEveryTool),
            (nameof(Bridge_RouterDispatchesBridgeToolToHandler), Bridge_RouterDispatchesBridgeToolToHandler),
            (nameof(Bridge_RouterServesRenamedCollisionUnderBridgeName), Bridge_RouterServesRenamedCollisionUnderBridgeName),
            (nameof(Bridge_RouterNeverSendsConnectorNameToBridge), Bridge_RouterNeverSendsConnectorNameToBridge),
            (nameof(Bridge_RouterUnknownToolStaysUnknown), Bridge_RouterUnknownToolStaysUnknown),
            (nameof(Bridge_HostValidatesArgumentsAgainstSchema), Bridge_HostValidatesArgumentsAgainstSchema),
            (nameof(Bridge_HostMapsBridgeErrorsToPipeCodes), Bridge_HostMapsBridgeErrorsToPipeCodes),
            (nameof(Bridge_HostRefusesWhenInventorBusy), Bridge_HostRefusesWhenInventorBusy),
            (nameof(Bridge_HostAppendsWarnings), Bridge_HostAppendsWarnings),
            (nameof(Bridge_HostPassesLiveDeadlineAndClient), Bridge_HostPassesLiveDeadlineAndClient),
            (nameof(Bridge_HostLinksCallerGoneTokenIntoDeadline), Bridge_HostLinksCallerGoneTokenIntoDeadline),
            (nameof(Bridge_TestRouterRefusesConnectorToolsCleanly), Bridge_TestRouterRefusesConnectorToolsCleanly),
            (nameof(Bridge_TimeoutAllowsForApproval), Bridge_TimeoutAllowsForApproval),
            (nameof(Bridge_EveryErrorCodeMaps), Bridge_EveryErrorCodeMaps),
            (nameof(Bridge_WriteGateTreatsSelectCommandAsIdle), Bridge_WriteGateTreatsSelectCommandAsIdle),
            (nameof(Bridge_AutoApproveIsOnOnlyForExplicitTrue), Bridge_AutoApproveIsOnOnlyForExplicitTrue),
            (nameof(Bridge_CreatePolicyEnforcesAllowlist), Bridge_CreatePolicyEnforcesAllowlist),
            (nameof(Bridge_WriteSchemasRejectApproveArgument), Bridge_WriteSchemasRejectApproveArgument),
        };
        foreach (var (name, body) in tests)
        {
            try
            {
                body();
                Console.WriteLine($"PASS {name}");
            }
            catch (Exception ex)
            {
                failures++;
                Console.Error.WriteLine($"FAIL {name}: {ex.Message}");
            }
        }
        return failures;
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static JsonElement J(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.Clone();
    }

    private static string Text(McpToolResult r) => string.Join("\n", r.Content.Select(c => c.Text));

    /// <summary>Fake handlers for every catalog tool: echo the tool name and the arguments.</summary>
    private static Dictionary<string, BridgeToolHandler> EchoHandlers(List<string> calls = null)
    {
        var handlers = new Dictionary<string, BridgeToolHandler>(StringComparer.Ordinal);
        foreach (BridgeToolDefinition d in BridgeToolCatalog.All)
        {
            string name = d.Name;
            handlers[name] = (app, args, ctx) =>
            {
                calls?.Add(name);
                return BridgeReply.Success(new JsonObject { ["handledBy"] = name, ["args"] = args.DeepClone() });
            };
        }
        return handlers;
    }

    private static ToolRouter RouterWith(Dictionary<string, BridgeToolHandler> handlers, Func<Inventor.Application, string> busy = null)
        => new ToolRouter(new BridgeToolHost(null, handlers, busy ?? (_ => null)));

    private static void Bridge_CatalogHasAllMergeCopyTools()
    {
        var names = BridgeToolCatalog.All.Select(d => d.Name).ToList();
        Assert(names.Count == ExpectedBridgeTools.Length, $"Expected {ExpectedBridgeTools.Length} Bridge tools, got {names.Count}.");
        foreach (string n in ExpectedBridgeTools)
            Assert(names.Contains(n), "Missing Bridge tool " + n);
    }

    private static void Bridge_ConnectorCatalogListsEveryBridgeToolUnchanged()
    {
        foreach (BridgeToolDefinition d in BridgeToolCatalog.All)
        {
            string exposed = BridgeMcpTools.ExposedName(d.Name);
            var tool = McpToolCatalog.All.SingleOrDefault(t => t.Name == exposed && t.IsBridge);
            Assert(tool != null, "tools/list lacks Bridge tool " + exposed);
            Assert(JsonNode.DeepEquals(JsonNode.Parse(tool.InputSchema.GetRawText()), JsonNode.Parse(d.InputSchema)),
                "Schema changed for " + exposed);
            if (exposed == d.Name)
                Assert(tool.Description == d.Description, "Description changed for " + d.Name);
            else
                Assert(tool.Description.StartsWith(d.Description, StringComparison.Ordinal), "Renamed tool keeps the description: " + exposed);
            Assert(tool.Annotations.ReadOnlyHint == d.ReadOnly && tool.Annotations.DestructiveHint == !d.ReadOnly, "Annotations of " + exposed);
        }
    }

    private static void Bridge_CollisionsAreExactlyTheDocumentedOnes()
    {
        var connectorOwn = McpToolCatalog.All.Where(t => !t.IsBridge).Select(t => t.Name).ToHashSet();
        var actual = BridgeToolCatalog.All.Select(d => d.Name).Where(connectorOwn.Contains).OrderBy(n => n).ToArray();
        var documented = BridgeMcpTools.ConnectorCollisions.OrderBy(n => n).ToArray();
        Assert(actual.SequenceEqual(documented),
            "Collisions " + string.Join(",", actual) + " differ from documented " + string.Join(",", documented));
        Assert(documented.SequenceEqual(new[] { "get_mass_properties" }), "Only get_mass_properties collides.");
    }

    private static void Bridge_CollisionKeepsConnectorToolAndRenamesBridgeTool()
    {
        var own = McpToolCatalog.All.Single(t => t.Name == "get_mass_properties");
        Assert(!own.IsBridge && own.Annotations.ReadOnlyHint, "get_mass_properties is the connector's read-only tool");
        Assert(own.InputSchema.GetProperty("properties").EnumerateObject().Count() == 0, "connector get_mass_properties schema unchanged (no args)");
        Assert(McpToolCatalog.All.Any(t => t.Name == "bridge_get_mass_properties"), "Bridge version listed as bridge_get_mass_properties");
        Assert(BridgeMcpTools.BridgeName("get_mass_properties") == null, "connector name is not a Bridge name");
        Assert(BridgeMcpTools.BridgeName("bridge_get_mass_properties") == "get_mass_properties", "renamed maps back");
        Assert(BridgeMcpTools.BridgeName("bridge_list_sketches") == null, "only collisions take the prefix");
        Assert(BridgeMcpTools.BridgeName("list_sketches") == "list_sketches", "plain Bridge name");
    }

    private static void Bridge_ConnectorToolNamesAreUnique()
    {
        var dup = McpToolCatalog.All.GroupBy(t => t.Name).Where(g => g.Count() > 1).Select(g => g.Key).ToList();
        Assert(dup.Count == 0, "Duplicate tool names: " + string.Join(",", dup));
    }

    private static void Bridge_RegistryHasHandlerForEveryTool()
    {
        var handlers = ToolRegistry.Build(new WriteGate());
        var catalog = BridgeToolCatalog.All.Select(d => d.Name).OrderBy(n => n).ToArray();
        Assert(handlers.Keys.OrderBy(n => n).SequenceEqual(catalog), "Registry and catalog differ.");
        _ = new BridgeToolHost(null, handlers, _ => null); // throws if a catalog tool has no handler
        bool threw = false;
        try { _ = new BridgeToolHost(null, new Dictionary<string, BridgeToolHandler>(), _ => null); }
        catch (InvalidOperationException) { threw = true; }
        Assert(threw, "A half-registered host must fail at startup.");
    }

    private static void Bridge_RouterDispatchesBridgeToolToHandler()
    {
        var calls = new List<string>();
        var router = RouterWith(EchoHandlers(calls));
        foreach (string name in ExpectedBridgeTools.Where(n => !BridgeMcpTools.ConnectorCollisions.Contains(n)))
        {
            BridgeToolDefinition d = BridgeToolCatalog.Find(name);
            var required = d.ParseInputSchema()["required"] as JsonArray;
            var args = new JsonObject();
            if (required != null)
            {
                foreach (JsonNode r in required)
                {
                    string prop = r.GetValue<string>();
                    string type = d.ParseInputSchema()["properties"][prop]["type"].GetValue<string>();
                    args[prop] = type switch
                    {
                        "string" => "x",
                        "integer" or "number" => 2,
                        "boolean" => true,
                        "array" => new JsonArray(),
                        _ => new JsonObject()
                    };
                }
            }
            var result = router.Handle(name, J(args.ToJsonString()));
            Assert(!result.IsError, name + ": " + Text(result));
            Assert(Text(result).Contains("\"handledBy\":\"" + name + "\""), name + " reached the wrong handler: " + Text(result));
        }
        Assert(calls.Count == ExpectedBridgeTools.Length - 1, "every non-colliding tool called once");
    }

    private static void Bridge_RouterServesRenamedCollisionUnderBridgeName()
    {
        var router = RouterWith(EchoHandlers());
        var result = router.Handle("bridge_get_mass_properties", J("{\"occurrence\":\"Rail:2\"}"));
        Assert(!result.IsError && Text(result).Contains("\"handledBy\":\"get_mass_properties\""), Text(result));
        Assert(Text(result).Contains("Rail:2"), "arguments passed through");
    }

    private static void Bridge_RouterNeverSendsConnectorNameToBridge()
    {
        var calls = new List<string>();
        var router = RouterWith(EchoHandlers(calls));
        var result = router.Handle("get_mass_properties", J("{}"));
        Assert(calls.Count == 0, "connector get_mass_properties must not reach the Bridge handler");
        Assert(!Text(result).Contains("handledBy"), Text(result));
        var read = router.Handle("inventor_read", J("{\"queryType\":\"status\"}"));
        Assert(calls.Count == 0 && read.IsError, "inventor_read is not a Bridge tool");
    }

    private static void Bridge_RouterUnknownToolStaysUnknown()
    {
        var router = RouterWith(EchoHandlers());
        foreach (string name in new[] { "no_such_tool", "bridge_list_sketches", "bridge_", "" })
        {
            var r = router.Handle(name, J("{}"));
            Assert(r.IsError && Text(r).StartsWith("[unknown_tool]"), name + ": " + Text(r));
        }
        Assert(!BridgeToolHost.Handles(null), "null is not a tool");
    }

    private static void Bridge_HostValidatesArgumentsAgainstSchema()
    {
        var calls = new List<string>();
        var router = RouterWith(EchoHandlers(calls));
        var unknown = router.Handle("list_sketches", J("{\"bogus\":1}"));
        Assert(unknown.IsError && Text(unknown).StartsWith("[invalid_args]") && Text(unknown).Contains("bogus"), Text(unknown));
        var missing = router.Handle("set_parameter", J("{\"name\":\"d0\"}"));
        Assert(missing.IsError && Text(missing).StartsWith("[invalid_args]") && Text(missing).Contains("expression"), Text(missing));
        var type = router.Handle("list_occurrences", J("{\"limit\":\"ten\"}"));
        Assert(type.IsError && Text(type).StartsWith("[invalid_args]"), Text(type));
        var notObject = router.Handle("list_sketches", J("[1]"));
        Assert(notObject.IsError && Text(notObject).StartsWith("[invalid_args]"), Text(notObject));
        Assert(calls.Count == 0, "invalid calls never reach a handler");
    }

    private static void Bridge_HostMapsBridgeErrorsToPipeCodes()
    {
        var handlers = EchoHandlers();
        handlers["set_parameter"] = (app, args, ctx) => BridgeReply.Fail(BridgeErrorCodes.ApprovalDenied, "The user denied the change in Inventor. Nothing was changed.");
        handlers["save_document"] = (app, args, ctx) => throw new ToolException("outside allowlist", BridgeErrorCodes.PathNotAllowed);
        handlers["list_sketches"] = (app, args, ctx) => throw new System.Runtime.InteropServices.COMException("boom", unchecked((int)0x80004005));
        handlers["list_features"] = (app, args, ctx) => throw new InvalidOperationException("bad state");
        handlers["list_parameters"] = (app, args, ctx) => BridgeReply.Fail(BridgeErrorCodes.InventorBusy, "busy now");
        var router = RouterWith(handlers);

        string denied = Text(router.Handle("set_parameter", J("{\"name\":\"d0\",\"expression\":\"5 mm\"}")));
        Assert(denied == "[approval_denied] The user denied the change in Inventor. Nothing was changed.", denied);
        string path = Text(router.Handle("save_document", J("{\"document\":\"a.ipt\"}")));
        Assert(path == "[path_not_allowed] outside allowlist", path);
        string com = Text(router.Handle("list_sketches", J("{}")));
        Assert(com == "[inventor_error] boom", com);
        string other = Text(router.Handle("list_features", J("{}")));
        Assert(other.StartsWith("[internal_error] InvalidOperationException: bad state"), other);
        string busy = Text(router.Handle("list_parameters", J("{}")));
        Assert(busy == "[busy] busy now", busy);
    }

    private static void Bridge_HostRefusesWhenInventorBusy()
    {
        var calls = new List<string>();
        var router = RouterWith(EchoHandlers(calls), _ => "Inventor has a dialog open. Close it and try again.");
        var r = router.Handle("list_sketches", J("{}"));
        Assert(r.IsError && Text(r) == "[busy] Inventor has a dialog open. Close it and try again.", Text(r));
        Assert(calls.Count == 0, "handler not called while Inventor is busy");
    }

    private static void Bridge_HostAppendsWarnings()
    {
        var handlers = EchoHandlers();
        handlers["list_sketches"] = (app, args, ctx) =>
        {
            var reply = BridgeReply.Success(new JsonObject { ["a"] = 1 });
            reply.Warnings.Add("w1");
            reply.Warnings.Add("w2");
            return reply;
        };
        var r = RouterWith(handlers).Handle("list_sketches", J("{}"));
        Assert(!r.IsError && r.Content.Count == 2 && r.Content[0].Text == "{\"a\":1}" && r.Content[1].Text == "warnings: w1; w2",
            string.Join(" | ", r.Content.Select(c => c.Text)));
    }

    private static void Bridge_HostPassesLiveDeadlineAndClient()
    {
        var handlers = EchoHandlers();
        CallContext seen = null;
        handlers["set_parameter"] = (app, args, ctx) => { seen = ctx; return BridgeReply.Success(null); };
        var r = RouterWith(handlers).Handle("set_parameter", J("{\"name\":\"d0\",\"expression\":\"5 mm\",\"dryRun\":true}"));
        Assert(!r.IsError && Text(r) == "{}", Text(r));
        Assert(seen != null && seen.Client == BridgeToolHost.ClientName && !seen.Cancellation.IsCancellationRequested && seen.RequestId.Length > 0,
            "context");
    }

    private static void Bridge_HostLinksCallerGoneTokenIntoDeadline()
    {
        var handlers = EchoHandlers();
        bool? cancelledAtStart = null, cancelledLater = null;
        using var gone = new System.Threading.CancellationTokenSource();
        handlers["set_parameter"] = (app, args, ctx) =>
        {
            cancelledAtStart = ctx.Cancellation.IsCancellationRequested;
            gone.Cancel(); // the pipe client disconnects while the approval dialog would be open
            cancelledLater = ctx.Cancellation.IsCancellationRequested;
            return BridgeReply.Success(null);
        };
        var r = RouterWith(handlers).Handle("set_parameter", J("{\"name\":\"d0\",\"expression\":\"5 mm\"}"), gone.Token);
        Assert(!r.IsError, Text(r));
        Assert(cancelledAtStart == false && cancelledLater == true, $"start {cancelledAtStart}, later {cancelledLater}");
    }

    private static void Bridge_TestRouterRefusesConnectorToolsCleanly()
    {
        var router = RouterWith(EchoHandlers());
        foreach (string tool in new[] { "inventor_read", "inventor_update", "inventor_execute" })
        {
            string text = Text(router.Handle(tool, J("{}")));
            Assert(text.StartsWith("[addin_unavailable]") && !text.Contains("NullReference"), tool + ": " + text);
        }
    }

    private static void Bridge_TimeoutAllowsForApproval()
    {
        var empty = J("{}");
        foreach (BridgeToolDefinition d in BridgeToolCatalog.All)
        {
            string exposed = BridgeMcpTools.ExposedName(d.Name);
            double s = ToolRouter.GetTimeout(exposed, empty).TotalSeconds;
            if (d.Kind == BridgeToolKind.Read)
                Assert(s == 60, exposed + " read timeout " + s);
            else
                Assert(s == 600 && s * 1000 > BridgeWire.ApprovalTimeoutMs + 60000, exposed + " write timeout " + s);
        }
        Assert(ToolRouter.GetTimeout("get_mass_properties", empty).TotalSeconds == 600, "connector get_mass_properties unchanged");
        Assert(ToolRouter.GetTimeout("inventor_read", empty).TotalSeconds == 60, "inventor_read unchanged");
    }

    private static void Bridge_EveryErrorCodeMaps()
    {
        var known = typeof(PipeErrorCodes).GetFields().Select(f => (string)f.GetValue(null)).ToHashSet();
        foreach (var f in typeof(BridgeErrorCodes).GetFields())
        {
            string code = (string)f.GetValue(null);
            string mapped = BridgeMcpTools.MapErrorCode(code);
            Assert(known.Contains(mapped), code + " -> " + mapped);
        }
        Assert(BridgeMcpTools.MapErrorCode(BridgeErrorCodes.InvalidArguments) == PipeErrorCodes.InvalidArgs, "invalid args");
        Assert(BridgeMcpTools.MapErrorCode(BridgeErrorCodes.InventorBusy) == PipeErrorCodes.Busy, "busy");
        Assert(BridgeMcpTools.MapErrorCode(BridgeErrorCodes.BridgeShuttingDown) == PipeErrorCodes.AddInUnavailable, "shutting down");
        Assert(BridgeMcpTools.MapErrorCode("something_new") == PipeErrorCodes.InternalError, "unknown");
    }

    private static void Bridge_WriteGateTreatsSelectCommandAsIdle()
    {
        Assert(WriteGate.IsIdleCommand(null) && WriteGate.IsIdleCommand("  ") && WriteGate.IsIdleCommand("AppSelectNorthwestArrowCmd"), "idle");
        Assert(!WriteGate.IsIdleCommand("PartExtrudeCmd"), "busy command");
    }

    private static void Bridge_AutoApproveIsOnOnlyForExplicitTrue()
    {
        string original = ConnectorSettings.FilePath;
        string dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "IAG.AutoApprove." + Guid.NewGuid());
        System.IO.Directory.CreateDirectory(dir);
        try
        {
            ConnectorSettings.FilePath = System.IO.Path.Combine(dir, "connector-settings.json");
            Assert(!ConnectorSettings.AutoApprove(), "missing file: off");
            foreach (var (json, expected) in new[]
            {
                ("{\"autoApprove\": true}", true),
                ("{ // on for this PC\n \"autoApprove\": true, }", true),
                ("{\"autoApprove\": false}", false),
                ("{\"autoApprove\": \"true\"}", false),
                ("{\"autoApprove\": 1}", false),
                ("{}", false),
                ("[true]", false),
                ("not json", false),
                ("", false)
            })
            {
                System.IO.File.WriteAllText(ConnectorSettings.FilePath, json);
                Assert(ConnectorSettings.AutoApprove() == expected, "autoApprove for " + json);
            }
        }
        finally
        {
            ConnectorSettings.FilePath = original;
            System.IO.Directory.Delete(dir, true);
        }
    }

    private static void Bridge_CreatePolicyEnforcesAllowlist()
    {
        string oldWrite = CreatePolicy.WriteRoot, oldRead = CreatePolicy.ReadRoot, oldSettings = CreatePolicy.SettingsPath;
        string root = Path.Combine(Path.GetTempPath(), "iag-bridge-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "w"));
            Directory.CreateDirectory(Path.Combine(root, "r"));
            CreatePolicy.WriteRoot = Path.Combine(root, "w");
            CreatePolicy.ReadRoot = Path.Combine(root, "r");
            CreatePolicy.SettingsPath = Path.Combine(root, "none.json");

            string ok = CreatePolicy.Writable(Path.Combine(root, "w", "a.ipt"), "path", ".ipt");
            Assert(ok == Path.Combine(root, "w", "a.ipt"), ok);
            Assert(CreatePolicy.Readable(Path.Combine(root, "r", "b.iam"), "path", ".iam").EndsWith("b.iam"), "read root readable");

            void Refused(Action a, string what)
            {
                try { a(); }
                catch (ToolException ex) when (ex.Code == BridgeErrorCodes.PathNotAllowed) { return; }
                throw new InvalidOperationException(what + " should be refused with path_not_allowed");
            }
            Refused(() => CreatePolicy.Writable(Path.Combine(root, "r", "b.ipt"), "path", ".ipt"), "write to read root");
            Refused(() => CreatePolicy.Writable(Path.Combine(root, "x.ipt"), "path", ".ipt"), "outside");
            Refused(() => CreatePolicy.Writable(Path.Combine(root, "w", "..", "x.ipt"), "path", ".ipt"), "dot-dot escape");
            Refused(() => CreatePolicy.Writable(@"\\server\share\w\a.ipt", "path", ".ipt"), "UNC");
            Refused(() => CreatePolicy.Writable(@"w\a.ipt", "path", ".ipt"), "relative");
            Refused(() => CreatePolicy.Writable(Path.Combine(root, "w", "a.txt"), "path", ".ipt"), "extension");
            Refused(() => CreatePolicy.Writable(Path.Combine(root, "w", "a.ipt:ads"), "path", ".ipt"), "stream");

            File.WriteAllText(CreatePolicy.SettingsPath, "{\"write\":[\"" + Path.Combine(root, "extra").Replace("\\", "\\\\") + "\",\"C:\\\\\"]}");
            Assert(CreatePolicy.IsWritable(Path.Combine(root, "extra", "c.ipt")), "allowlist.json adds a write folder");
            Assert(!CreatePolicy.WriteRoots.Any(r => r.Length <= 3), "a drive root is ignored");
        }
        finally
        {
            CreatePolicy.WriteRoot = oldWrite;
            CreatePolicy.ReadRoot = oldRead;
            CreatePolicy.SettingsPath = oldSettings;
            try { Directory.Delete(root, true); } catch (IOException) { }
        }
    }

    private static void Bridge_WriteSchemasRejectApproveArgument()
    {
        foreach (BridgeToolDefinition d in BridgeToolCatalog.All.Where(d => d.Kind != BridgeToolKind.Read))
        {
            var args = new JsonObject { ["approve"] = true };
            string problem = d.ValidateArguments(args);
            Assert(problem != null && problem.Contains("approve"), d.Name + " must reject a model-controlled 'approve'");
            Assert(d.ParseInputSchema()["properties"]["dryRun"] != null, d.Name + " has dryRun");
        }
    }
}

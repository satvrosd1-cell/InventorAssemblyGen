// Serves the ported Bridge tools through the connector's ToolRouter (pipe InventorAssemblyGen.Mcp),
// replacing the merge copy's AssemblyBridgeServer + MainThreadDispatcher. What those did per call is
// kept here: schema check of the top-level arguments, "Inventor not ready / has a dialog open" refusal,
// COM error mapping, and a cancellation token for the approval dialog (the caller's deadline, or the
// pipe connection ending, as AssemblyBridgeServer cancelled it).
// Runs on Inventor's UI thread (ToolRouter is invoked through UiThreadInvoker).
#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using InventorAssemblyGen.Core.Mcp;
using InventorAssemblyGen.Core.Mcp.Bridge;
using Inv = Inventor;

namespace InventorAssemblyGen.AddIn.Bridge
{
    internal sealed class BridgeToolHost
    {
        /// <summary>Client name written to the audit log and shown in the approval dialog.</summary>
        public const string ClientName = "inventor-mcp-connector";

        /// <summary>How long before the router's timeout the approval dialog is closed (Cancelled) if still open.</summary>
        internal static readonly TimeSpan CancelMargin = TimeSpan.FromSeconds(10);

        private const int RpcCallRejected = unchecked((int)0x80010001);
        private const int RpcServerCallRetryLater = unchecked((int)0x8001010A);

        private readonly Inv.Application? _app;
        private readonly IReadOnlyDictionary<string, BridgeToolHandler> _handlers;
        private readonly Func<Inv.Application?, string?> _busyReason;
        private int _nextId;

        /// <summary>Production: the real handlers (ToolRegistry) behind a WriteGate with the approval dialog.</summary>
        public BridgeToolHost(Inv.Application app)
            : this(app ?? throw new ArgumentNullException(nameof(app)), ToolRegistry.Build(new WriteGate()), DefaultBusyReason)
        {
        }

        /// <summary>Seam for tests: any handlers, any readiness check. Throws if a catalog tool has no handler.</summary>
        internal BridgeToolHost(Inv.Application? app, IReadOnlyDictionary<string, BridgeToolHandler> handlers, Func<Inv.Application?, string?> busyReason)
        {
            _app = app;
            _handlers = handlers ?? throw new ArgumentNullException(nameof(handlers));
            _busyReason = busyReason ?? (_ => null);
            foreach (BridgeToolDefinition d in BridgeToolCatalog.All)
            {
                if (!_handlers.ContainsKey(d.Name))
                    throw new InvalidOperationException($"Bridge tool '{d.Name}' has no handler.");
            }
        }

        /// <summary>True when <paramref name="tool"/> is a Bridge tool name as exposed by the connector.</summary>
        public static bool Handles(string tool) => BridgeMcpTools.BridgeName(tool) != null;

        /// <summary>
        /// Runs one Bridge tool. Never throws. The handler's cancellation fires shortly before <paramref name="timeout"/>
        /// or as soon as <paramref name="callerGone"/> is cancelled (the pipe client disconnected), so an approval
        /// dialog that is still open closes as Cancelled and nothing is applied for a caller that went away.
        /// </summary>
        public McpToolResult Handle(string tool, JsonElement args, TimeSpan timeout, CancellationToken callerGone = default)
        {
            try
            {
                string? bridgeName = BridgeMcpTools.BridgeName(tool);
                BridgeToolDefinition? definition = bridgeName != null ? BridgeToolCatalog.Find(bridgeName) : null;
                if (definition == null || !_handlers.TryGetValue(definition.Name, out BridgeToolHandler? handler))
                    return McpToolResult.Error(PipeErrorCodes.UnknownTool, $"Unknown tool '{tool}'.");

                JsonObject arguments;
                if (args.ValueKind == JsonValueKind.Undefined || args.ValueKind == JsonValueKind.Null)
                    arguments = new JsonObject();
                else if (JsonNode.Parse(args.GetRawText()) is JsonObject parsed)
                    arguments = parsed;
                else
                    return McpToolResult.Error(PipeErrorCodes.InvalidArgs, "Tool arguments must be a JSON object.");

                string? problem = definition.ValidateArguments(arguments);
                if (problem != null)
                    return McpToolResult.Error(PipeErrorCodes.InvalidArgs, problem);

                string? busy = _busyReason(_app);
                if (busy != null)
                    return McpToolResult.Error(PipeErrorCodes.Busy, busy);

                TimeSpan cancelAfter = timeout > CancelMargin + CancelMargin ? timeout - CancelMargin : timeout;
                using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(callerGone))
                {
                    deadline.CancelAfter(cancelAfter);
                    string requestId = "c" + Interlocked.Increment(ref _nextId).ToString(CultureInfo.InvariantCulture);
                    var context = new CallContext(ClientName, requestId, deadline.Token);
                    BridgeReply reply;
                    try
                    {
                        reply = handler(_app!, arguments, context)
                            ?? BridgeReply.Fail(BridgeErrorCodes.InternalError, "The tool handler returned no result.");
                    }
                    catch (COMException ex) when (ex.HResult == RpcCallRejected || ex.HResult == RpcServerCallRetryLater)
                    {
                        reply = BridgeReply.Fail(BridgeErrorCodes.InventorBusy, "Inventor rejected the call because it is busy.", ex.HResult, null);
                    }
                    catch (COMException ex)
                    {
                        reply = BridgeReply.Fail(BridgeErrorCodes.InventorError, ex.Message, ex.HResult, null);
                    }
                    catch (ToolException ex)
                    {
                        reply = BridgeReply.Fail(ex.Code, ex.Message);
                    }
                    return ToResult(reply);
                }
            }
            catch (Exception ex)
            {
                Trace.TraceError($"[InventorAssemblyGen] Bridge tool '{tool}' failed: {ex}");
                return McpToolResult.Error(PipeErrorCodes.InternalError, ex.GetType().Name + ": " + ex.Message);
            }
        }

        /// <summary>Same shape the merge copy's MCP server gave: data as JSON text (+ warnings), or "[code] message".</summary>
        internal static McpToolResult ToResult(BridgeReply reply)
        {
            if (reply.Ok)
            {
                var result = McpToolResult.Text(reply.Data == null ? "{}" : reply.Data.ToJsonString());
                if (reply.Warnings != null && reply.Warnings.Count > 0)
                    result.Content.Add(McpContent.FromText("warnings: " + string.Join("; ", reply.Warnings)));
                return result;
            }
            string code = reply.Error?.Code ?? BridgeErrorCodes.InternalError;
            string message = reply.Error?.Message ?? "Unknown bridge error.";
            return McpToolResult.Error(BridgeMcpTools.MapErrorCode(code), message);
        }

        /// <summary>The MainThreadDispatcher checks: Inventor not ready, or a modal dialog has disabled its main window.</summary>
        private static string? DefaultBusyReason(Inv.Application? app)
        {
            if (app == null) return "Inventor is not available.";
            try
            {
                if (!app.Ready) return "Inventor is not ready yet.";
                IntPtr mainFrame = new IntPtr(Convert.ToInt64(app.MainFrameHWND));
                if (mainFrame != IntPtr.Zero && !IsWindowEnabled(mainFrame))
                    return "Inventor has a dialog open. Close it and try again.";
            }
            catch (COMException ex) when (ex.HResult == RpcCallRejected || ex.HResult == RpcServerCallRetryLater)
            {
                return "Inventor rejected the call because it is busy.";
            }
            return null;
        }

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool IsWindowEnabled(IntPtr hWnd);
    }
}

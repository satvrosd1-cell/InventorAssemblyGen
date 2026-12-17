using System;
using System.Collections.Generic;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Threading;
using InventorAssemblyGen.AddIn.Bridge;
using InventorAssemblyGen.Core.Mcp;
using InventorAssemblyGen.Core.Mcp.Bridge;
using InventorAssemblyGen.Core.Projects;

namespace InventorAssemblyGen.AddIn.Mcp
{
    /// <summary>
    /// Maps MCP tool names to in-process handlers. Must be called on the Inventor UI thread.
    /// Never throws: every failure becomes an error result (spec §5).
    /// </summary>
    public sealed class ToolRouter : IDisposable
    {
        private readonly InventorReadTools _read;
        private readonly InventorUpdateTools _update;
        private readonly InventorExecuteTools _execute;
        private readonly LegacyTools _legacy;
        private readonly BridgeToolHost _bridge;

        public ToolRouter(Inventor.Application app, RecentDocumentStore recent)
        {
            if (app == null) throw new ArgumentNullException(nameof(app));
            if (recent == null) throw new ArgumentNullException(nameof(recent));
            _read = new InventorReadTools(app, recent);
            _update = new InventorUpdateTools(app);
            _execute = new InventorExecuteTools(app);
            _legacy = new LegacyTools(app);
            _bridge = new BridgeToolHost(app);
        }

        /// <summary>Seam for tests: only the Bridge tools are served (no Inventor needed).</summary>
        internal ToolRouter(BridgeToolHost bridge)
        {
            _bridge = bridge ?? throw new ArgumentNullException(nameof(bridge));
        }

        public McpToolResult Handle(string tool, JsonElement args) => Handle(tool, args, CancellationToken.None);

        /// <summary>
        /// <paramref name="callerGone"/> is cancelled when the pipe client disconnected; Bridge write tools then close
        /// the approval dialog as cancelled and apply nothing.
        /// </summary>
        public McpToolResult Handle(string tool, JsonElement args, CancellationToken callerGone)
        {
            try
            {
                if (args.ValueKind == JsonValueKind.Undefined || args.ValueKind == JsonValueKind.Null)
                    args = ToolArgs.EmptyObject;
                else if (args.ValueKind != JsonValueKind.Object)
                    return McpToolResult.Error(PipeErrorCodes.InvalidArgs, "Tool arguments must be a JSON object.");

                switch (tool)
                {
                    case "inventor_read": return _read?.Handle(args) ?? Unavailable(tool);
                    case "inventor_update": return _update?.Handle(args) ?? Unavailable(tool);
                    case "inventor_execute": return _execute?.Handle(args) ?? Unavailable(tool);
                }
                if (LegacyTools.Handles(tool))
                {
                    if (_legacy == null) return McpToolResult.Error(PipeErrorCodes.AddInUnavailable, "Legacy tools are not available.");
                    return _legacy.Handle(tool, args);
                }
                // Checked after the connector's own tools: a colliding Bridge name is served as bridge_<name>.
                if (BridgeToolHost.Handles(tool))
                    return _bridge.Handle(tool, args, GetTimeout(tool, args), callerGone);
                return McpToolResult.Error(PipeErrorCodes.UnknownTool, $"Unknown tool '{tool}'.");
            }
            catch (Exception ex)
            {
                return ToErrorResult(ex);
            }
        }

        private static McpToolResult Unavailable(string tool)
            => McpToolResult.Error(PipeErrorCodes.AddInUnavailable, $"'{tool}' is not available.");

        /// <summary>
        /// The end of "Timed out after Ns; ..." when a request outlives its wait: a Bridge write/export tool may be
        /// applying a change the user approved; anything else is described as a script that may still be running.
        /// </summary>
        public static string StillRunningMessage(string tool)
        {
            if (tool != null && !LegacyTools.Handles(tool) && BridgeMcpTools.IsWriteTool(tool))
                return "an approved change may still be applying inside Inventor. Check the model and the audit log "
                    + @"(%LOCALAPPDATA%\InventorAssemblyGen\audit) before retrying.";
            return UiThreadInvoker.DefaultStillRunningMessage;
        }

        /// <summary>
        /// Maps a handler exception to an error result: ToolException → its code; ToolArgumentException → invalid_args;
        /// anything else (including ArgumentException from COM, e.g. E_INVALIDARG) → unsupported with the message.
        /// </summary>
        public static McpToolResult ToErrorResult(Exception ex)
        {
            try
            {
                if (ex is ToolException tool) return McpToolResult.Error(tool.Code, tool.Message);
                if (ex is ToolArgumentException args) return McpToolResult.Error(PipeErrorCodes.InvalidArgs, args.Message);
                return McpToolResult.Error(PipeErrorCodes.Unsupported, ex.GetType().Name + ": " + ex.Message);
            }
            catch (Exception)
            {
                return McpToolResult.Error(PipeErrorCodes.Unsupported, "Unexpected error.");
            }
        }

        /// <summary>Legacy tools that can legitimately run for minutes (analysis, regeneration, opening large assemblies).</summary>
        private static readonly HashSet<string> LongRunningTools = new HashSet<string>(StringComparer.Ordinal)
        {
            "redesign_and_reanalyze", "run_supported_stress_analysis", "inspect_assembly",
            "check_interference", "get_mass_properties", "inventor_open_document"
        };

        /// <summary>
        /// How long the host should wait for <paramref name="tool"/>: an <c>inventor_execute</c> script gets its clamped
        /// timeout plus 5 s; an <c>inventor_execute</c> document operation 120 s; long-running legacy tools 600 s;
        /// Bridge write/export tools 600 s (they wait up to 120 s for the user's approval in Inventor, then apply);
        /// everything else 60 s.
        /// </summary>
        public static TimeSpan GetTimeout(string tool, JsonElement args)
        {
            if (tool != null && LongRunningTools.Contains(tool)) return TimeSpan.FromSeconds(600);
            if (tool != null && !LegacyTools.Handles(tool) && BridgeMcpTools.IsWriteTool(tool)) return TimeSpan.FromSeconds(600);
            if (tool != "inventor_execute" || args.ValueKind != JsonValueKind.Object) return TimeSpan.FromSeconds(60);
            try
            {
                if (!args.TryGetProperty("featureType", out var ft) || ft.ValueKind != JsonValueKind.String)
                    return TimeSpan.FromSeconds(60);
                if (ft.GetString() == "document") return TimeSpan.FromSeconds(120);
                if (ft.GetString() != "script") return TimeSpan.FromSeconds(60);
                int? requested = null;
                if (args.TryGetProperty("object", out var obj) && obj.ValueKind == JsonValueKind.Object
                    && obj.TryGetProperty("timeoutSeconds", out var t) && t.ValueKind == JsonValueKind.Number
                    && t.TryGetInt32(out int seconds))
                    requested = seconds;
                return TimeSpan.FromSeconds(ToolRules.ClampTimeoutSeconds(requested) + 5);
            }
            catch (Exception)
            {
                return TimeSpan.FromSeconds(60);
            }
        }

        public void Dispose() => _legacy?.Dispose();
    }

    /// <summary>Typed access to tool arguments; type mismatches and missing required values throw ArgumentException (→ invalid_args).</summary>
    internal static class ToolArgs
    {
        public static readonly JsonElement EmptyObject = JsonDocument.Parse("{}").RootElement.Clone();

        private static readonly JsonSerializerOptions WithNulls = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };

        /// <summary>Like <see cref="McpToolResult.Json"/> but keeps null values (e.g. <c>activeCommand: null</c>).</summary>
        public static McpToolResult JsonWithNulls(object value)
            => McpToolResult.Text(JsonSerializer.Serialize(value, WithNulls));

        public static string GetString(JsonElement args, string name)
        {
            if (!args.TryGetProperty(name, out var v) || v.ValueKind == JsonValueKind.Null) return null;
            if (v.ValueKind != JsonValueKind.String) throw new ToolArgumentException($"'{name}' must be a string.", name);
            return v.GetString();
        }

        public static string RequireString(JsonElement args, string name)
        {
            string value = GetString(args, name);
            if (string.IsNullOrWhiteSpace(value)) throw new ToolArgumentException($"'{name}' is required.", name);
            return value;
        }

        public static bool GetBool(JsonElement args, string name, bool fallback = false)
        {
            if (!args.TryGetProperty(name, out var v) || v.ValueKind == JsonValueKind.Null) return fallback;
            if (v.ValueKind == JsonValueKind.True) return true;
            if (v.ValueKind == JsonValueKind.False) return false;
            throw new ToolArgumentException($"'{name}' must be a boolean.", name);
        }

        public static int? GetInt(JsonElement args, string name)
        {
            if (!args.TryGetProperty(name, out var v) || v.ValueKind == JsonValueKind.Null) return null;
            if (v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out int i)) return i;
            throw new ToolArgumentException($"'{name}' must be an integer.", name);
        }

        public static JsonElement RequireObject(JsonElement args, string name)
        {
            if (!args.TryGetProperty(name, out var v) || v.ValueKind != JsonValueKind.Object)
                throw new ToolArgumentException($"'{name}' is required and must be an object.", name);
            return v;
        }
    }
}

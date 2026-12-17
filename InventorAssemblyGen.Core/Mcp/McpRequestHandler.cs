using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace InventorAssemblyGen.Core.Mcp
{
    /// <summary>Transport-independent MCP JSON-RPC handler. Tool execution is delegated.</summary>
    public sealed class McpRequestHandler
    {
        private static readonly string[] SupportedVersions = { "2025-06-18", "2025-03-26", "2024-11-05" };
        private static readonly JsonSerializerOptions ErrorOptions =
            new JsonSerializerOptions(McpJson.Options) { DefaultIgnoreCondition = JsonIgnoreCondition.Never };

        private readonly Func<string, JsonElement, McpToolResult> _callTool;

        public McpRequestHandler(Func<string, JsonElement, McpToolResult> callTool)
        {
            _callTool = callTool ?? throw new ArgumentNullException(nameof(callTool));
        }

        /// <summary>Returns the response JSON, or null when no response is due (notifications).</summary>
        public string HandleLine(string line)
        {
            JsonDocument doc;
            try
            {
                doc = JsonDocument.Parse(line);
            }
            catch (JsonException ex)
            {
                return Error(null, -32700, "Parse error: " + ex.Message);
            }

            using (doc)
            {
                JsonElement root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object)
                    return Error(null, -32600, "Invalid Request");

                bool hasId = root.TryGetProperty("id", out JsonElement idElement);
                JsonElement? id = hasId ? idElement.Clone() : (JsonElement?)null;
                string method = root.TryGetProperty("method", out JsonElement m) && m.ValueKind == JsonValueKind.String
                    ? m.GetString() : null;

                if (!hasId)
                    return null; // notification (or malformed): never reply

                if (method == null)
                    return Error(id, -32600, "Invalid Request: missing method");

                JsonElement parameters = root.TryGetProperty("params", out JsonElement p) ? p : default;

                try
                {
                    switch (method)
                    {
                        case "initialize":
                            return Result(id, new
                            {
                                protocolVersion = NegotiateVersion(parameters),
                                capabilities = new { tools = new { listChanged = false } },
                                serverInfo = new { name = "inventor-assemblygen-mcp", version = "1.0.0" }
                            });
                        case "ping":
                            return Result(id, new { });
                        case "tools/list":
                            return Result(id, new { tools = McpToolCatalog.All });
                        case "tools/call":
                            return Result(id, CallTool(parameters));
                        default:
                            return Error(id, -32601, "Method not found: " + method);
                    }
                }
                catch (Exception ex)
                {
                    return Error(id, -32603, "Internal error: " + ex.Message);
                }
            }
        }

        private static string NegotiateVersion(JsonElement parameters)
        {
            if (parameters.ValueKind == JsonValueKind.Object
                && parameters.TryGetProperty("protocolVersion", out JsonElement v)
                && v.ValueKind == JsonValueKind.String)
            {
                string requested = v.GetString();
                if (Array.IndexOf(SupportedVersions, requested) >= 0)
                    return requested;
            }
            return SupportedVersions[0];
        }

        private McpToolResult CallTool(JsonElement parameters)
        {
            string name = null;
            if (parameters.ValueKind == JsonValueKind.Object
                && parameters.TryGetProperty("name", out JsonElement n) && n.ValueKind == JsonValueKind.String)
                name = n.GetString();
            if (string.IsNullOrWhiteSpace(name))
                return McpToolResult.Error("invalid_args", "tools/call requires a tool name.");

            JsonElement args;
            if (parameters.TryGetProperty("arguments", out JsonElement a) && a.ValueKind == JsonValueKind.Object)
            {
                args = a;
            }
            else
            {
                using (JsonDocument empty = JsonDocument.Parse("{}"))
                    args = empty.RootElement.Clone();
            }

            try
            {
                return _callTool(name, args) ?? McpToolResult.Error("internal_error", "Tool returned no result.");
            }
            catch (Exception ex)
            {
                return McpToolResult.Error("internal_error", ex.Message);
            }
        }

        private static string Result(JsonElement? id, object result)
            => JsonSerializer.Serialize(
                new Dictionary<string, object> { ["jsonrpc"] = "2.0", ["id"] = id, ["result"] = result },
                McpJson.Options);

        private static string Error(JsonElement? id, int code, string message)
            => JsonSerializer.Serialize(
                new Dictionary<string, object>
                {
                    ["jsonrpc"] = "2.0",
                    ["id"] = id.HasValue ? (object)id.Value : null,
                    ["error"] = new { code, message }
                },
                ErrorOptions);
    }
}

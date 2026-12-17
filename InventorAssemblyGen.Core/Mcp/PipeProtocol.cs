using System;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace InventorAssemblyGen.Core.Mcp
{
    public sealed class PipeRequest
    {
        [JsonPropertyName("id")] public string Id { get; set; }
        [JsonPropertyName("tool")] public string Tool { get; set; }
        [JsonPropertyName("args")] public JsonElement Args { get; set; }
    }

    public sealed class PipeError
    {
        [JsonPropertyName("code")] public string Code { get; set; }
        [JsonPropertyName("message")] public string Message { get; set; }
    }

    public sealed class PipeResponse
    {
        [JsonPropertyName("id")] public string Id { get; set; }
        [JsonPropertyName("ok")] public bool Ok { get; set; }
        [JsonPropertyName("result")] public McpToolResult Result { get; set; }
        [JsonPropertyName("error")] public PipeError Error { get; set; }
    }

    public static class PipeErrorCodes
    {
        public const string AddInUnavailable = "addin_unavailable";
        public const string UnknownTool = "unknown_tool";
        public const string InvalidArgs = "invalid_args";
        public const string NoActiveDocument = "no_active_document";
        public const string CommandActive = "command_active";
        public const string CompileError = "compile_error";
        public const string ScriptError = "script_error";
        public const string Timeout = "timeout";
        public const string ConfirmationRequired = "confirmation_required";
        public const string Unsupported = "unsupported";
        public const string Busy = "busy";
        public const string InternalError = "internal_error";

        // Bridge tools (ported from the merge copy's Bridge pipe); see BridgeMcpTools.MapErrorCode.
        public const string InventorError = "inventor_error";
        public const string DocumentNotFound = "document_not_found";
        public const string DocumentReadOnly = "document_read_only";
        public const string PathNotAllowed = "path_not_allowed";
        public const string ApprovalDenied = "approval_denied";
        public const string ApprovalTimeout = "approval_timeout";
    }

    public static class PipeProtocol
    {
        public const string PipeName = "InventorAssemblyGen.Mcp";

        public static string Serialize(PipeRequest request)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            var args = request.Args.ValueKind == JsonValueKind.Undefined
                ? JsonDocument.Parse("{}").RootElement
                : request.Args;
            return JsonSerializer.Serialize(
                new PipeRequest { Id = request.Id, Tool = request.Tool, Args = args }, McpJson.Options);
        }

        public static string Serialize(PipeResponse response)
        {
            if (response == null) throw new ArgumentNullException(nameof(response));
            return JsonSerializer.Serialize(response, McpJson.Options);
        }

        public static PipeRequest ParseRequest(string line)
        {
            var r = JsonSerializer.Deserialize<PipeRequest>(line, McpJson.Options);
            if (r == null) throw new JsonException("Request is null.");
            return r;
        }

        public static PipeResponse ParseResponse(string line)
        {
            var r = JsonSerializer.Deserialize<PipeResponse>(line, McpJson.Options);
            if (r == null) throw new JsonException("Response is null.");
            return r;
        }
    }
}

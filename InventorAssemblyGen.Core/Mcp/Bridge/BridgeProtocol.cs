// Shared wire contract between the Inventor add-in and the MCP launcher.
// Lives only in InventorAssemblyGen.Contracts; both InventorAssemblyGen.AddIn and
// InventorAssemblyGen.Mcp reference this project, so the tool catalog and its hash match by
// construction. The catalog hash exchanged in "hello" still detects a stale deployed add-in.
// This file must not reference Inventor, WPF or any NuGet package.
// Tool definitions: BridgeToolCatalog.Definitions.cs.
//
// Framing: one UTF-8 JSON object per line, at most 4 MB per line.
//   request {"v":1,"id":"c7f1","op":"hello|call|cancel","tool":"...","arguments":{},"client":"...","deadlineMs":60000}
//   reply   {"v":1,"id":"c7f1","ok":true,"data":{},"warnings":[]}
//   reply   {"v":1,"id":"c7f1","ok":false,"error":{"code":"...","message":"...","hresult":-2147467259,"details":{}}}
// cancel: carries the id of the in-flight call to cancel. If that call is still running, its own
// reply (inventor_busy, "cancelled") is the only answer. If no such call is running, the bridge
// replies ok with data {"cancelled":false}.
#nullable disable
using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace InventorAssemblyGen.Core.Mcp.Bridge
{
    public static class BridgeWire
    {
        public const int Version = 1;
        public const int MaxLineBytes = 4 * 1024 * 1024;
        public const int DefaultDeadlineMs = 60000;
        public const int MaxDeadlineMs = 60000;

        /// <summary>The approval dialog auto-denies after this long.</summary>
        public const int ApprovalTimeoutMs = 120000;

        /// <summary>
        /// Write and export calls wait for the user's approval, so their deadline may reach the
        /// approval timeout plus time to apply the change.
        /// </summary>
        public const int MaxWriteDeadlineMs = ApprovalTimeoutMs + 60000;

        /// <summary>Deadline actually used for a call to <paramref name="definition"/>.</summary>
        public static int EffectiveDeadlineMs(BridgeToolDefinition definition, int requestedMs)
        {
            int max = definition != null && definition.Kind != BridgeToolKind.Read ? MaxWriteDeadlineMs : MaxDeadlineMs;
            return Math.Max(1, Math.Min(requestedMs, max));
        }

        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);

        /// <summary>Writes one JSON line. The caller serialises writers on the same stream.</summary>
        public static async Task WriteLineAsync(Stream stream, string json, CancellationToken cancellationToken)
        {
            byte[] bytes = Utf8.GetBytes(json + "\n");
            if (bytes.Length > MaxLineBytes)
                throw new BridgeLineTooLongException();
            await stream.WriteAsync(bytes, 0, bytes.Length, cancellationToken).ConfigureAwait(false);
            await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    public static class BridgeOps
    {
        public const string Hello = "hello";
        public const string Call = "call";
        public const string Cancel = "cancel";
    }

    public static class BridgeErrorCodes
    {
        public const string InvalidArguments = "invalid_arguments";
        public const string UnknownTool = "unknown_tool";
        public const string InventorBusy = "inventor_busy";
        public const string InventorError = "inventor_error";
        public const string DocumentNotFound = "document_not_found";
        public const string DocumentReadOnly = "document_read_only";
        public const string PathNotAllowed = "path_not_allowed";
        public const string ApprovalDenied = "approval_denied";
        public const string ApprovalTimeout = "approval_timeout";
        public const string ApprovalPending = "approval_pending";
        public const string BridgeUnavailable = "bridge_unavailable";
        public const string InternalError = "internal_error";
        public const string BridgeShuttingDown = "bridge_shutting_down";
    }

    public sealed class BridgeLineTooLongException : Exception
    {
        public BridgeLineTooLongException()
            : base("A bridge message exceeded the 4 MB line limit.")
        {
        }
    }

    public sealed class BridgeRequest
    {
        public int V = BridgeWire.Version;
        public string Id = string.Empty;
        public string Op;
        public string Tool;
        public JsonObject Arguments;
        public string Client;
        public int DeadlineMs = BridgeWire.DefaultDeadlineMs;

        public string ToJsonLine()
        {
            var root = new JsonObject
            {
                ["v"] = V,
                ["id"] = Id ?? string.Empty,
                ["op"] = Op
            };
            if (Tool != null)
                root["tool"] = Tool;
            if (Arguments != null)
                root["arguments"] = Arguments.DeepClone();
            if (Client != null)
                root["client"] = Client;
            root["deadlineMs"] = DeadlineMs;
            return root.ToJsonString();
        }

        /// <summary>Parses one request line. On failure <paramref name="request"/> still carries the id when it could be read.</summary>
        public static bool TryParse(string line, out BridgeRequest request, out string error)
        {
            request = new BridgeRequest();
            error = null;
            try
            {
                JsonObject root = JsonNode.Parse(line) as JsonObject;
                if (root == null)
                {
                    error = "Request must be a JSON object.";
                    return false;
                }

                request.Id = BridgeJson.GetString(root, "id") ?? string.Empty;

                if (!BridgeJson.TryGetInt(root, "v", out int version) || version != BridgeWire.Version)
                {
                    error = "Unsupported protocol version. Expected v=" + BridgeWire.Version + ".";
                    return false;
                }
                request.V = version;

                request.Op = BridgeJson.GetString(root, "op");
                if (string.IsNullOrEmpty(request.Op))
                {
                    error = "Request field 'op' is required.";
                    return false;
                }

                request.Tool = BridgeJson.GetString(root, "tool");
                request.Client = BridgeJson.GetString(root, "client");

                JsonNode arguments = root["arguments"];
                if (arguments != null)
                {
                    JsonObject argumentObject = arguments as JsonObject;
                    if (argumentObject == null)
                    {
                        error = "Request field 'arguments' must be a JSON object.";
                        return false;
                    }
                    root.Remove("arguments");
                    request.Arguments = argumentObject;
                }

                if (root["deadlineMs"] != null)
                {
                    if (!BridgeJson.TryGetInt(root, "deadlineMs", out int deadline) || deadline <= 0)
                    {
                        error = "Request field 'deadlineMs' must be a positive integer.";
                        return false;
                    }
                    // Clamped again per tool kind by BridgeWire.EffectiveDeadlineMs.
                    request.DeadlineMs = Math.Min(deadline, BridgeWire.MaxWriteDeadlineMs);
                }
                return true;
            }
            catch (Exception ex) when (ex is JsonException || ex is ArgumentException || ex is InvalidOperationException)
            {
                error = "Request is not valid JSON: " + ex.Message;
                return false;
            }
        }
    }

    public sealed class BridgeError
    {
        public string Code;
        public string Message;
        public int? Hresult;
        public JsonNode Details;
    }

    public sealed class BridgeReply
    {
        public int V = BridgeWire.Version;
        public string Id = string.Empty;
        public bool Ok;
        public JsonNode Data;
        public List<string> Warnings = new List<string>();
        public BridgeError Error;

        public static BridgeReply Success(JsonNode data)
        {
            return new BridgeReply { Ok = true, Data = data ?? new JsonObject() };
        }

        public static BridgeReply Fail(string code, string message)
        {
            return Fail(code, message, null, null);
        }

        public static BridgeReply Fail(string code, string message, int? hresult, JsonNode details)
        {
            return new BridgeReply
            {
                Ok = false,
                Error = new BridgeError { Code = code, Message = message, Hresult = hresult, Details = details }
            };
        }

        public string ToJsonLine()
        {
            var root = new JsonObject
            {
                ["v"] = V,
                ["id"] = Id ?? string.Empty,
                ["ok"] = Ok
            };

            if (Ok)
            {
                root["data"] = Data != null ? Data.DeepClone() : new JsonObject();
                var warnings = new JsonArray();
                if (Warnings != null)
                {
                    foreach (string warning in Warnings)
                        warnings.Add(JsonValue.Create(warning ?? string.Empty));
                }
                root["warnings"] = warnings;
            }
            else
            {
                BridgeError source = Error ?? new BridgeError
                {
                    Code = BridgeErrorCodes.InternalError,
                    Message = "The bridge produced a failure without details."
                };
                var error = new JsonObject
                {
                    ["code"] = source.Code ?? BridgeErrorCodes.InternalError,
                    ["message"] = source.Message ?? string.Empty
                };
                if (source.Hresult.HasValue)
                    error["hresult"] = source.Hresult.Value;
                error["details"] = source.Details != null ? source.Details.DeepClone() : new JsonObject();
                root["error"] = error;
            }
            return root.ToJsonString();
        }

        public static bool TryParse(string line, out BridgeReply reply, out string error)
        {
            reply = new BridgeReply();
            error = null;
            try
            {
                JsonObject root = JsonNode.Parse(line) as JsonObject;
                if (root == null)
                {
                    error = "Reply must be a JSON object.";
                    return false;
                }

                reply.Id = BridgeJson.GetString(root, "id") ?? string.Empty;
                if (BridgeJson.TryGetInt(root, "v", out int version))
                    reply.V = version;

                JsonNode ok = root["ok"];
                if (ok == null || (ok.GetValueKind() != JsonValueKind.True && ok.GetValueKind() != JsonValueKind.False))
                {
                    error = "Reply field 'ok' must be true or false.";
                    return false;
                }
                reply.Ok = ok.GetValueKind() == JsonValueKind.True;

                JsonNode data = root["data"];
                if (data != null)
                {
                    root.Remove("data");
                    reply.Data = data;
                }

                JsonArray warnings = root["warnings"] as JsonArray;
                if (warnings != null)
                {
                    foreach (JsonNode warning in warnings)
                    {
                        if (warning != null && warning.GetValueKind() == JsonValueKind.String)
                            reply.Warnings.Add(warning.GetValue<string>());
                    }
                }

                JsonObject errorObject = root["error"] as JsonObject;
                if (errorObject != null)
                {
                    var parsed = new BridgeError
                    {
                        Code = BridgeJson.GetString(errorObject, "code") ?? BridgeErrorCodes.InternalError,
                        Message = BridgeJson.GetString(errorObject, "message") ?? string.Empty
                    };
                    if (BridgeJson.TryGetInt(errorObject, "hresult", out int hresult))
                        parsed.Hresult = hresult;
                    JsonNode details = errorObject["details"];
                    if (details != null)
                    {
                        errorObject.Remove("details");
                        parsed.Details = details;
                    }
                    reply.Error = parsed;
                }
                else if (!reply.Ok)
                {
                    reply.Error = new BridgeError
                    {
                        Code = BridgeErrorCodes.InternalError,
                        Message = "The bridge reported a failure without an error object."
                    };
                }
                return true;
            }
            catch (Exception ex) when (ex is JsonException || ex is ArgumentException || ex is InvalidOperationException)
            {
                error = "Reply is not valid JSON: " + ex.Message;
                return false;
            }
        }
    }

    public static class BridgeJson
    {
        /// <summary>Returns the string value of a property, or null when absent or not a string.</summary>
        public static string GetString(JsonObject source, string name)
        {
            JsonNode node = source[name];
            if (node == null || node.GetValueKind() != JsonValueKind.String)
                return null;
            return node.GetValue<string>();
        }

        public static bool TryGetInt(JsonObject source, string name, out int value)
        {
            value = 0;
            JsonValue node = source[name] as JsonValue;
            if (node == null || node.GetValueKind() != JsonValueKind.Number)
                return false;
            return node.TryGetValue<int>(out value);
        }
    }

    /// <summary>Reads newline-delimited UTF-8 lines from a stream with a hard size cap per line.</summary>
    public sealed class BridgeLineReader
    {
        private readonly Stream _stream;
        private readonly byte[] _buffer = new byte[16 * 1024];
        private int _position;
        private int _length;

        public BridgeLineReader(Stream stream)
        {
            _stream = stream ?? throw new ArgumentNullException(nameof(stream));
        }

        /// <summary>Returns the next line without its terminator, or null at end of stream.</summary>
        public async Task<string> ReadLineAsync(CancellationToken cancellationToken)
        {
            using (var line = new MemoryStream())
            {
                while (true)
                {
                    if (_position == _length)
                    {
                        _length = await _stream.ReadAsync(_buffer, 0, _buffer.Length, cancellationToken).ConfigureAwait(false);
                        _position = 0;
                        if (_length == 0)
                            return line.Length == 0 ? null : Decode(line);
                    }

                    int newline = Array.IndexOf(_buffer, (byte)'\n', _position, _length - _position);
                    int end = newline < 0 ? _length : newline;
                    int count = end - _position;
                    if (line.Length + count > BridgeWire.MaxLineBytes)
                        throw new BridgeLineTooLongException();

                    line.Write(_buffer, _position, count);
                    _position = newline < 0 ? _length : newline + 1;
                    if (newline >= 0)
                        return Decode(line);
                }
            }
        }

        private static string Decode(MemoryStream line)
        {
            string text = Encoding.UTF8.GetString(line.GetBuffer(), 0, (int)line.Length);
            return text.EndsWith("\r", StringComparison.Ordinal) ? text.Substring(0, text.Length - 1) : text;
        }
    }

    public enum BridgeToolKind
    {
        Read,
        Export,
        Write
    }

    /// <summary>One tool as advertised to MCP clients and as registered in the add-in.</summary>
    public sealed class BridgeToolDefinition
    {
        public BridgeToolDefinition(string name, string description, string inputSchema, BridgeToolKind kind, bool readOnly)
        {
            Name = name;
            Description = description;
            InputSchema = inputSchema;
            Kind = kind;
            ReadOnly = readOnly;
        }

        public string Name { get; }
        public string Description { get; }

        /// <summary>JSON Schema (object type) as JSON text.</summary>
        public string InputSchema { get; }
        public BridgeToolKind Kind { get; }
        public bool ReadOnly { get; }

        public string KindCode
        {
            get
            {
                switch (Kind)
                {
                    case BridgeToolKind.Export: return "E";
                    case BridgeToolKind.Write: return "W";
                    default: return "R";
                }
            }
        }

        public JsonObject ParseInputSchema()
        {
            return (JsonObject)JsonNode.Parse(InputSchema);
        }

        /// <summary>
        /// Checks top-level arguments against the schema: unknown names (when additionalProperties
        /// is false), required names, and primitive types. Returns null when valid, else a message.
        /// </summary>
        public string ValidateArguments(JsonObject arguments)
        {
            JsonObject schema = ParseInputSchema();
            JsonObject properties = schema["properties"] as JsonObject;
            JsonNode additional = schema["additionalProperties"];
            bool allowAdditional = additional == null || additional.GetValueKind() != JsonValueKind.False;

            foreach (KeyValuePair<string, JsonNode> pair in arguments)
            {
                JsonObject property = properties != null ? properties[pair.Key] as JsonObject : null;
                if (property == null)
                {
                    if (!allowAdditional)
                        return "Unknown argument '" + pair.Key + "' for tool '" + Name + "'.";
                    continue;
                }

                if (pair.Value == null)
                    continue; // JSON null is treated as "not supplied".

                string type = BridgeJson.GetString(property, "type");
                if (type != null && !MatchesType(type, pair.Value.GetValueKind()))
                    return "Argument '" + pair.Key + "' must be of type " + type + ".";
            }

            JsonArray required = schema["required"] as JsonArray;
            if (required != null)
            {
                foreach (JsonNode item in required)
                {
                    if (item == null || item.GetValueKind() != JsonValueKind.String)
                        continue;
                    string name = item.GetValue<string>();
                    if (!arguments.ContainsKey(name) || arguments[name] == null)
                        return "Argument '" + name + "' is required for tool '" + Name + "'.";
                }
            }
            return null;
        }

        private static bool MatchesType(string type, JsonValueKind kind)
        {
            switch (type)
            {
                case "string": return kind == JsonValueKind.String;
                case "number":
                case "integer": return kind == JsonValueKind.Number;
                case "boolean": return kind == JsonValueKind.True || kind == JsonValueKind.False;
                case "object": return kind == JsonValueKind.Object;
                case "array": return kind == JsonValueKind.Array;
                default: return true;
            }
        }
    }

    /// <summary>The single tool list. The launcher serves tools/list from it; the add-in registers a handler per entry.</summary>
    public static partial class BridgeToolCatalog
    {
        public static readonly IReadOnlyList<BridgeToolDefinition> All = Definitions();

        private static readonly Lazy<string> LazyCatalogJson = new Lazy<string>(BuildCatalogJson);
        private static readonly Lazy<string> LazyCatalogHash = new Lazy<string>(BuildCatalogHash);

        /// <summary>Canonical JSON of the catalog. Both sides build it with this same code.</summary>
        public static string CatalogJson
        {
            get { return LazyCatalogJson.Value; }
        }

        /// <summary>Lower-case hex SHA-256 of <see cref="CatalogJson"/> (UTF-8).</summary>
        public static string CatalogHash
        {
            get { return LazyCatalogHash.Value; }
        }

        public static BridgeToolDefinition Find(string name)
        {
            if (string.IsNullOrEmpty(name))
                return null;
            foreach (BridgeToolDefinition definition in All)
            {
                if (string.Equals(definition.Name, name, StringComparison.Ordinal))
                    return definition;
            }
            return null;
        }

        /// <summary>The "tools" array of an MCP tools/list result.</summary>
        public static JsonArray DescribeForMcp()
        {
            var tools = new JsonArray();
            foreach (BridgeToolDefinition definition in All)
            {
                tools.Add(new JsonObject
                {
                    ["name"] = definition.Name,
                    ["description"] = definition.Description,
                    ["inputSchema"] = definition.ParseInputSchema(),
                    ["annotations"] = new JsonObject
                    {
                        ["readOnlyHint"] = definition.ReadOnly,
                        ["destructiveHint"] = !definition.ReadOnly,
                        ["openWorldHint"] = false
                    }
                });
            }
            return tools;
        }

        private static string BuildCatalogJson()
        {
            var tools = new JsonArray();
            foreach (BridgeToolDefinition definition in All)
            {
                tools.Add(new JsonObject
                {
                    ["name"] = definition.Name,
                    ["description"] = definition.Description,
                    ["inputSchema"] = definition.ParseInputSchema(),
                    ["kind"] = definition.KindCode,
                    ["readOnly"] = definition.ReadOnly
                });
            }
            return tools.ToJsonString();
        }

        private static string BuildCatalogHash()
        {
            byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(CatalogJson));
            return Convert.ToHexString(hash).ToLowerInvariant();
        }
    }
}

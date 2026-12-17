using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using InventorAssemblyGen.Core.Calc;
using InventorAssemblyGen.Core.Knowledge;
using InventorAssemblyGen.Core.Macros;

namespace InventorAssemblyGen.Core.Mcp
{
    /// <summary>Per-user storage locations for the macro library and knowledge folders.</summary>
    public static class LocalToolPaths
    {
        public static string DefaultRoot => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "InventorAssemblyGen");

        public static string MacrosDirectory => Path.Combine(DefaultRoot, "macros");

        public static string KnowledgeConfigPath => Path.Combine(DefaultRoot, "knowledge.json");
    }

    /// <summary>
    /// Serves <c>inventor_macro</c> and <c>inventor_knowledge</c> locally (file access only, never COM) and forwards
    /// every other tool to <c>forward</c> unchanged. Never throws: every failure becomes an error result.
    /// </summary>
    public sealed class LocalToolRouter
    {
        private const string TwoArgSignature = "Run(Application, IReadOnlyDictionary<string,string>)";
        private const int DefaultSearchLimit = 20;
        private const int DefaultReadChars = 20000;

        // Unlike McpJson.Options this keeps nulls (e.g. "nextOffset": null), as the spec's result shapes show.
        private static readonly JsonSerializerOptions OutOptions = new JsonSerializerOptions(McpJson.Options)
        {
            DefaultIgnoreCondition = JsonIgnoreCondition.Never
        };

        private static readonly JsonSerializerOptions ParamOptions = new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true
        };

        private readonly MacroStore _macros;
        private readonly KnowledgeIndex _knowledge;
        private readonly Func<string, JsonElement, McpToolResult> _forward;

        public LocalToolRouter(MacroStore macros, KnowledgeIndex knowledge, Func<string, JsonElement, McpToolResult> forward)
        {
            _macros = macros ?? throw new ArgumentNullException(nameof(macros));
            _knowledge = knowledge ?? throw new ArgumentNullException(nameof(knowledge));
            _forward = forward ?? throw new ArgumentNullException(nameof(forward));
        }

        public McpToolResult Call(string tool, JsonElement args)
        {
            if (tool == "inventor_calculate")
                return Calculate(args);
            if (tool != "inventor_macro" && tool != "inventor_knowledge")
                return _forward(tool, args);
            try
            {
                if (args.ValueKind != JsonValueKind.Object)
                    return Invalid("Arguments must be a JSON object with an 'operation'.");
                string op = Str(args, "operation");
                return tool == "inventor_macro" ? Macro(op, args) : Knowledge(op, args);
            }
            catch (MacroStoreException ex) { return McpToolResult.Error(ex.Code, ex.Message); }
            catch (KnowledgeException ex) { return McpToolResult.Error(ex.Code, ex.Message); }
            catch (Exception ex) { return McpToolResult.Error(PipeErrorCodes.Unsupported, ex.GetType().Name + ": " + ex.Message); }
        }

        // ---- inventor_calculate (numbers only, never Inventor) ----
        private static McpToolResult Calculate(JsonElement args)
        {
            try
            {
                if (args.ValueKind != JsonValueKind.Object)
                    return Invalid("Arguments must be a JSON object with 'calculator' and 'inputs'.");
                string calc = Str(args, "calculator");
                if (string.IsNullOrWhiteSpace(calc))
                    return Invalid("calculator is required: one of " + string.Join(", ", EngineeringCalc.Calculators) + ".");
                JsonElement inputs = args.TryGetProperty("inputs", out JsonElement i) ? i : default;
                if (inputs.ValueKind != JsonValueKind.Object)
                    return Invalid("inputs must be a JSON object.");
                return McpToolResult.Text(EngineeringCalc.Run(calc, inputs).ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            }
            catch (CalcException ex) { return Invalid(ex.Message); }
            catch (Exception ex) { return McpToolResult.Error(PipeErrorCodes.Unsupported, ex.GetType().Name + ": " + ex.Message); }
        }

        // ---- inventor_macro ----

        private McpToolResult Macro(string op, JsonElement a)
        {
            switch (op)
            {
                case "list":
                {
                    MacroListing listing = _macros.List(Str(a, "tag"));
                    return Out(new
                    {
                        macros = listing.Macros.Select(m => new
                        {
                            name = m.Name, description = m.Description, parameters = m.Parameters, tags = m.Tags,
                            readOnly = m.ReadOnly, verified = m.Verified, lastRun = m.LastRun
                        }),
                        invalid = listing.Invalid.Select(i => new { file = i.File, reason = i.Reason })
                    });
                }
                case "get":
                    return Out(_macros.Get(Str(a, "name")));
                case "save":
                    return MacroSave(a);
                case "delete":
                {
                    string name = Str(a, "name");
                    string trash = _macros.Delete(name, Bool(a, "userConfirmedDelete") == true);
                    return Out(new { deleted = name, movedTo = trash });
                }
                case "run":
                    return MacroRun(a);
                default:
                    return Invalid("Unknown operation '" + op + "'. Use list, get, save, delete or run.");
            }
        }

        private McpToolResult MacroSave(JsonElement a)
        {
            string name = Str(a, "name");
            if (!MacroStore.IsValidName(name))
                return Invalid("Invalid macro name '" + name + "'. Use lowercase letters, digits and '-' (1-64 chars, starting with a letter or digit).");
            string script = Str(a, "script");
            if (string.IsNullOrWhiteSpace(script)) return Invalid("script is required.");

            var parameters = new List<MacroParameter>();
            if (a.TryGetProperty("parameters", out JsonElement pe) && pe.ValueKind != JsonValueKind.Null)
            {
                try { parameters = JsonSerializer.Deserialize<List<MacroParameter>>(pe.GetRawText(), ParamOptions) ?? parameters; }
                catch (JsonException ex) { return Invalid("parameters must be an array of {name, type, default?, description?} (default as a string): " + ex.Message); }
            }
            string paramError = MacroArgs.ValidateParameters(parameters);
            if (paramError != null) return Invalid(paramError);

            var tags = new List<string>();
            if (a.TryGetProperty("tags", out JsonElement te) && te.ValueKind != JsonValueKind.Null)
            {
                if (te.ValueKind != JsonValueKind.Array || te.EnumerateArray().Any(t => t.ValueKind != JsonValueKind.String))
                    return Invalid("tags must be an array of strings.");
                tags = te.EnumerateArray().Select(t => t.GetString()).ToList();
            }

            bool overwrite = Bool(a, "overwrite") == true;
            bool readOnly = Bool(a, "readOnly") == true; // validated before anything is forwarded
            if (!overwrite && Exists(name))
                return McpToolResult.Error(PipeErrorCodes.ConfirmationRequired,
                    "A macro named " + name + " exists; ask the user before overwriting.");

            // Compile check through the add-in; the Cli itself never touches Inventor.
            McpToolResult compiled = _forward("inventor_execute", Json(new Dictionary<string, object>
            {
                ["featureType"] = "script",
                ["object"] = new Dictionary<string, object> { ["script"] = script, ["compileOnly"] = true }
            }));

            bool verified;
            string warning = null;
            if (compiled.IsError)
            {
                string code = ErrorCode(compiled);
                if (code != PipeErrorCodes.AddInUnavailable) return compiled; // compile_error and everything else: write nothing
                verified = false;
                warning = "Inventor add-in not running: the script was saved without being compiled (verified: false).";
            }
            else
            {
                List<string> signatures = ParseSignatures(compiled);
                if (signatures == null)
                    return McpToolResult.Error(PipeErrorCodes.Unsupported, "Unexpected compile response from the add-in: " + FirstText(compiled));
                if (parameters.Count > 0 && !signatures.Contains(TwoArgSignature))
                    return Invalid("Macro declares parameters but the script has no Run(Inventor.Application app, IReadOnlyDictionary<string,string> args).");
                verified = true;
            }

            var macro = new MacroDefinition
            {
                Name = name,
                Description = Str(a, "description") ?? string.Empty,
                Script = script,
                Parameters = parameters,
                Tags = tags,
                ReadOnly = readOnly,
                Verified = verified,
            };
            MacroDefinition saved = _macros.Save(macro, overwrite);
            saved.Script = null;
            return Out(new { macro = saved, verified, warning });
        }

        private bool Exists(string name)
        {
            try { _macros.Get(name); return true; }
            catch (MacroStoreException ex) { return ex.Code != PipeErrorCodes.InvalidArgs; } // unknown => invalid_args; corrupt => exists
        }

        private McpToolResult MacroRun(JsonElement a)
        {
            string name = Str(a, "name");
            MacroDefinition macro = _macros.Get(name);
            a.TryGetProperty("args", out JsonElement argsElement);
            Dictionary<string, string> normalised = MacroArgs.Normalize(macro.Parameters, argsElement);

            var obj = new Dictionary<string, object> { ["script"] = macro.Script };
            if (macro.Parameters.Count > 0) obj["args"] = normalised;
            obj["readOnly"] = macro.ReadOnly;
            if (a.TryGetProperty("timeoutSeconds", out JsonElement te) && te.ValueKind != JsonValueKind.Null)
            {
                if (!te.TryGetInt32(out int timeout) || timeout < 1 || timeout > 600)
                    return Invalid("timeoutSeconds must be an integer between 1 and 600.");
                obj["timeoutSeconds"] = timeout;
            }

            McpToolResult result = _forward("inventor_execute", Json(new Dictionary<string, object>
            {
                ["featureType"] = "script",
                ["object"] = obj
            }));

            try
            {
                _macros.RecordRun(name, new MacroLastRun
                {
                    Utc = DateTime.UtcNow,
                    Ok = !result.IsError,
                    Error = result.IsError ? FirstText(result) : null
                });
            }
            catch (Exception ex)
            {
                result.Content.Add(McpContent.FromText(JsonSerializer.Serialize(
                    new { warning = "Could not record lastRun: " + ex.Message }, McpJson.Options)));
            }

            if (!result.IsError)
                result.Content.Add(McpContent.FromText(JsonSerializer.Serialize(
                    new { macro = name, args = normalised }, McpJson.Options)));
            return result;
        }

        // ---- inventor_knowledge ----

        private McpToolResult Knowledge(string op, JsonElement a)
        {
            switch (op)
            {
                case "list":
                {
                    KnowledgeListing l = _knowledge.List();
                    return Out(new
                    {
                        folders = l.Folders.Select(f => new { path = f.Path, exists = f.Exists, files = f.Files, byType = f.ByType, ignored = f.Ignored }),
                        unreadable = l.Unreadable.Select(u => new { path = u.Path, reason = u.Reason })
                    });
                }
                case "search":
                {
                    string query = Str(a, "query");
                    if (string.IsNullOrWhiteSpace(query)) return Invalid("query is required.");
                    var hits = _knowledge.Search(query, Int(a, "limit") ?? DefaultSearchLimit, Str(a, "folder"));
                    return Out(new { hits = hits.Select(h => new { path = h.Path, location = h.Location, snippet = h.Snippet }) });
                }
                case "read":
                {
                    string path = Str(a, "path");
                    if (string.IsNullOrWhiteSpace(path)) return Invalid("path is required.");
                    KnowledgeChunk c = _knowledge.Read(path, Int(a, "offset") ?? 0, Int(a, "maxChars") ?? DefaultReadChars);
                    return Out(new { path = c.Path, offset = c.Offset, length = c.Length, totalLength = c.TotalLength, nextOffset = c.NextOffset, text = c.Text });
                }
                default:
                    return Invalid("Unknown operation '" + op + "'. Use list, search or read.");
            }
        }

        // ---- helpers ----

        private static McpToolResult Invalid(string message) => McpToolResult.Error(PipeErrorCodes.InvalidArgs, message);

        private static McpToolResult Out(object value) => McpToolResult.Text(JsonSerializer.Serialize(value, OutOptions));

        private static JsonElement Json(object value) => JsonSerializer.SerializeToElement(value, McpJson.Options);

        private static string Str(JsonElement o, string prop)
            => o.TryGetProperty(prop, out JsonElement e) && e.ValueKind == JsonValueKind.String ? e.GetString() : null;

        /// <summary>Optional boolean argument; absent/null means "not given", any other non-boolean is invalid_args.</summary>
        private static bool? Bool(JsonElement o, string prop)
        {
            if (!o.TryGetProperty(prop, out JsonElement e) || e.ValueKind == JsonValueKind.Null) return null;
            if (e.ValueKind == JsonValueKind.True || e.ValueKind == JsonValueKind.False) return e.GetBoolean();
            throw new MacroStoreException(PipeErrorCodes.InvalidArgs, prop + " must be true or false.");
        }

        /// <summary>Optional integer argument; a present value that is not an integer is invalid_args (range checks live in the index).</summary>
        private static int? Int(JsonElement o, string prop)
        {
            if (!o.TryGetProperty(prop, out JsonElement e) || e.ValueKind == JsonValueKind.Null) return null;
            if (e.ValueKind == JsonValueKind.Number && e.TryGetInt32(out int v)) return v;
            throw new MacroStoreException(PipeErrorCodes.InvalidArgs, prop + " must be an integer.");
        }

        private static string FirstText(McpToolResult r)
            => r.Content.FirstOrDefault(c => c.Type == "text")?.Text ?? string.Empty;

        /// <summary>Error results carry their code as a "[code] message" prefix (see McpToolResult.Error).</summary>
        private static string ErrorCode(McpToolResult r)
        {
            string text = FirstText(r);
            if (text.Length < 3 || text[0] != '[') return null;
            int end = text.IndexOf(']');
            return end > 1 ? text.Substring(1, end - 1) : null;
        }

        private static List<string> ParseSignatures(McpToolResult r)
        {
            try
            {
                using JsonDocument doc = JsonDocument.Parse(FirstText(r));
                if (doc.RootElement.ValueKind != JsonValueKind.Object
                    || !doc.RootElement.TryGetProperty("signatures", out JsonElement sigs)
                    || sigs.ValueKind != JsonValueKind.Array)
                    return null;
                return sigs.EnumerateArray().Where(s => s.ValueKind == JsonValueKind.String).Select(s => s.GetString()).ToList();
            }
            catch (JsonException) { return null; }
        }
    }
}

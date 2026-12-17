using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace InventorAssemblyGen.Core.Mcp
{
    public sealed class McpToolDefinition
    {
        [JsonPropertyName("name")] public string Name { get; set; }
        [JsonPropertyName("description")] public string Description { get; set; }
        [JsonPropertyName("inputSchema")] public JsonElement InputSchema { get; set; }

        /// <summary>MCP tool annotations (title and hints); set for every tool.</summary>
        [JsonPropertyName("annotations")] public McpToolAnnotations Annotations { get; set; }

        /// <summary>True for the ported Bridge tools, false for the connector's own tools. Not sent over MCP.</summary>
        [JsonIgnore] public bool IsBridge { get; set; }
    }

    public sealed class McpToolAnnotations
    {
        [JsonPropertyName("title")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string Title { get; set; }
        [JsonPropertyName("readOnlyHint")] public bool ReadOnlyHint { get; set; }
        [JsonPropertyName("destructiveHint")] public bool DestructiveHint { get; set; }
        [JsonPropertyName("openWorldHint")] public bool OpenWorldHint { get; set; }
    }

    /// <summary>The tools advertised over MCP (tools/list).</summary>
    public static class McpToolCatalog
    {
        public static IReadOnlyList<McpToolDefinition> All { get; } = Build();

        private static IReadOnlyList<McpToolDefinition> Build()
        {
            var tools = new List<McpToolDefinition>
            {
                // Inventor-native connector tools
                Tool("inventor_read", ReadDescription, ReadSchema()),
                Tool("inventor_update", UpdateDescription, UpdateSchema()),
                Tool("inventor_execute", ExecuteDescription, ExecuteSchema()),

                // Local tools (served by the Cli itself: files only; only macro run needs Inventor)
                Tool("inventor_macro", MacroDescription, MacroSchema()),
                Tool("inventor_knowledge", KnowledgeDescription, KnowledgeSchema()),
                Tool("inventor_calculate", CalculateDescription, CalculateSchema()),

                // Inspection/Analysis Tools
                Tool("detect_inventor_capabilities", "Detect active Inventor session/version/add-ins/analysis capabilities.", EmptySchema()),
                Tool("inspect_assembly", "Read-only assembly inspection: hierarchy, materials, mass properties, constraints, interference.", EmptySchema()),
                Tool("get_mass_properties", "Read-only extraction of assembly mass properties.", EmptySchema()),
                Tool("check_interference", "Read-only interference findings from active assembly.", EmptySchema()),
                Tool("run_supported_stress_analysis", "Attempt native stress analysis automation path and return supported status/results.", EmptySchema()),
                Tool("redesign_and_reanalyze", "Apply parameter changes to a controlled copy, regenerate, inspect, and reanalyze.", RedesignSchema()),

                // Session & Document Tools
                Tool("inventor_get_status", "Get current Inventor session status including active document and version.", EmptySchema()),
                Tool("inventor_open_document", "Open an existing Inventor document by path.", OpenDocumentSchema()),
                Tool("inventor_close_document", "Close the currently active Inventor document." + LegacyDocumentNote, EmptySchema()),
                Tool("inventor_save_document", "Save the currently active Inventor document." + LegacyDocumentNote, EmptySchema()),
                Tool("inventor_list_recent_documents", "List recently opened Inventor documents.", EmptySchema()),

                // Geometry Tools
                Tool("cad_create_sketch", "Create a new sketch on a specified work plane of the active part.", CreateSketchSchema()),
                Tool("cad_add_extrusion", "Add an extrusion feature to the active part from a named sketch.", AddExtrusionSchema()),
                Tool("cad_add_revolve", "Add a revolve feature to the active part from a named sketch.", AddRevolveSchema()),
                Tool("cad_add_hole", "Add a hole feature to the active part from a named sketch.", AddHoleSchema()),

                // Assembly Tools
                Tool("assembly_create_component", "Create a new component in the active assembly.", CreateComponentSchema()),
                Tool("assembly_place_component", "Place a component into the active assembly at specified position.", PlaceComponentSchema())
            };

            foreach (McpToolDefinition tool in tools)
                tool.Annotations = ConnectorAnnotations[tool.Name];

            // Bridge tools (ported from the merge copy's Bridge pipe; served by the add-in's Bridge/ handlers).
            // A Bridge name an existing tool already uses is served as bridge_<name> (BridgeMcpTools.ConnectorCollisions).
            tools.AddRange(Bridge.BridgeMcpTools.Definitions());
            return tools;
        }

        // ---- descriptions of the Inventor-native tools ----

        private const string LegacyDocumentNote =
            " Only when the user explicitly asks. Prefer inventor_execute featureType=document, which enforces save/discard confirmation.";

        private const string ReadDescription =
            "Read-only queries against the running Inventor 2027 session (never modifies the document). " +
            "Set queryType to one of: " +
            "'status' (Inventor version, active document name/path/type, dirty flag, open document count); " +
            "'document' with operation 'open' (list open documents), 'recent' (recently opened documents) or 'search' (fuzzy file-name match under the active project workspace; pass name); " +
            "'apiDocumentation' (searchPattern is a regex and is required; apiCategory 'class'|'member'|'all', default 'all'; filter is a type-name prefix) - use this to look up Inventor API types and member signatures before writing a script; " +
            "'screenshot' (returns a PNG of the active view; direction 'current'|'front'|'back'|'top'|'bottom'|'left'|'right'|'iso-top-left'|'iso-top-right'|'iso-bottom-left'|'iso-bottom-right'; width/height 32-4096; the original camera is restored unless keepView is true) - take a screenshot to verify the result after changing geometry; " +
            "'activeCommand' (name of the command currently active in Inventor, or null). " +
            "Differences from the Fusion connector: apiDocumentation returns type and member signatures only (the interop DLL has no descriptions); activeCommand returns only the command name, not dialog input values.";

        private const string UpdateDescription =
            "Undo or redo the last change in the active Inventor document (featureType 'undo' or 'redo'). " +
            "A successful inventor_execute script that ran with an active document is a single undo step named 'Claude script' on that document; " +
            "a script that ran with no active document has no transaction and cannot be undone this way. " +
            "Undo never goes past the document's creation/open step. Redo only works straight after undo: running any inventor_execute script " +
            "in between (even readOnly) starts an Inventor transaction, which clears Inventor's redo list. " +
            "Returns success, message, canUndo and canRedo; fails with an explicit error if there is nothing to undo/redo, no document is active, " +
            "or an Inventor command is active (command_active: ask the user to finish or cancel it).";

        private const string ExecuteDescription =
            "Run C# against the live Inventor session, or perform a document operation. " +
            "featureType 'script': object.script (required) must declare exactly " +
            "'public static class Script { public static object Run(Inventor.Application app) { ... } }'. " +
            "The usings System, System.Collections.Generic, System.Linq and Inventor are already included. Console output is captured and returned together with the ToString() of the returned value. " +
            "Do NOT catch exceptions inside the script: let them propagate so the transaction is aborted and the error (type, message, script line) is reported; compile errors are listed as line:col: message and nothing runs. " +
            "With an active document the script runs inside one undo transaction ('Claude script'): success commits a single undo step, an exception aborts and leaves the active document unchanged. With no active document it runs without a transaction. " +
            "The transaction, the rollback and the single undo step cover ONLY the active document: changes to other open documents, newly created documents and files written to disk are not rolled back. " +
            "Scripts must never call Save, SaveAs or Close, or create documents with Documents.Add and save them; to open, save or close use featureType 'document' instead. " +
            "The result reports otherDocumentsChanged (true, with a warning, when documents other than the active one were opened, closed, created, saved or modified). " +
            "object.readOnly=true always rolls the transaction back after the run; this is enforced by rollback, not by blocking edits up front, and without an active document changes cannot be rolled back. " +
            "dirtyChanged compares the active document's dirty flag after the run with dirtyBefore: if the document was already modified (dirtyBefore true), dirtyChanged cannot detect further changes. " +
            "Console output and the return value are each capped at 100,000 characters. " +
            "object.timeoutSeconds defaults to 120 (max 600); a timed-out script may keep running inside Inventor and cannot be safely aborted, and further calls fail with 'busy' until it ends. " +
            "A non-readOnly script is refused while an Inventor command is active; ask the user to finish or cancel it. " +
            "Scripts are C#, not Python. After changing geometry, verify with inventor_read queryType 'screenshot'. " +
            "featureType 'document': object.operation 'open' (object.path required, the file must exist; opens and activates), " +
            "'close' (if the active document has unsaved changes it requires object.userConfirmedSaveAndClose or object.userConfirmedCloseWithoutSave, which may only be set after the user explicitly said so), " +
            "'save' (saves the active document; only when the user explicitly asks - never save on your own initiative). " +
            "object.args (an object of string values) is passed to a script that declares 'Run(Inventor.Application app, IReadOnlyDictionary<string,string> args)'; parse values with CultureInfo.InvariantCulture. " +
            "object.compileOnly=true only compiles the script and returns its Run signatures without executing it.";

        private const string MacroDescription =
            "Reusable script macros stored on this computer (%APPDATA%\\InventorAssemblyGen\\macros). " +
            "operation 'list' (optional tag), 'get' (name), 'save' (name, description, script, optional parameters/tags/readOnly), 'delete' (name) and 'run' (name, optional args and timeoutSeconds). " +
            "list, get, save and delete work with Inventor closed (save then stores the script uncompiled, verified false). " +
            "A saved script follows the inventor_execute script rules; if parameters are declared it must declare 'public static object Run(Inventor.Application app, IReadOnlyDictionary<string,string> args)'. " +
            "Args arrive in the script as strings: parse numbers and booleans with CultureInfo.InvariantCulture. " +
            "'run' executes the macro as exactly one inventor_execute script (one undo step, the same rules and limits) and records the outcome as lastRun. " +
            "Set overwrite=true only after the user explicitly agreed to replace an existing macro, and userConfirmedDelete=true only after the user explicitly agreed to delete it (deleted macros are moved to a trash folder, not erased).";

        private const string KnowledgeDescription =
            "Read-only access to the user's reference documents (design standards, company rules). " +
            "The folders are configured by the user in %APPDATA%\\InventorAssemblyGen\\knowledge.json as {\"folders\": [\"C:\\\\Standards\"]}; no tool changes it. " +
            "operation 'list' (folders and file counts), 'search' (query; all words must occur in the same PDF page or 40-line block; limit 1-100, optional folder) and 'read' (path from a search hit; offset and maxChars up to 100000 to page through long files). " +
            "Formats: .md, .txt, .csv and text-based .pdf. Scanned PDFs have no extractable text and OCR is not supported; files over 20 MB are skipped. " +
            "Paths outside the configured folders are refused.";

        private const string CalculateDescription =
            "Engineering calculators (numbers and formulas only; Inventor is not used and nothing is changed). Units: mm, N, MPa, N·m unless the input name says otherwise. " +
            "Returns results, the formulas used and warnings (unknown inputs are listed as ignored). calculator and its inputs: " +
            "iso286_fit {nominal_mm, hole e.g. H7, shaft e.g. g6}: limits, fit type, clearance/interference (sizes up to 500 mm). " +
            "press_fit {joint_d_mm, hub_outer_d_mm, length_mm, interference_um or max_interference_um + min_interference_um, optional shaft_inner_d_mm, shaft_e_mpa, hub_e_mpa, shaft_poisson, hub_poisson, friction, smoothing_um, hub_yield_mpa, expansion_per_k, assembly_clearance_um}: Lame pressure, torque, axial force, stresses, heating temperature. " +
            "cone_joint {mean_d_mm, length_mm, taper_ratio (10 for 1:10) or half_angle_deg, axial_force_n, friction?}: pressure, transmissible torque, release force. " +
            "hub {kind split|slotted, shaft_d_mm, hub_length_mm, bolts, bolt_force_n, friction?, bolt_distance_mm (slotted), hub_outer_d_mm?, required_torque_nm?}: clamping force and torque. " +
            "brake {kind disc|drum|band|cone, friction?; disc: outer_d_mm, inner_d_mm, clamp_force_n, friction_faces?, model wear|pressure; drum: drum_d_mm, shoe_force_n, shoes?; band: drum_d_mm, slack_force_n, wrap_deg, band_width_mm?; cone: outer_d_mm, inner_d_mm, half_angle_deg, axial_force_n, model?; optional rpm, inertia_kgm2, load_torque_nm for stopping time}: braking torque. " +
            "tolerance_stack {dimensions:[{name?, nominal_mm, tolerance_mm or plus_mm + minus_mm, direction 1|-1}], sigma_level?, lower_limit_mm?, upper_limit_mm?}: worst case, RSS, contributions, ppm, Cpk. " +
            "Sections for beam and column are given inline: section rect (b_mm, h_mm), round (d_mm), tube (d_mm, inner_d_mm) or custom (i_mm4, y_mm, area_mm2). " +
            "beam {support simple|cantilever|fixed, length_mm, e_mpa?, section..., point_load_n? at load_at_mm?, udl_n_per_mm?, yield_mpa?}: reactions, max moment, stress, deflection. " +
            "column {ends pinned-pinned|fixed-free|fixed-pinned|fixed-fixed, length_mm, e_mpa?, yield_mpa, section..., load_n?}: Euler/Johnson buckling load and safety factor. " +
            "plate {shape circular|rectangular, edge clamped|simple, thickness_mm, pressure_mpa, e_mpa?, poisson?, d_mm (circular) or a_mm + b_mm, yield_mpa?}: max stress and deflection.";

        private static JsonElement CalculateSchema()
            => Schema(new
            {
                type = "object",
                properties = new
                {
                    calculator = new { type = "string", @enum = new[] { "iso286_fit", "press_fit", "cone_joint", "hub", "brake", "tolerance_stack", "beam", "column", "plate" } },
                    inputs = new { type = "object", description = "Inputs of the chosen calculator (see the tool description)." }
                },
                required = new[] { "calculator", "inputs" },
                additionalProperties = false
            });

        // ---- schemas of the Inventor-native tools ----

        private static JsonElement ReadSchema()
            => Schema(new
            {
                type = "object",
                properties = new
                {
                    queryType = new
                    {
                        type = "string",
                        @enum = new[] { "status", "document", "apiDocumentation", "screenshot", "activeCommand" },
                        description = "Kind of read-only query to run."
                    },
                    operation = new
                    {
                        type = "string",
                        @enum = new[] { "open", "recent", "search" },
                        description = "For queryType 'document': list open documents, recent documents, or search by name."
                    },
                    name = new { type = "string", description = "For document/search: file name (or part of it) to look for." },
                    searchPattern = new { type = "string", description = "For apiDocumentation: regular expression matched against type and member names (required for that query)." },
                    apiCategory = new
                    {
                        type = "string",
                        @enum = new[] { "class", "member", "all" },
                        description = "For apiDocumentation: what to match. Default 'all'."
                    },
                    filter = new { type = "string", description = "For apiDocumentation: only types whose name starts with this prefix." },
                    direction = new
                    {
                        type = "string",
                        @enum = new[]
                        {
                            "current", "front", "back", "top", "bottom", "left", "right",
                            "iso-top-left", "iso-top-right", "iso-bottom-left", "iso-bottom-right"
                        },
                        description = "For screenshot: view direction. Default 'current'."
                    },
                    width = new { type = "integer", minimum = 32, maximum = 4096, description = "For screenshot: image width in pixels (32-4096)." },
                    height = new { type = "integer", minimum = 32, maximum = 4096, description = "For screenshot: image height in pixels (32-4096)." },
                    keepView = new { type = "boolean", description = "For screenshot: keep the changed camera instead of restoring it. Default false." }
                },
                required = new[] { "queryType" },
                additionalProperties = false
            });

        private static JsonElement UpdateSchema()
            => Schema(new
            {
                type = "object",
                properties = new
                {
                    featureType = new
                    {
                        type = "string",
                        @enum = new[] { "undo", "redo" },
                        description = "Undo or redo the last transaction on the active document."
                    }
                },
                required = new[] { "featureType" },
                additionalProperties = false
            });

        private static JsonElement ExecuteSchema()
            => Schema(new
            {
                type = "object",
                properties = new
                {
                    featureType = new
                    {
                        type = "string",
                        @enum = new[] { "script", "document" },
                        description = "'script' runs C# in Inventor; 'document' opens, closes or saves a document."
                    },
                    @object = new
                    {
                        type = "object",
                        properties = new
                        {
                            script = new { type = "string", description = "C# source declaring public static class Script with public static object Run(Inventor.Application app). Do not catch exceptions." },
                            readOnly = new { type = "boolean", description = "Roll back all changes after the script runs. Default false." },
                            timeoutSeconds = new { type = "integer", minimum = 1, maximum = 600, description = "Script timeout in seconds. Default 120, max 600." },
                            args = new { type = "object", additionalProperties = new { type = "string" }, description = "String arguments for a script that declares Run(Inventor.Application app, IReadOnlyDictionary<string,string> args)." },
                            compileOnly = new { type = "boolean", description = "Only compile the script and report its Run signatures; nothing is executed. Default false." },
                            operation =new { type = "string", @enum = new[] { "open", "close", "save" }, description = "For featureType 'document'." },
                            path = new { type = "string", description = "For operation 'open': full path of an existing Inventor document." },
                            userConfirmedSaveAndClose = new { type = "boolean", description = "For close of a modified document: set true only if the user explicitly asked to save and close." },
                            userConfirmedCloseWithoutSave = new { type = "boolean", description = "For close of a modified document: set true only if the user explicitly asked to discard changes and close." }
                        },
                        additionalProperties = false
                    }
                },
                required = new[] { "featureType", "object" },
                additionalProperties = false
            });

        private static JsonElement MacroSchema()
            => Schema(new
            {
                type = "object",
                properties = new
                {
                    operation = new { type = "string", @enum = new[] { "list", "get", "save", "delete", "run" } },
                    name = new { type = "string", description = "Macro name: lowercase letters, digits and '-', 1-64 chars." },
                    description = new { type = "string", description = "For save: what the macro does." },
                    script = new { type = "string", description = "For save: C# source, same rules as inventor_execute scripts." },
                    parameters = new
                    {
                        type = "array",
                        description = "For save: declared parameters; the script then needs the two-argument Run.",
                        items = new
                        {
                            type = "object",
                            properties = new
                            {
                                name = new { type = "string", description = "Letters, digits, '_' (max 32), not starting with a digit." },
                                type = new { type = "string", @enum = new[] { "string", "number", "integer", "boolean" } },
                                @default = new { type = "string", description = "Default value as a string; omit to make the parameter required." },
                                description = new { type = "string" }
                            },
                            required = new[] { "name", "type" },
                            additionalProperties = false
                        }
                    },
                    tags = new { type = "array", items = new { type = "string" }, description = "For save: free-form tags." },
                    readOnly = new { type = "boolean", description = "For save: run always rolls back its changes. Default false." },
                    overwrite = new { type = "boolean", description = "For save: replace an existing macro. Only after the user explicitly agreed." },
                    userConfirmedDelete = new { type = "boolean", description = "For delete: only after the user explicitly agreed." },
                    args = new { type = "object", description = "For run: values for the declared parameters, by name." },
                    timeoutSeconds = new { type = "integer", minimum = 1, maximum = 600, description = "For run: script timeout. Default 120, max 600." },
                    tag = new { type = "string", description = "For list: only macros with this tag." }
                },
                required = new[] { "operation" },
                additionalProperties = false
            });

        private static JsonElement KnowledgeSchema()
            => Schema(new
            {
                type = "object",
                properties = new
                {
                    operation = new { type = "string", @enum = new[] { "list", "search", "read" } },
                    query = new { type = "string", description = "For search: words that must all occur in the same chunk." },
                    limit = new { type = "integer", minimum = 1, maximum = 100, description = "For search: maximum hits. Default 20." },
                    folder = new { type = "string", description = "For search: restrict to one configured folder." },
                    path = new { type = "string", description = "For read: full path of a file inside a configured folder." },
                    offset = new { type = "integer", minimum = 0, description = "For read: character offset to start at. Default 0." },
                    maxChars = new { type = "integer", minimum = 1, maximum = 100000, description = "For read: characters to return. Default 20000." }
                },
                required = new[] { "operation" },
                additionalProperties = false
            });

        // ---- existing tools: schemas moved verbatim from Cli/McpServer.cs ----

        private static McpToolDefinition Tool(string name, string description, JsonElement inputSchema)
            => new McpToolDefinition { Name = name, Description = description, InputSchema = inputSchema };

        /// <summary>
        /// Title and hints of every connector tool (MCP clients use them for permissions; directories require them).
        /// destructiveHint marks tools that can change a model, a file or stored data.
        /// A property, not a field: <see cref="All"/> is initialised first and reads it.
        /// </summary>
        internal static IReadOnlyDictionary<string, McpToolAnnotations> ConnectorAnnotations =>
            new Dictionary<string, McpToolAnnotations>
            {
                ["inventor_read"] = Hints("Read Inventor session", readOnly: true),
                ["inventor_update"] = Hints("Undo or redo in Inventor", readOnly: false, destructive: true),
                ["inventor_execute"] = Hints("Run script or document operation", readOnly: false, destructive: true),
                ["inventor_macro"] = Hints("Manage and run script macros", readOnly: false, destructive: true),
                ["inventor_knowledge"] = Hints("Search reference documents", readOnly: true),
                ["inventor_calculate"] = Hints("Engineering calculators", readOnly: true),
                ["detect_inventor_capabilities"] = Hints("Detect Inventor capabilities", readOnly: true),
                ["inspect_assembly"] = Hints("Inspect assembly", readOnly: true),
                ["get_mass_properties"] = Hints("Get mass properties", readOnly: true),
                ["check_interference"] = Hints("Check interference", readOnly: true),
                ["run_supported_stress_analysis"] = Hints("Run stress analysis", readOnly: false, destructive: true),
                ["redesign_and_reanalyze"] = Hints("Redesign a copy and reanalyze", readOnly: false, destructive: true),
                ["inventor_get_status"] = Hints("Get Inventor status", readOnly: true),
                ["inventor_open_document"] = Hints("Open document", readOnly: false, destructive: false),
                ["inventor_close_document"] = Hints("Close active document", readOnly: false, destructive: true),
                ["inventor_save_document"] = Hints("Save active document", readOnly: false, destructive: true),
                ["inventor_list_recent_documents"] = Hints("List recent documents", readOnly: true),
                ["cad_create_sketch"] = Hints("Create sketch", readOnly: false, destructive: true),
                ["cad_add_extrusion"] = Hints("Add extrusion", readOnly: false, destructive: true),
                ["cad_add_revolve"] = Hints("Add revolve", readOnly: false, destructive: true),
                ["cad_add_hole"] = Hints("Add hole", readOnly: false, destructive: true),
                ["assembly_create_component"] = Hints("Create assembly component", readOnly: false, destructive: true),
                ["assembly_place_component"] = Hints("Place assembly component", readOnly: false, destructive: true)
            };

        private static McpToolAnnotations Hints(string title, bool readOnly, bool destructive = false)
            => new McpToolAnnotations { Title = title, ReadOnlyHint = readOnly, DestructiveHint = destructive, OpenWorldHint = false };

        private static JsonElement Schema(object schema)
            => JsonSerializer.SerializeToElement(schema, McpJson.Options);

        private static JsonElement EmptySchema()
            => Schema(new { type = "object", properties = new { }, additionalProperties = false });

        private static JsonElement RedesignSchema()
            => Schema(new
            {
                type = "object",
                properties = new
                {
                    sourceAssemblyPath = new { type = "string" },
                    workingDirectory = new { type = "string" },
                    parameterChanges = new
                    {
                        type = "array",
                        items = new
                        {
                            type = "object",
                            properties = new
                            {
                                name = new { type = "string" },
                                expression = new { type = "string" }
                            },
                            required = new[] { "name", "expression" },
                            additionalProperties = false
                        }
                    },
                    runInspectionAfterRegenerate = new { type = "boolean" },
                    runStressAfterRegenerate = new { type = "boolean" }
                },
                required = new[] { "sourceAssemblyPath", "workingDirectory" },
                additionalProperties = false
            });

        private static JsonElement OpenDocumentSchema()
            => Schema(new
            {
                type = "object",
                properties = new { path = new { type = "string" } },
                required = new[] { "path" },
                additionalProperties = false
            });

        private static JsonElement CreateSketchSchema()
            => Schema(new
            {
                type = "object",
                properties = new
                {
                    workPlaneName = new { type = "string", @enum = new[] { "XY", "XZ", "YZ" } },
                    sketchName = new { type = "string" }
                },
                required = new[] { "workPlaneName", "sketchName" },
                additionalProperties = false
            });

        private static JsonElement AddExtrusionSchema()
            => Schema(new
            {
                type = "object",
                properties = new
                {
                    sketchPath = new { type = "string" },
                    distance = new { type = "number" },
                    symmetric = new { type = "boolean" }
                },
                required = new[] { "sketchPath", "distance" },
                additionalProperties = false
            });

        private static JsonElement AddRevolveSchema()
            => Schema(new
            {
                type = "object",
                properties = new
                {
                    sketchPath = new { type = "string" },
                    axisLength = new { type = "number" }
                },
                required = new[] { "sketchPath", "axisLength" },
                additionalProperties = false
            });

        private static JsonElement AddHoleSchema()
            => Schema(new
            {
                type = "object",
                properties = new
                {
                    sketchPath = new { type = "string" },
                    diameter = new { type = "number" },
                    depth = new { type = "number" }
                },
                required = new[] { "sketchPath", "diameter", "depth" },
                additionalProperties = false
            });

        private static JsonElement CreateComponentSchema()
            => Schema(new
            {
                type = "object",
                properties = new
                {
                    partName = new { type = "string" },
                    workPlaneName = new { type = "string", @enum = new[] { "XY", "XZ", "YZ" } },
                    partType = new { type = "string", @enum = new[] { "Box", "Cylinder" } }
                },
                required = new[] { "partName", "workPlaneName", "partType" },
                additionalProperties = false
            });

        private static JsonElement PlaceComponentSchema()
            => Schema(new
            {
                type = "object",
                properties = new
                {
                    partPath = new { type = "string" },
                    workPlaneName = new { type = "string", @enum = new[] { "XY", "XZ", "YZ" } },
                    position = new
                    {
                        type = "object",
                        properties = new
                        {
                            x = new { type = "number" },
                            y = new { type = "number" },
                            z = new { type = "number" }
                        },
                        required = new[] { "x", "y", "z" }
                    }
                },
                required = new[] { "partPath", "workPlaneName", "position" },
                additionalProperties = false
            });
    }
}

// The tool list served by the launcher (tools/list) and implemented by the add-in (Tools\*.cs).
// Ported from InventorAssemblyGen.Mcp2 (ReviewTools.cs, EditTools.cs). Differences from Mcp2:
//   - inventor_status is not here: the bridge "hello" reports status.
//   - write tools take 'dryRun' instead of the model-controlled 'approve'. A real write is approved
//     by the user in a dialog inside Inventor, never by an argument.
//   - every schema has additionalProperties:false, so a stray 'approve' is rejected.
// Changing anything here changes CatalogHash; rebuild the launcher and the add-in together.
#nullable disable
using System.Collections.Generic;
using System.Text.Json.Nodes;

namespace InventorAssemblyGen.Core.Mcp.Bridge
{
    /// <summary>
    /// Built-in path allowlist of the modelling tools. More folders can be added only outside the
    /// bridge, in %LOCALAPPDATA%\InventorAssemblyGen\allowlist.json (read by the add-in). The add-in
    /// enforces it in Tools\CreatePolicy.cs.
    /// </summary>
    public static class CreatePaths
    {
        /// <summary>Built-in write folder as shown in tool descriptions (the same on every PC).</summary>
        public const string WriteRootDisplay = @"Documents\Inventor AI";

        /// <summary>Built-in read-only folder as shown in tool descriptions.</summary>
        public const string ReadRootDisplay = @"Documents";

        /// <summary>Built-in folder the tools may write to (and read from): the user's Documents\Inventor AI.</summary>
        public static string WriteRoot => System.IO.Path.Combine(
            System.Environment.GetFolderPath(System.Environment.SpecialFolder.MyDocuments), "Inventor AI");

        /// <summary>Built-in folder the tools may only read from (open, place, export from): the user's Documents.</summary>
        public static string ReadRoot => System.Environment.GetFolderPath(System.Environment.SpecialFolder.MyDocuments);

        public const string SettingsFile = @"%LOCALAPPDATA%\InventorAssemblyGen\allowlist.json";

        /// <summary>Most operations in one batch_apply.</summary>
        public const int MaxBatch = 300;

        public const string Allowlist =
            " Paths must be in an allowlisted folder: writes under the user's " + WriteRootDisplay + @"\ (built in) or a 'write' folder of " + SettingsFile +
            "; reads also under the user's " + ReadRootDisplay + @"\ or a 'read' folder of that file. The bridge cannot change the allowlist.";
    }

    public static partial class BridgeToolCatalog
    {
        private const string PageHelp =
            " Paged: 'offset' (0-based, default 0) and 'limit' (1-200, default 50); use 'nextOffset' from the result.";

        private const string WriteHelp =
            " With dryRun=true it returns the planned change and changes nothing. Otherwise the user must approve the change " +
            "in a dialog inside Inventor (denied by default, auto-denied after 120 s); the change runs as one undoable transaction " +
            "and is written to the audit log.";

        private static List<BridgeToolDefinition> Definitions()
        {
            var list = new List<BridgeToolDefinition>
            {
                // ---------------------------------------------------------------- read
                Read("list_open_documents",
                    "Lists documents in Inventor with path, type, dirty flag, and whether they may be written." + PageHelp,
                    S.Obj(S.Str("scope", "'visible' (default): documents open in windows. 'all': every document loaded in memory, including referenced parts."),
                          S.Int("offset", "First item, 0-based."), S.Int("limit", "Items per page, 1-200."))),

                Read("get_document_info",
                    "Summary of one document: type, dirty, writability, iProperties (part number, description, revision), counts of occurrences, constraints, parameters, features.",
                    S.Obj(S.Document,
                          S.Str("documentName", "Deprecated alias of 'document' (display name). Use 'document'."))),

                Read("list_occurrences",
                    "Lists the occurrences at one level of an assembly: name, path, definition file, suppressed, visible, grounded, child count, and transform (cm)." + PageHelp,
                    S.Obj(S.Document,
                          S.Str("parent", "Occurrence path such as 'Frame:1/Rail:2' to list its children. Omit for the top level."),
                          S.Bool("include_transform", "Include rotation and translation (default true)."),
                          S.Int("offset", "First item, 0-based."), S.Int("limit", "Items per page, 1-200."))),

                Read("get_occurrence_tree",
                    "Occurrence tree of an assembly, depth-limited and node-limited. Nodes beyond the limits are counted, not listed. Includes per-definition counts of the listed nodes (a BOM-like view of what was walked).",
                    S.Obj(S.Document,
                          S.Str("parent", "Start below this occurrence path. Omit for the top level."),
                          S.Int("max_depth", "Levels to expand, 1-10 (default 2)."),
                          S.Int("max_nodes", "Maximum nodes to return, 1-2000 (default 200)."))),

                Read("find_occurrences_by_name",
                    "Searches occurrence names in an assembly, breadth-first, stopping at 'limit' matches or 'max_scan' visited occurrences. Suppressed occurrences are matched but not descended into.",
                    S.Obj(S.Document,
                          S.Str("pattern", "Wildcard pattern (* and ?), case-insensitive, matched against the whole occurrence name.", required: true),
                          S.Bool("regex", "Treat 'pattern' as a .NET regular expression (default false)."),
                          S.Int("max_depth", "Levels to search, 1-20 (default 20)."),
                          S.Int("max_scan", "Maximum occurrences to visit, 1-50000 (default 5000)."),
                          S.Int("limit", "Maximum matches to return, 1-200 (default 50)."))),

                Read("list_parameters",
                    "Lists parameters of a part or assembly: name, expression, value (database units), units, type, comment." + PageHelp,
                    S.Obj(S.Document,
                          S.Str("kind", "'all' (default), 'user', 'model', or 'reference'."),
                          S.Str("pattern", "Optional wildcard filter on the parameter name."),
                          S.Bool("regex", "Treat 'pattern' as a regular expression."),
                          S.Int("offset", "First item, 0-based."), S.Int("limit", "Items per page, 1-200."))),

                Read("list_features",
                    "Lists the features of a part (or assembly features of an assembly): name, type, suppressed, health." + PageHelp,
                    S.Obj(S.Document, S.Int("offset", "First item, 0-based."), S.Int("limit", "Items per page, 1-200."))),

                Read("get_mass_properties",
                    "Mass (kg), volume (cm^3), area (cm^2), and center of mass (cm) of a part, an assembly, or one occurrence. Can be slow on very large assemblies.",
                    S.Obj(S.Document, S.Str("occurrence", "Optional occurrence path; omit for the whole document."))),

                Read("find_interferences",
                    "Runs Inventor interference analysis on a limited set of occurrences. 'max_occurrences' is required and caps the set (2-100). " +
                    "Pass 'occurrences' (paths) to choose the set; otherwise the first max_occurrences top-level occurrences are used.",
                    S.Obj(S.Document,
                          S.Int("max_occurrences", "Required upper bound on the number of occurrences analysed, 2-100.", required: true),
                          S.StrArray("occurrences", "Occurrence paths to analyse against each other."))),

                // ---------------------------------------------------------------- write
                Write("set_parameter",
                    "Sets a model or user parameter's expression (e.g. '25 mm', 'd0 * 2') and updates the document." + WriteHelp,
                    S.Obj(S.Document, S.Str("name", "Parameter name.", required: true),
                          S.Str("expression", "New expression, with units.", required: true), S.DryRun)),

                Write("suppress_occurrence",
                    "Suppresses a top-level occurrence (in the active model state)." + WriteHelp,
                    S.Obj(S.Document, S.Occurrence, S.DryRun)),

                Write("unsuppress_occurrence",
                    "Unsuppresses a top-level occurrence (in the active model state)." + WriteHelp,
                    S.Obj(S.Document, S.Occurrence, S.DryRun)),

                Write("set_occurrence_visibility",
                    "Shows or hides a top-level occurrence (in the active design view)." + WriteHelp,
                    S.Obj(S.Document, S.Occurrence, S.Bool("visible", "true to show, false to hide.", required: true), S.DryRun)),

                Write("replace_occurrence_definition",
                    "Replaces the file referenced by one top-level occurrence (this occurrence only, not all instances). The new file must exist and be the same kind (.ipt or .iam)." + WriteHelp,
                    S.Obj(S.Document, S.Occurrence, S.Str("new_file", "Full local path of the replacement .ipt or .iam.", required: true), S.DryRun)),

                Write("add_constraint",
                    "Adds an assembly constraint: 'mate' or 'flush' (planes, axes or points), 'angle' (planes or axes), or 'insert' (circular edges). Entity one belongs to a top-level occurrence; entity two to another top-level occurrence, or to the assembly itself when 'occurrence_two' is omitted. " +
                    "Work features are given by name (e.g. 'XY Plane', 'Z Axis', 'Center Point'; names depend on the template language) or by index ('1','2','3' = origin YZ/XZ/XY planes, X/Y/Z axes; '1' = origin point). " +
                    "kind 'circular_edge' picks the first circular edge whose sample points lie inside 'edge_box_one'/'edge_box_two' [xmin,ymin,zmin,xmax,ymax,zmax] (cm, in that occurrence's own coordinates)." + WriteHelp,
                    S.Obj(S.Document,
                          S.Str("type", "'mate', 'flush', 'angle' or 'insert'.", required: true),
                          S.Str("occurrence_one", "Top-level occurrence name.", required: true),
                          S.Str("plane_one", "Entity one: work plane/axis/point name or index. Required unless kind_one is circular_edge."),
                          S.Str("kind_one", "'plane' (default), 'axis', 'point' or 'circular_edge'."),
                          S.NumArray("edge_box_one", "Box for kind_one='circular_edge'."),
                          S.Str("occurrence_two", "Top-level occurrence name; omit to use the assembly's own work features."),
                          S.Str("plane_two", "Entity two: work plane/axis/point name or index. Required unless kind_two is circular_edge."),
                          S.Str("kind_two", "'plane' (default), 'axis', 'point' or 'circular_edge'."),
                          S.NumArray("edge_box_two", "Box for kind_two='circular_edge'."),
                          S.Str("offset", "mate/flush/insert: offset expression with units, e.g. '0 mm' (default). The sign follows Inventor's face normals: check the placement with list_occurrences and negate the offset if the part landed on the wrong side."),
                          S.Str("angle", "angle: expression with units, e.g. '90 deg' (default '0 deg')."),
                          S.Bool("axes_opposed", "insert: axes opposed (default false = aligned)."),
                          S.DryRun)),

                Write("save_document",
                    "Saves exactly one named document (never SaveAll, never its dependents). 'document' is required. Dirty referenced documents stay unsaved and are listed in the plan." + WriteHelp,
                    S.Obj(S.Str("document", "Full path, file name, or display name of the document to save.", required: true), S.DryRun)),

            };
            list.AddRange(GeneralDefinitions());
            list.AddRange(ContentLibraryDefinitions());
            return list;
        }

        private static BridgeToolDefinition Read(string name, string description, JsonObject schema)
        {
            return new BridgeToolDefinition(name, description, schema.ToJsonString(), BridgeToolKind.Read, true);
        }

        private static BridgeToolDefinition Write(string name, string description, JsonObject schema)
        {
            return new BridgeToolDefinition(name, description, schema.ToJsonString(), BridgeToolKind.Write, false);
        }

        private static BridgeToolDefinition Export(string name, string description, JsonObject schema)
        {
            return new BridgeToolDefinition(name, description, schema.ToJsonString(), BridgeToolKind.Export, false);
        }

        /// <summary>JSON Schema builders. Property order is fixed, so the catalog hash is stable.</summary>
        private static class S
        {
            public struct Prop
            {
                public string Name;
                public string Type;
                public string Description;
                public bool Required;
                public string Items; // item type of an array; null = "string"
            }

            public static Prop Str(string name, string description, bool required = false) { return P(name, "string", description, required); }
            public static Prop Int(string name, string description, bool required = false) { return P(name, "integer", description, required); }
            public static Prop Num(string name, string description, bool required = false) { return P(name, "number", description, required); }
            public static Prop Bool(string name, string description, bool required = false) { return P(name, "boolean", description, required); }
            public static Prop StrArray(string name, string description, bool required = false) { return P(name, "array", description, required); }
            public static Prop ObjProp(string name, string description, bool required = false) { return P(name, "object", description, required); }

            public static Prop NumArray(string name, string description, bool required = false)
            {
                Prop p = P(name, "array", description, required);
                p.Items = "number";
                return p;
            }

            public static Prop ObjArray(string name, string description, bool required = false)
            {
                Prop p = P(name, "array", description, required);
                p.Items = "object";
                return p;
            }

            /// <summary>Required full path of a document in an allowlisted write folder (may be created earlier in the same batch).</summary>
            public static Prop Target(string kind)
            {
                return Str("document", "Full path of the " + kind + " (in an allowlisted write folder; may be created earlier in the same batch).", required: true);
            }

            public static Prop Document
            {
                get { return Str("document", "Full path, file name, or display name of a document loaded in Inventor. Omit for the active document."); }
            }

            public static Prop Occurrence
            {
                get { return Str("occurrence", "Top-level occurrence name in 'document', e.g. 'Rail:2'.", required: true); }
            }

            public static Prop DryRun
            {
                get { return Bool("dryRun", "true: return the planned change and change nothing (no approval dialog). Default false."); }
            }

            private static Prop P(string name, string type, string description, bool required)
            {
                return new Prop { Name = name, Type = type, Description = description, Required = required };
            }

            public static JsonObject Obj(params Prop[] props)
            {
                var properties = new JsonObject();
                var required = new JsonArray();
                foreach (Prop p in props)
                {
                    var prop = new JsonObject { ["type"] = p.Type, ["description"] = p.Description };
                    if (p.Type == "array")
                        prop["items"] = new JsonObject { ["type"] = p.Items ?? "string" };
                    properties[p.Name] = prop;
                    if (p.Required)
                        required.Add(p.Name);
                }

                var schema = new JsonObject { ["type"] = "object", ["properties"] = properties };
                if (required.Count > 0)
                    schema["required"] = required;
                schema["additionalProperties"] = false;
                return schema;
            }
        }
    }
}

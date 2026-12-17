// General modelling tools (documents, sketches, part features, parameters/iProperties,
// assemblies, export, undo) and the extra read tools. Implemented in the add-in by
// Tools\CreateTools.cs, Tools\OpPlanners.cs, Tools\InventorModelBackend.cs and Tools\ReadTools2.cs.
// Every length is in cm (Inventor database units) and every angle in degrees unless a field takes
// an Inventor expression with units (e.g. '25 mm', '90 deg').
#nullable disable
using System.Collections.Generic;

namespace InventorAssemblyGen.Core.Mcp.Bridge
{
    /// <summary>Lists shared by the catalog and the add-in (own class: static init order across partial files is not defined).</summary>
    public static class GeneralTools
    {
        /// <summary>Tools that batch_apply accepts (everything that changes or exports, except batch_apply and undo).</summary>
        public static readonly string[] BatchableTools =
        {
            "create_document", "open_document", "save_document_as", "close_document",
            "create_sketch", "add_sketch_entities", "add_sketch_constraints", "add_sketch_dimensions",
            "extrude", "revolve", "hole", "fillet", "chamfer", "create_work_plane",
            "set_user_parameters", "set_iproperties",
            "add_occurrence", "add_constraint", "replace_occurrence_definition", "set_occurrence_visibility",
            "suppress_occurrence", "unsuppress_occurrence", "set_parameter", "save_document",
            "place_content_center_part", "insert_fastener", "add_bolted_connection", "convert_to_weldment", "add_fillet_weld", "add_welding_symbol", "add_frame_member", "frame_end_cut", "add_pipe_run", "add_parallel_key", "create_shaft", "create_spring", "create_spur_gear", "add_spline", "create_cam", "create_belt_drive", "add_o_ring", "create_bevel_gear", "create_worm_drive", "create_cylindrical_cam",
            "sheet_metal_convert", "sheet_metal_face", "sheet_metal_contour_flange", "sheet_metal_flange", "sheet_metal_cut", "sheet_metal_corner_round", "sheet_metal_flat_pattern",
            "create_drawing", "export_model", "export_drawing"
        };

        /// <summary>
        /// Library generator add-ins that list_library_generators reports. Only Content Center has a
        /// public automation API in Inventor 2027 (checked: the Design Accelerator, Frame Generator,
        /// Tube &amp; Pipe and Cable &amp; Harness type libraries expose only their add-in server class).
        /// </summary>
        public static readonly string[][] LibraryAddIns =
        {
            new[] { "Content Center", "{3D88D7B5-6DD8-4205-A2B5-2B51F7BF74A7}", "place_content_center_part, list_content_center, list_content_libraries, configure_content_library, publish_to_content_center" },
            new[] { "Design Accelerator (Fasten, Power Transmission, Spring)", "{BB8FE430-83BF-418D-8DF9-9B323D3DB9B9}", "none: no public API" },
            new[] { "Frame Generator", "{AC211AE0-A7A5-4589-916D-81C529DA6D17}", "none: no public API" },
            new[] { "Frame Analysis", "{4E7C0152-6140-419F-B677-0466F03F013D}", "none: no public API" },
            new[] { "Tube & Pipe", "{4D39D5F1-0985-4783-AA5A-FC16C288418C}", "none: no public API" },
            new[] { "Cable & Harness", "{C6107C9D-C53F-4323-8768-F65F857F9F5A}", "none: no public API" },
            new[] { "Inventor Electrical", "{97c860a7-e4b3-4125-871a-d3ea63d4fe8d}", "none: no public API" },
            new[] { "Tolerance Analysis", "{96CEC276-BBD5-4B1B-9666-9AD7ABC45E3F}", "none: no public API" },
        };
    }

    public static partial class BridgeToolCatalog
    {
        private const string GateHelp =
            " With dryRun=true it validates and returns the plan and changes nothing. Otherwise the user approves it in a dialog inside Inventor " +
            "(denied by default, auto-denied after 120 s); modelling runs in one Inventor transaction, and the call is written to the audit log.";

        private const string BatchHelp = " Allowed inside batch_apply.";

        private const string SketchRefHelp =
            " Entity references: an id given in add_sketch_entities ('L1'), a point of it ('L1.start', 'L1.end', 'C1.center'), " +
            "or kind:index in the sketch, 1-based ('line:3', 'circle:1', 'arc:2', 'point:4').";

        private static List<BridgeToolDefinition> GeneralDefinitions()
        {
            string allow = CreatePaths.Allowlist;
            return new List<BridgeToolDefinition>
            {
                // ---------------------------------------------------------------- reads
                Read("list_sketches",
                    "Lists the sketches of a part: name, plane, entity counts (lines, circles, arcs, points), constraint and dimension counts, consumed/shared.",
                    S.Obj(S.Document)),

                Read("list_work_planes",
                    "Lists the work planes (origin planes first), work axes and work points of a part or assembly: name, visible, origin/construction.",
                    S.Obj(S.Document)),

                Read("get_sketch_geometry",
                    "Geometry of one sketch in sketch coordinates (cm): lines, circles, arcs and points with their kind:index references, constraints and dimensions." + PageHelp,
                    S.Obj(S.Document, S.Str("sketch", "Sketch name.", required: true),
                          S.Int("offset", "First item, 0-based."), S.Int("limit", "Items per page, 1-200."))),

                Read("get_iproperties",
                    "iProperties of a document: part number, description, revision, title, author, material, and all custom (user defined) properties.",
                    S.Obj(S.Document)),

                Read("list_constraints",
                    "Assembly constraints of an assembly (name, type, health, suppressed, the two occurrences), or with 'sketch' the geometric and dimension constraints of a part sketch." + PageHelp,
                    S.Obj(S.Document, S.Str("sketch", "Sketch name in a part; omit for assembly constraints."),
                          S.Int("offset", "First item, 0-based."), S.Int("limit", "Items per page, 1-200."))),

                Read("list_library_generators",
                    "Reports the library generator add-ins of this Inventor session (Content Center, Design Accelerator, Frame Generator, Frame Analysis, Tube & Pipe, Cable & Harness, Electrical, Tolerance Analysis): installed, activated, and which bridge tool (if any) drives it. " +
                    "Only Content Center has a public API; the others are listed so their absence from the tools is explicit. Changes nothing (never activates an add-in).",
                    S.Obj()),

                Read("list_content_center",
                    "Browses the Content Center library: with no arguments the top categories; with 'category_path' its sub-categories and families; with 'family' as well, that family's columns and rows (filtered by 'filter' {column: value}, exact match on display heading or internal name)." + PageHelp,
                    S.Obj(S.StrArray("category_path", "Category names from the top, e.g. [\"Fasteners\",\"Bolts\",\"Hex Head\"]."),
                          S.Str("family", "Family display name, e.g. 'ISO 4017'."),
                          S.ObjProp("filter", "{column: value} row filter (text, exact, case-insensitive)."),
                          S.Int("offset", "First row, 0-based."), S.Int("limit", "Rows per page, 1-200."))),

                Read("weld_report",
                    "Weld report of an assembly: every fillet weld made by add_fillet_weld (member, leg, throat = 0.707 x leg, length, volume, deposited mass, material) with totals, " +
                    "plus the weld beads and cosmetic welds Inventor holds when the assembly is a weldment.",
                    S.Obj(S.Document)),

                // ---------------------------------------------------------------- documents
                Write("create_document",
                    "Creates a new part (.ipt) or assembly (.iam) at 'path'. An existing file is refused unless overwrite=true (the old file is moved to a _replaced folder next to it), and never while that file is open." +
                    allow + BatchHelp + GateHelp,
                    S.Obj(S.Str("type", "'part' or 'assembly'.", required: true),
                          S.Str("path", "Full path of the new .ipt/.iam.", required: true),
                          S.Bool("overwrite", "Replace an existing file (default false)."),
                          S.Bool("visible", "Open the new document in a window (default true)."),
                          S.DryRun)),

                Write("open_document",
                    "Opens an existing .ipt/.iam/.idw/.dwg. Kind Write: it changes the Inventor session, so it is approved and audited; it does not change the file. A document already loaded is reused." +
                    allow + BatchHelp + GateHelp,
                    S.Obj(S.Str("path", "Full path of the file to open.", required: true),
                          S.Bool("visible", "Open in a window (default true)."),
                          S.DryRun)),

                Write("save_document_as",
                    "Saves a loaded document under a new path (.ipt/.iam matching its type). copy=false: the document becomes the new file (Save As); copy=true: writes a copy and the document keeps its file." +
                    allow + BatchHelp + GateHelp,
                    S.Obj(S.Str("document", "Full path of the loaded document (or one created earlier in the same batch).", required: true),
                          S.Str("path", "Full path of the new file.", required: true),
                          S.Bool("copy", "Save a copy (default false)."),
                          S.Bool("overwrite", "Replace an existing file (default false)."),
                          S.DryRun)),

                Write("close_document",
                    "Closes a document in an allowlisted folder. A document with unsaved changes is refused unless save=true or discard_changes=true." +
                    allow + BatchHelp + GateHelp,
                    S.Obj(S.Str("document", "Full path of the loaded document.", required: true),
                          S.Bool("save", "Save before closing (default false)."),
                          S.Bool("discard_changes", "Close without saving unsaved changes (default false)."),
                          S.DryRun)),

                // ---------------------------------------------------------------- sketches
                Write("create_sketch",
                    "Adds an empty 2D sketch to a part on an origin plane ('XY', 'XZ', 'YZ') or on a work plane given by name." + allow + BatchHelp + GateHelp,
                    S.Obj(S.Target("part"),
                          S.Str("name", "Sketch name, unique in the part.", required: true),
                          S.Str("plane", "'XY' (default), 'XZ', 'YZ', or a work plane name.")
                          , S.DryRun)),

                Write("add_sketch_entities",
                    "Adds up to 200 entities to a sketch, coordinates in sketch space (cm). Items: " +
                    "{type:'line', start:[x,y], end:[x,y]}, {type:'circle', center:[x,y], radius:r}, " +
                    "{type:'arc', center:[x,y], start:[x,y], end:[x,y], ccw:true} or {type:'arc', start, mid, end}, " +
                    "{type:'rectangle', corner1:[x,y], corner2:[x,y]}, {type:'polyline', points:[[x,y],...], closed:false}, " +
                    "{type:'point', at:[x,y], hole_center:false}. Optional on every item: 'id' (for later references) and 'construction'." + allow + BatchHelp + GateHelp,
                    S.Obj(S.Target("part"),
                          S.Str("sketch", "Sketch name.", required: true),
                          S.ObjArray("entities", "Entities to add (1-200).", required: true),
                          S.DryRun)),

                Write("add_sketch_constraints",
                    "Adds up to 200 geometric constraints: {type, a, b}. Types: horizontal (a), vertical (a), fixed (a), coincident (a point, b entity), " +
                    "parallel, perpendicular, tangent, equal (a, b)." + SketchRefHelp + " If Inventor rejects a constraint the call fails and is rolled back." + allow + BatchHelp + GateHelp,
                    S.Obj(S.Target("part"),
                          S.Str("sketch", "Sketch name.", required: true),
                          S.ObjArray("constraints", "Constraints to add (1-200).", required: true),
                          S.DryRun)),

                Write("add_sketch_dimensions",
                    "Adds up to 200 dimensions: {type:'distance', a:point, b:point, orientation:'aligned'|'horizontal'|'vertical'}, {type:'radius'|'diameter', a:circle/arc}, " +
                    "{type:'angle', a:line, b:line}. Optional 'value' (expression with units, e.g. '25 mm', '30 deg') drives the dimension; 'text_at' [x,y] places the text; 'driven':true makes it a reference dimension." +
                    SketchRefHelp + " If Inventor rejects a dimension (e.g. over-constrained) the call fails and is rolled back." + allow + BatchHelp + GateHelp,
                    S.Obj(S.Target("part"),
                          S.Str("sketch", "Sketch name.", required: true),
                          S.ObjArray("dimensions", "Dimensions to add (1-200).", required: true),
                          S.DryRun)),

                // ---------------------------------------------------------------- part features
                Write("extrude",
                    "Extrudes all closed profiles of a sketch (PartFeatureExtentDirectionEnum kPositive=20993, kNegative=20994, kSymmetric=20995; PartFeatureOperationEnum kJoin=20481, kCut=20482, kIntersect=20483, kNewBody=20485)." +
                    allow + BatchHelp + GateHelp,
                    S.Obj(S.Target("part"),
                          S.Str("sketch", "Sketch with the profile.", required: true),
                          S.Str("name", "Feature name (optional, unique in the part)."),
                          S.Num("distance_cm", "Distance in cm (> 0); total distance for 'symmetric'.", required: true),
                          S.Str("direction", "'positive' (default), 'negative' or 'symmetric'."),
                          S.Str("operation", "'new_body' (default), 'join', 'cut' or 'intersect'."),
                          S.Num("taper_deg", "Taper angle in degrees (default 0)."),
                          S.DryRun)),

                Write("revolve",
                    "Revolves all closed profiles of a sketch about an axis: a line of that sketch (reference such as 'L1' or 'line:2') or the part's 'X', 'Y', 'Z' axis or a work axis name. " +
                    "angle_deg omitted or 360: full revolve." + allow + BatchHelp + GateHelp,
                    S.Obj(S.Target("part"),
                          S.Str("sketch", "Sketch with the profile.", required: true),
                          S.Str("axis", "Axis reference.", required: true),
                          S.Str("name", "Feature name (optional)."),
                          S.Num("angle_deg", "Angle in degrees (0 < a <= 360)."),
                          S.Str("direction", "'positive' (default), 'negative' or 'symmetric' (partial revolve only)."),
                          S.Str("operation", "'new_body' (default), 'join', 'cut' or 'intersect'."),
                          S.DryRun)),

                Write("hole",
                    "Simple drilled hole(s) at sketch points (centers: point references; default: every hole-center point of the sketch), by depth or through all." +
                    allow + BatchHelp + GateHelp,
                    S.Obj(S.Target("part"),
                          S.Str("sketch", "Sketch with the center points.", required: true),
                          S.StrArray("centers", "Point references; omit for all hole-center points."),
                          S.Str("name", "Feature name (optional)."),
                          S.Num("diameter_cm", "Hole diameter in cm.", required: true),
                          S.Num("depth_cm", "Depth in cm; omit with through_all=true."),
                          S.Bool("through_all", "Through all (default false)."),
                          S.Str("direction", "'negative' (default, into the material below the sketch plane), 'positive' or 'symmetric'."),
                          S.DryRun)),

                Write("fillet",
                    "Constant-radius fillet on edges chosen by 'edges': {box_cm:[xmin,ymin,zmin,xmax,ymax,zmax]} (edges whose sampled points all lie in the box), " +
                    "{feature:'Extrusion1', faces:'start'|'end'|'side'|'all'} (edges of those faces), or {named_face:'Top'} (iLogic named geometry). " +
                    "Fails when no edge or more than max_edges match." + allow + BatchHelp + GateHelp,
                    S.Obj(S.Target("part"),
                          S.ObjProp("edges", "Edge selector.", required: true),
                          S.Num("radius_cm", "Radius in cm.", required: true),
                          S.Str("name", "Feature name (optional)."),
                          S.Int("max_edges", "Upper bound on matched edges, 1-500 (default 50)."),
                          S.DryRun)),

                Write("chamfer",
                    "Equal-distance chamfer on edges chosen like fillet's 'edges'." + allow + BatchHelp + GateHelp,
                    S.Obj(S.Target("part"),
                          S.ObjProp("edges", "Edge selector.", required: true),
                          S.Num("distance_cm", "Distance in cm.", required: true),
                          S.Str("name", "Feature name (optional)."),
                          S.Int("max_edges", "Upper bound on matched edges, 1-500 (default 50)."),
                          S.DryRun)),

                // ---------------------------------------------------------------- fasteners
                Write("insert_fastener",
                    "Places a Content Center fastener and seats it in a hole with an insert constraint, in one step. kind: hex_bolt (ISO 4017), socket_screw (ISO 4762), nut (ISO 4032), " +
                    "washer (ISO 7089), dowel_pin (ISO 2338 m6), clevis_pin (ISO 2341 A), grooved_pin (ISO 8742), bearing (ISO 15 deep groove, by 'designation'; target = a shaft edge). " +
                    "Bolts and pins need diameter_mm and length_mm; nuts and washers diameter_mm only. The fastener's seating edge is found automatically (under the head, the bore, or a pin end); " +
                    "the target is a circular edge of a part occurrence, chosen by a box in that part's own coordinates (cm), on the face the fastener sits on. " +
                    "flip=true turns it the other way; offset_mm lifts it off the face. The part file goes to '<assembly folder>\\Fasteners\\' and is reused for the same size. " +
                    "category_path/family/row override the preset (see list_content_center). Any other Content Center fastener or shaft part (all bolt, nut, washer, pin and rivet families; bearings, circlips, collars, lock nuts, seals, thrust washers; sheet metal hardware such as PEM self-clinching nuts, studs and standoffs under category_path ['Sheet Metal', 'Nuts'|'Studs'|'Standoffs'], which seat by their body on the sheet with the shank in the hole): omit kind (or kind 'any') and give category_path, family and row; 'seat' picks the edge (head, bore or end; default from the category)." + allow + BatchHelp + GateHelp,
                    S.Obj(S.Str("assembly", "Full path of the assembly.", required: true),
                          S.Str("kind", "hex_bolt, socket_screw, nut, washer, dowel_pin, clevis_pin, grooved_pin, bearing, or any (default: category_path/family/row)."),
                          S.Str("seat", "Seating edge: head, bore or end (overrides the default)."),
                          S.Num("diameter_mm", "Nominal diameter, e.g. 8 for M8."),
                          S.Num("length_mm", "Nominal length (bolts and pins)."),
                          S.Str("designation", "Bearing designation, e.g. '6204'."),
                          S.Str("name", "Occurrence name, unique at the top level.", required: true),
                          S.Str("target_occurrence", "Occurrence that has the hole (or shaft).", required: true),
                          S.NumArray("target_edge_box_cm", "[xmin,ymin,zmin,xmax,ymax,zmax] around the hole's circular edge, in the target part's coordinates (cm).", required: true),
                          S.Bool("flip", "Seat it the other way round (default false)."),
                          S.Num("offset_mm", "Distance between the seating faces (default 0)."),
                          S.StrArray("category_path", "Override: Content Center category path."),
                          S.Str("family", "Override: family display name."),
                          S.ObjProp("row", "Override: {column: value} selecting one row."),
                          S.Str("file", "Override: full path of the part file."),
                          S.DryRun)),

                Write("add_bolted_connection",
                    "Bolts two parts together through a hole: a hex bolt (ISO 4017) or socket screw (ISO 4762), ISO 7089 washers under the head and nut, and an ISO 4032 nut, each placed from Content Center " +
                    "and inserted on the hole edges. Without length_mm the bolt length is the shortest standard length that covers the grip (measured between the two hole edges), the washers, the nut and two thread pitches. " +
                    "Occurrences are named '<name>_bolt', '<name>_washer_top', '<name>_washer_bottom', '<name>_nut'. Metric coarse sizes M3 to M30." + allow + BatchHelp + GateHelp,
                    S.Obj(S.Str("assembly", "Full path of the assembly.", required: true),
                          S.Num("diameter_mm", "Thread size, e.g. 8 for M8.", required: true),
                          S.Str("bolt", "'hex' (default) or 'socket'."),
                          S.Num("length_mm", "Bolt length; default from the grip."),
                          S.Bool("washers", "Add washers (default true)."),
                          S.Bool("nut", "Add a nut (default true; false when the bottom part is tapped)."),
                          S.Str("name", "Name prefix for the occurrences.", required: true),
                          S.Str("top_occurrence", "Part the bolt head sits on.", required: true),
                          S.NumArray("top_edge_box_cm", "Box around the hole edge on that part's outer face (its own coordinates, cm).", required: true),
                          S.Str("bottom_occurrence", "Part the nut sits on (may be the same part).", required: true),
                          S.NumArray("bottom_edge_box_cm", "Box around the hole edge on the far outer face (its own coordinates, cm).", required: true),
                          S.DryRun)),

                // ---------------------------------------------------------------- weldments
                Write("convert_to_weldment",
                    "Makes an assembly a weldment (Inventor's Convert to Weldment; no change when it already is) and sets the weld bead material (default 'Steel, Mild, Welded', from the active material library). " +
                    "Only undo reverses it: Inventor has no way back from a weldment to a plain assembly." + allow + BatchHelp + GateHelp,
                    S.Obj(S.Str("assembly", "Full path of the assembly.", required: true),
                          S.Str("weld_material", "Weld bead material display name."),
                          S.DryRun)),

                Write("add_fillet_weld",
                    "Adds real equal-leg fillet welds (weld beads in the weldment's Welds group, as Inventor's own Fillet Weld command makes them) where a member meets another part. " +
                    "The assembly must be a weldment (convert_to_weldment) and open in a window. Joints are found from contact (or a fit-up gap up to gap_mm): one weld per member side face and other part, " +
                    "with face set 1 = that side face of the member and face set 2 = the other part's faces it meets; so a plate welded on both sides gives two welds (a double fillet). " +
                    "Existing weld beads are never used as faces. Without edge_box_cm every joint of the member is welded; with it only the joint edges in that box (member part's own coordinates, cm). " +
                    "Optional: intermittent welds (length + pitch or gap; staggered shifts every second side by half a pitch), start/end offsets, a model welding symbol, the weld bead material. " +
                    "No part is added, nothing is grounded and no file or folder is written. " +
                    "The call fills Inventor's dialog and returns; Inventor finishes the welds a moment later, so confirm with weld_report: lastAddFilletWeld lists each weld made and, for each one Inventor refused, its error text (the error box is closed for you). " +
                    "Several add_fillet_weld calls on the same weldment (one after another, or in one batch_apply) are queued and made in order. " +
                    "It runs Inventor's command, so it cannot run inside a batch's global transaction (use transaction='none') and Undo is Inventor's own Ctrl+Z." + allow + BatchHelp + GateHelp,
                    S.Obj(S.Str("assembly", "Full path of the weldment assembly.", required: true),
                          S.Str("occurrence", "The welded member (a part occurrence at the top level).", required: true),
                          S.NumArray("edge_box_cm", "Optional [xmin,ymin,zmin,xmax,ymax,zmax] around the joint edge(s), in the member part's coordinates (cm). Default: every joint of the member."),
                          S.Num("leg_mm", "Leg size z (default 5; 1 to 50). Throat a = 0.707 x leg."),
                          S.Num("throat_mm", "Throat a instead of leg_mm (ISO 2553 'a3' = 3); leg = a x 1.414."),
                          S.Str("name", "Name of the weld in the Welds group (with several welds: name-1, name-2, ...). Default: Inventor's 'Fillet Weld N'."),
                          S.Int("max_edges", "Most joint edges to use (default 50)."),
                          S.Num("gap_mm", "Accepted fit-up gap between the member and the other part (default 0.1, up to 3)."),
                          S.Num("intermittent_length_mm", "Intermittent weld: segment length l."),
                          S.Num("intermittent_pitch_mm", "Intermittent weld: pitch (centre to centre of segments)."),
                          S.Num("intermittent_gap_mm", "Intermittent weld: gap e between segments, instead of the pitch (pitch = l + e)."),
                          S.Bool("staggered", "Intermittent on both sides, staggered: every second side starts half a pitch later."),
                          S.Num("start_offset_mm", "Leave this much unwelded at the start of each weld."),
                          S.Num("end_offset_mm", "Leave this much unwelded at the end of each weld."),
                          S.Bool("welding_symbol", "Also create Inventor's model welding symbol for each weld (the dialog's 'Create Welding Symbol')."),
                          S.Bool("faces_only", "Only find the joints and list the faces of each face set (owner, point, normal, plane); run no Inventor command."),
                          S.Bool("include_ends", "Also weld short joints (shorter than 3 x leg, e.g. plate ends and chamfers). Default false: they are skipped and listed."),
                          S.Str("weld_material", "Set the weldment's weld bead material first (e.g. 'Steel, Mild, Welded'); a warning is returned when it does not match the member's material."),
                          S.Str("contour", "Only 'flat' (default) for now."),
                          S.DryRun)),

                Write("add_welding_symbol",
                    "Adds model welding symbols (Inventor's 3D annotation, in the weldment's Welding Symbols) to weld beads that already exist, by bead name (see weld_report), so the beads need not be remade. " +
                    "One symbol per entry of beads: 'A' puts the values on the arrow side only; 'A|B' makes one symbol for a weld on both sides (A = arrow side, B = other side), e.g. the two beads of a double or staggered fillet. " +
                    "Example ISO 2553 'a3 n x 50 (50)', staggered, tail 'ISO 5817-C': prefix 'a', size '3', number 'n', length '50', spacing '50', stagger 'iso', tail_note 'ISO 5817-C'. " +
                    "The symbol is drawn in the plane of the member face the bead sits on (else the bead's flat face), with its leader on the bead. Fillet welds only. " +
                    "Nothing else changes; Undo is Ctrl+Z or delete the symbol in the browser." + allow + BatchHelp + GateHelp,
                    S.Obj(S.Str("assembly", "Full path of the weldment assembly (open in a window).", required: true),
                          S.StrArray("beads", "Weld bead names, one entry per symbol: 'A' (one side) or 'A|B' (both sides, A = arrow side).", required: true),
                          S.Str("size", "Size or throat value, e.g. '3' (with prefix 'a' = a3)."),
                          S.Num("throat_mm", "Instead of size: the throat a as a number."),
                          S.Str("prefix", "Text before the size: 'a' (throat, default) or 'z' (leg)."),
                          S.Str("number", "Number of segments of an intermittent weld, e.g. 'n' or '6'."),
                          S.Str("length", "Segment length l of an intermittent weld (or the weld length), e.g. '50'."),
                          S.Str("spacing", "Gap e between segments, shown in brackets, e.g. '50' -> (50)."),
                          S.Str("stagger", "For 'A|B' symbols: 'iso' (ISO staggered Z), 'ansi', 'mirror' or 'none' (default)."),
                          S.Str("identification_line", "ISO identification (dashed) line: 'below' (default), 'above' or 'none'."),
                          S.Str("tail_note", "Text in the tail, e.g. 'ISO 5817-C' or a process number."),
                          S.Bool("all_around", "Weld all around circle."),
                          S.Bool("field_weld", "Field (site) weld flag."),
                          S.DryRun)),

                // ---------------------------------------------------------------- frames
                Write("add_frame_member",
                    "Adds a frame member: a Content Center Structural Shapes profile (any family and size) cut to the exact length from start_cm to end_cm (assembly coordinates, cm, along the member's centre line). " +
                    "category is the Structural Shapes sub-category (Angles, Channels, I-Beams, Other, Round Bars, Round Tubes, Square/Rectangular Tubes, Square/Rectangular/Hex Bars, Tees, Zees); " +
                    "family and row pick the size (see list_content_center, e.g. family 'DIN EN 10219-2 (Rectangular Hollow Section - Cold Formed)', row {\"Designation\": \"40 x 20 x 2\"}). " +
                    "The profile's height runs along world Z (world Y for a vertical member); rotation_deg turns it about the member axis. extend_start_mm/extend_end_mm lengthen it past the points. " +
                    "Each member is its own part in '<assembly folder>\\Frame\\<name>.ipt', placed grounded. Join members with frame_end_cut." + allow + BatchHelp + GateHelp,
                    S.Obj(S.Str("assembly", "Full path of the assembly.", required: true),
                          S.Str("name", "Occurrence and file name, unique at the top level.", required: true),
                          S.Str("category", "Structural Shapes sub-category.", required: true),
                          S.Str("family", "Family display name.", required: true),
                          S.ObjProp("row", "{column: value} picking exactly one size row.", required: true),
                          S.NumArray("start_cm", "[x,y,z] start of the centre line (cm).", required: true),
                          S.NumArray("end_cm", "[x,y,z] end of the centre line (cm).", required: true),
                          S.Num("rotation_deg", "Turn of the profile about the member axis (default 0)."),
                          S.Num("extend_start_mm", "Extra length before start_cm (default 0)."),
                          S.Num("extend_end_mm", "Extra length after end_cm (default 0)."),
                          S.Str("file", "Override: full path of the member part."),
                          S.Bool("overwrite", "Replace an existing member file (default false)."),
                          S.DryRun)),

                Write("frame_end_cut",
                    "Joins two frame members (from add_frame_member) where their centre lines meet. mode 'mitre' (default): lengthens both past the joint as needed and cuts both on the bisecting plane, for corners at any angle from 10 to 170 degrees. " +
                    "mode 'trim': cuts 'occurrence' flush against the near side face of 'other_occurrence' (a butt joint; it is lengthened first if it stops short). " +
                    "The cut is made in the member's part, so save the member parts with save_document afterwards." + allow + BatchHelp + GateHelp,
                    S.Obj(S.Str("assembly", "Full path of the assembly.", required: true),
                          S.Str("occurrence", "The member to cut (with mitre, both are cut).", required: true),
                          S.Str("other_occurrence", "The member it meets.", required: true),
                          S.Str("mode", "'mitre' (default) or 'trim'."),
                          S.DryRun)),

                // ---------------------------------------------------------------- pipes
                Write("add_pipe_run",
                    "Lays a pipe run along points_cm (assembly coordinates, cm, the pipe centre line): a Content Center pipe cut to length on every leg and an elbow at every corner, placed grounded. " +
                    "pipe and elbow are {family, row, category?} from Content Center Tube & Pipe (see list_content_center; pipe category defaults to 'Pipes' under Conduits, elbow to 'Elbows' under Fittings; 'Tubes', 'Hoses' or a full 'A/B/C' path also work). " +
                    "Elbows snap by their own connection points, so pipe lengths are corrected for each elbow and pipes go into sockets up to the stop. Every corner must turn by the elbow's angle (e.g. 90 or 45). " +
                    "Parts go to '<assembly folder>\\Pipe\\<name>\\' (<name>-P1.ipt..., one shared <name>-elbow.ipt); occurrences are <name>-P1..., <name>-E1...." + allow + BatchHelp + GateHelp,
                    S.Obj(S.Str("assembly", "Full path of the assembly.", required: true),
                          S.Str("name", "Run name: prefix of the occurrences and part files.", required: true),
                          S.StrArray("points_cm", "Array of 2 to 40 points [x,y,z] in cm along the centre line.", required: true),
                          S.ObjProp("pipe", "{family, row: {column: value}, category?} of the pipe.", required: true),
                          S.ObjProp("elbow", "{family, row: {column: value}, category?} of the elbow; required when the run has corners."),
                          S.ObjArray("tees", "Optional tees: [{\"at\": index of an inner point where the run goes straight on, \"branch\": [x,y,z] direction of the side outlet}]. The result gives each outlet's point and direction to continue the branch with another add_pipe_run."),
                          S.ObjProp("tee", "{family, row: {column: value}, category? (default 'Tees')} of the tee; required with 'tees'."),
                          S.ObjProp("start_fitting", "Optional {family, row, category? (default 'Flanges'; e.g. 'Caps', 'Couplings'), connection? (1 or 2: which connection faces the pipe, default 1)} placed at the first point, where it meets the pipe."),
                          S.ObjProp("end_fitting", "Optional fitting at the last point, same form as start_fitting."),
                          S.Bool("overwrite", "Replace existing part files of this run (default false)."),
                          S.DryRun)),

                // ---------------------------------------------------------------- keys
                Write("add_parallel_key",
                    "Adds a DIN 6885-1 parallel key: cuts the keyway into the shaft (form A rounded ends or form B square, depth t1) and, with hub_occurrence, right through the hub bore (depth t2), " +
                    "then places the Content Center key (Shaft Parts > Keys > Keys - Machine) grounded in it. The key size b x h, t1 and t2 follow from shaft_diameter_mm. " +
                    "The shaft axis is given in assembly coordinates (cm): axis_point_cm on the axis and axis_dir along it; start_cm is where the keyway starts, measured from axis_point_cm along axis_dir; " +
                    "toward is the side the key sits on (default world +Z, or +Y for a vertical shaft). The shaft and hub parts must be in an allowlisted folder; save them afterwards." + allow + BatchHelp + GateHelp,
                    S.Obj(S.Str("assembly", "Full path of the assembly.", required: true),
                          S.Str("name", "Occurrence name of the key.", required: true),
                          S.Str("shaft_occurrence", "The shaft.", required: true),
                          S.Str("hub_occurrence", "Optional hub (gear, pulley, coupling) on the shaft; its keyway goes right through it."),
                          S.Num("shaft_diameter_mm", "Shaft diameter at the key (over 6 up to 170).", required: true),
                          S.NumArray("axis_point_cm", "[x,y,z] a point on the shaft axis (assembly cm).", required: true),
                          S.NumArray("axis_dir", "[x,y,z] direction of the shaft axis.", required: true),
                          S.Num("start_cm", "Where the keyway starts, along axis_dir from axis_point_cm.", required: true),
                          S.Num("length_mm", "Key length, a standard length of the family (e.g. 20, 25, 28, 32, 36, 40, 45, 50).", required: true),
                          S.NumArray("toward", "[x,y,z] side of the shaft the key sits on."),
                          S.Str("form", "'A' rounded ends (default) or 'B' square ends."),
                          S.Str("family", "Override: Content Center key family (default 'DIN 6885-1 A' or 'B')."),
                          S.DryRun)),

                // ---------------------------------------------------------------- shafts
                Write("create_shaft",
                    "Creates a stepped shaft as a new part (the Design Accelerator shaft generator has no public API): sections from the start, each {diameter_mm, length_mm}, " +
                    "45-degree chamfers on both ends and optional retaining-ring grooves {at_mm from the shaft start, width_mm, diameter_mm = groove bottom, e.g. DIN 471 m and d2}. " +
                    "The shaft axis is part X from 0. With assembly it is saved as <assembly folder>\\Shafts\\<name>.ipt and placed grounded with its start at axis_point_cm and its axis along axis_dir; " +
                    "add keyways afterwards with add_parallel_key. Returns length, volume and mass." + allow + BatchHelp + GateHelp,
                    S.Obj(S.Str("name", "Shaft name (occurrence and default file name).", required: true),
                          S.ObjArray("sections", "Shaft sections from the start: [{diameter_mm, length_mm}] (1-30).", required: true),
                          S.Num("chamfer_mm", "End chamfer, 45 degrees (default 1; 0 for none)."),
                          S.ObjArray("grooves", "Retaining-ring grooves: [{at_mm, width_mm, diameter_mm}]."),
                          S.Str("material", "Material name from the Inventor material library (e.g. 'Steel')."),
                          S.Str("file", "Full path of the new .ipt (needed without assembly)."),
                          S.Str("assembly", "Optional assembly to place the shaft in."),
                          S.NumArray("axis_point_cm", "[x,y,z] where the shaft start sits in the assembly (default origin)."),
                          S.NumArray("axis_dir", "[x,y,z] shaft axis direction in the assembly (default [1,0,0])."),
                          S.Bool("overwrite", "Replace an existing file (the old one goes to _replaced\\)."),
                          S.DryRun)),

                Write("create_spring",
                    "Creates a spring as a new part (the Design Accelerator spring generators have no public API) and returns its spring numbers with the formulas used. " +
                    "kind compression (ends closed_ground, closed or open; EN 13906-1), extension (close wound with simplified half loops), torsion (tangent legs; EN 13906-3) " +
                    "or belleville (disc spring, Almen-Laszlo forces at 25/50/75/100% of h0). The spring axis is part Z from 0. " +
                    "With assembly it is saved as <assembly folder>\\Springs\\<name>.ipt and placed grounded at axis_point_cm along axis_dir." + allow + BatchHelp + GateHelp,
                    S.Obj(S.Str("name", "Spring name (occurrence and default file name).", required: true),
                          S.Str("kind", "'compression' (default), 'extension', 'torsion' or 'belleville'."),
                          S.Num("wire_d_mm", "Wire diameter d (coil springs)."),
                          S.Num("mean_d_mm", "Mean coil diameter D (coil springs)."),
                          S.Num("active_coils", "Active coils n (coil springs)."),
                          S.Num("free_length_mm", "Free length L0 (compression)."),
                          S.Str("ends", "Compression ends: 'closed_ground' (default), 'closed' or 'open'."),
                          S.Num("leg_length_mm", "Torsion leg length (default D)."),
                          S.Bool("left_hand", "Left-hand coil (default right-hand)."),
                          S.Num("working_force_n", "Optional working force: deflection and stress (compression, extension)."),
                          S.Num("working_torque_nmm", "Optional working torque: angle and stress (torsion)."),
                          S.Num("outer_d_mm", "Belleville outer diameter De."),
                          S.Num("inner_d_mm", "Belleville inner diameter Di."),
                          S.Num("thickness_mm", "Belleville thickness t."),
                          S.Num("free_height_mm", "Belleville free height l0 (t + h0)."),
                          S.Num("shear_modulus_mpa", "G (default 81500, spring steel)."),
                          S.Num("elastic_modulus_mpa", "E (default 206000)."),
                          S.Str("material", "Material name from the Inventor material library."),
                          S.Str("file", "Full path of the new .ipt (needed without assembly)."),
                          S.Str("assembly", "Optional assembly to place the spring in."),
                          S.NumArray("axis_point_cm", "[x,y,z] where the spring start sits in the assembly (default origin)."),
                          S.NumArray("axis_dir", "[x,y,z] spring axis direction in the assembly (default [0,0,1])."),
                          S.Bool("overwrite", "Replace an existing file (the old one goes to _replaced\\)."),
                          S.DryRun)),

                Write("create_spur_gear",
                    "Creates an external involute spur gear as a new part (the Design Accelerator gear generator has no public API): ISO 53 basic rack (addendum m, dedendum 1.25 m), " +
                    "true involute flanks, sharp root corners, optional bore. The gear axis is part Z, the face from z = 0 to face_width_mm, and a tooth gap is centred on +X (turn it with phase_deg). " +
                    "Returns pitch/tip/root/base diameters and tooth thickness; with mate_teeth also the centre distance, ratio, contact ratio and the mate's phase_deg; with torque_nm the tangential and radial forces. " +
                    "With assembly it is saved as <assembly folder>\\Gears\\<name>.ipt and placed grounded at axis_point_cm along axis_dir." + allow + BatchHelp + GateHelp,
                    S.Obj(S.Str("name", "Gear name (occurrence and default file name).", required: true),
                          S.Num("module_mm", "Module m (0.2..50).", required: true),
                          S.Num("teeth", "Number of teeth z (6..400).", required: true),
                          S.Num("face_width_mm", "Face width b.", required: true),
                          S.Num("pressure_angle_deg", "Pressure angle (default 20)."),
                          S.Num("profile_shift", "Profile shift coefficient x (default 0)."),
                          S.Num("bore_mm", "Bore diameter (default none)."),
                          S.Num("phase_deg", "Rotation of the teeth about the gear axis (default 0)."),
                          S.Num("mate_teeth", "Teeth of the mating gear, for centre distance and contact ratio."),
                          S.Num("torque_nm", "Torque on this gear, for the tooth forces."),
                          S.Str("material", "Material name from the Inventor material library."),
                          S.Str("file", "Full path of the new .ipt (needed without assembly)."),
                          S.Str("assembly", "Optional assembly to place the gear in."),
                          S.NumArray("axis_point_cm", "[x,y,z] where the gear face (z = 0) centre sits in the assembly (default origin)."),
                          S.NumArray("axis_dir", "[x,y,z] gear axis direction in the assembly (default [0,0,1])."),
                          S.Bool("overwrite", "Replace an existing file (the old one goes to _replaced\\)."),
                          S.DryRun)),

                Write("add_spline",
                    "Cuts a spline connection (the Design Accelerator spline generators have no public API): kind 'parallel' = ISO 14 straight-sided (series light or medium, picked by inner_d_mm) " +
                    "or 'involute' = DIN 5480 (30 degrees, reference_d_mm and module_mm; teeth and profile shift follow from them). The spaces are cut into the shaft over length_mm from start_cm " +
                    "and, with hub_occurrence, right through the hub; zero clearance, sharp corners, no run-out. The shaft must already have the spline outer diameter there and the hub the spline bore " +
                    "(the result says which). The axis is given in assembly coordinates (cm): axis_point_cm on it and axis_dir along it; start_cm is measured from axis_point_cm along axis_dir. " +
                    "The shaft and hub parts must be in an allowlisted folder; save them afterwards." + allow + BatchHelp + GateHelp,
                    S.Obj(S.Str("assembly", "Full path of the assembly.", required: true),
                          S.Str("shaft_occurrence", "The shaft.", required: true),
                          S.Str("hub_occurrence", "Optional hub on the shaft; its spline goes right through it."),
                          S.Str("kind", "'parallel' (ISO 14, default) or 'involute' (DIN 5480)."),
                          S.Str("series", "ISO 14 series: 'light' (default) or 'medium'."),
                          S.Num("inner_d_mm", "ISO 14 inner diameter d (picks the size, e.g. 23 for 6 x 23 x 26)."),
                          S.Num("reference_d_mm", "DIN 5480 reference diameter dB (e.g. 25)."),
                          S.Num("module_mm", "DIN 5480 module (e.g. 1.25)."),
                          S.Num("teeth", "DIN 5480 teeth (default from dB and m)."),
                          S.NumArray("axis_point_cm", "[x,y,z] a point on the shaft axis (assembly cm).", required: true),
                          S.NumArray("axis_dir", "[x,y,z] direction of the shaft axis.", required: true),
                          S.Num("start_cm", "Where the spline starts, along axis_dir from axis_point_cm.", required: true),
                          S.Num("length_mm", "Spline length on the shaft.", required: true),
                          S.Str("name", "Feature name (default 'Spline')."),
                          S.DryRun)),

                Write("create_cam",
                    "Creates a cam as a new part (the Design Accelerator cam generators have no public API): kind 'disc' (in-line radial follower, base_d_mm = base circle of the cam profile, optional bore) " +
                    "or 'linear' (a plate, base_height_mm under the lowest follower position). The motion is a list of segments {angle_deg (disc) or length_mm (linear), lift_mm (+ rise, - return, 0 dwell), " +
                    "law: cycloidal (default), harmonic, uniform or 345}; disc segments add up to 360 degrees and their lifts to 0. With roller_d_mm the profile is the pitch curve offset by the roller radius. " +
                    "Returns lift range, max pressure angle, min pitch curve radius (undercut check) and velocity/acceleration (per rad, or in m/s with rpm). " +
                    "The cam lies on part XY, extruded along +Z by thickness_mm; with assembly it is saved as <assembly folder>\\Cams\\<name>.ipt and placed grounded at axis_point_cm along axis_dir." + allow + BatchHelp + GateHelp,
                    S.Obj(S.Str("name", "Cam name (occurrence and default file name).", required: true),
                          S.Str("kind", "'disc' (default) or 'linear'."),
                          S.Num("base_d_mm", "Disc: base circle diameter of the cam profile."),
                          S.Num("base_height_mm", "Linear: plate height under the lowest follower position."),
                          S.Num("roller_d_mm", "Roller follower diameter (0 or omitted: knife edge)."),
                          S.Num("thickness_mm", "Cam thickness.", required: true),
                          S.Num("bore_mm", "Disc: bore diameter."),
                          S.ObjArray("segments", "Motion segments [{angle_deg | length_mm, lift_mm, law}].", required: true),
                          S.Num("rpm", "Disc: speed for follower velocity and acceleration."),
                          S.Str("material", "Material name from the Inventor material library."),
                          S.Str("file", "Full path of the new .ipt (needed without assembly)."),
                          S.Str("assembly", "Optional assembly to place the cam in."),
                          S.NumArray("axis_point_cm", "[x,y,z] where the cam origin sits in the assembly (default origin)."),
                          S.NumArray("axis_dir", "[x,y,z] cam axis (part Z) direction in the assembly (default [0,0,1])."),
                          S.Bool("overwrite", "Replace an existing file (the old one goes to _replaced\\)."),
                          S.DryRun)),

                Write("create_belt_drive",
                    "Creates a belt or chain drive as new parts (the Design Accelerator V-belt, synchronous belt and roller chain generators have no public API): " +
                    "kind 'v_belt' (section SPZ, SPA, SPB or SPC; grooved pulleys from driver_d_mm/driven_d_mm datum diameters, 'grooves'), " +
                    "'timing_belt' (HTD 3M, 5M, 8M or 14M; toothed pulleys from driver_teeth/driven_teeth, width_mm) or 'roller_chain' (ISO 606 05B..24B, 08A..16A; sprockets from the teeth). " +
                    "Timing belts are rounded to whole belt teeth and chains to an even number of links, and the centre distance is recomputed to fit; V-belts use center_distance_mm or belt_length_mm. " +
                    "The belt is a simplified band around the pitch line (a chain is its two link-plate bands). Returns pitch diameters, length, teeth/links, exact centre distance, ratio, wrap angle and, with rpm (driver) and power_kw, speed, pull and torque. " +
                    "The driver sits at axis_point_cm, the driven on drive +X at the centre distance, both axes along axis_dir; with assembly the parts go to <assembly folder>\\Drives\\ and are placed grounded, " +
                    "without it give 'folder'." + allow + BatchHelp + GateHelp,
                    S.Obj(S.Str("name", "Drive name (prefix of the occurrence and file names).", required: true),
                          S.Str("kind", "'v_belt', 'timing_belt' or 'roller_chain'.", required: true),
                          S.Str("section", "Belt section or chain size: SPZ/SPA/SPB/SPC, 3M/5M/8M/14M, 05B/06B/08B/10B/12B/16B/20B/24B/08A/10A/12A/16A.", required: true),
                          S.Num("driver_d_mm", "V-belt: driver pulley datum diameter."),
                          S.Num("driven_d_mm", "V-belt: driven pulley datum diameter."),
                          S.Int("driver_teeth", "Timing belt or chain: driver teeth."),
                          S.Int("driven_teeth", "Timing belt or chain: driven teeth."),
                          S.Num("center_distance_mm", "Wanted centre distance (timing belt and chain: adjusted to whole teeth/links)."),
                          S.Num("belt_length_mm", "V-belt: datum length instead of the centre distance."),
                          S.Int("grooves", "V-belt: number of grooves and belts (default 1)."),
                          S.Num("width_mm", "Timing belt width (default by section)."),
                          S.Num("driver_bore_mm", "Driver bore diameter."),
                          S.Num("driven_bore_mm", "Driven bore diameter."),
                          S.Num("rpm", "Driver speed for belt speed and driven speed."),
                          S.Num("power_kw", "Transmitted power for pull and torque (needs rpm)."),
                          S.Str("material", "Pulley/sprocket material from the Inventor material library."),
                          S.Str("folder", "Folder for the new parts (needed without assembly)."),
                          S.Str("assembly", "Optional assembly to place the drive in."),
                          S.NumArray("axis_point_cm", "[x,y,z] of the driver centre in the assembly (default origin)."),
                          S.NumArray("axis_dir", "[x,y,z] wheel axis direction in the assembly (default [0,0,1])."),
                          S.Bool("overwrite", "Replace existing files (old ones go to _replaced\\)."),
                          S.DryRun)),

                Write("add_o_ring",
                    "Sizes an O-ring seal and its groove (ISO 3601-2 proportions, rounded), makes the O-ring as a new torus part and, with 'occurrence', cuts the groove into that part. " +
                    "kind 'piston' (groove in the inner part; sealed_d_mm = the bore it seals in), 'rod' (groove in the bore of 'occurrence'; sealed_d_mm = the rod) or 'face' " +
                    "(axial groove; sealed_d_mm = groove outer diameter; the sealing face is at position_cm with the part on the +axis_dir side); duty 'static' (default) or 'dynamic'. " +
                    "The groove starts at position_cm along axis_dir from axis_point_cm (assembly cm). Returns the ring inner diameter (or uses inner_d_mm), groove depth and width, squeeze, fill and stretch with warnings. " +
                    "The ring is modelled uncompressed (it overlaps the mating part by the squeeze). With assembly it is saved as <assembly folder>\\Seals\\<name>.ipt and placed grounded in the groove." +
                    allow + BatchHelp + GateHelp,
                    S.Obj(S.Str("name", "O-ring name (occurrence and default file name).", required: true),
                          S.Str("kind", "'piston' (default), 'rod' or 'face'."),
                          S.Str("duty", "'static' (default) or 'dynamic' (radial only)."),
                          S.Num("cross_section_mm", "O-ring cross section d2 (ISO 3601: 1.02, 1.6, 1.78, 2, 2.4, 2.62, 3, 3.53, 4, 5.33, 5.7, 6.99 ...).", required: true),
                          S.Num("sealed_d_mm", "Piston: bore diameter; rod: rod diameter; face: groove outer diameter.", required: true),
                          S.Num("inner_d_mm", "O-ring inner diameter d1 (default: chosen for a normal stretch)."),
                          S.Str("occurrence", "Part occurrence to cut the groove into (needs assembly)."),
                          S.Num("position_cm", "Groove start along axis_dir from axis_point_cm (default 0)."),
                          S.Str("material", "O-ring material from the Inventor material library."),
                          S.Str("file", "Full path of the new .ipt (needed without assembly)."),
                          S.Str("assembly", "Optional assembly to cut the groove and place the ring in."),
                          S.NumArray("axis_point_cm", "[x,y,z] point on the seal axis in the assembly (default origin)."),
                          S.NumArray("axis_dir", "[x,y,z] seal axis direction in the assembly (default [0,0,1])."),
                          S.Bool("overwrite", "Replace an existing file (the old one goes to _replaced\\)."),
                          S.DryRun)),

                Write("create_bevel_gear",
                    "Creates a straight bevel gear as a new part (the Design Accelerator bevel gear generator has no public API): Tredgold back-cone involute teeth converging to the cone apex, " +
                    "cone angle from teeth, mate_teeth and shaft_angle_deg (default 90). Returns pitch/tip/root diameters, cone angles, cone distance, virtual teeth, forces with torque_nm, " +
                    "and how to place the mate (axis_dir and phase_deg, same apex). Part Z is the gear axis with the apex at the part origin and the gear below it; " +
                    "with assembly it is saved as <assembly folder>\\Gears\\<name>.ipt and placed grounded with its apex at axis_point_cm along axis_dir." + allow + BatchHelp + GateHelp,
                    S.Obj(S.Str("name", "Gear name (occurrence and default file name).", required: true),
                          S.Num("module_mm", "Module at the heel (outer end).", required: true),
                          S.Int("teeth", "Teeth of this gear.", required: true),
                          S.Int("mate_teeth", "Teeth of the mating gear (sets the cone angle).", required: true),
                          S.Num("shaft_angle_deg", "Angle between the shafts (default 90)."),
                          S.Num("face_width_mm", "Face width along the cone (default Re/3.5)."),
                          S.Num("pressure_angle_deg", "Pressure angle (default 20)."),
                          S.Num("bore_mm", "Bore diameter."),
                          S.Num("phase_deg", "Turns the teeth about the axis (use the mate phase_deg from the other gear)."),
                          S.Num("torque_nm", "Torque on this gear for the tooth forces."),
                          S.Str("material", "Material name from the Inventor material library."),
                          S.Str("file", "Full path of the new .ipt (needed without assembly)."),
                          S.Str("assembly", "Optional assembly to place the gear in."),
                          S.NumArray("axis_point_cm", "[x,y,z] of the cone apex in the assembly (default origin)."),
                          S.NumArray("axis_dir", "[x,y,z] gear axis (part Z, from the gear towards the apex) in the assembly (default [0,0,1])."),
                          S.Bool("overwrite", "Replace an existing file (the old one goes to _replaced\\)."),
                          S.DryRun)),

                Write("create_worm_drive",
                    "Creates a worm and its worm wheel as new parts (the Design Accelerator worm gear generator has no public API): a right-hand ZA worm (straight flanks in the axial section, " +
                    "worm_starts threads) and a throated wheel with involute gaps along the lead angle, meshing at the centre distance. Returns ratio, centre distance, lead angle, diameters, " +
                    "efficiency and self-locking (friction, default 0.05), and with rpm (worm) and torque_nm (worm) the wheel speed, torque and forces. The wheel sits at axis_point_cm with its " +
                    "axis along axis_dir and its mid-plane there; the worm axis runs along the wheel's +Y at the centre distance on the wheel's +X. With assembly both go to <assembly folder>\\Gears\\ " +
                    "and are placed grounded; without it give 'folder'." + allow + BatchHelp + GateHelp,
                    S.Obj(S.Str("name", "Drive name (prefix of the occurrence and file names).", required: true),
                          S.Num("module_mm", "Axial module of the worm (= transverse module of the wheel).", required: true),
                          S.Int("wheel_teeth", "Wheel teeth (18 to 200).", required: true),
                          S.Int("worm_starts", "Worm starts (1 to 6, default 1)."),
                          S.Num("worm_d_mm", "Worm pitch diameter (default 10 modules)."),
                          S.Num("worm_length_mm", "Worm thread length (default (12.5 + 0.09 z2) m)."),
                          S.Num("face_width_mm", "Wheel face width (default 0.75 worm tip diameter)."),
                          S.Num("pressure_angle_deg", "Axial pressure angle (default 20)."),
                          S.Num("worm_bore_mm", "Worm bore diameter."),
                          S.Num("wheel_bore_mm", "Wheel bore diameter."),
                          S.Num("friction", "Friction coefficient for efficiency (default 0.05)."),
                          S.Num("rpm", "Worm speed."),
                          S.Num("torque_nm", "Worm torque (needs rpm)."),
                          S.Str("material", "Worm material from the Inventor material library."),
                          S.Str("wheel_material", "Wheel material (default: material)."),
                          S.Str("folder", "Folder for the new parts (needed without assembly)."),
                          S.Str("assembly", "Optional assembly to place the drive in."),
                          S.NumArray("axis_point_cm", "[x,y,z] wheel centre (mid-plane) in the assembly (default origin)."),
                          S.NumArray("axis_dir", "[x,y,z] wheel axis direction in the assembly (default [0,0,1])."),
                          S.Bool("overwrite", "Replace existing files (old ones go to _replaced\\)."),
                          S.DryRun)),

                Write("create_cylindrical_cam",
                    "Creates a cylindrical (barrel) cam as a new part (the Design Accelerator cam generator has no public API): a cylinder along part Z from 0 to length_mm with a groove for a roller " +
                    "follower that moves along the axis. The motion is a list of segments {angle_deg, lift_mm (+ toward +Z, - back, 0 dwell), law: cycloidal (default), harmonic, uniform or 345} adding up " +
                    "to 360 degrees with lifts adding up to 0; the groove centre is at track_start_mm + lift (default: centred on the length). Returns lift range, max pressure angle at the mean groove " +
                    "radius and velocity/acceleration (per rad, or m/s with rpm). With assembly it is saved as <assembly folder>\\Cams\\<name>.ipt and placed grounded at axis_point_cm along axis_dir." +
                    allow + BatchHelp + GateHelp,
                    S.Obj(S.Str("name", "Cam name (occurrence and default file name).", required: true),
                          S.Num("cylinder_d_mm", "Cylinder outside diameter.", required: true),
                          S.Num("length_mm", "Cylinder length.", required: true),
                          S.Num("roller_d_mm", "Follower roller diameter (= groove width).", required: true),
                          S.Num("groove_depth_mm", "Groove depth (default 0.6 roller diameter)."),
                          S.Num("track_start_mm", "Groove centre position along Z at zero lift."),
                          S.ObjArray("segments", "Motion segments [{angle_deg, lift_mm, law}].", required: true),
                          S.Num("bore_mm", "Bore diameter."),
                          S.Num("rpm", "Speed for follower velocity and acceleration."),
                          S.Str("material", "Material name from the Inventor material library."),
                          S.Str("file", "Full path of the new .ipt (needed without assembly)."),
                          S.Str("assembly", "Optional assembly to place the cam in."),
                          S.NumArray("axis_point_cm", "[x,y,z] where the cam origin sits in the assembly (default origin)."),
                          S.NumArray("axis_dir", "[x,y,z] cam axis (part Z) direction in the assembly (default [0,0,1])."),
                          S.Bool("overwrite", "Replace an existing file (the old one goes to _replaced\\)."),
                          S.DryRun)),

                // ---------------------------------------------------------------- sheet metal
                Write("sheet_metal_convert",
                    "Makes a part a sheet metal part (no change when it already is) and optionally sets its thickness, overriding the sheet metal style. " +
                    "Run it before the other sheet_metal_* tools; in a batch it may come right after create_document." + allow + BatchHelp + GateHelp,
                    S.Obj(S.Target("part"),
                          S.Num("thickness_cm", "Sheet thickness in cm (e.g. 0.2 for 2 mm); omit to keep the style's thickness."),
                          S.DryRun)),

                Write("sheet_metal_face",
                    "Sheet metal Face: a flat plate from the closed profile(s) of a sketch, one sheet thick (the base feature of most sheet metal parts)." + allow + BatchHelp + GateHelp,
                    S.Obj(S.Target("part"),
                          S.Str("sketch", "Sketch with a closed profile.", required: true),
                          S.Str("name", "Feature name (optional)."),
                          S.DryRun)),

                Write("sheet_metal_contour_flange",
                    "Sheet metal Contour Flange: follows an open sketch path of lines/arcs (the cross-section of a channel, Z or hat profile) and extends it 'distance_cm' along the sketch normal; bends are added at the corners." +
                    allow + BatchHelp + GateHelp,
                    S.Obj(S.Target("part"),
                          S.Str("sketch", "Sketch with one open chain of lines/arcs.", required: true),
                          S.Num("distance_cm", "Width of the flange along the sketch normal, in cm.", required: true),
                          S.Str("direction", "'positive' (default), 'negative' or 'symmetric'."),
                          S.Str("name", "Feature name (optional)."),
                          S.DryRun)),

                Write("sheet_metal_flange",
                    "Sheet metal Flange on edges of the sheet chosen like fillet's 'edges' ({box_cm:[...]} is the usual choice: a thin box around one top or bottom edge). " +
                    "Height 'height_cm', bend angle 'angle_deg' (default 90)." + allow + BatchHelp + GateHelp,
                    S.Obj(S.Target("part"),
                          S.ObjProp("edges", "Edge selector.", required: true),
                          S.Num("height_cm", "Flange height in cm.", required: true),
                          S.Num("angle_deg", "Bend angle in degrees, 0-180 (default 90)."),
                          S.Str("name", "Feature name (optional)."),
                          S.Int("max_edges", "Upper bound on matched edges, 1-100 (default 10)."),
                          S.DryRun)),

                Write("sheet_metal_cut",
                    "Sheet metal Cut: removes the closed profile(s) of a sketch through the sheet thickness (holes, slots, notches)." + allow + BatchHelp + GateHelp,
                    S.Obj(S.Target("part"),
                          S.Str("sketch", "Sketch with closed profile(s), on or parallel to the sheet.", required: true),
                          S.Str("name", "Feature name (optional)."),
                          S.DryRun)),

                Write("sheet_metal_corner_round",
                    "Sheet metal Corner Round: rounds sheet corners (the short edges through the thickness) chosen like fillet's 'edges'." + allow + BatchHelp + GateHelp,
                    S.Obj(S.Target("part"),
                          S.ObjProp("edges", "Edge selector.", required: true),
                          S.Num("radius_cm", "Radius in cm.", required: true),
                          S.Str("name", "Feature name (optional)."),
                          S.Int("max_edges", "Upper bound on matched edges, 1-200 (default 20)."),
                          S.DryRun)),

                Write("sheet_metal_flat_pattern",
                    "Creates (or reuses) the flat pattern of a sheet metal part and returns its length, width and bend count. " +
                    "Export it as DXF with export_model format 'dxf'." + allow + BatchHelp + GateHelp,
                    S.Obj(S.Target("part"),
                          S.DryRun)),

                Write("create_work_plane",
                    "Adds a work plane to a part: mode 'offset' {plane, offset_cm}, 'angle' {plane, axis, angle_deg} (about an axis lying in the plane), or 'three_points' {points_cm: [x1,y1,z1, x2,y2,z2, x3,y3,z3]} (model cm; hidden work points are created)." +
                    " Planes: 'XY', 'XZ', 'YZ' or a work plane name; axes: 'X', 'Y', 'Z' or a work axis name." + allow + BatchHelp + GateHelp,
                    S.Obj(S.Target("part"),
                          S.Str("name", "Work plane name, unique in the part.", required: true),
                          S.Str("mode", "'offset', 'angle' or 'three_points'.", required: true),
                          S.Str("plane", "Base plane (offset, angle)."),
                          S.Num("offset_cm", "Offset in cm (offset)."),
                          S.Str("axis", "Axis (angle)."),
                          S.Num("angle_deg", "Angle in degrees (angle)."),
                          S.NumArray("points_cm", "Nine numbers (three_points)."),
                          S.Bool("visible", "Show the plane (default true)."),
                          S.DryRun)),

                // ---------------------------------------------------------------- parameters and iProperties
                Write("set_user_parameters",
                    "Creates or updates up to 50 user parameters: [{name, expression, units?, comment?}]. units (e.g. 'mm', 'deg', 'ul') applies only when a parameter is created (default 'mm')." +
                    allow + BatchHelp + GateHelp,
                    S.Obj(S.Target("part or assembly"),
                          S.ObjArray("parameters", "Parameters (1-50).", required: true),
                          S.DryRun)),

                Write("set_iproperties",
                    "Sets iProperties: part_number, description, revision, and custom {name: value} (text) properties, created when missing." + allow + BatchHelp + GateHelp,
                    S.Obj(S.Target("part or assembly"),
                          S.Str("part_number", "Part Number."),
                          S.Str("description", "Description."),
                          S.Str("revision", "Revision Number."),
                          S.ObjProp("custom", "Custom properties {name: text}."),
                          S.DryRun)),

                // ---------------------------------------------------------------- assemblies
                Write("add_occurrence",
                    "Places a part/assembly file (definition_file, a readable allowlisted path or a file created earlier in the same batch) in an assembly. The matrix is written cell by cell. Orientation, at most one of: " +
                    "'rotation' {axis:[x,y,z], angle_deg}; 'direction' [x,y,z] (local +Z maps to it, local +X = (0,1,0) x direction, or +X when parallel to Y); " +
                    "'z_axis' with optional 'x_axis' (full frame, x orthogonalised); 'three_points_cm' [origin, a point on local +X, a point in the local XY plane] (9 numbers; replaces origin_cm). None: identity." +
                    allow + BatchHelp + GateHelp,
                    S.Obj(S.Str("assembly", "Full path of the target assembly.", required: true),
                          S.Str("definition_file", "Full path of the .ipt/.iam to place.", required: true),
                          S.Str("name", "Occurrence name, unique at the top level.", required: true),
                          S.NumArray("origin_cm", "[x,y,z] in cm (default [0,0,0])."),
                          S.ObjProp("rotation", "{\"axis\":[x,y,z],\"angle_deg\":a}"),
                          S.NumArray("direction", "Image of local +Z."),
                          S.NumArray("z_axis", "Image of local +Z (full frame)."),
                          S.NumArray("x_axis", "Image of local +X (full frame, needs z_axis)."),
                          S.NumArray("three_points_cm", "Nine numbers."),
                          S.Bool("grounded", "Ground it (default false)."),
                          S.DryRun)),

                Write("place_content_center_part",
                    "Creates one Content Center member (bolt, nut, washer, pin, key, bearing, O-ring, structural shape ... any family of the configured libraries) as a custom part file at 'file' and places it in an assembly. " +
                    "The row is chosen by 'row' {column: value}: display headings or internal names, exact text, case-insensitive; it must match exactly one row (see list_content_center). " +
                    "The category, family and row are checked before anything is created. Placement arguments are those of add_occurrence. Lengths in cm." + allow + BatchHelp + GateHelp,
                    S.Obj(S.Str("assembly", "Full path of the target assembly.", required: true),
                          S.StrArray("category_path", "Category names from the top (1-10), e.g. [\"Fasteners\",\"Bolts\",\"Hex Head\"].", required: true),
                          S.Str("family", "Family display name, e.g. 'ISO 4017'.", required: true),
                          S.ObjProp("row", "{column: value} selecting one row, e.g. {\"Thread Description\":\"M8\",\"Nominal Length\":\"30\"} (1-10 columns).", required: true),
                          S.Str("file", "Full path of the .ipt to create (allowlisted write folder).", required: true),
                          S.Bool("overwrite", "Replace an existing file (default false)."),
                          S.Str("name", "Occurrence name, unique at the top level.", required: true),
                          S.NumArray("origin_cm", "[x,y,z] in cm (default [0,0,0])."),
                          S.ObjProp("rotation", "{\"axis\":[x,y,z],\"angle_deg\":a}"),
                          S.NumArray("direction", "Image of local +Z."),
                          S.NumArray("z_axis", "Image of local +Z (full frame)."),
                          S.NumArray("x_axis", "Image of local +X (full frame, needs z_axis)."),
                          S.NumArray("three_points_cm", "Nine numbers."),
                          S.Bool("grounded", "Ground it (default false)."),
                          S.DryRun)),

                // ---------------------------------------------------------------- batch, export, undo
                Write("batch_apply",
                    "Runs up to " + CreatePaths.MaxBatch + " operations {tool, arguments} after ONE approval. Allowed tools: " + string.Join(", ", GeneralTools.BatchableTools) + ". " +
                    "The whole batch is validated first (later operations may use documents, sketches and entity ids created by earlier ones); dryRun returns the planned list with counts. " +
                    "Order: open_document operations first, then all modelling in ONE Inventor global transaction (new documents stay in memory until it is committed; parts created in the batch are placed by component definition), " +
                    "then file operations (new documents written, save_document, save_document_as, close_document, export_*) in their order; those must come after all modelling operations. " +
                    "It stops at the first failure and rolls back: transaction aborted, documents opened or created by the batch closed without saving, files it wrote deleted, replaced files restored. " +
                    "transaction='none' runs without an Inventor transaction (new documents are written as soon as they are created; rollback as above)." + GateHelp,
                    S.Obj(S.ObjArray("operations", "Items {\"tool\":..., \"arguments\":{...}} without dryRun.", required: true),
                          S.Str("transaction", "'global' (default) or 'none'."),
                          S.DryRun)),

                Export("create_drawing",
                    "Creates a new drawing (.idw or .dwg, metric ISO template) of a part or assembly and leaves it open: a base view, projected views " +
                    "(at most one of left/right and one of top/bottom, plus 'iso', which is shaded) on a 2 x 2 grid that follows the standard's projection angle, " +
                    "a scale that fits the sheet unless 'scale' is given, a structured parts list at the top right and one balloon per component (assemblies; on by default), " +
                    "optionally the model dimensions on the base view and a second sheet with the flat pattern of a sheet metal part. " +
                    "'pdf_path' also exports it to PDF. Export later with export_drawing." +
                    allow + BatchHelp + GateHelp,
                    S.Obj(S.Str("document", "Full path of the part or assembly (.ipt/.iam).", required: true),
                          S.Str("path", "New drawing file (.idw or .dwg) in an allowlisted write folder.", required: true),
                          S.Str("sheet_size", "'A4', 'A3' (default), 'A2', 'A1' or 'A0', landscape."),
                          S.Str("base_view", "'front' (default), 'back', 'top', 'bottom', 'left' or 'right'."),
                          S.StrArray("projected_views", "Views projected from the base view: 'top', 'bottom', 'left', 'right', 'iso'. Default ['top', 'right', 'iso']; [] for the base view only."),
                          S.Str("style", "'hidden_line_removed' (default), 'hidden_line' or 'shaded'."),
                          S.Num("scale", "Drawing scale, e.g. 1 (1:1), 0.5 (1:2), 2 (2:1). Default: the largest standard scale that fits."),
                          S.Bool("parts_list", "Add a parts list (assemblies only; default true for an assembly)."),
                          S.Bool("balloons", "Balloon each component on the base view (needs parts_list; default true for an assembly)."),
                          S.Bool("retrieve_dimensions", "Bring the model's sketch and feature dimensions onto the base view (default false)."),
                          S.Bool("flat_pattern_view", "Add a 'Flat pattern' sheet (sheet metal parts only; default false)."),
                          S.Str("pdf_path", "Also export the finished drawing to this .pdf."),
                          S.Bool("overwrite", "Replace existing output files (default false; old copies are kept in _replaced\\)."),
                          S.DryRun)),

                Export("export_model",
                    "Exports a loaded part/assembly from an allowlisted folder: 'step' (STEP translator), 'ipt'/'iam' (a copy of the native file), or 'dxf' (the flat pattern of a sheet metal part; created first if missing). The output path must be in an allowlisted write folder." +
                    allow + BatchHelp + GateHelp,
                    S.Obj(S.Str("document", "Full path of the loaded document.", required: true),
                          S.Str("format", "'step', 'ipt', 'iam' or 'dxf'.", required: true),
                          S.Str("path", "Output file (.stp/.step, .ipt, .iam or .dxf).", required: true),
                          S.Bool("overwrite", "Replace an existing output file (default false)."),
                          S.DryRun)),

                Export("export_drawing",
                    "Exports an existing drawing (.idw/.dwg) to 'pdf' or 'dwg'. Give 'drawing', or 'document' to use the drawing with the same name next to that model. A drawing that is not open is opened hidden and closed again." +
                    allow + BatchHelp + GateHelp,
                    S.Obj(S.Str("drawing", "Full path of the .idw/.dwg."),
                          S.Str("document", "Full path of a model whose same-named drawing is used."),
                          S.Str("format", "'pdf' or 'dwg'.", required: true),
                          S.Str("path", "Output file (.pdf or .dwg).", required: true),
                          S.Bool("overwrite", "Replace an existing output file (default false)."),
                          S.DryRun)),

                Write("undo_last_bridge_operation",
                    "Undoes the most recent change this bridge made in this Inventor session (one Inventor Undo step), only if it is still the newest transaction in Inventor's undo list and was not followed by file writes. " +
                    "Calls that created or saved files cannot be undone this way (the plan says so)." + GateHelp,
                    S.Obj(S.DryRun)),
            };
        }
    }
}

// Planning of each general tool: validates arguments against the batch's simulated state and
// returns a PlannedOp whose Apply calls IModelBackend with normalised arguments ("exec").
// Lengths are cm, angles degrees, coordinates of sketch entities are sketch-space cm.
#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using InventorAssemblyGen.Core.Mcp.Bridge;

namespace InventorAssemblyGen.AddIn.Bridge
{
    internal static partial class CreateTools
    {
        private const double MaxLengthCm = 10000.0; // 100 m: anything larger is a units mistake
        private const double MinLengthCm = 1e-4;
        private const int MaxItems = 200;

        private static readonly string[] PartExt = { ".ipt" };
        private static readonly string[] AsmExt = { ".iam" };
        private static readonly string[] ModelExt = { ".ipt", ".iam" };
        private static readonly string[] OpenExt = { ".ipt", ".iam", ".idw", ".dwg" };

        private static PlannedOp PlanOne(PlanState s, string tool, JsonObject a)
        {
            switch (tool)
            {
                case "create_document": return PlanCreateDocument(s, a);
                case "open_document": return PlanOpenDocument(s, a);
                case "save_document_as": return PlanSaveAs(s, a);
                case "close_document": return PlanClose(s, a);
                case "create_sketch": return PlanCreateSketch(s, a);
                case "add_sketch_entities": return PlanSketchEntities(s, a);
                case "add_sketch_constraints": return PlanSketchConstraints(s, a);
                case "add_sketch_dimensions": return PlanSketchDimensions(s, a);
                case "extrude": return PlanExtrude(s, a);
                case "revolve": return PlanRevolve(s, a);
                case "hole": return PlanHole(s, a);
                case "fillet": return PlanEdgeFeature(s, a, "fillet", "radius_cm");
                case "chamfer": return PlanEdgeFeature(s, a, "chamfer", "distance_cm");
                case "create_work_plane": return PlanWorkPlane(s, a);
                case "sheet_metal_convert": return PlanSheetMetalConvert(s, a);
                case "sheet_metal_face": return PlanSheetMetalFace(s, a);
                case "sheet_metal_contour_flange": return PlanSheetMetalContourFlange(s, a);
                case "sheet_metal_flange": return PlanSheetMetalFlange(s, a);
                case "sheet_metal_cut": return PlanSheetMetalCut(s, a);
                case "sheet_metal_corner_round": return PlanSheetMetalCornerRound(s, a);
                case "sheet_metal_flat_pattern": return PlanSheetMetalFlatPattern(s, a);
                case "set_user_parameters": return PlanUserParameters(s, a);
                case "set_iproperties": return PlanIProperties(s, a);
                case "add_occurrence": return PlanAddOccurrence(s, a);
                case "place_content_center_part": return PlanContentCenter(s, a);
                case "export_model": return PlanExportModel(s, a);
                case "export_drawing": return PlanExportDrawing(s, a);
                case "create_drawing": return PlanCreateDrawing(s, a);
                case "insert_fastener": return PlanInsertFastener(s, a);
                case "add_bolted_connection": return PlanBoltedConnection(s, a);
                case "convert_to_weldment": return PlanConvertToWeldment(s, a);
                case "add_fillet_weld": return PlanAddFilletWeld(s, a);
                case "add_welding_symbol": return PlanAddWeldingSymbol(s, a);
                case "add_frame_member": return PlanAddFrameMember(s, a);
                case "frame_end_cut": return PlanFrameEndCut(s, a);
                case "add_pipe_run": return PlanAddPipeRun(s, a);
                case "add_parallel_key": return PlanAddParallelKey(s, a);
                case "create_shaft": return PlanCreateShaft(s, a);
                case "create_spring": return PlanCreateSpring(s, a);
                case "create_spur_gear": return PlanCreateSpurGear(s, a);
                case "add_spline": return PlanAddSpline(s, a);
                case "create_cam": return PlanCreateCam(s, a);
                case "create_belt_drive": return PlanCreateBeltDrive(s, a);
                case "add_o_ring": return PlanAddORing(s, a);
                case "create_bevel_gear": return PlanCreateBevelGear(s, a);
                case "create_worm_drive": return PlanCreateWormDrive(s, a);
                case "create_cylindrical_cam": return PlanCreateCylindricalCam(s, a);
                case "set_parameter":
                case "suppress_occurrence":
                case "unsuppress_occurrence":
                case "set_occurrence_visibility":
                case "replace_occurrence_definition":
                case "add_constraint":
                case "save_document":
                    return PlanExisting(s, tool, a);
                default: throw new ToolException($"'{tool}' cannot be planned here.");
            }
        }

        // ================================================================== documents

        private static PlannedOp PlanCreateDocument(PlanState s, JsonObject a)
        {
            string type = Args.RequiredStr(a, "type").ToLowerInvariant();
            if (type is not ("part" or "assembly"))
                throw new ToolException("'type' must be 'part' or 'assembly'.");
            bool assembly = type == "assembly";
            string path = CreatePolicy.Writable(Args.RequiredStr(a, "path"), "path", assembly ? ".iam" : ".ipt");
            bool overwrite = Args.Bool(a, "overwrite", false);
            bool visible = Args.Bool(a, "visible", true);

            if (s.Docs.ContainsKey(path) && (s.Docs[path].CreatedInBatch || s.Docs[path].OpenedInBatch))
                throw new ToolException($"'{path}' is already created or opened earlier in this batch.");
            if (s.Backend.FindLoaded(path) is not null)
                throw new ToolException($"'{path}' is open in Inventor; it cannot be replaced while open.");
            if (Directory.Exists(path))
                throw new ToolException($"'{path}' is a folder.");
            bool exists = File.Exists(path);
            if (exists && !overwrite)
                throw new ToolException($"'{path}' already exists. Pass overwrite=true to replace it (the old file is kept in _replaced\\).");

            s.Docs[path] = new DocPlan(path, type, null) { CreatedInBatch = true };
            s.Created.Add(path);
            bool global = s.Global;
            return new PlannedOp
            {
                Summary = $"create {type} {path}" + (exists ? " (replaces the existing file; old copy kept in _replaced\\)" : string.Empty),
                Preview = new JsonObject { ["type"] = type, ["path"] = path, ["replacesExisting"] = exists, ["visible"] = visible },
                Apply = rt =>
                {
                    object doc = rt.B.CreateDocument(assembly, visible);
                    rt.Docs[path] = doc;
                    rt.Created.Add((path, doc, assembly, overwrite));
                    rt.EnsureTransaction(doc);
                    if (!global)
                        rt.WriteFile(path, overwrite, () => rt.B.SaveAs(doc, path, false));
                    return new JsonObject { ["created"] = path, ["type"] = type, ["written"] = global ? "after the transaction" : "now" };
                }
            };
        }

        private static PlannedOp PlanOpenDocument(PlanState s, JsonObject a)
        {
            string path = CreatePolicy.Readable(Args.RequiredStr(a, "path"), "path", OpenExt);
            bool visible = Args.Bool(a, "visible", true);
            if (s.Docs.TryGetValue(path, out DocPlan? known) && (known.CreatedInBatch || known.OpenedInBatch))
                throw new ToolException($"'{path}' is already created or opened earlier in this batch.");
            if (!File.Exists(path))
                throw new ToolException($"'{path}' does not exist.", BridgeErrorCodes.DocumentNotFound);

            DocPlan? loaded = s.Doc(path);
            if (loaded is null)
            {
                string kind = Path.GetExtension(path).ToLowerInvariant() switch { ".iam" => "assembly", ".ipt" => "part", _ => "drawing" };
                s.Docs[path] = new DocPlan(path, kind, null) { OpenedInBatch = true };
                s.Opened.Add(path);
            }
            return new PlannedOp
            {
                Phase = OpPhase.Open,
                Summary = loaded is not null ? $"use {path} (already loaded; not reopened)" : $"open {path}" + (visible ? string.Empty : " (hidden)"),
                Preview = new JsonObject { ["path"] = path, ["alreadyLoaded"] = loaded is not null, ["visible"] = visible },
                Apply = rt =>
                {
                    object? existing = rt.B.FindLoaded(path);
                    if (existing is not null)
                    {
                        rt.Docs[path] = existing;
                        return new JsonObject { ["path"] = path, ["reused"] = true };
                    }
                    object doc = rt.B.Open(path, visible);
                    rt.Docs[path] = doc;
                    rt.Opened.Add((path, doc));
                    return new JsonObject { ["path"] = path, ["opened"] = true };
                }
            };
        }

        private static PlannedOp PlanSaveAs(PlanState s, JsonObject a)
        {
            (string source, DocPlan doc) = KnownDoc(s, a, "document", readable: true, OpenExt);
            string ext = doc.Kind switch { "part" => ".ipt", "assembly" => ".iam", _ => Path.GetExtension(source).ToLowerInvariant() };
            string path = CreatePolicy.Writable(Args.RequiredStr(a, "path"), "path", ext);
            bool copy = Args.Bool(a, "copy", false);
            bool overwrite = Args.Bool(a, "overwrite", false);
            if (string.Equals(path, source, StringComparison.OrdinalIgnoreCase))
                throw new ToolException("'path' is the document's own file; use save_document.");
            CheckOutput(s, path, overwrite);
            s.FileTargets.Add(path);
            if (!copy)
            {
                s.Docs.Remove(source);
                s.Docs[path] = doc;
            }
            return new PlannedOp
            {
                Phase = OpPhase.File,
                Summary = (copy ? "save a copy of " : "save ") + $"{Path.GetFileName(source)} as {path}",
                Preview = new JsonObject { ["document"] = source, ["path"] = path, ["copy"] = copy, ["replacesExisting"] = File.Exists(path) },
                Apply = rt =>
                {
                    object d = rt.Doc(source);
                    rt.WriteFile(path, overwrite, () => rt.B.SaveAs(d, path, copy));
                    if (!copy)
                        rt.Docs[path] = d;
                    return new JsonObject { ["saved"] = path, ["copy"] = copy };
                }
            };
        }

        private static PlannedOp PlanClose(PlanState s, JsonObject a)
        {
            (string path, DocPlan doc) = KnownDoc(s, a, "document", readable: true, OpenExt);
            bool save = Args.Bool(a, "save", false);
            bool discard = Args.Bool(a, "discard_changes", false);
            if (save && discard)
                throw new ToolException("Give save=true or discard_changes=true, not both.");
            if (save)
            {
                if (!CreatePolicy.IsWritable(path))
                    throw new ToolException($"'{path}' is not in an allowlisted write folder; it can be closed only without saving.", BridgeErrorCodes.PathNotAllowed);
                s.FileTargets.Add(path);
            }
            else if (!discard)
            {
                bool dirty = doc.Modified && !doc.CreatedInBatch;
                if (!dirty && !doc.CreatedInBatch)
                {
                    object? loaded = s.Backend.FindLoaded(path);
                    dirty = loaded is not null && s.Backend.IsDirty(loaded);
                }
                if (dirty)
                    throw new ToolException($"'{Path.GetFileName(path)}' has unsaved changes. Pass save=true or discard_changes=true.");
            }
            doc.Closed = true;
            return new PlannedOp
            {
                Phase = OpPhase.File,
                Summary = $"close {path}" + (save ? " (saved first)" : discard ? " (unsaved changes discarded)" : string.Empty),
                Preview = new JsonObject { ["document"] = path, ["save"] = save, ["discardChanges"] = discard },
                Apply = rt =>
                {
                    object d = rt.Doc(path);
                    if (save)
                        rt.WriteFile(path, true, () => rt.B.Save(d));
                    rt.B.Close(d);
                    rt.ClosedByBatch.Add(d);
                    rt.Docs.Remove(path);
                    return new JsonObject { ["closed"] = path, ["saved"] = save };
                }
            };
        }

        // ================================================================== sketches

        private static PlannedOp PlanCreateSketch(PlanState s, JsonObject a)
        {
            (string path, DocPlan doc) = Target(s, a, "part");
            string name = Name(a, "name", required: true)!;
            HashSet<string> sketches = doc.Names("sketch");
            if (sketches.Contains(name))
                throw new ToolException($"'{Path.GetFileName(path)}' already has a sketch named '{name}'.");
            string plane = PlaneRef(doc, Args.Str(a, "plane") ?? "XY", "plane");
            sketches.Add(name);
            doc.SketchIds(name).Clear();
            doc.Modified = true;
            var exec = new JsonObject { ["_doc"] = path, ["name"] = name, ["plane"] = plane };
            return ModelOp(path, "create_sketch", exec, $"sketch '{name}' on {plane} in {Path.GetFileName(path)}");
        }

        private static PlannedOp PlanSketchEntities(PlanState s, JsonObject a)
        {
            (string path, DocPlan doc, string sketch) = SketchTarget(s, a);
            JsonArray items = Items(a, "entities", MaxItems);
            Dictionary<string, string> ids = doc.SketchIds(sketch);
            var normal = new JsonArray();
            var kinds = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int i = 0; i < items.Count; i++)
            {
                string at = $"entities[{i}]";
                JsonObject e = items[i] as JsonObject ?? throw new ToolException($"{at} must be an object.");
                string type = (Args.Str(e, "type") ?? throw new ToolException($"{at}.type is required.")).ToLowerInvariant();
                var n = new JsonObject { ["type"] = type };
                string[] allowed;
                switch (type)
                {
                    case "line":
                        n["start"] = Arr(Vec2(e, "start", at)); n["end"] = Arr(Vec2(e, "end", at));
                        allowed = new[] { "start", "end" };
                        break;
                    case "circle":
                        n["center"] = Arr(Vec2(e, "center", at)); n["radius"] = Positive(e, "radius", at);
                        allowed = new[] { "center", "radius" };
                        break;
                    case "arc":
                        if (e["mid"] is not null)
                        {
                            n["start"] = Arr(Vec2(e, "start", at)); n["mid"] = Arr(Vec2(e, "mid", at)); n["end"] = Arr(Vec2(e, "end", at));
                            allowed = new[] { "start", "mid", "end" };
                        }
                        else
                        {
                            n["center"] = Arr(Vec2(e, "center", at)); n["start"] = Arr(Vec2(e, "start", at)); n["end"] = Arr(Vec2(e, "end", at));
                            n["ccw"] = Args.Bool(e, "ccw", true);
                            allowed = new[] { "center", "start", "end", "ccw" };
                        }
                        break;
                    case "rectangle":
                        double[] c1 = Vec2(e, "corner1", at), c2 = Vec2(e, "corner2", at);
                        if (Math.Abs(c1[0] - c2[0]) < MinLengthCm || Math.Abs(c1[1] - c2[1]) < MinLengthCm)
                            throw new ToolException($"{at}: the rectangle has zero width or height.");
                        n["corner1"] = Arr(c1); n["corner2"] = Arr(c2);
                        allowed = new[] { "corner1", "corner2" };
                        break;
                    case "polyline":
                        JsonArray pts = e["points"] as JsonArray ?? throw new ToolException($"{at}.points must be an array of [x,y].");
                        if (pts.Count < 2 || pts.Count > MaxItems)
                            throw new ToolException($"{at}.points needs 2-{MaxItems} points.");
                        var np = new JsonArray();
                        for (int k = 0; k < pts.Count; k++)
                            np.Add(Arr(Point2(pts[k], $"{at}.points[{k}]")));
                        n["points"] = np;
                        n["closed"] = Args.Bool(e, "closed", false);
                        allowed = new[] { "points", "closed" };
                        break;
                    case "point":
                        n["at"] = Arr(Vec2(e, "at", at));
                        n["hole_center"] = Args.Bool(e, "hole_center", false);
                        allowed = new[] { "at", "hole_center" };
                        break;
                    default:
                        throw new ToolException($"{at}.type '{type}' is not one of line, circle, arc, rectangle, polyline, point.");
                }
                foreach (KeyValuePair<string, JsonNode?> p in e)
                {
                    if (p.Key is not ("type" or "id" or "construction") && !allowed.Contains(p.Key))
                        throw new ToolException($"{at}: unknown field '{p.Key}' for a {type}.");
                }
                n["construction"] = Args.Bool(e, "construction", false);
                string? id = Args.Str(e, "id");
                if (id is not null)
                {
                    if (!Regex.IsMatch(id, "^[A-Za-z_][A-Za-z0-9_]{0,40}$"))
                        throw new ToolException($"{at}.id must be letters, digits or '_' (not starting with a digit), at most 41 characters.");
                    if (ids.ContainsKey(id))
                        throw new ToolException($"{at}.id '{id}' is already used in sketch '{sketch}'.");
                    ids[id] = type;
                    n["id"] = id;
                }
                kinds[type] = kinds.TryGetValue(type, out int c) ? c + 1 : 1;
                normal.Add(n);
            }
            doc.Modified = true;
            var exec = new JsonObject { ["_doc"] = path, ["sketch"] = sketch, ["entities"] = normal };
            return ModelOp(path, "add_sketch_entities", exec,
                $"{items.Count} sketch entities ({string.Join(", ", kinds.Select(k => k.Value + " " + k.Key))}) in {Path.GetFileName(path)}/{sketch}");
        }

        private static readonly Dictionary<string, int> ConstraintArity = new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["horizontal"] = 1, ["vertical"] = 1, ["fixed"] = 1,
            ["coincident"] = 2, ["parallel"] = 2, ["perpendicular"] = 2, ["tangent"] = 2, ["equal"] = 2
        };

        private static PlannedOp PlanSketchConstraints(PlanState s, JsonObject a)
        {
            (string path, DocPlan doc, string sketch) = SketchTarget(s, a);
            JsonArray items = Items(a, "constraints", MaxItems);
            Dictionary<string, string> ids = doc.SketchIds(sketch);
            var normal = new JsonArray();
            for (int i = 0; i < items.Count; i++)
            {
                string at = $"constraints[{i}]";
                JsonObject c = items[i] as JsonObject ?? throw new ToolException($"{at} must be an object.");
                string type = (Args.Str(c, "type") ?? throw new ToolException($"{at}.type is required.")).ToLowerInvariant();
                if (!ConstraintArity.TryGetValue(type, out int arity))
                    throw new ToolException($"{at}.type '{type}' is not one of {string.Join(", ", ConstraintArity.Keys)}.");
                Only(c, at, "type", "a", "b");
                var n = new JsonObject { ["type"] = type, ["a"] = SketchRef(c, "a", at, ids, sketch) };
                if (arity == 2)
                    n["b"] = SketchRef(c, "b", at, ids, sketch);
                else if (c["b"] is not null)
                    throw new ToolException($"{at}: '{type}' takes only 'a'.");
                normal.Add(n);
            }
            doc.Modified = true;
            var exec = new JsonObject { ["_doc"] = path, ["sketch"] = sketch, ["constraints"] = normal };
            return ModelOp(path, "add_sketch_constraints", exec, $"{items.Count} sketch constraints in {Path.GetFileName(path)}/{sketch}");
        }

        private static PlannedOp PlanSketchDimensions(PlanState s, JsonObject a)
        {
            (string path, DocPlan doc, string sketch) = SketchTarget(s, a);
            JsonArray items = Items(a, "dimensions", MaxItems);
            Dictionary<string, string> ids = doc.SketchIds(sketch);
            var normal = new JsonArray();
            for (int i = 0; i < items.Count; i++)
            {
                string at = $"dimensions[{i}]";
                JsonObject d = items[i] as JsonObject ?? throw new ToolException($"{at} must be an object.");
                string type = (Args.Str(d, "type") ?? throw new ToolException($"{at}.type is required.")).ToLowerInvariant();
                Only(d, at, "type", "a", "b", "orientation", "value", "text_at", "driven");
                var n = new JsonObject { ["type"] = type, ["a"] = SketchRef(d, "a", at, ids, sketch) };
                switch (type)
                {
                    case "distance":
                        n["b"] = SketchRef(d, "b", at, ids, sketch);
                        string o = (Args.Str(d, "orientation") ?? "aligned").ToLowerInvariant();
                        if (o is not ("aligned" or "horizontal" or "vertical"))
                            throw new ToolException($"{at}.orientation must be aligned, horizontal or vertical.");
                        n["orientation"] = o;
                        break;
                    case "radius":
                    case "diameter":
                        break;
                    case "angle":
                        n["b"] = SketchRef(d, "b", at, ids, sketch);
                        break;
                    default:
                        throw new ToolException($"{at}.type must be distance, radius, diameter or angle.");
                }
                string? value = Args.Str(d, "value");
                if (value is not null)
                {
                    if (value.Length > 200)
                        throw new ToolException($"{at}.value is too long.");
                    n["value"] = value;
                }
                if (d["text_at"] is not null)
                    n["text_at"] = Arr(Vec2(d, "text_at", at));
                n["driven"] = Args.Bool(d, "driven", false);
                normal.Add(n);
            }
            doc.Modified = true;
            var exec = new JsonObject { ["_doc"] = path, ["sketch"] = sketch, ["dimensions"] = normal };
            return ModelOp(path, "add_sketch_dimensions", exec, $"{items.Count} sketch dimensions in {Path.GetFileName(path)}/{sketch}");
        }

        // ================================================================== part features

        private static PlannedOp PlanExtrude(PlanState s, JsonObject a)
        {
            (string path, DocPlan doc, string sketch) = SketchTarget(s, a);
            double distance = Length(a, "distance_cm", required: true);
            string direction = Direction(a, "positive");
            string operation = Operation(a, doc);
            double taper = Number(a, "taper_deg", required: false);
            if (Math.Abs(taper) >= 89)
                throw new ToolException("'taper_deg' must be within +/-89.");
            string? name = FeatureName(a, doc);
            var exec = new JsonObject
            {
                ["_doc"] = path, ["sketch"] = sketch, ["name"] = name, ["distance_cm"] = distance,
                ["direction"] = direction, ["operation"] = operation, ["taper_deg"] = taper
            };
            return ModelOp(path, "extrude", exec,
                $"extrude {sketch} {F(distance)} cm {direction} {operation}" + (taper != 0 ? $" taper {F(taper)} deg" : string.Empty) + Named(name) + $" in {Path.GetFileName(path)}");
        }

        private static PlannedOp PlanRevolve(PlanState s, JsonObject a)
        {
            (string path, DocPlan doc, string sketch) = SketchTarget(s, a);
            string axisArg = Args.RequiredStr(a, "axis");
            string axis = AxisRef(doc, axisArg, "axis", sketch);
            double angle = a["angle_deg"] is null ? 360 : Number(a, "angle_deg", required: true);
            if (angle <= 0 || angle > 360)
                throw new ToolException("'angle_deg' must be in (0, 360].");
            string direction = Direction(a, "positive");
            if (angle >= 360 && direction == "symmetric")
                throw new ToolException("'symmetric' needs a partial angle.");
            string operation = Operation(a, doc);
            string? name = FeatureName(a, doc);
            var exec = new JsonObject
            {
                ["_doc"] = path, ["sketch"] = sketch, ["axis"] = axis, ["angle_deg"] = angle,
                ["direction"] = direction, ["operation"] = operation, ["name"] = name
            };
            return ModelOp(path, "revolve", exec, $"revolve {sketch} about {axis} {F(angle)} deg {operation}" + Named(name) + $" in {Path.GetFileName(path)}");
        }

        private static PlannedOp PlanHole(PlanState s, JsonObject a)
        {
            (string path, DocPlan doc, string sketch) = SketchTarget(s, a);
            RequireBody(doc, "hole");
            Dictionary<string, string> ids = doc.SketchIds(sketch);
            var centers = new JsonArray();
            foreach (string c in Args.StrList(a, "centers"))
                centers.Add(CheckRef(c, "centers", ids, sketch));
            if (centers.Count > MaxItems)
                throw new ToolException($"At most {MaxItems} hole centers.");
            double diameter = Length(a, "diameter_cm", required: true);
            bool through = Args.Bool(a, "through_all", false);
            double depth = a["depth_cm"] is null ? 0 : Length(a, "depth_cm", required: true);
            if (through == (a["depth_cm"] is not null))
                throw new ToolException("Give exactly one of 'depth_cm' and through_all=true.");
            string direction = Direction(a, "negative");
            string? name = FeatureName(a, doc);
            var exec = new JsonObject
            {
                ["_doc"] = path, ["sketch"] = sketch, ["centers"] = centers, ["diameter_cm"] = diameter,
                ["depth_cm"] = depth, ["through_all"] = through, ["direction"] = direction, ["name"] = name
            };
            return ModelOp(path, "hole", exec,
                $"hole d={F(diameter)} cm " + (through ? "through all" : $"depth {F(depth)} cm") +
                $" at {(centers.Count == 0 ? "all hole centers" : centers.Count + " point(s)")} of {sketch}" + Named(name) + $" in {Path.GetFileName(path)}");
        }

        private static PlannedOp PlanEdgeFeature(PlanState s, JsonObject a, string tool, string sizeArg)
        {
            (string path, DocPlan doc) = Target(s, a, "part");
            RequireBody(doc, tool);
            double size = Length(a, sizeArg, required: true);
            int maxEdges = Args.Int(a, "max_edges", 50, 1, 500);
            JsonObject selector = EdgeSelector(a["edges"], doc, "edges");
            string? name = FeatureName(a, doc);
            var exec = new JsonObject { ["_doc"] = path, ["size_cm"] = size, ["edges"] = selector, ["max_edges"] = maxEdges, ["name"] = name };
            return ModelOp(path, tool, exec, $"{tool} {F(size)} cm on edges {selector.ToJsonString()}" + Named(name) + $" in {Path.GetFileName(path)}");
        }

        /// <summary>Validates an edge selector: box_cm, feature+faces, or named_face. Returns it normalised.</summary>
        internal static JsonObject EdgeSelector(JsonNode? node, DocPlan doc, string at)
        {
            JsonObject sel = node as JsonObject ?? throw new ToolException($"'{at}' must be an object.");
            int modes = (sel["box_cm"] is not null ? 1 : 0) + (sel["feature"] is not null ? 1 : 0) + (sel["named_face"] is not null ? 1 : 0);
            if (modes != 1)
                throw new ToolException($"'{at}' needs exactly one of box_cm, feature (+faces), named_face.");
            if (sel["box_cm"] is not null)
            {
                Only(sel, at, "box_cm");
                double[] box = Numbers(sel["box_cm"], 6, $"{at}.box_cm");
                if (box[0] > box[3] || box[1] > box[4] || box[2] > box[5])
                    throw new ToolException($"{at}.box_cm must be [xmin,ymin,zmin,xmax,ymax,zmax] with min <= max.");
                return new JsonObject { ["box_cm"] = Arr(box) };
            }
            if (sel["feature"] is not null)
            {
                Only(sel, at, "feature", "faces");
                string feature = Args.Str(sel, "feature") ?? throw new ToolException($"{at}.feature must be a name.");
                if (!doc.Names("feature").Contains(feature))
                    throw new ToolException($"{at}.feature: '{Path.GetFileName(doc.Path)}' has no feature named '{feature}' (name features explicitly to refer to them in a batch).");
                string faces = (Args.Str(sel, "faces") ?? "all").ToLowerInvariant();
                if (faces is not ("start" or "end" or "side" or "all"))
                    throw new ToolException($"{at}.faces must be start, end, side or all.");
                return new JsonObject { ["feature"] = feature, ["faces"] = faces };
            }
            Only(sel, at, "named_face");
            return new JsonObject { ["named_face"] = Args.Str(sel, "named_face") ?? throw new ToolException($"{at}.named_face must be a name.") };
        }

        private static PlannedOp PlanWorkPlane(PlanState s, JsonObject a)
        {
            (string path, DocPlan doc) = Target(s, a, "part");
            string name = Name(a, "name", required: true)!;
            HashSet<string> planes = doc.Names("workplane");
            if (planes.Contains(name) || name is "XY" or "XZ" or "YZ")
                throw new ToolException($"'{Path.GetFileName(path)}' already has a work plane named '{name}'.");
            string mode = Args.RequiredStr(a, "mode").ToLowerInvariant();
            var exec = new JsonObject { ["_doc"] = path, ["name"] = name, ["mode"] = mode, ["visible"] = Args.Bool(a, "visible", true) };
            string summary;
            switch (mode)
            {
                case "offset":
                    exec["plane"] = PlaneRef(doc, Args.RequiredStr(a, "plane"), "plane");
                    exec["offset_cm"] = Coordinate(a, "offset_cm", true);
                    summary = $"work plane '{name}' = {exec["plane"]} offset {F((double)exec["offset_cm"]!)} cm";
                    break;
                case "angle":
                    exec["plane"] = PlaneRef(doc, Args.RequiredStr(a, "plane"), "plane");
                    exec["axis"] = AxisRef(doc, Args.RequiredStr(a, "axis"), "axis", null);
                    double ang = Number(a, "angle_deg", required: true);
                    if (Math.Abs(ang) > 360)
                        throw new ToolException("'angle_deg' must be within +/-360.");
                    exec["angle_deg"] = ang;
                    summary = $"work plane '{name}' = {exec["plane"]} rotated {F(ang)} deg about {exec["axis"]}";
                    break;
                case "three_points":
                    double[] p = Numbers(a["points_cm"], 9, "points_cm");
                    double[] u = { p[3] - p[0], p[4] - p[1], p[5] - p[2] }, v = { p[6] - p[0], p[7] - p[1], p[8] - p[2] };
                    if (Norm(Cross(u, v)) < 1e-9)
                        throw new ToolException("'points_cm': the three points are collinear.");
                    exec["points_cm"] = Arr(p);
                    summary = $"work plane '{name}' through three points";
                    break;
                default:
                    throw new ToolException("'mode' must be offset, angle or three_points.");
            }
            foreach (string field in new[] { "plane", "offset_cm", "axis", "angle_deg", "points_cm" })
            {
                if (a[field] is not null && !exec.ContainsKey(field))
                    throw new ToolException($"'{field}' does not apply to mode '{mode}'.");
            }
            planes.Add(name);
            doc.Modified = true;
            return ModelOp(path, "create_work_plane", exec, summary + $" in {Path.GetFileName(path)}");
        }

        // ================================================================== parameters, iProperties

        private static PlannedOp PlanUserParameters(PlanState s, JsonObject a)
        {
            (string path, DocPlan doc) = Target(s, a, "part or assembly");
            JsonArray items = Items(a, "parameters", 50);
            var normal = new JsonArray();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int created = 0;
            HashSet<string> existing = doc.Names("parameter");
            for (int i = 0; i < items.Count; i++)
            {
                string at = $"parameters[{i}]";
                JsonObject p = items[i] as JsonObject ?? throw new ToolException($"{at} must be an object.");
                Only(p, at, "name", "expression", "units", "comment");
                string name = Args.Str(p, "name") ?? throw new ToolException($"{at}.name is required.");
                if (!Regex.IsMatch(name, "^[A-Za-z_][A-Za-z0-9_]{0,63}$"))
                    throw new ToolException($"{at}.name '{name}' is not a valid parameter name.");
                if (!seen.Add(name))
                    throw new ToolException($"{at}.name '{name}' appears twice.");
                string expression = Args.Str(p, "expression") ?? throw new ToolException($"{at}.expression is required.");
                if (expression.Length > 500)
                    throw new ToolException($"{at}.expression is too long.");
                if (!existing.Contains(name))
                    created++;
                existing.Add(name);
                normal.Add(new JsonObject
                {
                    ["name"] = name, ["expression"] = expression,
                    ["units"] = Args.Str(p, "units") ?? "mm", ["comment"] = Args.Str(p, "comment")
                });
            }
            doc.Modified = true;
            var exec = new JsonObject { ["_doc"] = path, ["parameters"] = normal };
            return ModelOp(path, "set_user_parameters", exec, $"{items.Count} user parameter(s) ({created} new) in {Path.GetFileName(path)}");
        }

        private static PlannedOp PlanIProperties(PlanState s, JsonObject a)
        {
            (string path, DocPlan doc) = Target(s, a, "part or assembly");
            var exec = new JsonObject { ["_doc"] = path };
            foreach (string f in new[] { "part_number", "description", "revision" })
            {
                string? v = Args.Str(a, f);
                if (v is not null)
                    exec[f] = v.Length <= 1000 ? v : throw new ToolException($"'{f}' is too long.");
            }
            if (a["custom"] is not null)
            {
                JsonObject custom = a["custom"] as JsonObject ?? throw new ToolException("'custom' must be an object {name: text}.");
                if (custom.Count > 100)
                    throw new ToolException("At most 100 custom properties per call.");
                var c = new JsonObject();
                foreach (KeyValuePair<string, JsonNode?> p in custom)
                {
                    if (string.IsNullOrWhiteSpace(p.Key) || p.Key.Length > 100)
                        throw new ToolException("Custom property names must be 1-100 characters.");
                    if (p.Value is not JsonValue jv || p.Value.GetValueKind() is JsonValueKind.Object or JsonValueKind.Array)
                        throw new ToolException($"custom['{p.Key}'] must be text, a number or true/false.");
                    c[p.Key] = p.Value.GetValueKind() == JsonValueKind.String ? jv.GetValue<string>() : p.Value.ToJsonString();
                }
                exec["custom"] = c;
            }
            if (exec.Count == 1)
                throw new ToolException("Give at least one of part_number, description, revision, custom.");
            doc.Modified = true;
            return ModelOp(path, "set_iproperties", exec, $"iProperties ({string.Join(", ", exec.Select(p => p.Key).Where(k => k != "_doc"))}) of {Path.GetFileName(path)}");
        }

        // ================================================================== assemblies

        private static PlannedOp PlanAddOccurrence(PlanState s, JsonObject a)
        {
            string asmPath = CreatePolicy.Writable(Args.RequiredStr(a, "assembly"), "assembly", AsmExt);
            DocPlan asm = Known(s, asmPath, "assembly");
            if (asm.Kind != "assembly")
                throw new ToolException($"'{asmPath}' is a {asm.Kind}, not an assembly.");

            string defPath = CreatePolicy.Readable(Args.RequiredStr(a, "definition_file"), "definition_file", ModelExt);
            if (string.Equals(defPath, asmPath, StringComparison.OrdinalIgnoreCase))
                throw new ToolException("An assembly cannot be placed in itself.");
            bool defInBatch = s.Docs.TryGetValue(defPath, out DocPlan? defDoc) && defDoc.CreatedInBatch;
            if (!defInBatch && !File.Exists(defPath) && s.Backend.FindLoaded(defPath) is null)
                throw new ToolException($"'{defPath}' does not exist and is not created earlier in this batch.", BridgeErrorCodes.DocumentNotFound);

            string name = Name(a, "name", required: true)!;
            HashSet<string> names = asm.Names("occurrence");
            if (names.Contains(name))
                throw new ToolException($"'{Path.GetFileName(asmPath)}' already has an occurrence named '{name}'.");

            (double[] origin, JsonArray frame, string orientation) = Placement(a);
            bool grounded = Args.Bool(a, "grounded", false);
            names.Add(name);
            asm.Modified = true;
            var exec = new JsonObject
            {
                ["_doc"] = asmPath, ["definition_file"] = defPath, ["name"] = name, ["frame"] = frame, ["grounded"] = grounded
            };
            bool global = s.Global;
            return new PlannedOp
            {
                Summary = $"place '{name}' = {Path.GetFileName(defPath)} at ({F(origin[0])}, {F(origin[1])}, {F(origin[2])}) cm, {orientation}{(grounded ? ", grounded" : string.Empty)} in {Path.GetFileName(asmPath)}",
                Preview = (JsonObject)exec.DeepClone(),
                Apply = rt =>
                {
                    object doc = rt.Doc(asmPath);
                    rt.EnsureTransaction(doc);
                    // A document created by this batch has no file yet in global mode: place it by its definition.
                    object? related = rt.CreatedDoc(defPath);
                    if (related is not null && !global)
                        related = null; // 'none' mode: it was written already, place by path
                    return rt.B.Model("add_occurrence", doc, exec, related);
                }
            };
        }

        /// <summary>Origin and orientation of add_occurrence / place_content_center_part as a row-major 3x4 matrix.</summary>
        private static (double[] Origin, JsonArray Frame, string Orientation) Placement(JsonObject a)
        {
            double[] origin;
            double[] x, y, z;
            string orientation;
            if (a["three_points_cm"] is not null)
            {
                if (a["origin_cm"] is not null || a["rotation"] is not null || a["direction"] is not null || a["z_axis"] is not null || a["x_axis"] is not null)
                    throw new ToolException("'three_points_cm' replaces origin_cm and every other orientation.");
                double[] p = Numbers(a["three_points_cm"], 9, "three_points_cm");
                origin = new[] { p[0], p[1], p[2] };
                double[] xp = { p[3] - p[0], p[4] - p[1], p[5] - p[2] }, yp = { p[6] - p[0], p[7] - p[1], p[8] - p[2] };
                double[] zz = Cross(xp, yp);
                if (Norm(xp) < 1e-9 || Norm(zz) < 1e-9)
                    throw new ToolException("'three_points_cm': the points are coincident or collinear.");
                (x, y, z) = FromXZ(xp, zz, "three_points_cm");
                orientation = "frame from three points";
            }
            else
            {
                origin = Vec3(a, "origin_cm", required: false) ?? new double[3];
                (x, y, z, orientation) = Frame(a);
            }
            CheckCoordinates(origin, "origin_cm");
            var frame = new JsonArray(
                x[0], y[0], z[0], origin[0],
                x[1], y[1], z[1], origin[1],
                x[2], y[2], z[2], origin[2]);
            return (origin, frame, orientation);
        }

        // ================================================================== Content Center

        private static PlannedOp PlanContentCenter(PlanState s, JsonObject a)
        {
            string asmPath = CreatePolicy.Writable(Args.RequiredStr(a, "assembly"), "assembly", AsmExt);
            DocPlan asm = Known(s, asmPath, "assembly");
            if (asm.Kind != "assembly")
                throw new ToolException($"'{asmPath}' is a {asm.Kind}, not an assembly.");

            List<string> category = Args.StrList(a, "category_path");
            if (category.Count is 0 or > 10 || category.Any(c => c.Length > 200))
                throw new ToolException("'category_path' needs 1-10 category names (each at most 200 characters).");
            string family = Args.RequiredStr(a, "family");
            if (family.Length > 200)
                throw new ToolException("'family' is too long.");
            JsonObject rowArg = a["row"] as JsonObject ?? throw new ToolException("'row' must be an object {column: value}.");
            if (rowArg.Count is 0 or > 10)
                throw new ToolException("'row' needs 1-10 {column: value} pairs.");
            var row = new List<(string Column, string Value)>();
            var rowJson = new JsonObject();
            foreach (KeyValuePair<string, JsonNode?> p in rowArg)
            {
                if (string.IsNullOrWhiteSpace(p.Key) || p.Key.Length > 200)
                    throw new ToolException("'row' column names must be 1-200 characters.");
                if (p.Value is not JsonValue v || p.Value.GetValueKind() is not (JsonValueKind.String or JsonValueKind.Number))
                    throw new ToolException($"row['{p.Key}'] must be text or a number.");
                string text = p.Value.GetValueKind() == JsonValueKind.String ? v.GetValue<string>() : p.Value.ToJsonString();
                row.Add((p.Key, text));
                rowJson[p.Key] = text;
            }

            string file = CreatePolicy.Writable(Args.RequiredStr(a, "file"), "file", PartExt);
            bool overwrite = Args.Bool(a, "overwrite", false);
            CheckOutput(s, file, overwrite);

            string name = Name(a, "name", required: true)!;
            HashSet<string> names = asm.Names("occurrence");
            if (names.Contains(name))
                throw new ToolException($"'{Path.GetFileName(asmPath)}' already has an occurrence named '{name}'.");
            (double[] origin, JsonArray frame, string orientation) = Placement(a);
            bool grounded = Args.Bool(a, "grounded", false);

            // The library lookup is read-only: the category, family and exactly one row must exist now.
            string member = s.Backend.ResolveContentCenterRow(category.ToArray(), family, row);

            s.FileTargets.Add(file);
            names.Add(name);
            asm.Modified = true;
            var create = new JsonObject
            {
                ["_doc"] = asmPath, ["category_path"] = new JsonArray(category.Select(c => (JsonNode)JsonValue.Create(c)!).ToArray()),
                ["family"] = family, ["row"] = rowJson, ["file"] = file
            };
            var place = new JsonObject { ["_doc"] = asmPath, ["definition_file"] = file, ["name"] = name, ["frame"] = frame, ["grounded"] = grounded };
            return new PlannedOp
            {
                Summary = $"Content Center {string.Join(" / ", category)} / {family} [{member}] -> {file}, placed as '{name}' at ({F(origin[0])}, {F(origin[1])}, {F(origin[2])}) cm, {orientation} in {Path.GetFileName(asmPath)}",
                Preview = new JsonObject { ["member"] = member, ["create"] = create.DeepClone(), ["place"] = place.DeepClone() },
                Apply = rt =>
                {
                    object doc = rt.Doc(asmPath);
                    rt.EnsureTransaction(doc);
                    JsonObject created = new JsonObject();
                    rt.WriteFile(file, overwrite, () => created = rt.B.Model("content_center_member", doc, create, null));
                    JsonObject placed = rt.B.Model("add_occurrence", doc, place, null);
                    placed["member"] = created;
                    return placed;
                }
            };
        }

        // ================================================================== export

        private static PlannedOp PlanExportModel(PlanState s, JsonObject a)
        {
            (string source, DocPlan doc) = KnownDoc(s, a, "document", readable: true, ModelExt);
            string format = Args.RequiredStr(a, "format").ToLowerInvariant();
            string[] ext = format switch
            {
                "step" => new[] { ".stp", ".step" },
                "ipt" when doc.Kind == "part" => PartExt,
                "iam" when doc.Kind == "assembly" => AsmExt,
                "dxf" when doc.Kind == "part" => new[] { ".dxf" },
                "ipt" or "iam" or "dxf" => throw new ToolException($"A {doc.Kind} cannot be exported as {format}."),
                _ => throw new ToolException("'format' must be step, ipt, iam or dxf.")
            };
            if (format == "dxf")
                RequireSheetMetal(doc, "export_model format 'dxf'");
            string path = CreatePolicy.Writable(Args.RequiredStr(a, "path"), "path", ext);
            if (string.Equals(path, source, StringComparison.OrdinalIgnoreCase))
                throw new ToolException("'path' is the document's own file.");
            bool overwrite = Args.Bool(a, "overwrite", false);
            CheckOutput(s, path, overwrite);
            s.FileTargets.Add(path);
            return new PlannedOp
            {
                Phase = OpPhase.File,
                Summary = $"export {Path.GetFileName(source)} as {format.ToUpperInvariant()} to {path}",
                Preview = new JsonObject { ["document"] = source, ["format"] = format, ["path"] = path },
                Apply = rt =>
                {
                    object d = rt.Doc(source);
                    rt.WriteFile(path, overwrite, () => rt.B.Export(format, d, path));
                    return new JsonObject { ["exported"] = path, ["format"] = format };
                }
            };
        }

        private static PlannedOp PlanExportDrawing(PlanState s, JsonObject a)
        {
            string? drawingArg = Args.Str(a, "drawing"), modelArg = Args.Str(a, "document");
            if ((drawingArg is null) == (modelArg is null))
                throw new ToolException("Give exactly one of 'drawing' and 'document'.");
            string drawing;
            if (drawingArg is not null)
            {
                drawing = CreatePolicy.Readable(drawingArg, "drawing", ".idw", ".dwg");
            }
            else
            {
                string model = CreatePolicy.Readable(modelArg!, "document", ModelExt);
                string stem = Path.Combine(Path.GetDirectoryName(model)!, Path.GetFileNameWithoutExtension(model));
                drawing = File.Exists(stem + ".idw") ? stem + ".idw"
                    : File.Exists(stem + ".dwg") ? stem + ".dwg"
                    : throw new ToolException($"No drawing '{Path.GetFileName(stem)}.idw' or '.dwg' next to '{model}'.", BridgeErrorCodes.DocumentNotFound);
                drawing = CreatePolicy.Readable(drawing, "document", ".idw", ".dwg");
            }
            if (!File.Exists(drawing) && s.Backend.FindLoaded(drawing) is null)
                throw new ToolException($"The drawing '{drawing}' does not exist.", BridgeErrorCodes.DocumentNotFound);
            string format = Args.RequiredStr(a, "format").ToLowerInvariant();
            if (format is not ("pdf" or "dwg"))
                throw new ToolException("'format' must be pdf or dwg.");
            string path = CreatePolicy.Writable(Args.RequiredStr(a, "path"), "path", "." + format);
            if (string.Equals(path, drawing, StringComparison.OrdinalIgnoreCase))
                throw new ToolException("'path' is the drawing's own file.");
            bool overwrite = Args.Bool(a, "overwrite", false);
            CheckOutput(s, path, overwrite);
            s.FileTargets.Add(path);
            return new PlannedOp
            {
                Phase = OpPhase.File,
                Summary = $"export drawing {Path.GetFileName(drawing)} as {format.ToUpperInvariant()} to {path}",
                Preview = new JsonObject { ["drawing"] = drawing, ["format"] = format, ["path"] = path },
                Apply = rt =>
                {
                    object? d = rt.B.FindLoaded(drawing);
                    bool opened = d is null;
                    d ??= rt.B.Open(drawing, false);
                    try
                    {
                        object dd = d;
                        rt.WriteFile(path, overwrite, () => rt.B.Export(format, dd, path));
                    }
                    finally
                    {
                        if (opened)
                            rt.B.Close(d);
                    }
                    return new JsonObject { ["exported"] = path, ["format"] = format, ["drawing"] = drawing };
                }
            };
        }

        // ================================================================== existing write tools inside a batch

        private static PlannedOp PlanExisting(PlanState s, string tool, JsonObject a)
        {
            string kinds = tool is "set_parameter" or "save_document" ? "part or assembly" : "assembly";
            string raw = Args.Str(a, "document") ?? throw new ToolException($"In a batch, '{tool}' needs 'document' as a full path.");
            string path = CreatePolicy.Writable(raw, "document", kinds == "assembly" ? AsmExt : ModelExt);
            DocPlan doc = Known(s, path, kinds);
            if (kinds == "assembly" && doc.Kind != "assembly")
                throw new ToolException($"'{path}' is not an assembly.");

            if (tool is "suppress_occurrence" or "unsuppress_occurrence" or "set_occurrence_visibility" or "replace_occurrence_definition")
                RequireOccurrence(doc, Args.RequiredStr(a, "occurrence"));
            if (tool == "add_constraint")
            {
                RequireOccurrence(doc, Args.RequiredStr(a, "occurrence_one"));
                string? two = Args.Str(a, "occurrence_two");
                if (two is not null)
                    RequireOccurrence(doc, two);
            }
            if (tool == "replace_occurrence_definition")
                CreatePolicy.Readable(Args.RequiredStr(a, "new_file"), "new_file", ModelExt);

            var args = (JsonObject)a.DeepClone();
            if (tool == "save_document")
            {
                s.FileTargets.Add(path);
                return new PlannedOp
                {
                    Phase = OpPhase.File,
                    Summary = $"save {path}",
                    Preview = new JsonObject { ["document"] = path },
                    Apply = rt =>
                    {
                        rt.WriteFile(path, true, () => rt.B.ExistingTool(tool, args, rt.Docs));
                        return new JsonObject { ["saved"] = path };
                    }
                };
            }
            doc.Modified = true;
            return new PlannedOp
            {
                Summary = $"{tool} in {Path.GetFileName(path)}: {string.Join(", ", a.Where(p => p.Key != "document").Select(p => p.Key + "=" + p.Value?.ToJsonString()))}",
                Preview = (JsonObject)a.DeepClone(),
                Apply = rt =>
                {
                    object d = rt.Doc(path);
                    rt.EnsureTransaction(d);
                    return rt.B.ExistingTool(tool, args, rt.Docs);
                }
            };
        }

        private static void RequireOccurrence(DocPlan doc, string name)
        {
            if (name.Contains('/'))
                throw new ToolException($"'{name}': only top-level occurrence names are accepted.");
            if (!doc.Names("occurrence").Contains(name))
                throw new ToolException($"'{Path.GetFileName(doc.Path)}' has no top-level occurrence named '{name}'.");
        }

        // ================================================================== shared helpers

        private static PlannedOp ModelOp(string path, string op, JsonObject exec, string summary)
        {
            return new PlannedOp
            {
                Summary = summary,
                Preview = (JsonObject)exec.DeepClone(),
                Apply = rt =>
                {
                    object doc = rt.Doc(path);
                    rt.EnsureTransaction(doc);
                    return rt.B.Model(op, doc, exec, null);
                }
            };
        }

        /// <summary>A document to change: in an allowlisted write folder, loaded or created earlier in the batch, of the given kind.</summary>
        private static (string Path, DocPlan Doc) Target(PlanState s, JsonObject a, string kinds)
        {
            string[] ext = kinds == "part" ? PartExt : kinds == "assembly" ? AsmExt : ModelExt;
            string path = CreatePolicy.Writable(Args.RequiredStr(a, "document"), "document", ext);
            DocPlan doc = Known(s, path, kinds);
            if (!kinds.Contains(doc.Kind, StringComparison.Ordinal))
                throw new ToolException($"'{path}' is a {doc.Kind}; this needs a {kinds}.");
            return (path, doc);
        }

        private static DocPlan Known(PlanState s, string path, string kinds)
        {
            DocPlan doc = s.Doc(path)
                ?? throw new ToolException($"'{path}' is not loaded in Inventor and is not created earlier in this batch. Use create_document or open_document first.", BridgeErrorCodes.DocumentNotFound);
            if (doc.Closed)
                throw new ToolException($"'{path}' is closed earlier in this batch.");
            return doc;
        }

        /// <summary>A loaded (or batch) document in any allowlisted folder, for reading/saving/exporting.</summary>
        private static (string Path, DocPlan Doc) KnownDoc(PlanState s, JsonObject a, string arg, bool readable, string[] ext)
        {
            string path = readable ? CreatePolicy.Readable(Args.RequiredStr(a, arg), arg, ext) : CreatePolicy.Writable(Args.RequiredStr(a, arg), arg, ext);
            return (path, Known(s, path, "document"));
        }

        private static (string Path, DocPlan Doc, string Sketch) SketchTarget(PlanState s, JsonObject a)
        {
            (string path, DocPlan doc) = Target(s, a, "part");
            string sketch = Args.RequiredStr(a, "sketch");
            if (!doc.Names("sketch").Contains(sketch))
                throw new ToolException($"'{Path.GetFileName(path)}' has no sketch named '{sketch}'.");
            return (path, doc, sketch);
        }

        private static void CheckOutput(PlanState s, string path, bool overwrite)
        {
            if (s.FileTargets.Contains(path, StringComparer.OrdinalIgnoreCase) || s.Created.Contains(path, StringComparer.OrdinalIgnoreCase))
                throw new ToolException($"'{path}' is written twice in this batch.");
            if (Directory.Exists(path))
                throw new ToolException($"'{path}' is a folder.");
            if (File.Exists(path) && !overwrite)
                throw new ToolException($"'{path}' already exists. Pass overwrite=true to replace it (the old file is kept in _replaced\\).");
            if (s.Backend.FindLoaded(path) is not null)
                throw new ToolException($"'{path}' is open in Inventor.");
        }

        private static void RequireBody(DocPlan doc, string tool)
        {
            if (doc.Names("feature").Count == 0)
                throw new ToolException($"'{tool}' needs an existing solid in '{Path.GetFileName(doc.Path)}'.");
        }

        private static string? FeatureName(JsonObject a, DocPlan doc)
        {
            string? name = Name(a, "name", required: false);
            HashSet<string> features = doc.Names("feature");
            if (name is not null && features.Contains(name))
                throw new ToolException($"'{Path.GetFileName(doc.Path)}' already has a feature named '{name}'.");
            features.Add(name ?? "(unnamed #" + (features.Count + 1) + ")");
            doc.Modified = true;
            return name;
        }

        private static string Named(string? name) => name is null ? string.Empty : $" as '{name}'";

        private static string? Name(JsonObject a, string arg, bool required)
        {
            string? name = required ? Args.RequiredStr(a, arg) : Args.Str(a, arg);
            if (name is not null && (name.Length > 100 || name.IndexOfAny(new[] { '/', '\\', '|', ':', '\r', '\n', '\t' }) >= 0))
                throw new ToolException($"'{arg}' must be at most 100 characters without / \\ | : or control characters.");
            return name;
        }

        private static string PlaneRef(DocPlan doc, string plane, string arg)
        {
            string up = plane.ToUpperInvariant();
            if (up is "XY" or "XZ" or "YZ")
                return up;
            if (!doc.Names("workplane").Contains(plane))
                throw new ToolException($"'{arg}': '{Path.GetFileName(doc.Path)}' has no work plane '{plane}' (use XY, XZ, YZ or a work plane name).");
            return plane;
        }

        private static string AxisRef(DocPlan doc, string axis, string arg, string? sketch)
        {
            string up = axis.ToUpperInvariant();
            if (up is "X" or "Y" or "Z")
                return up;
            if (doc.Names("workaxis").Contains(axis))
                return axis;
            if (sketch is not null)
                return "sketch:" + CheckRef(axis, arg, doc.SketchIds(sketch), sketch);
            throw new ToolException($"'{arg}': '{axis}' is not X, Y, Z or a work axis of '{Path.GetFileName(doc.Path)}'.");
        }

        private static string Direction(JsonObject a, string fallback)
        {
            string d = (Args.Str(a, "direction") ?? fallback).ToLowerInvariant();
            return d switch
            {
                "positive" or "+" or "+z" => "positive",
                "negative" or "-" or "-z" => "negative",
                "symmetric" => "symmetric",
                _ => throw new ToolException("'direction' must be 'positive', 'negative' or 'symmetric'.")
            };
        }

        private static string Operation(JsonObject a, DocPlan doc)
        {
            string o = (Args.Str(a, "operation") ?? "new_body").ToLowerInvariant();
            if (o is not ("new_body" or "join" or "cut" or "intersect"))
                throw new ToolException("'operation' must be new_body, join, cut or intersect.");
            if (o != "new_body" && doc.Names("feature").Count == 0)
                throw new ToolException($"operation '{o}' needs an existing solid in '{Path.GetFileName(doc.Path)}'; use 'new_body' for the first feature.");
            return o;
        }

        // sketch references: id, id.start/.end/.center, id.N (segment of rectangle/polyline), id.N.start/.end, kind:index
        private static readonly Regex IdRef = new Regex(@"^(?<id>[A-Za-z_][A-Za-z0-9_]{0,40})(\.(?<seg>[1-9][0-9]{0,2}))?(\.(?<pt>start|end|center|mid))?$", RegexOptions.CultureInvariant);
        private static readonly Regex IndexRef = new Regex(@"^(?<kind>line|circle|arc|point)\:(?<n>[1-9][0-9]{0,4})(\.(?<pt>start|end|center))?$", RegexOptions.CultureInvariant);

        private static string SketchRef(JsonObject o, string field, string at, Dictionary<string, string> ids, string sketch) =>
            CheckRef(Args.Str(o, field) ?? throw new ToolException($"{at}.{field} is required."), $"{at}.{field}", ids, sketch);

        private static string CheckRef(string reference, string at, Dictionary<string, string> ids, string sketch)
        {
            if (IndexRef.IsMatch(reference))
                return reference;
            Match m = IdRef.Match(reference);
            if (!m.Success)
                throw new ToolException($"{at}: '{reference}' is not a sketch reference (id, id.start, id.2, line:3, point:1.start ...).");
            string id = m.Groups["id"].Value;
            if (!ids.TryGetValue(id, out string? kind))
                throw new ToolException($"{at}: sketch '{sketch}' has no entity with id '{id}'.");
            bool seg = m.Groups["seg"].Success;
            if (seg && kind is not ("rectangle" or "polyline"))
                throw new ToolException($"{at}: '{id}' is a {kind}; segment numbers apply to rectangles and polylines.");
            if (!seg && kind is "rectangle" or "polyline")
                throw new ToolException($"{at}: '{id}' is a {kind}; name a segment, e.g. '{id}.1'.");
            if (seg && kind == "rectangle" && int.Parse(m.Groups["seg"].Value, CultureInfo.InvariantCulture) > 4)
                throw new ToolException($"{at}: a rectangle has segments 1-4.");
            return reference;
        }

        private static void Only(JsonObject o, string at, params string[] allowed)
        {
            foreach (KeyValuePair<string, JsonNode?> p in o)
            {
                if (!allowed.Contains(p.Key))
                    throw new ToolException($"{at}: unknown field '{p.Key}' (allowed: {string.Join(", ", allowed)}).");
            }
        }

        private static JsonArray Items(JsonObject a, string name, int max)
        {
            JsonArray items = a[name] as JsonArray ?? throw new ToolException($"'{name}' must be an array.");
            if (items.Count == 0 || items.Count > max)
                throw new ToolException($"'{name}' needs 1-{max} items (got {items.Count}).");
            return items;
        }

        // ---------- numbers and vectors

        internal static (double[] X, double[] Y, double[] Z, string Description) Frame(JsonObject a)
        {
            bool hasDir = a["direction"] is not null, hasZ = a["z_axis"] is not null, hasX = a["x_axis"] is not null, hasRot = a["rotation"] is not null;
            if (hasX && !hasZ)
                throw new ToolException("'x_axis' needs 'z_axis'.");
            if ((hasDir ? 1 : 0) + (hasZ ? 1 : 0) + (hasRot ? 1 : 0) > 1)
                throw new ToolException("Give at most one orientation: 'rotation', 'direction', 'z_axis' (+ 'x_axis') or 'three_points_cm'.");

            if (hasDir)
            {
                double[] d = Unit(Vec3(a, "direction", required: true)!, "direction");
                (double[] x, double[] y, double[] z) = FromXZ(DefaultX(d), d, "direction");
                return (x, y, z, $"local +Z -> ({F(d[0])}, {F(d[1])}, {F(d[2])})");
            }
            if (hasZ)
            {
                double[] zAxis = Unit(Vec3(a, "z_axis", required: true)!, "z_axis");
                double[] xAxis = hasX ? Unit(Vec3(a, "x_axis", required: true)!, "x_axis") : DefaultX(zAxis);
                (double[] x, double[] y, double[] z) = FromXZ(xAxis, zAxis, "x_axis");
                return (x, y, z, $"frame X=({F(x[0])}, {F(x[1])}, {F(x[2])}) Z=({F(z[0])}, {F(z[1])}, {F(z[2])})");
            }
            if (hasRot)
            {
                JsonObject rot = a["rotation"] as JsonObject ?? throw new ToolException("'rotation' must be an object {\"axis\":[x,y,z],\"angle_deg\":a}.");
                Only(rot, "rotation", "axis", "angle_deg");
                double[] k = Unit(Vec3(rot, "axis", required: true)!, "rotation.axis");
                double angle = Number(rot, "angle_deg", required: true);
                if (Math.Abs(angle) > 3600)
                    throw new ToolException("'rotation.angle_deg' must be within +/-3600.");
                double t = angle * Math.PI / 180.0, c = Math.Cos(t), sn = Math.Sin(t), v = 1 - c;
                // Rodrigues: columns are the images of the local axes.
                double[] x = { c + k[0] * k[0] * v, k[1] * k[0] * v + k[2] * sn, k[2] * k[0] * v - k[1] * sn };
                double[] y = { k[0] * k[1] * v - k[2] * sn, c + k[1] * k[1] * v, k[2] * k[1] * v + k[0] * sn };
                double[] z = { k[0] * k[2] * v + k[1] * sn, k[1] * k[2] * v - k[0] * sn, c + k[2] * k[2] * v };
                return (x, y, z, $"rotated {F(angle)} deg about ({F(k[0])}, {F(k[1])}, {F(k[2])})");
            }
            return (new double[] { 1, 0, 0 }, new double[] { 0, 1, 0 }, new double[] { 0, 0, 1 }, "identity orientation");
        }

        /// <summary>Local +X for a given +Z: (0,1,0) x z, or +X when z is parallel to Y.</summary>
        private static double[] DefaultX(double[] z)
        {
            double[] x = Cross(new double[] { 0, 1, 0 }, z);
            return Norm(x) < 1e-6 ? new double[] { 1, 0, 0 } : x;
        }

        private static (double[] X, double[] Y, double[] Z) FromXZ(double[] xIn, double[] zIn, string argument)
        {
            double[] z = Unit(zIn, argument);
            double dot = xIn[0] * z[0] + xIn[1] * z[1] + xIn[2] * z[2];
            double[] x = { xIn[0] - dot * z[0], xIn[1] - dot * z[1], xIn[2] - dot * z[2] };
            if (Norm(x) < 1e-9)
                throw new ToolException($"'{argument}': the X axis is parallel to the Z axis.");
            x = Unit(x, argument);
            return (x, Cross(z, x), z);
        }

        private static double[] Cross(double[] a, double[] b) =>
            new[] { a[1] * b[2] - a[2] * b[1], a[2] * b[0] - a[0] * b[2], a[0] * b[1] - a[1] * b[0] };

        private static double Norm(double[] v) => Math.Sqrt(v[0] * v[0] + v[1] * v[1] + v[2] * v[2]);

        private static double[] Unit(double[] v, string argument)
        {
            double n = Norm(v);
            if (n < 1e-12)
                throw new ToolException($"'{argument}' must not be the zero vector.");
            return new[] { v[0] / n, v[1] / n, v[2] / n };
        }

        internal static double Number(JsonObject a, string name, bool required)
        {
            JsonNode? node = a[name];
            if (node is null)
            {
                if (required)
                    throw new ToolException($"'{name}' is required.");
                return 0.0;
            }
            if (node is JsonValue v && node.GetValueKind() == JsonValueKind.Number && v.TryGetValue(out double d) && double.IsFinite(d))
                return d;
            throw new ToolException($"'{name}' must be a finite number.");
        }

        private static double Length(JsonObject a, string name, bool required)
        {
            double v = Number(a, name, required);
            if (v < MinLengthCm || v > MaxLengthCm)
                throw new ToolException($"'{name}' must be between {MinLengthCm} and {MaxLengthCm} cm (got {F(v)}).");
            return v;
        }

        private static double Positive(JsonObject a, string name, string at)
        {
            double v = Number(a, name, required: true);
            if (v < MinLengthCm || v > MaxLengthCm)
                throw new ToolException($"{at}.{name} must be between {MinLengthCm} and {MaxLengthCm} cm.");
            return v;
        }

        private static double Coordinate(JsonObject a, string name, bool required)
        {
            double v = Number(a, name, required);
            if (Math.Abs(v) > MaxLengthCm)
                throw new ToolException($"'{name}' must be within +/-{MaxLengthCm} cm.");
            return v;
        }

        private static void CheckCoordinates(double[] v, string name)
        {
            if (v.Any(c => Math.Abs(c) > MaxLengthCm))
                throw new ToolException($"'{name}' must be within +/-{MaxLengthCm} cm.");
        }

        internal static double[]? Vec3(JsonObject a, string name, bool required)
        {
            if (a[name] is null)
            {
                if (required)
                    throw new ToolException($"'{name}' is required.");
                return null;
            }
            return Numbers(a[name], 3, name);
        }

        private static double[] Vec2(JsonObject a, string name, string at)
        {
            if (a[name] is null)
                throw new ToolException($"{at}.{name} is required.");
            return Point2(a[name], $"{at}.{name}");
        }

        private static double[] Point2(JsonNode? node, string at)
        {
            double[] v = Numbers(node, 2, at);
            CheckCoordinates(v, at);
            return v;
        }

        private static double[] Numbers(JsonNode? node, int count, string at)
        {
            if (node is not JsonArray arr || arr.Count != count)
                throw new ToolException($"'{at}' must be an array of {count} numbers.");
            var v = new double[count];
            for (int i = 0; i < count; i++)
            {
                if (arr[i] is JsonValue jv && arr[i]!.GetValueKind() == JsonValueKind.Number && jv.TryGetValue(out double d) && double.IsFinite(d))
                    v[i] = d;
                else
                    throw new ToolException($"'{at}' must be an array of {count} finite numbers.");
            }
            return v;
        }

        private static JsonArray Arr(double[] v) => new JsonArray(v.Select(d => (JsonNode)JsonValue.Create(d)!).ToArray());

        private static string F(double v) => v.ToString("0.####", CultureInfo.InvariantCulture);
    }
}

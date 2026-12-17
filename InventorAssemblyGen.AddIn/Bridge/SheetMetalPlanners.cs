// Planning of the sheet metal tools (catalog: BridgeToolCatalog.General.cs; Inventor calls:
// SheetMetalBackend.cs). A part counts as sheet metal when the document's subtype is Sheet Metal,
// or when sheet_metal_convert runs on it earlier in the same batch.
#nullable enable
using System;
using System.IO;
using System.Text.Json.Nodes;
using InventorAssemblyGen.Core.Mcp.Bridge;

namespace InventorAssemblyGen.AddIn.Bridge
{
    internal static partial class CreateTools
    {
        /// <summary>Entry of the "subtype" name category that marks a sheet metal part.</summary>
        internal const string SheetMetalTag = "sheetmetal";

        private const double MaxSheetThicknessCm = 5.0;

        private static void RequireSheetMetal(DocPlan doc, string tool)
        {
            if (!doc.Names("subtype").Contains(SheetMetalTag))
                throw new ToolException($"'{tool}' needs a sheet metal part; run sheet_metal_convert on '{Path.GetFileName(doc.Path)}' first.");
        }

        private static PlannedOp PlanSheetMetalConvert(PlanState s, JsonObject a)
        {
            (string path, DocPlan doc) = Target(s, a, "part");
            double? thickness = a["thickness_cm"] is null ? null : Length(a, "thickness_cm", required: true);
            if (thickness > MaxSheetThicknessCm)
                throw new ToolException($"'thickness_cm' must be at most {F(MaxSheetThicknessCm)} cm for sheet metal (got {F(thickness.Value)}).");
            bool already = doc.Names("subtype").Contains(SheetMetalTag);
            doc.Names("subtype").Add(SheetMetalTag);
            doc.Modified = true;
            var exec = new JsonObject { ["_doc"] = path, ["thickness_cm"] = thickness is null ? null : JsonValue.Create(thickness.Value) };
            return ModelOp(path, "sheet_metal_convert", exec,
                (already ? "keep sheet metal" : "convert to sheet metal") + (thickness is null ? string.Empty : $", thickness {F(thickness.Value)} cm") + $" in {Path.GetFileName(path)}");
        }

        private static PlannedOp PlanSheetMetalFace(PlanState s, JsonObject a)
        {
            (string path, DocPlan doc, string sketch) = SketchTarget(s, a);
            RequireSheetMetal(doc, "sheet_metal_face");
            string? name = FeatureName(a, doc);
            var exec = new JsonObject { ["_doc"] = path, ["sketch"] = sketch, ["name"] = name };
            return ModelOp(path, "sheet_metal_face", exec, $"sheet metal face from {sketch}" + Named(name) + $" in {Path.GetFileName(path)}");
        }

        private static PlannedOp PlanSheetMetalContourFlange(PlanState s, JsonObject a)
        {
            (string path, DocPlan doc, string sketch) = SketchTarget(s, a);
            RequireSheetMetal(doc, "sheet_metal_contour_flange");
            double distance = Length(a, "distance_cm", required: true);
            string direction = Direction(a, "positive");
            string? name = FeatureName(a, doc);
            var exec = new JsonObject { ["_doc"] = path, ["sketch"] = sketch, ["distance_cm"] = distance, ["direction"] = direction, ["name"] = name };
            return ModelOp(path, "sheet_metal_contour_flange", exec,
                $"contour flange along {sketch}, {F(distance)} cm {direction}" + Named(name) + $" in {Path.GetFileName(path)}");
        }

        private static PlannedOp PlanSheetMetalFlange(PlanState s, JsonObject a)
        {
            (string path, DocPlan doc) = Target(s, a, "part");
            RequireSheetMetal(doc, "sheet_metal_flange");
            RequireBody(doc, "sheet_metal_flange");
            JsonObject selector = EdgeSelector(a["edges"], doc, "edges");
            double height = Length(a, "height_cm", required: true);
            double angle = a["angle_deg"] is null ? 90.0 : Number(a, "angle_deg", required: true);
            if (angle <= 0 || angle > 180)
                throw new ToolException("'angle_deg' must be greater than 0 and at most 180.");
            int maxEdges = Args.Int(a, "max_edges", 10, 1, 100);
            string? name = FeatureName(a, doc);
            var exec = new JsonObject
            {
                ["_doc"] = path, ["edges"] = selector, ["height_cm"] = height, ["angle_deg"] = angle, ["max_edges"] = maxEdges, ["name"] = name
            };
            return ModelOp(path, "sheet_metal_flange", exec,
                $"flange {F(height)} cm at {F(angle)} deg on edges {selector.ToJsonString()}" + Named(name) + $" in {Path.GetFileName(path)}");
        }

        private static PlannedOp PlanSheetMetalCut(PlanState s, JsonObject a)
        {
            (string path, DocPlan doc, string sketch) = SketchTarget(s, a);
            RequireSheetMetal(doc, "sheet_metal_cut");
            RequireBody(doc, "sheet_metal_cut");
            string? name = FeatureName(a, doc);
            var exec = new JsonObject { ["_doc"] = path, ["sketch"] = sketch, ["name"] = name };
            return ModelOp(path, "sheet_metal_cut", exec, $"cut {sketch} through the sheet" + Named(name) + $" in {Path.GetFileName(path)}");
        }

        private static PlannedOp PlanSheetMetalCornerRound(PlanState s, JsonObject a)
        {
            (string path, DocPlan doc) = Target(s, a, "part");
            RequireSheetMetal(doc, "sheet_metal_corner_round");
            RequireBody(doc, "sheet_metal_corner_round");
            JsonObject selector = EdgeSelector(a["edges"], doc, "edges");
            double radius = Length(a, "radius_cm", required: true);
            int maxEdges = Args.Int(a, "max_edges", 20, 1, 200);
            string? name = FeatureName(a, doc);
            var exec = new JsonObject { ["_doc"] = path, ["edges"] = selector, ["radius_cm"] = radius, ["max_edges"] = maxEdges, ["name"] = name };
            return ModelOp(path, "sheet_metal_corner_round", exec,
                $"corner round {F(radius)} cm on edges {selector.ToJsonString()}" + Named(name) + $" in {Path.GetFileName(path)}");
        }

        private static PlannedOp PlanSheetMetalFlatPattern(PlanState s, JsonObject a)
        {
            (string path, DocPlan doc) = Target(s, a, "part");
            RequireSheetMetal(doc, "sheet_metal_flat_pattern");
            RequireBody(doc, "sheet_metal_flat_pattern");
            doc.Modified = true;
            var exec = new JsonObject { ["_doc"] = path };
            return ModelOp(path, "sheet_metal_flat_pattern", exec, $"create or update the flat pattern of {Path.GetFileName(path)}");
        }
    }
}

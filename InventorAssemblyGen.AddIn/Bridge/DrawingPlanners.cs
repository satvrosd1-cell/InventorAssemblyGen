// Planning of create_drawing (catalog: BridgeToolCatalog.General.cs; Inventor calls: DrawingBackend.cs).
// A drawing is a new file, so it runs in the file phase after the modelling transaction, like the exports.
#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using InventorAssemblyGen.Core.Mcp.Bridge;

namespace InventorAssemblyGen.AddIn.Bridge
{
    internal static partial class CreateTools
    {
        internal static readonly string[] DrawingSheetSizes = { "A4", "A3", "A2", "A1", "A0" };
        internal static readonly string[] DrawingBaseViews = { "front", "back", "top", "bottom", "left", "right" };
        internal static readonly string[] DrawingProjections = { "top", "bottom", "left", "right", "iso" };
        internal static readonly string[] DrawingStyles = { "hidden_line_removed", "hidden_line", "shaded" };

        private static PlannedOp PlanCreateDrawing(PlanState s, JsonObject a)
        {
            (string model, DocPlan doc) = KnownDoc(s, a, "document", readable: true, ModelExt);
            bool assembly = doc.Kind == "assembly";
            string path = CreatePolicy.Writable(Args.RequiredStr(a, "path"), "path", ".idw", ".dwg");
            if (s.Backend.FindLoaded(path) is not null)
                throw new ToolException($"'{path}' is open in Inventor; it cannot be replaced while open.");
            bool overwrite = Args.Bool(a, "overwrite", false);
            CheckOutput(s, path, overwrite);

            string sheet = (Args.Str(a, "sheet_size") ?? "A3").ToUpperInvariant();
            if (!DrawingSheetSizes.Contains(sheet))
                throw new ToolException("'sheet_size' must be A4, A3, A2, A1 or A0.");
            string baseView = (Args.Str(a, "base_view") ?? "front").ToLowerInvariant();
            if (!DrawingBaseViews.Contains(baseView))
                throw new ToolException("'base_view' must be front, back, top, bottom, left or right.");
            string style = (Args.Str(a, "style") ?? "hidden_line_removed").ToLowerInvariant();
            if (!DrawingStyles.Contains(style))
                throw new ToolException("'style' must be hidden_line_removed, hidden_line or shaded.");

            List<string> projected = a["projected_views"] is null
                ? new List<string> { "top", "right", "iso" }
                : StringList(a["projected_views"], "projected_views").Select(v => v.ToLowerInvariant()).ToList();
            foreach (string v in projected)
                if (!DrawingProjections.Contains(v))
                    throw new ToolException($"'projected_views' entries must be top, bottom, left, right or iso (got '{v}').");
            if (projected.Distinct().Count() != projected.Count)
                throw new ToolException("'projected_views' lists a view twice.");
            if (projected.Count(v => v is "left" or "right") > 1 || projected.Count(v => v is "top" or "bottom") > 1)
                throw new ToolException("'projected_views' takes at most one of left/right and one of top/bottom (there is one place on each side of the base view).");

            double? scale = null;
            if (a["scale"] is not null)
            {
                scale = Number(a, "scale", required: true);
                if (scale <= 0 || scale > 100)
                    throw new ToolException("'scale' must be greater than 0 and at most 100 (0.5 means 1:2).");
            }

            bool partsList = Args.Bool(a, "parts_list", assembly);
            bool balloons = Args.Bool(a, "balloons", assembly);
            if ((partsList || balloons) && !assembly)
                throw new ToolException("'parts_list' and 'balloons' need an assembly; this is a part.");
            if (balloons && !partsList)
                throw new ToolException("'balloons' needs 'parts_list' (balloons are numbered from it).");
            bool flat = Args.Bool(a, "flat_pattern_view", false);
            if (flat)
                RequireSheetMetal(doc, "create_drawing flat_pattern_view");
            bool dims = Args.Bool(a, "retrieve_dimensions", false);

            string? pdf = Args.Str(a, "pdf_path");
            if (pdf is not null)
            {
                pdf = CreatePolicy.Writable(pdf, "pdf_path", ".pdf");
                CheckOutput(s, pdf, overwrite);
            }
            s.FileTargets.Add(path);
            if (pdf is not null)
                s.FileTargets.Add(pdf);

            var exec = new JsonObject
            {
                ["path"] = path,
                ["sheet_size"] = sheet,
                ["base_view"] = baseView,
                ["projected_views"] = new JsonArray(projected.Select(v => (JsonNode?)JsonValue.Create(v)).ToArray()),
                ["style"] = style,
                ["scale"] = scale is null ? null : JsonValue.Create(scale.Value),
                ["parts_list"] = partsList,
                ["balloons"] = balloons,
                ["flat_pattern_view"] = flat,
                ["retrieve_dimensions"] = dims
            };
            string what = $"{baseView} view" + (projected.Count > 0 ? " + " + string.Join(", ", projected) : string.Empty)
                + (partsList ? ", parts list" : string.Empty) + (balloons ? ", balloons" : string.Empty)
                + (flat ? ", flat pattern sheet" : string.Empty) + (dims ? ", model dimensions" : string.Empty);

            return new PlannedOp
            {
                Phase = OpPhase.File,
                Summary = $"create drawing {path} of {Path.GetFileName(model)} on {sheet}: {what}" + (pdf is null ? string.Empty : $"; PDF to {pdf}"),
                Preview = new JsonObject { ["document"] = model, ["path"] = path, ["options"] = exec.DeepClone(), ["pdf_path"] = pdf },
                Apply = rt =>
                {
                    object? m = rt.Docs.TryGetValue(model, out object? known) ? known : rt.B.FindLoaded(model);
                    m ??= rt.B.Open(model, false);
                    JsonObject result = new JsonObject();
                    object md = m;
                    rt.WriteFile(path, overwrite, () => result = rt.B.Model("create_drawing", md, exec, null));
                    if (pdf is not null)
                    {
                        object? drawing = rt.B.FindLoaded(path) ?? throw new ToolException($"The new drawing '{path}' is not loaded, so it cannot be exported.");
                        rt.WriteFile(pdf, overwrite, () => rt.B.Export("pdf", drawing, pdf));
                        result["pdf"] = pdf;
                    }
                    result["drawing"] = path;
                    return result;
                }
            };
        }

        private static List<string> StringList(JsonNode? node, string at)
        {
            if (node is not JsonArray arr)
                throw new ToolException($"'{at}' must be an array of strings.");
            var list = new List<string>();
            foreach (JsonNode? item in arr)
            {
                if (item is not JsonValue v || !v.TryGetValue(out string? text) || string.IsNullOrWhiteSpace(text))
                    throw new ToolException($"'{at}' must be an array of strings.");
                list.Add(text.Trim());
            }
            return list;
        }
    }
}

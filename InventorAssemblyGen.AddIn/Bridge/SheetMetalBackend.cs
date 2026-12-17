// Inventor API calls of the sheet metal tools (planning: SheetMetalPlanners.cs). Main thread only.
#nullable enable
using System;
using System.Text.Json.Nodes;
using InventorAssemblyGen.Core.Mcp.Bridge;
using Inv = Inventor;
using static InventorAssemblyGen.AddIn.Bridge.InvHelp;

namespace InventorAssemblyGen.AddIn.Bridge
{
    internal sealed partial class InventorModelBackend
    {
        /// <summary>PartDocument.SubType of a sheet metal part.</summary>
        internal const string SheetMetalSubType = "{9C464203-9BAE-11D3-8BAD-0060B0CE6BB4}";

        private const string FlatPatternDxfFormat = "FLAT PATTERN DXF?AcadVersion=2018&OuterProfileLayer=OUTER&InteriorProfilesLayer=INNER&BendUpLayer=BEND_UP&BendDownLayer=BEND_DOWN";

        internal static bool IsSheetMetal(object document) =>
            document is Inv.PartDocument part &&
            string.Equals(Safe(() => part.SubType, string.Empty), SheetMetalSubType, StringComparison.OrdinalIgnoreCase);

        private static Inv.SheetMetalComponentDefinition Sheet(object document)
        {
            if (!IsSheetMetal(document))
                throw new ToolException("This part is not sheet metal; run sheet_metal_convert first.");
            return (Inv.SheetMetalComponentDefinition)((Inv.PartDocument)document).ComponentDefinition;
        }

        private static Inv.SheetMetalFeatures SheetFeatures(Inv.SheetMetalComponentDefinition cd) => (Inv.SheetMetalFeatures)cd.Features;

        private JsonObject SheetConvert(object document, JsonObject x)
        {
            var doc = (Inv.PartDocument)document;
            bool converted = false;
            if (!IsSheetMetal(doc))
            {
                doc.SubType = SheetMetalSubType;
                converted = true;
            }
            var cd = (Inv.SheetMetalComponentDefinition)doc.ComponentDefinition;
            if (x["thickness_cm"] is JsonNode thickness)
            {
                cd.UseSheetMetalStyleThickness = false;
                cd.Thickness.Value = (double)thickness;
            }
            return new JsonObject
            {
                ["sheetMetal"] = true,
                ["converted"] = converted,
                ["thickness"] = Safe(() => (string?)cd.Thickness.Expression, null),
                ["thickness_cm"] = Safe(() => (double?)cd.Thickness.Value, null)
            };
        }

        private JsonObject SheetFace(object document, JsonObject x)
        {
            Inv.SheetMetalComponentDefinition cd = Sheet(document);
            Inv.PlanarSketch sk = cd.Sketches[(string)x["sketch"]!];
            Inv.FaceFeatures faces = SheetFeatures(cd).FaceFeatures;
            object feature = faces.Add(faces.CreateFaceFeatureDefinition(sk.Profiles.AddForSolid()));
            return Finish(Part(document), feature, x);
        }

        private JsonObject SheetContourFlange(object document, JsonObject x)
        {
            Inv.SheetMetalComponentDefinition cd = Sheet(document);
            Inv.PartComponentDefinition pcd = Part(document);
            Inv.PlanarSketch sk = cd.Sketches[(string)x["sketch"]!];
            object start = sk.SketchLines.Count > 0 ? (object)sk.SketchLines[1]
                : sk.SketchArcs.Count > 0 ? (object)sk.SketchArcs[1]
                : throw new ToolException($"Sketch '{sk.Name}' has no line or arc to follow.");
            Inv.Path path = pcd.Features.CreatePath(start);
            Inv.ContourFlangeFeatures flanges = SheetFeatures(cd).ContourFlangeFeatures;
            Inv.ContourFlangeDefinition def = flanges.CreateContourFlangeDefinition(path);
            def.SetDistanceExtent((double)x["distance_cm"]!, Dir((string)x["direction"]!));
            object feature = flanges.Add(def);
            return Finish(pcd, feature, x);
        }

        private Inv.EdgeCollection SheetEdges(Inv.PartComponentDefinition pcd, JsonObject x)
        {
            Inv.EdgeCollection edges = EdgeSelection.Select(_app, pcd, (JsonObject)x["edges"]!, null);
            int max = (int)x["max_edges"]!;
            if (edges.Count == 0)
                throw new ToolException($"No edge matches {x["edges"]!.ToJsonString()}.");
            if (edges.Count > max)
                throw new ToolException($"{edges.Count} edges match {x["edges"]!.ToJsonString()}, more than max_edges={max}.");
            return edges;
        }

        private JsonObject SheetFlange(object document, JsonObject x)
        {
            Inv.SheetMetalComponentDefinition cd = Sheet(document);
            Inv.PartComponentDefinition pcd = Part(document);
            Inv.EdgeCollection edges = SheetEdges(pcd, x);
            Inv.FlangeFeatures flanges = SheetFeatures(cd).FlangeFeatures;
            // Argument order verified on Inventor 2027: (edges, angle, distance).
            Inv.FlangeDefinition def = flanges.CreateFlangeDefinition(edges, Deg((double)x["angle_deg"]!), (double)x["height_cm"]!);
            object feature = flanges.Add(def);
            JsonObject r = Finish(pcd, feature, x);
            r["edges"] = edges.Count;
            return r;
        }

        private JsonObject SheetCut(object document, JsonObject x)
        {
            Inv.SheetMetalComponentDefinition cd = Sheet(document);
            Inv.PlanarSketch sk = cd.Sketches[(string)x["sketch"]!];
            Inv.CutFeatures cuts = SheetFeatures(cd).CutFeatures;
            Inv.CutDefinition def = cuts.CreateCutDefinition(sk.Profiles.AddForSolid());
            // The default extent is one thickness on one side of the sketch, which misses the sheet when the
            // sketch plane is on its other face (Inventor then reports kDriverLostHealth). Cut through both ways.
            def.SetThroughAllExtent(Inv.PartFeatureExtentDirectionEnum.kSymmetricExtentDirection);
            object feature = cuts.Add(def);
            return Finish(Part(document), feature, x);
        }

        private JsonObject SheetCornerRound(object document, JsonObject x)
        {
            Inv.SheetMetalComponentDefinition cd = Sheet(document);
            Inv.PartComponentDefinition pcd = Part(document);
            Inv.EdgeCollection edges = SheetEdges(pcd, x);
            Inv.CornerRoundFeatures rounds = SheetFeatures(cd).CornerRoundFeatures;
            object feature = rounds.Add(rounds.CreateCornerRoundDefinition(edges, (double)x["radius_cm"]!));
            JsonObject r = Finish(pcd, feature, x);
            r["edges"] = edges.Count;
            return r;
        }

        private static bool EnsureFlatPattern(Inv.SheetMetalComponentDefinition cd)
        {
            if (cd.HasFlatPattern)
                return false;
            cd.Unfold();
            cd.FlatPattern.ExitEdit();
            return true;
        }

        private JsonObject SheetFlatPattern(object document, JsonObject x)
        {
            Inv.SheetMetalComponentDefinition cd = Sheet(document);
            bool created = EnsureFlatPattern(cd);
            Inv.FlatPattern fp = cd.FlatPattern;
            return new JsonObject
            {
                ["flatPattern"] = true,
                ["created"] = created,
                ["length_cm"] = Safe(() => (double?)fp.Length, null),
                ["width_cm"] = Safe(() => (double?)fp.Width, null),
                ["bends"] = Safe(() => (int?)fp.FlatBendResults.Count, null),
                ["thickness"] = Safe(() => (string?)cd.Thickness.Expression, null)
            };
        }

        /// <summary>Writes the flat pattern (created first when missing) as DXF.</summary>
        private static void ExportFlatPatternDxf(object document, string path)
        {
            Inv.SheetMetalComponentDefinition cd = Sheet(document);
            EnsureFlatPattern(cd);
            cd.FlatPattern.DataIO.WriteDataToFile(FlatPatternDxfFormat, path);
        }
    }
}

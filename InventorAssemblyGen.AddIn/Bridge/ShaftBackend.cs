// Inventor calls of create_shaft (planning: ShaftPlanners.cs). The shaft is a new part: one closed
// half profile on the XY plane (axis along part X from 0, steps per section, 45-degree end chamfers)
// revolved full about the X axis, then retaining-ring grooves revolved as one cut. Main thread only.
#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;
using InventorAssemblyGen.Core.Mcp.Bridge;
using Inv = Inventor;
using static InventorAssemblyGen.AddIn.Bridge.InvHelp;

namespace InventorAssemblyGen.AddIn.Bridge
{
    internal sealed partial class InventorModelBackend
    {
        private JsonObject ShaftPart(JsonObject x)
        {
            var sections = ((JsonArray)x["sections_cm"]!).Select(n => ((double)n![0]!, (double)n[1]!)).ToList();
            var grooves = ((JsonArray)x["grooves_cm"]!).Select(n => ((double)n![0]!, (double)n[1]!, (double)n[2]!)).ToList();
            double c = (double)x["chamfer_cm"]!;
            double total = sections.Sum(t => t.Item2);

            string template = Safe(() => _app.FileManager.GetTemplateFile(Inv.DocumentTypeEnum.kPartDocumentObject,
                Inv.SystemOfMeasureEnum.kMetricSystemOfMeasure, Inv.DraftingStandardEnum.kISO_DraftingStandard), string.Empty);
            var part = (Inv.PartDocument)_app.Documents.Add(Inv.DocumentTypeEnum.kPartDocumentObject, template, false);
            try
            {
                Inv.PartComponentDefinition pd = part.ComponentDefinition;
                Inv.WorkPlane xy = pd.WorkPlanes[3];
                Inv.WorkAxis axis = pd.WorkAxes[1];

                // Half profile: start on the axis, up the first end face, along each section, down the last end face.
                var pts = new List<(double X, double Y)> { (0, 0) };
                double r0 = sections[0].Item1 / 2, rn = sections[^1].Item1 / 2;
                if (c > 0) { pts.Add((0, r0 - c)); pts.Add((c, r0)); }
                else pts.Add((0, r0));
                double at = 0;
                for (int i = 0; i < sections.Count; i++)
                {
                    double r = sections[i].Item1 / 2;
                    if (i > 0)
                        pts.Add((at, r));
                    at += sections[i].Item2;
                    if (i < sections.Count - 1)
                        pts.Add((at, r));
                }
                if (c > 0) { pts.Add((total - c, rn)); pts.Add((total, rn - c)); }
                else pts.Add((total, rn));
                pts.Add((total, 0));
                var clean = new List<(double X, double Y)>();
                foreach (var p in pts)
                    if (clean.Count == 0 || Math.Abs(clean[^1].X - p.X) > 1e-7 || Math.Abs(clean[^1].Y - p.Y) > 1e-7)
                        clean.Add(p);

                Inv.PlanarSketch sk = pd.Sketches.Add(xy, false);
                sk.Name = "Shaft profile";
                Polygon(sk, clean);
                object body = pd.Features.RevolveFeatures.AddFull(sk.Profiles.AddForSolid(), axis, Inv.PartFeatureOperationEnum.kNewBodyOperation);
                Safe(() => { ((dynamic)body).Name = "Shaft"; return true; }, false);
                CheckHealth(body, "the shaft body");

                if (grooves.Count > 0)
                {
                    Inv.PlanarSketch gs = pd.Sketches.Add(xy, false);
                    gs.Name = "Shaft grooves";
                    foreach (var (g0, w, gd) in grooves)
                    {
                        double top = RadiusOver(sections, g0, g0 + w) + 0.1;
                        Polygon(gs, new List<(double, double)> { (g0, gd / 2), (g0 + w, gd / 2), (g0 + w, top), (g0, top) });
                    }
                    object cut = pd.Features.RevolveFeatures.AddFull(gs.Profiles.AddForSolid(), axis, Inv.PartFeatureOperationEnum.kCutOperation);
                    Safe(() => { ((dynamic)cut).Name = "Ring grooves"; return true; }, false);
                    CheckHealth(cut, "the ring grooves");
                }

                string? materialName = (string?)x["material"];
                if (materialName is not null)
                    part.ActiveMaterial = MaterialAsset((Inv._Document)part, materialName);
                string desc = "Shaft " + string.Join(" / ", sections.Select(t =>
                    string.Format(CultureInfo.InvariantCulture, "D{0:0.###}x{1:0.###}", t.Item1 * 10, t.Item2 * 10)));
                Safe(() => { part.PropertySets["Design Tracking Properties"]["Description"].Value = desc; return true; }, false);
                part.Update();
                double volume = Safe(() => pd.MassProperties.Volume, 0);
                double mass = Safe(() => pd.MassProperties.Mass, 0);
                part.SaveAs((string)x["file"]!, false);
                return new JsonObject
                {
                    ["description"] = desc,
                    ["length_mm"] = Math.Round(total * 10, 3),
                    ["volume_cm3"] = Math.Round(volume, 4),
                    ["mass_kg"] = Math.Round(mass, 4),
                    ["material"] = Safe(() => part.ActiveMaterial.DisplayName, materialName ?? string.Empty),
                    ["grooves"] = grooves.Count
                };
            }
            finally
            {
                part.Close(true);
            }
        }

        /// <summary>Closed polygon of sketch lines through points given in model X/Y (the sketch is on XY).</summary>
        private void Polygon(Inv.PlanarSketch sk, IList<(double X, double Y)> pts)
        {
            Inv.Point2d P(int i) => sk.ModelToSketchSpace(_app.TransientGeometry.CreatePoint(pts[i].X, pts[i].Y, 0));
            Inv.SketchLine first = sk.SketchLines.AddByTwoPoints(P(0), P(1));
            Inv.SketchLine last = first;
            for (int i = 2; i < pts.Count; i++)
                last = sk.SketchLines.AddByTwoPoints(last.EndSketchPoint, P(i));
            sk.SketchLines.AddByTwoPoints(last.EndSketchPoint, first.StartSketchPoint);
        }

        /// <summary>Largest section radius between two positions along the shaft (cm).</summary>
        private static double RadiusOver(List<(double D, double L)> sections, double from, double to)
        {
            double at = 0, r = 0;
            foreach (var (d, l) in sections)
            {
                if (at < to && at + l > from)
                    r = Math.Max(r, d / 2);
                at += l;
            }
            return r;
        }

        private static void CheckHealth(object feature, string what)
        {
            string health;
            try
            {
                health = HealthName((object?)((dynamic)feature).HealthStatus) ?? "unknown";
            }
            catch (Exception ex)
            {
                // Inside an assembly transaction Inventor can't report the health of a feature in a part
                // ("Value does not fall within the expected range"); the callers check the geometry instead.
                _ = ex;
                return;
            }
            if (health != "kUpToDateHealth")
                throw new ToolException($"Inventor could not build {what} (feature health {health}).", BridgeErrorCodes.InventorError);
        }
    }
}

// Inventor calls of create_bevel_gear and create_worm_drive (planning and gear numbers: BevelWormPlanners.cs).
// loft_gap_part: a revolved blank (polygon of [r, z] points, cm, about part Z), one tooth gap cut as a loft
// between closed sections on planes z = const (similar sections towards a cone apex for a bevel gear, sections
// turned along the helix for a worm wheel), and a circular pattern of that cut. worm_part: a core cylinder with
// a straight-flank (ZA) thread coiled on it, one coil per start, trimmed to the worm length. Main thread only.
#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using InventorAssemblyGen.Core.Mcp.Bridge;
using Inv = Inventor;
using static InventorAssemblyGen.AddIn.Bridge.InvHelp;

namespace InventorAssemblyGen.AddIn.Bridge
{
    internal sealed partial class InventorModelBackend
    {
        /// <summary>Draws a closed loop of points (cm, on the sketch's plane z) as runs between corners: splines, or lines where a run has no inner points.</summary>
        private void DrawLoopAt(Inv.PlanarSketch sk, List<(double X, double Y)> pts, int[] corners, double z)
        {
            Inv.Point2d P(int i) => sk.ModelToSketchSpace(P3(pts[i].X, pts[i].Y, z));
            var cuts = corners.Where(c => c >= 0 && c < pts.Count).Distinct().OrderBy(c => c).ToList();
            var ends = cuts.Select(c => sk.SketchPoints.Add(P(c), false)).ToList();
            for (int k = 0; k < cuts.Count; k++)
            {
                int from = cuts[k], to = k + 1 < cuts.Count ? cuts[k + 1] : cuts[0] + pts.Count;
                Inv.SketchPoint a = ends[k], b = ends[(k + 1) % cuts.Count];
                var inner = new List<Inv.Point2d>();
                for (int i = from + 1; i < to; i++)
                    inner.Add(P(i % pts.Count));
                if (inner.Count == 0)
                {
                    sk.SketchLines.AddByTwoPoints(a, b);
                    continue;
                }
                try
                {
                    Inv.ObjectCollection fit = _app.TransientObjects.CreateObjectCollection();
                    fit.Add(a);
                    foreach (Inv.Point2d p in inner)
                        fit.Add(p);
                    fit.Add(b);
                    sk.SketchSplines.Add(fit);
                }
                catch (COMException)
                {
                    Inv.SketchLine? last = null;
                    for (int i = 0; i <= inner.Count; i++)
                        last = sk.SketchLines.AddByTwoPoints(i == 0 ? a : (object)last!.EndSketchPoint, i == inner.Count ? b : (object)inner[i]);
                }
            }
        }

        private static List<(double X, double Y)> Pairs(JsonNode? n) =>
            ((JsonArray)n!).Select(p => ((double)p![0]!, (double)p[1]!)).ToList();

        private Inv.RevolveFeature RevolveBlank(Inv.PartComponentDefinition pd, List<(double X, double Y)> rz, string name)
        {
            Inv.PlanarSketch sk = pd.Sketches.Add(pd.WorkPlanes[2], false);
            sk.Name = name + " profile";
            var corners = rz.Select(p => sk.SketchPoints.Add(sk.ModelToSketchSpace(P3(p.X, 0, p.Y)), false)).ToList();
            for (int i = 0; i < corners.Count; i++)
                sk.SketchLines.AddByTwoPoints(corners[i], corners[(i + 1) % corners.Count]);
            Inv.RevolveFeature body = pd.Features.RevolveFeatures.AddFull(sk.Profiles.AddForSolid(), pd.WorkAxes[3], Inv.PartFeatureOperationEnum.kNewBodyOperation);
            Safe(() => { body.Name = name; return true; }, false);
            CheckHealth(body, "the " + name.ToLowerInvariant());
            return body;
        }

        private JsonObject FinishPart(Inv.PartDocument part, JsonObject x)
        {
            Inv.PartComponentDefinition pd = part.ComponentDefinition;
            string? materialName = (string?)x["material"];
            if (materialName is not null)
                part.ActiveMaterial = MaterialAsset((Inv._Document)part, materialName);
            Safe(() => { part.PropertySets["Design Tracking Properties"]["Description"].Value = (string)x["description"]!; return true; }, false);
            part.Update();
            double volume = Safe(() => pd.MassProperties.Volume, 0);
            double mass = Safe(() => pd.MassProperties.Mass, 0);
            part.SaveAs((string)x["file"]!, false);
            return new JsonObject
            {
                ["volume_cm3"] = Math.Round(volume, 4),
                ["mass_kg"] = Math.Round(mass, 4),
                ["material"] = Safe(() => part.ActiveMaterial.DisplayName, materialName ?? string.Empty)
            };
        }

        private Inv.PartDocument NewPartDocument()
        {
            string template = Safe(() => _app.FileManager.GetTemplateFile(Inv.DocumentTypeEnum.kPartDocumentObject,
                Inv.SystemOfMeasureEnum.kMetricSystemOfMeasure, Inv.DraftingStandardEnum.kISO_DraftingStandard), string.Empty);
            return (Inv.PartDocument)_app.Documents.Add(Inv.DocumentTypeEnum.kPartDocumentObject, template, false);
        }

        private JsonObject LoftGapPart(JsonObject x)
        {
            Inv.PartDocument part = NewPartDocument();
            string stage = "blank";
            try
            {
                Inv.PartComponentDefinition pd = part.ComponentDefinition;
                RevolveBlank(pd, Pairs(x["blank_rz_cm"]), (string)x["blank_name"]!);

                stage = "tooth gap sections";
                Inv.ObjectCollection sections = _app.TransientObjects.CreateObjectCollection();
                int i = 0;
                foreach (JsonNode? sec in (JsonArray)x["sections"]!)
                {
                    double z = (double)sec!["z_cm"]!;
                    Inv.WorkPlane plane = pd.WorkPlanes.AddByPlaneAndOffset(pd.WorkPlanes[3], z, false);
                    plane.Visible = false;
                    Inv.PlanarSketch sk = pd.Sketches.Add(plane, false);
                    sk.Name = $"Tooth gap {++i}";
                    DrawLoopAt(sk, Pairs(sec["points_cm"]), ((JsonArray)sec["corners"]!).Select(n => (int)n!).ToArray(), z);
                    sections.Add(sk.Profiles.AddForSolid());
                }

                stage = "tooth gap loft";
                Inv.LoftDefinition def = pd.Features.LoftFeatures.CreateLoftDefinition(sections, Inv.PartFeatureOperationEnum.kCutOperation);
                Inv.LoftFeature gap = pd.Features.LoftFeatures.Add(def);
                Safe(() => { gap.Name = "Tooth gap"; return true; }, false);
                CheckHealth(gap, "the tooth gap");

                stage = "tooth pattern";
                Inv.ObjectCollection parents = _app.TransientObjects.CreateObjectCollection();
                parents.Add(gap);
                int teeth = (int)x["teeth"]!;
                Inv.CircularPatternFeature pattern = pd.Features.CircularPatternFeatures.Add(parents, pd.WorkAxes[3], true, teeth, 2 * Math.PI, true, Inv.PatternComputeTypeEnum.kIdenticalCompute);
                Safe(() => { pattern.Name = "Teeth"; return true; }, false);
                CheckHealth(pattern, "the tooth pattern");
                return FinishPart(part, x);
            }
            catch (COMException ex)
            {
                throw new ToolException($"Inventor could not build the gear at step '{stage}': {ex.Message}", BridgeErrorCodes.InventorError);
            }
            finally
            {
                part.Close(true);
            }
        }

        private JsonObject WormPart(JsonObject x)
        {
            Inv.PartDocument part = NewPartDocument();
            string stage = "core";
            try
            {
                Inv.PartComponentDefinition pd = part.ComponentDefinition;
                double len = (double)x["length_cm"]!, rf = (double)x["rf_cm"]!, ra = (double)x["ra_cm"]!, r1 = (double)x["r1_cm"]!;
                double px = (double)x["px_cm"]!, lead = (double)x["lead_cm"]!, alpha = (double)x["alpha_rad"]!, zs = (double)x["zs_cm"]!;
                double bore = (double)x["bore_cm"]!;
                int starts = (int)x["starts"]!;
                RevolveBlank(pd, new List<(double, double)> { (bore / 2, 0), (rf, 0), (rf, len), (bore / 2, len) }, "Worm core");

                stage = "thread";
                double rIn = rf - 0.1 * (ra - r1);
                double W(double r) => px / 4 - (r - r1) * Math.Tan(alpha);
                double revs = (len - zs + 2 * px) / lead + 0.5;
                Inv.CoilFeature MakeCoil(double z0, bool reversed, bool cw)
                {
                    Inv.PlanarSketch sk = pd.Sketches.Add(pd.WorkPlanes[2], false);
                    sk.Name = "Thread profile";
                    var c = new[] { (rIn, z0 - W(rIn)), (ra, z0 - W(ra)), (ra, z0 + W(ra)), (rIn, z0 + W(rIn)) }
                        .Select(p => sk.SketchPoints.Add(sk.ModelToSketchSpace(P3(p.Item1, 0, p.Item2)), false)).ToList();
                    for (int i = 0; i < 4; i++)
                        sk.SketchLines.AddByTwoPoints(c[i], c[(i + 1) % 4]);
                    return pd.Features.CoilFeatures.AddByPitchAndRevolution(sk.Profiles.AddForSolid(), pd.WorkAxes[3], lead, revs,
                        Inv.PartFeatureOperationEnum.kJoinOperation, reversed, cw);
                }
                // First start: find the coil direction (it must climb +Z) and hand (right hand: the thread centre is at
                // z0 + lead/4 a quarter turn counter-clockwise from +X), then repeat for the other starts.
                bool rev = false, cw = false;
                Inv.CoilFeature coil = MakeCoil(zs, rev, cw);
                if (pd.SurfaceBodies[1].RangeBox.MaxPoint.Z < len)
                {
                    coil.Delete(false, false, false);
                    rev = true;
                    coil = MakeCoil(zs, rev, cw);
                }
                double zProbe = zs + lead / 4 + Math.Ceiling((len / 2 - zs - lead / 4) / lead) * lead;
                if (!Inside(pd, new[] { 0, r1, zProbe }))
                {
                    coil.Delete(false, false, false);
                    cw = true;
                    coil = MakeCoil(zs, rev, cw);
                    if (!Inside(pd, new[] { 0, r1, zProbe }))
                        throw new ToolException("The worm thread did not come out right-handed.", BridgeErrorCodes.InventorError);
                }
                CheckHealth(coil, "the worm thread");
                if (starts > 1)
                {
                    // More starts: the same thread turned by 360/starts degrees (a shift of one axial pitch along the lead).
                    stage = "thread starts";
                    Inv.ObjectCollection parents = _app.TransientObjects.CreateObjectCollection();
                    parents.Add(coil);
                    Inv.CircularPatternFeature more;
                    try
                    {
                        more = pd.Features.CircularPatternFeatures.Add(parents, pd.WorkAxes[3], true, starts, 2 * Math.PI, true, Inv.PatternComputeTypeEnum.kIdenticalCompute);
                    }
                    catch (COMException)
                    {
                        more = pd.Features.CircularPatternFeatures.Add(parents, pd.WorkAxes[3], true, starts, 2 * Math.PI, true, Inv.PatternComputeTypeEnum.kAdjustToModelCompute);
                    }
                    CheckHealth(more, "the worm thread starts");
                }

                stage = "trim ends";
                double big = ra + 1;
                Inv.PlanarSketch low = pd.Sketches.Add(pd.WorkPlanes[3], false);
                low.SketchCircles.AddByCenterRadius(low.ModelToSketchSpace(P3(0, 0, 0)), big);
                pd.Features.ExtrudeFeatures.AddByDistanceExtent(low.Profiles.AddForSolid(), lead + 4 * px,
                    Inv.PartFeatureExtentDirectionEnum.kNegativeExtentDirection, Inv.PartFeatureOperationEnum.kCutOperation);
                Inv.WorkPlane top = pd.WorkPlanes.AddByPlaneAndOffset(pd.WorkPlanes[3], len, false);
                top.Visible = false;
                Inv.PlanarSketch high = pd.Sketches.Add(top, false);
                high.SketchCircles.AddByCenterRadius(high.ModelToSketchSpace(P3(0, 0, len)), big);
                pd.Features.ExtrudeFeatures.AddByDistanceExtent(high.Profiles.AddForSolid(), lead + 4 * px,
                    Inv.PartFeatureExtentDirectionEnum.kPositiveExtentDirection, Inv.PartFeatureOperationEnum.kCutOperation);
                // RangeBox is loose on coils, so probe just past both ends instead.
                double rMid = (rf + ra) / 2;
                for (int i = 0; i < 12; i++)
                {
                    double ang = i * Math.PI / 6;
                    if (Inside(pd, new[] { rMid * Math.Cos(ang), rMid * Math.Sin(ang), -0.02 }) || Inside(pd, new[] { rMid * Math.Cos(ang), rMid * Math.Sin(ang), len + 0.02 }))
                        throw new ToolException("The worm ends did not trim to the worm length.", BridgeErrorCodes.InventorError);
                }
                return FinishPart(part, x);
            }
            catch (COMException ex)
            {
                throw new ToolException($"Inventor could not build the worm at step '{stage}': {ex.Message}", BridgeErrorCodes.InventorError);
            }
            finally
            {
                part.Close(true);
            }
        }
    }
}

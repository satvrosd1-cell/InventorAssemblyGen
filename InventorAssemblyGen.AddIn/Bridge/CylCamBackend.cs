// Inventor calls of create_cylindrical_cam (planning and cam motion: CylCamPlanners.cs): a cylinder along part Z
// with the follower groove engraved and wrapped onto its outer face. The groove band is given developed (arc length
// on the outer surface, z) in four overlapping quarters, each sketched on the plane tangent at its middle and
// engraved with wrap-to-face. Main thread only.
#nullable enable
using System;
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
        private JsonObject CylinderCamPart(JsonObject x)
        {
            Inv.PartDocument part = NewPartDocument();
            string stage = "cylinder";
            try
            {
                Inv.PartComponentDefinition pd = part.ComponentDefinition;
                double r = (double)x["r_cm"]!, len = (double)x["length_cm"]!, bore = (double)x["bore_cm"]!, depth = (double)x["depth_cm"]!;
                RevolveBlank(pd, new System.Collections.Generic.List<(double, double)> { (bore / 2, 0), (r, 0), (r, len), (bore / 2, len) }, "Cam cylinder");
                Inv.Face? Outer()
                {
                    foreach (Inv.Face f in pd.SurfaceBodies[1].Faces)
                        if (f.SurfaceType == Inv.SurfaceTypeEnum.kCylinderSurface && Math.Abs(((Inv.Cylinder)f.Geometry).Radius - r) < 1e-4)
                            return f;
                    return null;
                }

                int q = 0;
                foreach (JsonNode? quarter in (JsonArray)x["quarters"]!)
                {
                    stage = $"groove quarter {++q}";
                    double tc = (double)quarter!["center_rad"]!;
                    double[] o = { r * Math.Cos(tc), r * Math.Sin(tc), 0 }, t = { -Math.Sin(tc), Math.Cos(tc), 0 }, zz = { 0, 0, 1 };
                    Inv.WorkPlane plane = pd.WorkPlanes.AddFixed(Pt(o), Uv(t), Uv(zz), false);
                    plane.Visible = false;
                    Inv.PlanarSketch sk = pd.Sketches.Add(plane, false);
                    sk.Name = $"Groove {q}";
                    var pts = Pairs(quarter["points_cm"]).Select(p => (o[0] + p.X * t[0], o[1] + p.X * t[1], p.Y)).ToList();
                    int[] corners = ((JsonArray)quarter["corners"]!).Select(n => (int)n!).ToArray();
                    DrawLoopModel(sk, pts, corners);
                    Inv.Face face = Outer() ?? throw new ToolException("The cam cylinder lost its outer face.", BridgeErrorCodes.InventorError);
                    double before = pd.MassProperties.Volume;
                    Inv.EmbossFeature cut = pd.Features.EmbossFeatures.AddEngraveFromFace(sk.Profiles.AddForSolid(), depth,
                        Inv.PartFeatureExtentDirectionEnum.kNegativeExtentDirection, null, face);
                    if (before - pd.MassProperties.Volume <= 1e-6)
                    {
                        cut.Delete(true, false, false);
                        cut = pd.Features.EmbossFeatures.AddEngraveFromFace(sk.Profiles.AddForSolid(), depth,
                            Inv.PartFeatureExtentDirectionEnum.kPositiveExtentDirection, null, Outer());
                        if (before - pd.MassProperties.Volume <= 1e-6)
                            throw new ToolException($"The groove quarter {q} did not cut the cylinder.", BridgeErrorCodes.InventorError);
                    }
                    Safe(() => { cut.Name = $"Groove {q}"; return true; }, false);
                    CheckHealth(cut, "the cam groove");
                }
                return FinishPart(part, x);
            }
            catch (COMException ex)
            {
                throw new ToolException($"Inventor could not build the cylindrical cam at step '{stage}': {ex.Message}", BridgeErrorCodes.InventorError);
            }
            finally
            {
                part.Close(true);
            }
        }

        /// <summary>Like DrawLoopAt, with the points given in model space (cm) on the sketch plane.</summary>
        private void DrawLoopModel(Inv.PlanarSketch sk, System.Collections.Generic.List<(double X, double Y, double Z)> pts, int[] corners)
        {
            Inv.Point2d P(int i) => sk.ModelToSketchSpace(P3(pts[i].X, pts[i].Y, pts[i].Z));
            var cuts = corners.Where(c => c >= 0 && c < pts.Count).Distinct().OrderBy(c => c).ToList();
            var ends = cuts.Select(c => sk.SketchPoints.Add(P(c), false)).ToList();
            for (int k = 0; k < cuts.Count; k++)
            {
                int from = cuts[k], to = k + 1 < cuts.Count ? cuts[k + 1] : cuts[0] + pts.Count;
                Inv.SketchPoint a = ends[k], b = ends[(k + 1) % cuts.Count];
                Inv.ObjectCollection fit = _app.TransientObjects.CreateObjectCollection();
                fit.Add(a);
                for (int i = from + 1; i < to; i++)
                    fit.Add(P(i % pts.Count));
                fit.Add(b);
                if (fit.Count == 2)
                    sk.SketchLines.AddByTwoPoints(a, b);
                else
                    sk.SketchSplines.Add(fit);
            }
        }
    }
}

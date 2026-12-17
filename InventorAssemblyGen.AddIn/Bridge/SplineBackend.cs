// Inventor calls of add_spline (planning and spline sizes: SplinePlanners.cs). One space of the spline is
// sketched on a fixed plane across the axis at the spline start (x axis = the space centre direction) and
// cut along the axis, then patterned around a fixed work axis. The space is bounded by two flanks given as
// a half angle per radius (straight sides for ISO 14, involutes for DIN 5480) and arcs at both radii.
// In the shaft the space is a gap between teeth; in the hub it is the slot a shaft tooth sits in.
// Main thread only.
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
        private JsonObject SplineCut(object assembly, JsonObject x)
        {
            var asm = (Inv.AssemblyDocument)assembly;
            string name = (string)x["occurrence"]!;
            Inv.ComponentOccurrence occ = FindTopLevelOccurrence(asm, name);
            if (occ.DefinitionDocumentType != Inv.DocumentTypeEnum.kPartDocumentObject)
                throw new ToolException($"'{name}' is not a part occurrence.");
            var part = (Inv.PartDocument)((Inv.PartComponentDefinition)occ.Definition).Document;
            Inv.PartComponentDefinition cd = part.ComponentDefinition;
            if (cd.SurfaceBodies.Count == 0)
                throw new ToolException($"'{name}' has no solid body to cut.");
            if (!CreatePolicy.IsWritable(part.FullFileName))
                throw new ToolException($"Refusing to cut '{part.FullFileName}': it is outside the allowlisted folders.", BridgeErrorCodes.PathNotAllowed);

            static double[] V(JsonNode? n) => ((JsonArray)n!).Select(v => (double)v!).ToArray();
            Inv.Matrix inverse = occ.Transformation;
            inverse.Invert();
            Inv.Point q = _app.TransientGeometry.CreatePoint(V(x["axis_point"])[0], V(x["axis_point"])[1], V(x["axis_point"])[2]);
            q.TransformBy(inverse);
            double[] axisPoint = { q.X, q.Y, q.Z };
            double[] ad = V(x["axis_dir"]);
            Inv.Vector av = _app.TransientGeometry.CreateVector(ad[0], ad[1], ad[2]);
            av.TransformBy(inverse);
            double[] axis = Unit(new[] { av.X, av.Y, av.Z });
            double[] up = Math.Abs(axis[2]) > 0.9 ? new double[] { 1, 0, 0 } : new double[] { 0, 0, 1 };
            double[] e1 = Unit(Sub(up, Scale(axis, Dot(up, axis))));
            double[] e2 = Cross(axis, e1);

            bool hub = (string)x["kind"]! == "hub";
            double start, length;
            if (hub)
            {
                Inv.Box box = cd.RangeBox;
                double lo = double.MaxValue, hi = double.MinValue;
                foreach (double bx in new[] { box.MinPoint.X, box.MaxPoint.X })
                    foreach (double by in new[] { box.MinPoint.Y, box.MaxPoint.Y })
                        foreach (double bz in new[] { box.MinPoint.Z, box.MaxPoint.Z })
                        {
                            double t = Dot(Sub(new[] { bx, by, bz }, axisPoint), axis);
                            lo = Math.Min(lo, t);
                            hi = Math.Max(hi, t);
                        }
                start = lo - 0.1;
                length = hi - lo + 0.2;
            }
            else
            {
                start = (double)x["start_cm"]!;
                length = (double)x["length_cm"]!;
            }

            int n = (int)x["count"]!;
            double rIn = (double)x["r_in_cm"]!, rOut = (double)x["r_out_cm"]!, probeR = (double)x["probe_r_cm"]!;
            double[] halves = V(x["half_angles"]);   // half angle of the space at evenly spaced radii rIn..rOut
            int segs = halves.Length - 1;
            double[] origin = Add(axisPoint, Scale(axis, start));
            string feature = (string)x["feature_name"]!;

            Inv.WorkPlane plane = cd.WorkPlanes.AddFixed(Pt(origin), Uv(e1), Uv(e2), false);
            plane.Name = feature + " plane";
            plane.Visible = false;
            Inv.PlanarSketch sk = cd.Sketches.Add(plane, false);
            sk.Name = feature;
            double turn = 0;
            Inv.Point2d P(double rho, double ang) =>
                sk.ModelToSketchSpace(Pt(Add(origin, Add(Scale(e1, rho * Math.Cos(ang + turn)), Scale(e2, rho * Math.Sin(ang + turn))))));
            double R(int i) => rIn + (rOut - rIn) * i / segs;
            Inv.SketchPoint Flank(int side, out Inv.SketchPoint outer)
            {
                Inv.SketchLine first = sk.SketchLines.AddByTwoPoints(P(R(0), side * halves[0]), P(R(1), side * halves[1]));
                Inv.SketchLine last = first;
                for (int i = 2; i <= segs; i++)
                    last = sk.SketchLines.AddByTwoPoints(last.EndSketchPoint, P(R(i), side * halves[i]));
                outer = last.EndSketchPoint;
                return first.StartSketchPoint;
            }
            // Every space in one sketch (a circular pattern of a feature made in the same Inventor transaction fails).
            for (int k = 0; k < n; k++)
            {
                turn = 2 * Math.PI * k / n;
                Inv.SketchPoint innerL = Flank(+1, out Inv.SketchPoint outerL);
                Inv.SketchPoint innerR = Flank(-1, out Inv.SketchPoint outerR);
                sk.SketchArcs.AddByThreePoints(outerR, P(rOut, 0), outerL);
                sk.SketchArcs.AddByThreePoints(innerR, P(rIn, 0), innerL);
            }

            double before = cd.MassProperties.Volume;
            double[] probe = Add(Add(origin, Scale(axis, Math.Min(length / 2, 0.2))), Scale(e1, probeR));
            Inv.ExtrudeFeature Make(Inv.PartFeatureExtentDirectionEnum dir) =>
                cd.Features.ExtrudeFeatures.AddByDistanceExtent(sk.Profiles.AddForSolid(), length, dir, Inv.PartFeatureOperationEnum.kCutOperation);
            Inv.ExtrudeFeature cut;
            try
            {
                cut = Make(Inv.PartFeatureExtentDirectionEnum.kPositiveExtentDirection);
                if (Inside(cd, probe))
                {
                    cut.Delete(true, false, false);
                    cut = Make(Inv.PartFeatureExtentDirectionEnum.kNegativeExtentDirection);
                    if (Inside(cd, probe))
                        throw new ToolException($"The spline space did not cut '{name}': check axis_point_cm, axis_dir, start_cm and the diameters.", BridgeErrorCodes.InventorError);
                }
                Safe(() => { cut.Name = feature; return true; }, false);
                CheckHealth(cut, "the spline space");

            }
            catch (COMException ex)
            {
                string where = ex.StackTrace?.Split('\n').FirstOrDefault(l => l.Contains("SplineBackend"))?.Trim() ?? string.Empty;
                throw new ToolException($"Inventor could not cut the spline spaces in '{name}': {ex.Message} ({where})", BridgeErrorCodes.InventorError);
            }
            return new JsonObject
            {
                ["occurrence"] = name, ["feature"] = feature,
                ["removed_cm3"] = Math.Round(before - cd.MassProperties.Volume, 4), ["file"] = part.FullFileName
            };
        }
    }
}

// Inventor calls of add_parallel_key (planning: KeyPlanners.cs): the keyway cut in a shaft or a hub.
// Everything arrives in assembly coordinates (cm) and is turned into the part's own coordinates through
// the occurrence's transformation. The sketch sits on a fixed work plane whose x axis runs along the
// shaft and whose normal points 'toward' the key side, so the cut always extrudes outward.
// Main thread only.
#nullable enable
using System;
using System.Linq;
using System.Text.Json.Nodes;
using InventorAssemblyGen.Core.Mcp.Bridge;
using Inv = Inventor;
using static InventorAssemblyGen.AddIn.Bridge.InvHelp;

namespace InventorAssemblyGen.AddIn.Bridge
{
    internal sealed partial class InventorModelBackend
    {
        private JsonObject KeywayCut(object assembly, JsonObject x)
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
            double[] ToPart(double[] p)
            {
                Inv.Point q = _app.TransientGeometry.CreatePoint(p[0], p[1], p[2]);
                q.TransformBy(inverse);
                return new[] { q.X, q.Y, q.Z };
            }
            double[] DirToPart(double[] d)
            {
                Inv.Vector v = _app.TransientGeometry.CreateVector(d[0], d[1], d[2]);
                v.TransformBy(inverse);
                return Unit(new[] { v.X, v.Y, v.Z });
            }

            double[] axisPoint = ToPart(V(x["axis_point"]));
            double[] axis = DirToPart(V(x["axis_dir"]));
            double[] toward = DirToPart(V(x["toward"]));
            toward = Unit(Sub(toward, Scale(axis, Dot(toward, axis))));
            double radius = (double)x["radius_cm"]!, width = (double)x["width_cm"]!, depth = (double)x["depth_cm"]!;
            bool hub = (string)x["kind"]! == "hub";
            double start, length;
            if (hub)
            {
                // Through the whole hub: its extent along the axis, plus a little either side.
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

            // Shaft: the sketch is the keyway floor (radius - depth), cut outward past the surface.
            // Hub: the sketch lies just inside the bore, cut outward to radius + depth.
            double planeRadius = hub ? radius - 0.1 : radius - depth;
            double cutDistance = hub ? depth + 0.1 : depth + 0.1;
            double[] origin = Add(Add(axisPoint, Scale(axis, start)), Scale(toward, planeRadius));
            double[] across = Cross(toward, axis);   // plane normal = axis x across = toward
            Inv.WorkPlane plane = cd.WorkPlanes.AddFixed(Pt(origin), Uv(axis), Uv(across), false);
            plane.Visible = false;
            Inv.PlanarSketch sk = cd.Sketches.Add(plane, false);
            Inv.Point2d S(double along, double side)
            {
                double[] m = Add(Add(origin, Scale(axis, along)), Scale(across, side));
                return sk.ModelToSketchSpace(Pt(m));
            }
            double h = width / 2;
            if (hub || x["square"]?.GetValue<bool>() == true || length <= width + 1e-6)
            {
                Inv.SketchLines lines = sk.SketchLines;
                lines.AddAsTwoPointRectangle(S(0, -h), S(length, h));
            }
            else
            {
                // Form A: rounded ends (a slot as wide as the key).
                Inv.SketchLine top = sk.SketchLines.AddByTwoPoints(S(h, h), S(length - h, h));
                Inv.SketchLine bottom = sk.SketchLines.AddByTwoPoints(S(length - h, -h), S(h, -h));
                sk.SketchArcs.AddByThreePoints(top.EndSketchPoint, S(length, 0), bottom.StartSketchPoint);
                sk.SketchArcs.AddByThreePoints(bottom.EndSketchPoint, S(0, 0), top.StartSketchPoint);
            }

            double before = cd.MassProperties.Volume;
            Inv.Profile profile = sk.Profiles.AddForSolid();
            Inv.ExtrudeFeature cut = cd.Features.ExtrudeFeatures.AddByDistanceExtent(profile, cutDistance,
                Inv.PartFeatureExtentDirectionEnum.kPositiveExtentDirection, Inv.PartFeatureOperationEnum.kCutOperation);
            double removed = before - cd.MassProperties.Volume;
            if (removed <= 1e-6)
            {
                cut.Delete(true, false, false);
                cut = cd.Features.ExtrudeFeatures.AddByDistanceExtent(sk.Profiles.AddForSolid(), cutDistance,
                    Inv.PartFeatureExtentDirectionEnum.kNegativeExtentDirection, Inv.PartFeatureOperationEnum.kCutOperation);
                removed = before - cd.MassProperties.Volume;
                if (removed <= 1e-6)
                    throw new ToolException($"The keyway did not cut '{name}': check axis_point_cm, axis_dir and the diameter.", BridgeErrorCodes.InventorError);
            }
            Safe(() => { cut.Name = (string)x["feature_name"]!; return true; }, false);
            return new JsonObject
            {
                ["occurrence"] = name, ["feature"] = Safe(() => cut.Name, "keyway"),
                ["removed_cm3"] = Math.Round(removed, 4), ["file"] = part.FullFileName
            };
        }
    }
}

// Inventor calls of add_o_ring (planning and seal numbers: SealPlanners.cs): a ring groove revolved and cut
// into a part occurrence about an axis given in assembly coordinates (cm): the rectangle from r_in to r_out
// and from start to start + length along the axis, cut all round. The O-ring itself is a revolve_part
// (BeltBackend.cs). Main thread only.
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
        private JsonObject GrooveCut(object assembly, JsonObject x)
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
            double[] d = V(x["axis_dir"]);
            Inv.Vector v = _app.TransientGeometry.CreateVector(d[0], d[1], d[2]);
            v.TransformBy(inverse);
            double[] axis = Unit(new[] { v.X, v.Y, v.Z });
            double[] radial = Unit(Math.Abs(axis[2]) > 0.9 ? Cross(axis, new[] { 1.0, 0, 0 }) : Cross(axis, new[] { 0, 0, 1.0 }));

            double rIn = (double)x["r_in_cm"]!, rOut = (double)x["r_out_cm"]!;
            double start = (double)x["start_cm"]!, length = (double)x["length_cm"]!;
            Inv.WorkPlane plane = cd.WorkPlanes.AddFixed(Pt(axisPoint), Uv(axis), Uv(radial), false);
            plane.Visible = false;
            Inv.WorkAxis workAxis = cd.WorkAxes.AddFixed(Pt(axisPoint), Uv(axis), false);
            workAxis.Visible = false;
            Inv.PlanarSketch sk = cd.Sketches.Add(plane, false);
            Inv.Point2d S(double along, double r) => sk.ModelToSketchSpace(Pt(Add(Add(axisPoint, Scale(axis, along)), Scale(radial, r))));
            sk.SketchLines.AddAsTwoPointRectangle(S(start, rIn), S(start + length, rOut));

            double before = cd.MassProperties.Volume;
            Inv.RevolveFeature cut = cd.Features.RevolveFeatures.AddFull(sk.Profiles.AddForSolid(), workAxis, Inv.PartFeatureOperationEnum.kCutOperation);
            double removed = before - cd.MassProperties.Volume;
            if (removed <= 1e-6)
            {
                cut.Delete(false, false, false);
                throw new ToolException($"The groove did not cut '{name}': check axis_point_cm, axis_dir, position_cm and the diameters.", BridgeErrorCodes.InventorError);
            }
            CheckHealth(cut, "the groove");
            Safe(() => { cut.Name = (string)x["feature_name"]!; return true; }, false);
            return new JsonObject
            {
                ["occurrence"] = name, ["feature"] = Safe(() => cut.Name, "groove"),
                ["removed_cm3"] = Math.Round(removed, 4), ["file"] = part.FullFileName
            };
        }
    }
}

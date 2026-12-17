// Inventor calls of create_spring (planning and spring calculations: SpringPlanners.cs). Every spring is
// a new part with its axis along part Z from 0: compression, extension and torsion springs are coil
// features of a wire circle on the XZ plane (extension springs get half loops, torsion springs tangent
// legs), a Belleville washer is a revolved section. Main thread only.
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
        private JsonObject SpringPart(JsonObject x)
        {
            string kind = (string)x["kind"]!;
            string template = Safe(() => _app.FileManager.GetTemplateFile(Inv.DocumentTypeEnum.kPartDocumentObject,
                Inv.SystemOfMeasureEnum.kMetricSystemOfMeasure, Inv.DraftingStandardEnum.kISO_DraftingStandard), string.Empty);
            var part = (Inv.PartDocument)_app.Documents.Add(Inv.DocumentTypeEnum.kPartDocumentObject, template, false);
            try
            {
                Inv.PartComponentDefinition pd = part.ComponentDefinition;
                try
                {
                    if (kind == "belleville")
                        Belleville(pd, x);
                    else
                        CoilSpring(pd, kind, x);
                }
                catch (COMException ex)
                {
                    throw new ToolException($"Inventor could not build the spring at step '{_springStage}': {ex.Message}", BridgeErrorCodes.InventorError);
                }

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
            finally
            {
                part.Close(true);
            }
        }

        private string _springStage = string.Empty;

        private void CoilSpring(Inv.PartComponentDefinition pd, string kind, JsonObject x)
        {
            double d = (double)x["d_cm"]!, r = (double)x["mean_d_cm"]! / 2, n = (double)x["coils"]!, z0 = (double)x["z0_cm"]!;
            bool cw = (bool)x["left_hand"]!;
            Inv.WorkAxis zAxis = pd.WorkAxes[3];
            Inv.PlanarSketch sk = pd.Sketches.Add(pd.WorkPlanes[2], false);
            sk.Name = "Wire";
            sk.SketchCircles.AddByCenterRadius(sk.ModelToSketchSpace(P3(r, 0, z0)), d / 2);
            Inv.Profile Prof() => sk.Profiles.AddForSolid();

            Inv.CoilFeature Coil(bool reversed)
            {
                if (kind == "compression")
                {
                    bool flat = (bool)x["flat_ends"]!;
                    double h = (double)x["height_cm"]!, trans = Math.PI / 2, flatAngle = 1.5 * Math.PI;
                    return flat
                        ? pd.Features.CoilFeatures.AddByRevolutionAndHeight(Prof(), zAxis, n, h, Inv.PartFeatureOperationEnum.kNewBodyOperation,
                            reversed, cw, 0.0, true, trans, flatAngle, true, trans, flatAngle)
                        : pd.Features.CoilFeatures.AddByRevolutionAndHeight(Prof(), zAxis, n, h, Inv.PartFeatureOperationEnum.kNewBodyOperation, reversed, cw);
                }
                return pd.Features.CoilFeatures.AddByPitchAndRevolution(Prof(), zAxis, (double)x["pitch_cm"]!, n,
                    Inv.PartFeatureOperationEnum.kNewBodyOperation, reversed, cw);
            }

            _springStage = "coil";
            Inv.CoilFeature coil = Coil(false);
            if (pd.SurfaceBodies[1].RangeBox.MaxPoint.Z < z0 + d)
            {
                coil.Delete(true, false, false);
                coil = Coil(true);
            }
            Safe(() => { coil.Name = "Coil"; return true; }, false);
            CheckHealth(coil, "the coil");
            Inv.Box box = pd.SurfaceBodies[1].RangeBox;
            double z1 = box.MaxPoint.Z - d / 2;

            if (kind == "compression" && (bool)x["ground"]!)
            {
                double l0 = (double)x["free_length_cm"]!, big = 2 * r + 2 * d;
                GrindCut(pd, pd.WorkPlanes[3], 0, big, d, r, Inv.PartFeatureExtentDirectionEnum.kNegativeExtentDirection, "Ground end 1");
                Inv.WorkPlane top = pd.WorkPlanes.AddByPlaneAndOffset(pd.WorkPlanes[3], l0, false);
                top.Name = "Spring top";
                top.Visible = false;
                GrindCut(pd, top, l0, big, d, r, Inv.PartFeatureExtentDirectionEnum.kPositiveExtentDirection, "Ground end 2");
            }
            else if (kind == "extension")
            {
                HalfLoop(pd, r, d, z0, -1, "Loop 1");
                HalfLoop(pd, r, d, z1, +1, "Loop 2");
            }
            else if (kind == "torsion")
            {
                double leg = (double)x["leg_cm"]!, pitch = (double)x["pitch_cm"]!;
                // Rotation sense of the coil as built: is the helix a quarter turn on at +Y?
                double s = Inside(pd, new[] { 0, r, z0 + pitch / 4 }) ? 1 : -1;
                double th = s * 2 * Math.PI * n;
                Leg(pd, new[] { r, 0, z0 }, new[] { 0, -s, 0 }, d, leg, "Leg 1");
                Leg(pd, new[] { r * Math.Cos(th), r * Math.Sin(th), z1 }, new[] { -s * Math.Sin(th), s * Math.Cos(th), 0 }, d, leg, "Leg 2");
            }
        }

        private void Belleville(Inv.PartComponentDefinition pd, JsonObject x)
        {
            double ri = (double)x["inner_d_cm"]! / 2, ro = (double)x["outer_d_cm"]! / 2, t = (double)x["t_cm"]!, h0 = (double)x["h0_cm"]!;
            Inv.PlanarSketch sk = pd.Sketches.Add(pd.WorkPlanes[2], false);
            sk.Name = "Disc section";
            Inv.Point2d Q(double rr, double z) => sk.ModelToSketchSpace(P3(rr, 0, z));
            Inv.SketchLine a = sk.SketchLines.AddByTwoPoints(Q(ro, 0), Q(ro, t));
            Inv.SketchLine b = sk.SketchLines.AddByTwoPoints(a.EndSketchPoint, Q(ri, h0 + t));
            Inv.SketchLine c = sk.SketchLines.AddByTwoPoints(b.EndSketchPoint, Q(ri, h0));
            sk.SketchLines.AddByTwoPoints(c.EndSketchPoint, a.StartSketchPoint);
            object f = pd.Features.RevolveFeatures.AddFull(sk.Profiles.AddForSolid(), pd.WorkAxes[3], Inv.PartFeatureOperationEnum.kNewBodyOperation);
            Safe(() => { ((dynamic)f).Name = "Disc spring"; return true; }, false);
            CheckHealth(f, "the disc spring");
        }

        /// <summary>Cuts everything beyond a plane (one wire thick) for a ground spring end.</summary>
        private void GrindCut(Inv.PartComponentDefinition pd, Inv.WorkPlane plane, double z, double half, double d, double wireRadius, Inv.PartFeatureExtentDirectionEnum dir, string name)
        {
            Inv.PlanarSketch sk = pd.Sketches.Add(plane, false);
            sk.Name = name;
            sk.SketchLines.AddAsTwoPointRectangle(sk.ModelToSketchSpace(P3(-half, -half, z)), sk.ModelToSketchSpace(P3(half, half, z)));
            _springStage = name;
            Inv.Profile Prof() => sk.Profiles.AddForSolid();
            bool below = dir == Inv.PartFeatureExtentDirectionEnum.kNegativeExtentDirection;
            // RangeBox is loose on coils, so probe the wire just beyond the plane near the coil end (angle 0, +-30 deg).
            double rw = wireRadius;
            bool Left() => new[] { 0.0, Math.PI / 6, -Math.PI / 6 }.Any(a =>
                Inside(pd, new[] { rw * Math.Cos(a), rw * Math.Sin(a), below ? z - d / 4 : z + d / 4 }));
            Inv.ExtrudeFeature cut = pd.Features.ExtrudeFeatures.AddByDistanceExtent(Prof(), d, dir, Inv.PartFeatureOperationEnum.kCutOperation);
            if (Left())
            {
                cut.Delete(true, false, false);
                var other = below ? Inv.PartFeatureExtentDirectionEnum.kPositiveExtentDirection : Inv.PartFeatureExtentDirectionEnum.kNegativeExtentDirection;
                cut = pd.Features.ExtrudeFeatures.AddByDistanceExtent(Prof(), d, other, Inv.PartFeatureOperationEnum.kCutOperation);
                if (Left())
                    throw new ToolException($"{name}: the cut did not remove the wire beyond the end plane.", BridgeErrorCodes.InventorError);
            }
            Safe(() => { cut.Name = name; return true; }, false);
            CheckHealth(cut, name.ToLowerInvariant());
        }

        /// <summary>Half a loop over the spring end: the wire turned 180 degrees about a Y line through the axis.</summary>
        private void HalfLoop(Inv.PartComponentDefinition pd, double r, double d, double z, int side, string name)
        {
            _springStage = name;
            Inv.WorkPlane plane = pd.WorkPlanes.AddByPlaneAndOffset(pd.WorkPlanes[3], z, false);
            plane.Name = name + " plane";
            plane.Visible = false;
            Inv.WorkAxis axis = pd.WorkAxes.AddFixed(P3(0, 0, z), _app.TransientGeometry.CreateUnitVector(0, 1, 0), false);
            axis.Name = name + " axis";
            axis.Visible = false;
            Inv.PlanarSketch sk = pd.Sketches.Add(plane, false);
            sk.Name = name;
            sk.SketchCircles.AddByCenterRadius(sk.ModelToSketchSpace(P3(r, 0, z)), d / 2);
            Inv.Profile Prof() => sk.Profiles.AddForSolid();
            double[] probe = { 0, 0, z + side * r };
            Inv.RevolveFeature Make(Inv.PartFeatureExtentDirectionEnum dir) =>
                pd.Features.RevolveFeatures.AddByAngle(Prof(), axis, Math.PI, dir, Inv.PartFeatureOperationEnum.kJoinOperation);
            Inv.RevolveFeature f = Make(Inv.PartFeatureExtentDirectionEnum.kPositiveExtentDirection);
            if (!Inside(pd, probe))
            {
                f.Delete(true, false, false);
                f = Make(Inv.PartFeatureExtentDirectionEnum.kNegativeExtentDirection);
            }
            Safe(() => { f.Name = name; return true; }, false);
            CheckHealth(f, name.ToLowerInvariant());
        }

        /// <summary>A straight leg of wire from a coil end along a direction.</summary>
        private void Leg(Inv.PartComponentDefinition pd, double[] at, double[] dir, double d, double length, string name)
        {
            _springStage = name;
            // Plane through the coil end with its normal along the leg: x = Z, y = dir x Z.
            double[] y = { dir[1], -dir[0], 0 };
            Inv.WorkPlane plane = pd.WorkPlanes.AddFixed(P3(at[0], at[1], at[2]), _app.TransientGeometry.CreateUnitVector(0, 0, 1),
                _app.TransientGeometry.CreateUnitVector(y[0], y[1], y[2]), false);
            plane.Name = name + " plane";
            plane.Visible = false;
            Inv.PlanarSketch sk = pd.Sketches.Add(plane, false);
            sk.Name = name;
            sk.SketchCircles.AddByCenterRadius(sk.ModelToSketchSpace(P3(at[0], at[1], at[2])), d / 2);
            Inv.Profile Prof() => sk.Profiles.AddForSolid();
            double[] probe = { at[0] + dir[0] * length * 0.6, at[1] + dir[1] * length * 0.6, at[2] };
            Inv.ExtrudeFeature Make(Inv.PartFeatureExtentDirectionEnum e) =>
                pd.Features.ExtrudeFeatures.AddByDistanceExtent(Prof(), length, e, Inv.PartFeatureOperationEnum.kJoinOperation);
            Inv.ExtrudeFeature f = Make(Inv.PartFeatureExtentDirectionEnum.kPositiveExtentDirection);
            if (!Inside(pd, probe))
            {
                f.Delete(true, false, false);
                f = Make(Inv.PartFeatureExtentDirectionEnum.kNegativeExtentDirection);
            }
            Safe(() => { f.Name = name; return true; }, false);
            CheckHealth(f, name.ToLowerInvariant());
        }

        private static bool Inside(Inv.PartComponentDefinition pd, double[] p)
        {
            foreach (Inv.SurfaceBody body in pd.SurfaceBodies)
            {
                double[] q = (double[])p.Clone();
                if (body.get_IsPointInside(ref q, false) == Inv.ContainmentEnum.kInsideContainment)
                    return true;
            }
            return false;
        }

        private Inv.Point P3(double px, double py, double pz) => _app.TransientGeometry.CreatePoint(px, py, pz);
    }
}

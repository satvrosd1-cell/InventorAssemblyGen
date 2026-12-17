// Inventor calls of create_spur_gear (planning and gear numbers: GearPlanners.cs). The gear is a new part,
// axis along part Z, face from z = 0 to the face width: a tip-diameter blank (with bore), one tooth gap cut
// with true involute flanks (spline through the involute, root and tip as arcs, sharp root corners), and a
// circular pattern of that cut for all teeth. Main thread only.
#nullable enable
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using InventorAssemblyGen.Core.Mcp.Bridge;
using Inv = Inventor;
using static InventorAssemblyGen.AddIn.Bridge.InvHelp;

namespace InventorAssemblyGen.AddIn.Bridge
{
    internal sealed partial class InventorModelBackend
    {
        private JsonObject SpurGearPart(JsonObject x)
        {
            int z = (int)x["teeth"]!;
            double rb = (double)x["rb_cm"]!, ra = (double)x["ra_cm"]!, rf = (double)x["rf_cm"]!, m = (double)x["m_cm"]!;
            double psi = (double)x["psi_rad"]!, alpha = (double)x["alpha_rad"]!, b = (double)x["b_cm"]!;
            double bore = (double)x["bore_cm"]!, phase = (double)x["phase_rad"]!;

            string template = Safe(() => _app.FileManager.GetTemplateFile(Inv.DocumentTypeEnum.kPartDocumentObject,
                Inv.SystemOfMeasureEnum.kMetricSystemOfMeasure, Inv.DraftingStandardEnum.kISO_DraftingStandard), string.Empty);
            var part = (Inv.PartDocument)_app.Documents.Add(Inv.DocumentTypeEnum.kPartDocumentObject, template, false);
            string stage = "blank";
            try
            {
                Inv.PartComponentDefinition pd = part.ComponentDefinition;
                Inv.TransientGeometry tg = _app.TransientGeometry;
                Inv.WorkPlane xy = pd.WorkPlanes[3];

                Inv.PlanarSketch blank = pd.Sketches.Add(xy, false);
                blank.Name = "Blank";
                blank.SketchCircles.AddByCenterRadius(blank.ModelToSketchSpace(P3(0, 0, 0)), ra);
                if (bore > 0)
                    blank.SketchCircles.AddByCenterRadius(blank.ModelToSketchSpace(P3(0, 0, 0)), bore / 2);
                Inv.ExtrudeFeature body = pd.Features.ExtrudeFeatures.AddByDistanceExtent(blank.Profiles.AddForSolid(), b,
                    Inv.PartFeatureExtentDirectionEnum.kPositiveExtentDirection, Inv.PartFeatureOperationEnum.kNewBodyOperation);
                if (pd.SurfaceBodies[1].RangeBox.MaxPoint.Z < b / 2)
                {
                    body.Delete(true, false, false);
                    body = pd.Features.ExtrudeFeatures.AddByDistanceExtent(blank.Profiles.AddForSolid(), b,
                        Inv.PartFeatureExtentDirectionEnum.kNegativeExtentDirection, Inv.PartFeatureOperationEnum.kNewBodyOperation);
                }
                Safe(() => { body.Name = "Gear blank"; return true; }, false);
                CheckHealth(body, "the gear blank");

                // One gap centred on angle 'phase': flank half angle gamma(rho) = pi/z - psi - inv(alpha) + inv(alpha_rho).
                stage = "tooth gap sketch";
                double Involute(double a) => Math.Tan(a) - a;
                double Gamma(double rho) => Math.PI / z - psi - Involute(alpha) + Involute(Math.Acos(Math.Min(1, rb / rho)));
                double rho0 = Math.Max(rb, rf), rTop = ra + 0.5 * m;
                Inv.PlanarSketch sk = pd.Sketches.Add(xy, false);
                sk.Name = "Tooth gap";
                Inv.Point2d Pol(double rho, double ang) => sk.ModelToSketchSpace(P3(rho * Math.Cos(ang + phase), rho * Math.Sin(ang + phase), 0));
                const int N = 16;
                Inv.SketchEntity Flank(int side, out Inv.SketchPoint low, out Inv.SketchPoint high)
                {
                    var pts = new List<Inv.Point2d>();
                    for (int i = 0; i <= N; i++)
                    {
                        double rho = rho0 + (rTop - rho0) * i / N;
                        pts.Add(Pol(rho, side * Gamma(rho)));
                    }
                    low = sk.SketchPoints.Add(pts[0], false);
                    high = sk.SketchPoints.Add(pts[N], false);
                    try
                    {
                        Inv.ObjectCollection fit = _app.TransientObjects.CreateObjectCollection();
                        fit.Add(low);
                        for (int i = 1; i < N; i++)
                            fit.Add(pts[i]);
                        fit.Add(high);
                        return (Inv.SketchEntity)sk.SketchSplines.Add(fit);
                    }
                    catch (COMException)
                    {
                        Inv.SketchLine? last = null;
                        for (int i = 1; i <= N; i++)
                            last = sk.SketchLines.AddByTwoPoints(i == 1 ? low : last!.EndSketchPoint, i == N ? high : pts[i]);
                        return (Inv.SketchEntity)last!;
                    }
                }
                Flank(+1, out Inv.SketchPoint lowL, out Inv.SketchPoint highL);
                Flank(-1, out Inv.SketchPoint lowR, out Inv.SketchPoint highR);
                sk.SketchArcs.AddByThreePoints(highR, Pol(rTop, 0), highL);
                if (rf < rb - 1e-6)
                {
                    double g0 = Gamma(rb);
                    Inv.SketchPoint footL = sk.SketchPoints.Add(Pol(rf, g0), false);
                    Inv.SketchPoint footR = sk.SketchPoints.Add(Pol(rf, -g0), false);
                    sk.SketchLines.AddByTwoPoints(lowL, footL);
                    sk.SketchLines.AddByTwoPoints(lowR, footR);
                    sk.SketchArcs.AddByThreePoints(footR, Pol(rf, 0), footL);
                }
                else
                {
                    sk.SketchArcs.AddByThreePoints(lowR, Pol(rf, 0), lowL);
                }

                stage = "tooth gap cut";
                Inv.ExtrudeFeature gap = pd.Features.ExtrudeFeatures.AddByDistanceExtent(sk.Profiles.AddForSolid(), 3 * b + 1,
                    Inv.PartFeatureExtentDirectionEnum.kSymmetricExtentDirection, Inv.PartFeatureOperationEnum.kCutOperation);
                Safe(() => { gap.Name = "Tooth gap"; return true; }, false);
                CheckHealth(gap, "the tooth gap");

                stage = "tooth pattern";
                Inv.ObjectCollection parents = _app.TransientObjects.CreateObjectCollection();
                parents.Add(gap);
                Inv.CircularPatternFeature pattern = pd.Features.CircularPatternFeatures.Add(parents, pd.WorkAxes[3], true, z, 2 * Math.PI, true, Inv.PatternComputeTypeEnum.kIdenticalCompute);
                Safe(() => { pattern.Name = "Teeth"; return true; }, false);
                CheckHealth(pattern, "the tooth pattern");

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
            catch (COMException ex)
            {
                throw new ToolException($"Inventor could not build the gear at step '{stage}': {ex.Message}", BridgeErrorCodes.InventorError);
            }
            finally
            {
                part.Close(true);
            }
        }
    }
}

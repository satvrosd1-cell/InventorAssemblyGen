// Inventor calls of create_cam (planning and cam motion: CamPlanners.cs): a new part extruded along part Z
// from one closed outline on the XY plane, given as points (cm) and drawn as a few fit splines that share
// their end points (or as lines where Inventor refuses a spline), with an optional centred bore. Main thread only.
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
        private JsonObject OutlinePart(JsonObject x)
        {
            var pts = ((JsonArray)x["points_cm"]!).Select(n => ((double)n![0]!, (double)n[1]!)).ToList();
            int[] corners = ((JsonArray)x["corners"]!).Select(n => (int)n!).ToArray();
            double thickness = (double)x["thickness_cm"]!, bore = (double)x["bore_cm"]!;
            string template = Safe(() => _app.FileManager.GetTemplateFile(Inv.DocumentTypeEnum.kPartDocumentObject,
                Inv.SystemOfMeasureEnum.kMetricSystemOfMeasure, Inv.DraftingStandardEnum.kISO_DraftingStandard), string.Empty);
            var part = (Inv.PartDocument)_app.Documents.Add(Inv.DocumentTypeEnum.kPartDocumentObject, template, false);
            try
            {
                Inv.PartComponentDefinition pd = part.ComponentDefinition;
                Inv.PlanarSketch sk = pd.Sketches.Add(pd.WorkPlanes[3], false);
                sk.Name = (string)x["sketch_name"]!;
                void DrawLoop(List<(double, double)> pts, int[] corners)
                {
                    Inv.Point2d P(int i) => sk.ModelToSketchSpace(P3(pts[i].Item1, pts[i].Item2, 0));
                    // Split the closed loop at the corner indices (sharp points) into runs drawn as one spline each.
                    var cuts = corners.Where(c => c >= 0 && c < pts.Count).Distinct().OrderBy(c => c).ToList();
                    if (cuts.Count < 2)
                        cuts = Enumerable.Range(0, 4).Select(k => k * pts.Count / 4).ToList();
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
                DrawLoop(pts, corners);
                // Further closed loops (holes, or the inside of a belt band).
                if (x["loops"] is JsonArray loops)
                {
                    foreach (JsonNode? loop in loops)
                        DrawLoop(((JsonArray)loop!["points_cm"]!).Select(n => ((double)n![0]!, (double)n[1]!)).ToList(),
                                 ((JsonArray)loop["corners"]!).Select(n => (int)n!).ToArray());
                }
                if (bore > 0)
                {
                    double[] c = ((JsonArray)x["bore_center_cm"]!).Select(n => (double)n!).ToArray();
                    sk.SketchCircles.AddByCenterRadius(sk.ModelToSketchSpace(P3(c[0], c[1], 0)), bore / 2);
                }
                Inv.ExtrudeFeature body = pd.Features.ExtrudeFeatures.AddByDistanceExtent(sk.Profiles.AddForSolid(), thickness,
                    Inv.PartFeatureExtentDirectionEnum.kPositiveExtentDirection, Inv.PartFeatureOperationEnum.kNewBodyOperation);
                Safe(() => { body.Name = (string)x["feature_name"]!; return true; }, false);
                CheckHealth(body, "the outline body");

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
                throw new ToolException($"Inventor could not build the part outline: {ex.Message}", BridgeErrorCodes.InventorError);
            }
            finally
            {
                part.Close(true);
            }
        }
    }
}

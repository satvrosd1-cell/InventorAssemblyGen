// Inventor calls of create_belt_drive (planning and drive numbers: BeltPlanners.cs) that OutlinePart
// (CamBackend.cs) does not cover: a new part revolved 360 degrees about part Z from one closed polygon given
// as [r, z] points (cm) on the XZ plane, used for V-belt pulleys with their grooves. Main thread only.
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
        private JsonObject RevolvePart(JsonObject x)
        {
            var pts = ((JsonArray)x["points_cm"]!).Select(n => ((double)n![0]!, (double)n[1]!)).ToList();
            string template = Safe(() => _app.FileManager.GetTemplateFile(Inv.DocumentTypeEnum.kPartDocumentObject,
                Inv.SystemOfMeasureEnum.kMetricSystemOfMeasure, Inv.DraftingStandardEnum.kISO_DraftingStandard), string.Empty);
            var part = (Inv.PartDocument)_app.Documents.Add(Inv.DocumentTypeEnum.kPartDocumentObject, template, false);
            try
            {
                Inv.PartComponentDefinition pd = part.ComponentDefinition;
                Inv.PlanarSketch sk = pd.Sketches.Add(pd.WorkPlanes[2], false);
                sk.Name = (string)x["sketch_name"]!;
                if (x["circle"] is JsonArray circle)
                {
                    // A round section (an O-ring): [r, z, radius].
                    sk.SketchCircles.AddByCenterRadius(sk.ModelToSketchSpace(P3((double)circle[0]!, 0, (double)circle[1]!)), (double)circle[2]!);
                }
                else
                {
                    var corners = pts.Select(p => sk.SketchPoints.Add(sk.ModelToSketchSpace(P3(p.Item1, 0, p.Item2)), false)).ToList();
                    for (int i = 0; i < corners.Count; i++)
                        sk.SketchLines.AddByTwoPoints(corners[i], corners[(i + 1) % corners.Count]);
                }
                Inv.RevolveFeature body = pd.Features.RevolveFeatures.AddFull(sk.Profiles.AddForSolid(), pd.WorkAxes[3],
                    Inv.PartFeatureOperationEnum.kNewBodyOperation);
                Safe(() => { body.Name = (string)x["feature_name"]!; return true; }, false);
                CheckHealth(body, "the revolved body");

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
                throw new ToolException($"Inventor could not build the revolved part: {ex.Message}", BridgeErrorCodes.InventorError);
            }
            finally
            {
                part.Close(true);
            }
        }
    }
}

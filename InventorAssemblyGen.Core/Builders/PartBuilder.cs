using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Inventor;
using InventorAssemblyGen.Core.Models;

namespace InventorAssemblyGen.Core.Builders
{
    public class PartBuilder
    {
        private readonly Application _app;
        private readonly TraceWriter _trace;
        private TransientGeometry TG;

        public PartBuilder(Application inventorApp, TraceWriter trace = null)
        {
            _app = inventorApp;
            _trace = trace ?? new TraceWriter();
            TG = _app.TransientGeometry;
        }

        public PartDocument CreatePart(PartDefinition partDef)
        {
            WriteTrace($"Creating part: {partDef.DisplayName} (type: {partDef.Type})");

            PartDocument partDoc = _app.Documents.Add(
                DocumentTypeEnum.kPartDocumentObject,
                "",
                false) as PartDocument;

            try
            {
                if (partDef?.CadDefinition?.Features != null && partDef.CadDefinition.Features.Count > 0)
                {
                    BuildFromFeatureSpec(partDoc, partDef);
                }
                else
                {
                    switch (partDef.Type)
                    {
                        case PartType.Box:
                            BuildBoxPart(partDoc, partDef.Dimensions);
                            break;
                        case PartType.Cylinder:
                            BuildCylinderPart(partDoc, partDef);
                            break;
                        case PartType.Custom:
                            BuildCustomPart(partDoc, partDef);
                            break;
                        default:
                            throw new NotSupportedException($"Unsupported part type '{partDef.Type}'.");
                    }
                }

                ApplyParameters(partDoc, partDef.Parameters);
                partDoc.Update();

                // Save at the end after all modifications
                if (!string.IsNullOrEmpty(partDef.FilePath))
                {
                    CadFileSave.SaveTo((Document)partDoc, partDef.FilePath);
                }
            }
            catch
            {
                // A failed or refused part must not stay open, unsaved and invisible, in the user's Inventor session.
                partDoc.Close(true);
                throw;
            }

            WriteTrace($"Part created successfully: {partDef.DisplayName}");
            return partDoc;
        }

        private void BuildBoxPart(PartDocument partDoc, PartDimensions dims)
        {
            WriteTrace($"  Building box: {dims.Width} x {dims.Depth} x {dims.Height} mm");

            WorkPlane xyPlane = partDoc.ComponentDefinition.WorkPlanes[PartFeatureBuilder.WorkPlaneIndex(DesignSketchPlane.XY)];
            PlanarSketch sketch = partDoc.ComponentDefinition.Sketches.Add(xyPlane);

            // Plan dimensions are millimetres; the Inventor API works in centimetres. The box is centred on the part's
            // Z axis and sits on Z = 0, like the cylinder, so a part placed at Offset Z = Height stands on it.
            var p1 = TG.CreatePoint2d(
                InventorUnits.ToInventorLength(-dims.Width / 2.0),
                InventorUnits.ToInventorLength(-dims.Depth / 2.0));
            var p2 = TG.CreatePoint2d(
                InventorUnits.ToInventorLength(dims.Width / 2.0),
                InventorUnits.ToInventorLength(dims.Depth / 2.0));

            sketch.SketchLines.AddAsTwoPointRectangle(p1, p2);

            if (sketch.SketchLines.Count >= 5)
            {
                sketch.GeometricConstraints.AddCoincident(
                    (SketchEntity)sketch.SketchLines[1],
                    (SketchEntity)sketch.SketchLines[4]);
            }

            Profile profile = sketch.Profiles.AddForSolid(false);

            partDoc.ComponentDefinition.Features.ExtrudeFeatures.AddByDistanceExtent(
                profile,
                InventorUnits.ToInventorLength(dims.Height),
                PartFeatureExtentDirectionEnum.kPositiveExtentDirection,
                PartFeatureOperationEnum.kNewBodyOperation);

            WriteTrace($"  Box extruded: {dims.Width} x {dims.Depth} x {dims.Height} mm");
        }

        /// <summary>
        /// A Cylinder part is a plain cylinder of the planned radius and length. The plan has one radius, so a stepped
        /// head and shaft would be geometry nobody asked for (a part named "Pin" used to come out 30% light).
        /// </summary>
        public static CylinderProfile GetCylinderProfile(PartDefinition partDef, PartDimensions dims)
        {
            return new CylinderProfile
            {
                IsStepped = false,
                HeadRadius = Math.Max(dims.Radius, 2.0),
                ShaftRadius = Math.Max(dims.Radius, 2.0),
                HeadLength = Math.Max(dims.Length, 5.0),
                ShaftLength = 0
            };
        }

        public sealed class CylinderProfile
        {
            public bool IsStepped { get; set; }
            public double HeadRadius { get; set; }
            public double ShaftRadius { get; set; }
            public double HeadLength { get; set; }
            public double ShaftLength { get; set; }
        }

        private void BuildCylinderPart(PartDocument partDoc, PartDefinition partDef)
        {
            PartDimensions dims = partDef.Dimensions;
            CylinderProfile profile = GetCylinderProfile(partDef, dims);

            WriteTrace($"  Building cylinder: name={partDef?.Name ?? "unnamed"}, radius={dims.Radius}, length={dims.Length}");

            WorkPlane xyPlane = partDoc.ComponentDefinition.WorkPlanes[PartFeatureBuilder.WorkPlaneIndex(DesignSketchPlane.XY)];
            PlanarSketch sketch = partDoc.ComponentDefinition.Sketches.Add(xyPlane);
            var center = TG.CreatePoint2d(0, 0);
            sketch.SketchCircles.AddByCenterRadius(
                center, InventorUnits.ToInventorLength(profile.HeadRadius));

            Profile profileItem = sketch.Profiles.AddForSolid(false);
            partDoc.ComponentDefinition.Features.ExtrudeFeatures.AddByDistanceExtent(
                profileItem,
                InventorUnits.ToInventorLength(profile.HeadLength),
                PartFeatureExtentDirectionEnum.kPositiveExtentDirection,
                PartFeatureOperationEnum.kNewBodyOperation);

            partDoc.Update();
            WriteTrace($"  Cylinder built: r={profile.HeadRadius}, h={profile.HeadLength}");

            // Post-generation inspection: verify dimensions match design specification
            InspectGeneratedPart(partDoc, partDef, dims);
        }

        private void InspectGeneratedPart(PartDocument partDoc, PartDefinition partDef, PartDimensions dims)
        {
            try
            {
                MassProperties massProps = partDoc.ComponentDefinition.MassProperties;
                
                // Verify volume is reasonable (non-zero for solid parts)
                if (massProps.Volume <= 0.001)
                {
                    WriteTrace($"  WARNING: Part '{partDef?.Name ?? "unnamed"}' has near-zero volume ({massProps.Volume:F6} cm³). Geometry may be invalid.");
                }

                // For cylinders, verify dimensions are within tolerance of design specification
                if (partDef.Type == PartType.Cylinder)
                {
                    double expectedVolume = Math.PI * dims.Radius * dims.Radius * dims.Length / 1000.0; // Convert mm³ to cm³
                    double volumeTolerance = 0.05; // 5% tolerance
                    
                    if (Math.Abs(massProps.Volume - expectedVolume) > expectedVolume * volumeTolerance)
                    {
                        WriteTrace($"  WARNING: Part '{partDef?.Name ?? "unnamed"}' volume mismatch. Expected ~{expectedVolume:F3} cm³, got {massProps.Volume:F3} cm³ ({Math.Abs(massProps.Volume - expectedVolume) / expectedVolume * 100:F1}% deviation).");
                    }
                    else
                    {
                        WriteTrace($"  Inspection passed: Part '{partDef?.Name ?? "unnamed"}' volume within tolerance ({massProps.Volume:F3} cm³ vs expected ~{expectedVolume:F3} cm³).");
                    }
                }
            }
            catch (Exception ex)
            {
                WriteTrace($"  Inspection error for part '{partDef?.Name ?? "unnamed"}': {ex.Message}");
            }
        }

        private void BuildCustomPart(PartDocument partDoc, PartDefinition partDef)
        {
            PartDimensions dims = partDef?.Dimensions ?? new PartDimensions();

            bool hasExplicitBoxDims = dims.Width > 0 && dims.Depth > 0 && dims.Height > 0;
            bool hasExplicitCylinderDims = dims.Radius > 0 && dims.Length > 0;

            if (hasExplicitBoxDims)
            {
                WriteTrace($"  Building custom part as explicit box strategy: {partDef.DisplayName} | w={dims.Width}, d={dims.Depth}, h={dims.Height}");
                BuildBoxPart(partDoc, dims);
                return;
            }

            if (hasExplicitCylinderDims)
            {
                WriteTrace($"  Building custom part as explicit cylinder strategy: {partDef.DisplayName} | r={dims.Radius}, l={dims.Length}");
                BuildCylinderPart(partDoc, partDef);
                return;
            }

            throw new InvalidOperationException(
                $"Custom part '{partDef?.DisplayName ?? partDef?.Name ?? "unnamed"}' is unsupported without explicit feature definitions or explicit primitive dimensions.");
        }

        private void BuildFromFeatureSpec(PartDocument partDoc, PartDefinition partDef)
        {
            IList<CadFeatureOperation> ordered = OrderFeatures(partDef);
            foreach (CadFeatureOperation feature in ordered)
            {
                switch (feature)
                {
                    case CadProfileExtrudeOperation extrude:
                        BuildProfileFeature(partDoc, partDef, extrude, PartFeatureOperationEnum.kNewBodyOperation);
                        break;
                    case CadProfileCutOperation cut:
                        BuildProfileFeature(partDoc, partDef, cut, PartFeatureOperationEnum.kCutOperation);
                        break;
                    default:
                        throw new NotSupportedException($"Feature '{feature?.Id}' in part '{partDef?.Name}' is not supported by this builder.");
                }
            }
        }

        private IList<CadFeatureOperation> OrderFeatures(PartDefinition partDef)
        {
            var byId = (partDef?.CadDefinition?.Features ?? new List<CadFeatureOperation>())
                .Where(feature => feature != null)
                .ToDictionary(feature => feature.Id, feature => feature, StringComparer.OrdinalIgnoreCase);
            var ordered = new List<CadFeatureOperation>();
            var visiting = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (CadFeatureOperation feature in byId.Values)
                VisitFeature(feature.Id, byId, visiting, visited, ordered);

            return ordered;
        }

        private static void VisitFeature(
            string id,
            Dictionary<string, CadFeatureOperation> byId,
            HashSet<string> visiting,
            HashSet<string> visited,
            List<CadFeatureOperation> ordered)
        {
            if (visited.Contains(id))
                return;
            if (!byId.ContainsKey(id))
                throw new InvalidOperationException($"Feature dependency '{id}' is missing.");
            if (!visiting.Add(id))
                throw new InvalidOperationException($"Feature dependency cycle detected at '{id}'.");

            CadFeatureOperation current = byId[id];
            foreach (string dependency in current.DependsOn ?? new List<string>())
                VisitFeature(dependency, byId, visiting, visited, ordered);

            visiting.Remove(id);
            visited.Add(id);
            ordered.Add(current);
        }

        private void BuildProfileFeature(
            PartDocument partDoc,
            PartDefinition partDef,
            CadProfileOperationBase operation,
            PartFeatureOperationEnum featureOperation)
        {
            WriteTrace($"  Feature strategy: {operation.GetType().Name} ({operation.Id}) for part '{partDef?.Name}'");

            WorkPlane plane = operation.Plane switch
            {
                CadSketchPlane.XY => partDoc.ComponentDefinition.WorkPlanes[PartFeatureBuilder.WorkPlaneIndex(DesignSketchPlane.XY)],
                CadSketchPlane.XZ => partDoc.ComponentDefinition.WorkPlanes[PartFeatureBuilder.WorkPlaneIndex(DesignSketchPlane.XZ)],
                CadSketchPlane.YZ => partDoc.ComponentDefinition.WorkPlanes[PartFeatureBuilder.WorkPlaneIndex(DesignSketchPlane.YZ)],
                _ => throw new NotSupportedException($"Unsupported sketch plane '{operation.Plane}'.")
            };

            PlanarSketch sketch = partDoc.ComponentDefinition.Sketches.Add(plane);
            Point2d origin = TG.CreatePoint2d(InventorUnits.ToInventorLength(operation.OriginX), InventorUnits.ToInventorLength(operation.OriginY));

            switch (operation.Shape)
            {
                case CadProfileShape.Circle:
                    sketch.SketchCircles.AddByCenterRadius(origin, InventorUnits.ToInventorLength(operation.Diameter / 2.0));
                    break;
                case CadProfileShape.Rectangle:
                    Point2d corner = TG.CreatePoint2d(
                        InventorUnits.ToInventorLength(operation.OriginX + operation.Width),
                        InventorUnits.ToInventorLength(operation.OriginY + operation.Depth));
                    sketch.SketchLines.AddAsTwoPointRectangle(origin, corner);
                    break;
                default:
                    throw new NotSupportedException($"Unsupported profile shape '{operation.Shape}'.");
            }

            Profile profile = sketch.Profiles.AddForSolid(false);
            partDoc.ComponentDefinition.Features.ExtrudeFeatures.AddByDistanceExtent(
                profile,
                InventorUnits.ToInventorLength(operation.Distance),
                operation.Symmetric
                    ? PartFeatureExtentDirectionEnum.kSymmetricExtentDirection
                    : PartFeatureExtentDirectionEnum.kPositiveExtentDirection,
                featureOperation);
        }

        private void ApplyParameters(PartDocument partDoc, Dictionary<string, string> parameters)
        {
            foreach (var kvp in parameters)
            {
                try
                {
                    UserParameters userParams = partDoc.ComponentDefinition.Parameters.UserParameters;
                    UserParameter param;

                    try
                    {
                        param = userParams[kvp.Key];
                    }
                    catch
                    {
                        param = userParams.AddByExpression(kvp.Key, kvp.Value, null);
                        continue;
                    }

                    param.Expression = kvp.Value;
                    WriteTrace($"  Parameter set: {kvp.Key} = {kvp.Value}");
                }
                catch (Exception ex)
                {
                    WriteTrace($"  Failed to set parameter '{kvp.Key}': {ex.Message}");
                }
            }
        }

        private void WriteTrace(string message)
        {
            _trace?.Write(message);
            System.Diagnostics.Trace.WriteLine(message);
        }
    }
}
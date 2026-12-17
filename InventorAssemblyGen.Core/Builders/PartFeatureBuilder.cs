using System;
using System.Collections.Generic;
using System.Linq;
using Inventor;
using InventorAssemblyGen.Core.Models;
using InventorAssemblyGen.Core.Services;

namespace InventorAssemblyGen.Core.Builders
{
    /// <summary>Creates native, editable sketch-based features for one machined part, in plan order.</summary>
    internal sealed class PartFeatureBuilder
    {
        private readonly TransientGeometry _tg;

        public PartFeatureBuilder(Application inventorApp)
        {
            _tg = inventorApp.TransientGeometry;
        }

        public void Build(PartDocument document, PartDesign part, GenerationReport report)
        {
            foreach (ModelingOperation feature in part.Features)
            {
                string scope = $"{part.Name}/{feature.Id}";
                try
                {
                    switch (feature)
                    {
                        case ExtrudeOperation extrude:
                            BuildExtrude(document, extrude);
                            break;
                        case RevolveOperation revolve:
                            BuildRevolve(document, revolve);
                            break;
                        case HoleOperation hole:
                            BuildHole(document, hole);
                            break;
                        default:
                            throw new NotSupportedException($"Feature type '{feature.GetType().Name}' is not supported.");
                    }
                    report.Add("Feature", scope, GenerationStatus.Completed, "Created.");
                }
                catch (Exception ex)
                {
                    report.Add("Feature", scope, GenerationStatus.Failed, ex.Message);
                    throw new InvalidOperationException(
                        $"Feature '{feature.Id}' in part '{part.Name}' could not be created: {ex.Message}", ex);
                }
            }
            document.Update();
        }

        private void BuildExtrude(PartDocument document, ExtrudeOperation extrude)
        {
            ProfileDefinition profile = extrude.Profile;
            PlanarSketch sketch = document.ComponentDefinition.Sketches.Add(PlaneFor(document, profile.Plane));
            Point2d origin = _tg.CreatePoint2d(Cm(profile.OriginX), Cm(profile.OriginY));

            if (profile.Shape == DesignProfileShape.Circle)
            {
                sketch.SketchCircles.AddByCenterRadius(origin, Cm(profile.Diameter / 2));
            }
            else
            {
                Point2d corner = _tg.CreatePoint2d(
                    Cm(profile.OriginX + profile.Width),
                    Cm(profile.OriginY + profile.Depth));
                sketch.SketchLines.AddAsTwoPointRectangle(origin, corner);
            }

            Profile sketchProfile = sketch.Profiles.AddForSolid(false);
            document.ComponentDefinition.Features.ExtrudeFeatures.AddByDistanceExtent(
                sketchProfile,
                Cm(extrude.Distance),
                extrude.Symmetric
                    ? PartFeatureExtentDirectionEnum.kSymmetricExtentDirection
                    : PartFeatureExtentDirectionEnum.kPositiveExtentDirection,
                ToOperation(extrude.Operation));
        }

        private void BuildRevolve(PartDocument document, RevolveOperation revolve)
        {
            PlanarSketch sketch = document.ComponentDefinition.Sketches.Add(PlaneFor(document, revolve.Plane));

            var outline = new List<SketchLine>();
            for (int i = 0; i < revolve.Points.Count; i++)
            {
                ProfilePoint start = revolve.Points[i];
                ProfilePoint end = revolve.Points[(i + 1) % revolve.Points.Count];
                outline.Add(sketch.SketchLines.AddByTwoPoints(
                    _tg.CreatePoint2d(Cm(start.X), Cm(start.Y)),
                    _tg.CreatePoint2d(Cm(end.X), Cm(end.Y))));
            }

            // The revolve axis is the sketch's vertical construction line through the origin.
            double axisHalfLength = revolve.Points.Max(p => Math.Abs(p.Y)) + 10;
            SketchLine axis = sketch.SketchLines.AddByTwoPoints(
                _tg.CreatePoint2d(0, -Cm(axisHalfLength)),
                _tg.CreatePoint2d(0, Cm(axisHalfLength)));
            axis.Construction = true;

            Profile profile = sketch.Profiles.AddForSolid(false);
            document.ComponentDefinition.Features.RevolveFeatures.AddFull(profile, axis, ToOperation(revolve.Operation));
        }

        private void BuildHole(PartDocument document, HoleOperation hole)
        {
            PlanarSketch sketch = document.ComponentDefinition.Sketches.Add(PlaneFor(document, hole.Plane));
            Point2d center = _tg.CreatePoint2d(Cm(hole.CenterX), Cm(hole.CenterY));
            sketch.SketchCircles.AddByCenterRadius(center, Cm(hole.Diameter / 2));

            Profile profile = sketch.Profiles.AddForSolid(false);
            document.ComponentDefinition.Features.ExtrudeFeatures.AddByDistanceExtent(
                profile,
                Cm(hole.Depth),
                PartFeatureExtentDirectionEnum.kNegativeExtentDirection,
                PartFeatureOperationEnum.kCutOperation);
        }

        private static WorkPlane PlaneFor(PartDocument document, DesignSketchPlane plane)
        {
            return document.ComponentDefinition.WorkPlanes[WorkPlaneIndex(plane)];
        }

        /// <summary>
        /// Index of a part's origin work plane: 1 = YZ, 2 = XZ, 3 = XY. Measured on Inventor 2027.1: a sketch on
        /// index 1 extrudes along X, so index 1 is the YZ plane (an earlier "1 = XY" assumption built every part sideways).
        /// </summary>
        internal static int WorkPlaneIndex(DesignSketchPlane plane)
        {
            switch (plane)
            {
                case DesignSketchPlane.YZ: return 1;
                case DesignSketchPlane.XZ: return 2;
                case DesignSketchPlane.XY: return 3;
                default: throw new ArgumentOutOfRangeException(nameof(plane));
            }
        }

        /// <summary>Origin work plane index for an MCP plane name ("XY", "XZ" or "YZ"); same mapping as above.</summary>
        internal static int WorkPlaneIndex(string name)
        {
            switch (name)
            {
                case "XY": return WorkPlaneIndex(DesignSketchPlane.XY);
                case "XZ": return WorkPlaneIndex(DesignSketchPlane.XZ);
                case "YZ": return WorkPlaneIndex(DesignSketchPlane.YZ);
                default: throw new ArgumentException($"Unknown work plane: {name}", nameof(name));
            }
        }

        private static PartFeatureOperationEnum ToOperation(BodyOperation operation)
        {
            switch (operation)
            {
                case BodyOperation.NewBody: return PartFeatureOperationEnum.kNewBodyOperation;
                case BodyOperation.Join: return PartFeatureOperationEnum.kJoinOperation;
                case BodyOperation.Cut: return PartFeatureOperationEnum.kCutOperation;
                default: throw new ArgumentOutOfRangeException(nameof(operation));
            }
        }

        private static double Cm(double millimetres) => InventorUnits.ToInventorLength(millimetres);
    }
}

using System;
using Inventor;
using InventorAssemblyGen.Core.Builders;

namespace InventorAssemblyGen.Core.Services
{
    /// <summary>
    /// Sketch and feature helpers for the active part document. Uses the real Inventor
    /// automation surface (<c>PartComponentDefinition.Sketches</c>, <c>Profiles</c>).
    /// </summary>
    public sealed class McpGeometryService : IDisposable
    {
        private readonly Application _application;
        private readonly TransientGeometry _tg;
        private bool _disposed;

        public McpGeometryService(Application inventorApp)
        {
            _application = inventorApp ?? throw new ArgumentNullException(nameof(inventorApp));
            _tg = inventorApp.TransientGeometry;
        }

        public PlanarSketch CreateSketch(string workPlaneName, string sketchName)
        {
            PartDocument part = RequireActivePart();
            WorkPlane plane = GetWorkPlane(part, workPlaneName);

            PlanarSketch sketch = part.ComponentDefinition.Sketches.Add(plane);
            if (!string.IsNullOrWhiteSpace(sketchName))
                sketch.Name = sketchName;
            return sketch;
        }

        public ExtrudeFeature AddExtrusion(PartDocument part, PlanarSketch sketch, double distance, bool symmetric)
        {
            if (part == null)
                throw new ArgumentException("A part document is required.", nameof(part));
            if (sketch == null)
                throw new ArgumentException("A sketch is required.", nameof(sketch));

            Profile profile = sketch.Profiles.AddForSolid(false);
            PartFeatureExtentDirectionEnum direction = symmetric
                ? PartFeatureExtentDirectionEnum.kSymmetricExtentDirection
                : PartFeatureExtentDirectionEnum.kPositiveExtentDirection;

            return part.ComponentDefinition.Features.ExtrudeFeatures.AddByDistanceExtent(
                profile,
                InventorUnits.ToInventorLength(distance),
                direction,
                PartFeatureOperationEnum.kNewBodyOperation);
        }

        public RevolveFeature AddRevolve(PartDocument part, PlanarSketch sketch, double axisLength)
        {
            if (part == null)
                throw new ArgumentException("A part document is required.", nameof(part));
            if (sketch == null)
                throw new ArgumentException("A sketch is required.", nameof(sketch));

            SketchLine axis = sketch.SketchLines.AddByTwoPoints(
                _tg.CreatePoint2d(0, -InventorUnits.ToInventorLength(axisLength)),
                _tg.CreatePoint2d(0, InventorUnits.ToInventorLength(axisLength)));
            axis.Construction = true;

            Profile profile = sketch.Profiles.AddForSolid(false);
            return part.ComponentDefinition.Features.RevolveFeatures.AddFull(
                profile, axis, PartFeatureOperationEnum.kNewBodyOperation);
        }

        public ExtrudeFeature AddHole(PartDocument part, PlanarSketch sketch, double diameter, double depth)
        {
            if (part == null)
                throw new ArgumentException("A part document is required.", nameof(part));
            if (sketch == null)
                throw new ArgumentException("A sketch is required.", nameof(sketch));

            Profile profile = sketch.Profiles.AddForSolid(false);
            return part.ComponentDefinition.Features.ExtrudeFeatures.AddByDistanceExtent(
                profile,
                InventorUnits.ToInventorLength(depth),
                PartFeatureExtentDirectionEnum.kNegativeExtentDirection,
                PartFeatureOperationEnum.kCutOperation);
        }

        private PartDocument RequireActivePart()
        {
            var part = _application.ActiveDocument as PartDocument;
            if (part == null)
                throw new InvalidOperationException("Active document must be a part.");
            return part;
        }

        private static WorkPlane GetWorkPlane(PartDocument part, string name)
        {
            return part.ComponentDefinition.WorkPlanes[PartFeatureBuilder.WorkPlaneIndex(name)];
        }

        public void Dispose()
        {
            if (!_disposed)
            {
                _disposed = true;
            }
        }
    }
}

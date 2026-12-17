using System;
using Inventor;
using InventorAssemblyGen.Core.Builders;
using InventorAssemblyGen.Core.Models;
using IOFile = System.IO.File;
using IOPath = System.IO.Path;

namespace InventorAssemblyGen.Core.Services
{
    /// <summary>
    /// Creates and places components in the active assembly using the real Inventor API.
    /// New components are built as part documents, saved next to the assembly, and then
    /// added to the assembly as occurrences.
    /// </summary>
    public sealed class McpAssemblyService : IDisposable
    {
        private readonly Application _application;
        private readonly TransientGeometry _tg;
        private bool _disposed;

        public McpAssemblyService(Application inventorApp)
        {
            _application = inventorApp ?? throw new ArgumentNullException(nameof(inventorApp));
            _tg = inventorApp.TransientGeometry;
        }

        /// <summary>
        /// Creates a new part document, gives it a primitive body, saves it beside the active
        /// assembly, and adds it to that assembly at the origin.
        /// </summary>
        public PartDocument CreateComponent(string partName, string workPlaneName, PartType type)
        {
            if (string.IsNullOrWhiteSpace(partName))
                throw new ArgumentException("A part name is required.", nameof(partName));

            // Validate the plane name up front so we fail fast with a clear message.
            ValidateWorkPlaneName(workPlaneName);

            AssemblyDocument assembly = RequireActiveAssembly();

            PartDocument document = (PartDocument)_application.Documents.Add(
                DocumentTypeEnum.kPartDocumentObject, "", false);
            try
            {
                // The plane must come from the newly-created PartDocument, NOT from the assembly.
                // A WorkPlane from a different document cannot be used in Sketches.Add() — it
                // passes a cross-document reference that Inventor rejects or silently misinterprets.
                WorkPlane plane = GetWorkPlane(document, workPlaneName);
                BuildPrimitiveBody(document, plane, type);
                document.Update();

                string folder = ResolveComponentFolder(assembly);
                System.IO.Directory.CreateDirectory(folder);
                string path = IOPath.Combine(folder, SafeFileName(partName) + ".ipt");
                if (IOFile.Exists(path))
                    path = IOPath.Combine(folder, SafeFileName(partName) + "_" + Guid.NewGuid().ToString("N") + ".ipt");

                document.SaveAs(path, false);

                Matrix placement = CreateTranslationMatrix(0, 0, 0);
                ComponentOccurrence occurrence = assembly.ComponentDefinition.Occurrences
                    .AddByComponentDefinition((ComponentDefinition)document.ComponentDefinition, placement);
                occurrence.Name = partName;
                assembly.Update();

                return document;
            }
            catch
            {
                document.Close(true);
                throw;
            }
        }

        /// <summary>
        /// Adds an existing part to the active assembly at the given position, in millimetres.
        /// </summary>
        public void PlaceComponent(PartDocument part, string workPlaneName, PositionVector position)
        {
            if (part == null)
                throw new ArgumentException("A part document is required.", nameof(part));

            AssemblyDocument assembly = RequireActiveAssembly();
            // Validate the plane name so an unknown value fails loudly instead of being ignored.
            ValidateWorkPlaneName(workPlaneName);

            double x = position?.X ?? 0;
            double y = position?.Y ?? 0;
            double z = position?.Z ?? 0;

            Matrix placement = CreateTranslationMatrix(x, y, z);
            ComponentOccurrence occurrence = assembly.ComponentDefinition.Occurrences
                .AddByComponentDefinition((ComponentDefinition)part.ComponentDefinition, placement);
            occurrence.Name = part.DisplayName;
            assembly.Update();
        }

        private AssemblyDocument RequireActiveAssembly()
        {
            var assembly = _application.ActiveDocument as AssemblyDocument;
            if (assembly == null)
                throw new InvalidOperationException("Active document must be an assembly.");
            return assembly;
        }

        /// <summary>
        /// Returns the named work plane from the given PartDocument.
        /// Must always come from the same document the sketch will be added to.
        /// </summary>
        private static WorkPlane GetWorkPlane(PartDocument document, string name)
        {
            return document.ComponentDefinition.WorkPlanes[PartFeatureBuilder.WorkPlaneIndex(name)];
        }

        /// <summary>
        /// Validates a work-plane name without resolving it against any document.
        /// Use when a plane is needed for validation only (e.g. PlaceComponent).
        /// </summary>
        private static void ValidateWorkPlaneName(string name)
        {
            switch (name)
            {
                case "XY":
                case "XZ":
                case "YZ":
                    return;
                default:
                    throw new ArgumentException($"Unknown work plane: {name}", nameof(name));
            }
        }

        private void BuildPrimitiveBody(PartDocument document, WorkPlane plane, PartType type)
        {
            PlanarSketch sketch = document.ComponentDefinition.Sketches.Add(plane);
            Profile profile;

            switch (type)
            {
                case PartType.Box:
                {
                    double side = InventorUnits.ToInventorLength(20);
                    Point2d corner = _tg.CreatePoint2d(side, side);
                    sketch.SketchLines.AddAsTwoPointRectangle(_tg.CreatePoint2d(0, 0), corner);
                    profile = sketch.Profiles.AddForSolid(false);
                    document.ComponentDefinition.Features.ExtrudeFeatures.AddByDistanceExtent(
                        profile,
                        side,
                        PartFeatureExtentDirectionEnum.kPositiveExtentDirection,
                        PartFeatureOperationEnum.kNewBodyOperation);
                    break;
                }
                case PartType.Cylinder:
                {
                    double radius = InventorUnits.ToInventorLength(10);
                    double height = InventorUnits.ToInventorLength(20);
                    sketch.SketchCircles.AddByCenterRadius(_tg.CreatePoint2d(0, 0), radius);
                    profile = sketch.Profiles.AddForSolid(false);
                    document.ComponentDefinition.Features.ExtrudeFeatures.AddByDistanceExtent(
                        profile,
                        height,
                        PartFeatureExtentDirectionEnum.kPositiveExtentDirection,
                        PartFeatureOperationEnum.kNewBodyOperation);
                    break;
                }
                default:
                    throw new NotSupportedException(
                        $"Component type '{type}' cannot be created directly; build the part in Inventor and use assembly_place_component.");
            }
        }

        private Matrix CreateTranslationMatrix(double xMm, double yMm, double zMm)
        {
            Matrix matrix = _tg.CreateMatrix();
            matrix.SetToIdentity();
            matrix.SetTranslation(
                _tg.CreateVector(
                    InventorUnits.ToInventorLength(xMm),
                    InventorUnits.ToInventorLength(yMm),
                    InventorUnits.ToInventorLength(zMm)),
                true);
            return matrix;
        }

        private static string ResolveComponentFolder(AssemblyDocument assembly)
        {
            string assemblyFolder = null;
            try
            {
                assemblyFolder = IOPath.GetDirectoryName(assembly.FullFileName);
            }
            catch
            {
                // An unsaved assembly has no path; fall through to the temp folder.
            }

            return string.IsNullOrWhiteSpace(assemblyFolder)
                ? IOPath.Combine(IOPath.GetTempPath(), "InventorAssemblyGen", "components")
                : IOPath.Combine(assemblyFolder, "components");
        }

        private static string SafeFileName(string name)
        {
            char[] invalid = IOPath.GetInvalidFileNameChars();
            var safe = new char[name.Length];
            for (int i = 0; i < name.Length; i++)
            {
                char character = name[i];
                safe[i] = Array.IndexOf(invalid, character) >= 0 || char.IsWhiteSpace(character) ? '_' : character;
            }

            string result = new string(safe).Trim('_', '.');
            return result.Length == 0 ? "component" : result;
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

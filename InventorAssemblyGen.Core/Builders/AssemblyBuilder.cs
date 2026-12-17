using System;
using System.Diagnostics;
using System.Reflection;
using Inventor;
using InventorAssemblyGen.Core.Models;

namespace InventorAssemblyGen.Core.Builders
{
    public class AssemblyBuilder
    {
        private readonly Application _app;
        private readonly TraceWriter _trace;
        private TransientGeometry TG;

        public AssemblyBuilder(Application inventorApp, TraceWriter trace = null)
        {
            _app = inventorApp;
            _trace = trace ?? new TraceWriter();
            TG = _app.TransientGeometry;
        }

        public AssemblyDocument CreateAssembly(TopAssemblyDefinition asmDef)
        {
            WriteTrace($"Creating assembly: {asmDef.DisplayName}");

            AssemblyDocument asmDoc = _app.Documents.Add(
                DocumentTypeEnum.kAssemblyDocumentObject,
                "",
                false) as AssemblyDocument;

            if (!string.IsNullOrEmpty(asmDef.FilePath))
            {
                SaveWithoutOverwrite(asmDoc, asmDef.FilePath);
            }

            return asmDoc;
        }

        public AssemblyDocument CreateSubAssembly(SubAssemblyDefinition subAsmDef)
        {
            WriteTrace($"Creating subassembly: {subAsmDef.DisplayName}");

            AssemblyDocument subDoc = _app.Documents.Add(
                DocumentTypeEnum.kAssemblyDocumentObject,
                "",
                false) as AssemblyDocument;

            if (!string.IsNullOrEmpty(subAsmDef.FilePath))
            {
                SaveWithoutOverwrite(subDoc, subAsmDef.FilePath);
            }

            return subDoc;
        }

        /// <summary>
        /// Saves a newly created assembly document without ever replacing an existing file.
        /// The README contract is that existing CAD files are never overwritten, so a pre-existing
        /// target is reported as an error instead of being silently replaced.
        /// </summary>
        private static void SaveWithoutOverwrite(AssemblyDocument document, string path)
        {
            CadFileSave.SaveTo((Document)document, path);
        }

        public ComponentOccurrence PlacePart(AssemblyDocument asmDoc, PartDefinition partDef, bool isFirst = false)
        {
            WriteTrace($"  Placing part: {partDef.DisplayName}");

            string fullPath = partDef.FilePath;
            if (string.IsNullOrEmpty(fullPath))
            {
                string safeName = System.IO.Path.GetFileNameWithoutExtension(partDef.DisplayName);
                fullPath = System.IO.Path.Combine(
                    System.IO.Path.GetDirectoryName(asmDoc.FullFileName) ?? ".",
                    safeName + ".ipt");
            }

            if (!System.IO.File.Exists(fullPath))
            {
                throw new System.IO.FileNotFoundException($"Part file not found: {fullPath}");
            }

            Document partDoc;
            try
            {
                partDoc = (Document)_app.Documents.ItemByName[fullPath];
            }
            catch
            {
                partDoc = _app.Documents.Open(fullPath, false);
            }

            Matrix transform = TG.CreateMatrix();
            transform.SetToIdentity();

            if (partDef.Offset != null)
            {
                if (double.IsNaN(partDef.Offset.X) || double.IsInfinity(partDef.Offset.X) ||
                    double.IsNaN(partDef.Offset.Y) || double.IsInfinity(partDef.Offset.Y) ||
                    double.IsNaN(partDef.Offset.Z) || double.IsInfinity(partDef.Offset.Z))
                {
                    throw new ArgumentException(
                        $"Invalid placement offset for part '{partDef?.DisplayName ?? partDef?.Name ?? "unnamed"}'. Offsets must be finite millimetre values.");
                }

                transform.SetTranslation(TG.CreateVector(
                    partDef.Offset.X / 10.0,
                    partDef.Offset.Y / 10.0,
                    partDef.Offset.Z / 10.0), false);
                WriteTrace($"  Applying placement offset (mm, world XYZ): X={partDef.Offset.X}, Y={partDef.Offset.Y}, Z={partDef.Offset.Z}");
            }

            if (isFirst)
            {
                WriteTrace($"  Placing at origin (base placement)");
            }

            ComponentOccurrence occurrence = asmDoc.ComponentDefinition.Occurrences.AddByComponentDefinition(
                (ComponentDefinition)((PartDocument)partDoc).ComponentDefinition, transform);

            if (!string.IsNullOrEmpty(partDef.Name))
            {
                occurrence.Name = partDef.Name;
            }

            WriteTrace($"  Part placed: {occurrence.Name}");
            return occurrence;
        }

        public ComponentOccurrence PlaceSubAssembly(AssemblyDocument parentAsmDoc, SubAssemblyDefinition subAsmDef, ComponentOccurrence parentOcc = null, bool isFirst = false)
        {
            WriteTrace($"  Placing subassembly: {subAsmDef.DisplayName}");

            string fullPath = subAsmDef.FilePath;
            if (string.IsNullOrEmpty(fullPath))
            {
                string safeName = System.IO.Path.GetFileNameWithoutExtension(subAsmDef.DisplayName);
                fullPath = System.IO.Path.Combine(
                    System.IO.Path.GetDirectoryName(parentAsmDoc.FullFileName) ?? ".",
                    safeName + ".iam");
            }

            if (!System.IO.File.Exists(fullPath))
            {
                throw new System.IO.FileNotFoundException($"Subassembly file not found: {fullPath}");
            }

            Document subDoc;
            try
            {
                subDoc = (Document)_app.Documents.ItemByName[fullPath];
            }
            catch
            {
                subDoc = _app.Documents.Open(fullPath, false);
            }

            Matrix transform = TG.CreateMatrix();
            transform.SetToIdentity();

            if (isFirst)
            {
                WriteTrace($"  Placing subassembly at origin (base placement)");
            }

            ComponentOccurrence occurrence = parentAsmDoc.ComponentDefinition.Occurrences.AddByComponentDefinition(
                (ComponentDefinition)((AssemblyDocument)subDoc).ComponentDefinition, transform);

            if (!string.IsNullOrEmpty(subAsmDef.Name))
            {
                occurrence.Name = subAsmDef.Name;
            }

            WriteTrace($"  Subassembly placed: {occurrence.Name}");
            return occurrence;
        }

        /// <summary>
        /// Adds a mate or angle constraint between two occurrences.
        /// </summary>
        /// <returns>
        /// True when the constraint was created. False when the constraint could not be realized;
        /// the reason is recorded so the caller can surface it as an actionable failure
        /// rather than silently producing an unconstrained assembly.
        /// </returns>
        public bool AddConstraint(AssemblyDocument asmDoc, ConstraintDefinition constraint, out string failure)
        {
            failure = null;
            WriteTrace($"  Adding constraint: {constraint.Type} between '{constraint.Occurrence1}' and '{constraint.Occurrence2 ?? "(base)"}'");

            ComponentOccurrence occ1 = asmDoc.ComponentDefinition.Occurrences.get_ItemByName(constraint.Occurrence1);

            ComponentOccurrence occ2 = null;
            if (constraint.Occurrence2 != null)
            {
                occ2 = asmDoc.ComponentDefinition.Occurrences.get_ItemByName(constraint.Occurrence2);
            }

            try
            {
                // Get geometry intents from the occurrences
                GeometryIntent intent1 = CreateGeometryIntentFromOccurrence(asmDoc, occ1);

                GeometryIntent intent2 = null;
                if (occ2 != null)
                {
                    intent2 = CreateGeometryIntentFromOccurrence(asmDoc, occ2);
                }

                // The constraint offset is stored in millimetres but the Inventor API works in centimetres.
                double offset = InventorUnits.ToInventorLength(constraint.Offset);

                switch (constraint.Type)
                {
                    case ConstraintType.Mate:
                    case ConstraintType.Coincident:
                        asmDoc.ComponentDefinition.Constraints.AddMateConstraint2(
                            (object)intent1,
                            (object)intent2,
                            offset,
                            InferredTypeEnum.kNoInference,
                            InferredTypeEnum.kNoInference,
                            MateConstraintSolutionTypeEnum.kUndirectedSolutionType,
                            Type.Missing,
                            Type.Missing);
                        break;

                    case ConstraintType.Align:
                    case ConstraintType.Tangent:
                        asmDoc.ComponentDefinition.Constraints.AddFlushConstraint(
                            (object)intent1,
                            (object)intent2,
                            offset);
                        break;

                    case ConstraintType.Angle:
                        if (intent2 == null)
                        {
                            failure = "An angle constraint requires two occurrences.";
                            WriteTrace($"  Failed to add constraint: {failure}");
                            return false;
                        }

                        asmDoc.ComponentDefinition.Constraints.AddAngleConstraint(
                            (object)intent1,
                            (object)intent2,
                            constraint.Angle,
                            AngleConstraintSolutionTypeEnum.kUndirectedSolution);
                        break;

                    default:
                        failure = $"Constraint type '{constraint.Type}' is not supported by this builder.";
                        WriteTrace($"  Failed to add constraint: {failure}");
                        return false;
                }

                WriteTrace("  Constraint added successfully");
                return true;
            }
            catch (Exception ex)
            {
                failure = ex.Message;
                WriteTrace($"  Failed to add constraint: {ex.Message}");
                return false;
            }
        }

        private GeometryIntent CreateGeometryIntentFromOccurrence(AssemblyDocument asmDoc, ComponentOccurrence occ)
        {
            // Get the first face from the occurrence definition and create an assembly-space
            // face proxy using CreateGeometryProxy, then wrap it in a GeometryIntent.
            SurfaceBodies surfaceBodies = occ.Definition.SurfaceBodies;
            if (surfaceBodies.Count > 0)
            {
                SurfaceBody body = surfaceBodies[1];
                if (body.Faces.Count > 0)
                {
                    Face face = body.Faces[1];
                    object proxy = null;
                    occ.CreateGeometryProxy(face, out proxy);
                    if (proxy != null)
                    {
                        return asmDoc.ComponentDefinition.CreateGeometryIntent(proxy, Type.Missing);
                    }
                    return asmDoc.ComponentDefinition.CreateGeometryIntent(face, Type.Missing);
                }
            }
            // Fallback: use the occurrence's definition proxy
            object defProxy = null;
            occ.CreateGeometryProxy(occ.Definition, out defProxy);
            return asmDoc.ComponentDefinition.CreateGeometryIntent(defProxy ?? occ.Definition, Type.Missing);
        }

        public void UpdateAssembly(AssemblyDocument asmDoc, string filePath)
        {
            asmDoc.Update();
            if (!string.IsNullOrEmpty(filePath))
            {
                // CreateAssembly already saved the document at this path, so this saves it in place.
                SaveWithoutOverwrite(asmDoc, filePath);
            }
            WriteTrace("  Assembly updated and saved");
        }

        private void WriteTrace(string message)
        {
            _trace?.Write(message);
            System.Diagnostics.Trace.WriteLine(message);
        }
    }
}
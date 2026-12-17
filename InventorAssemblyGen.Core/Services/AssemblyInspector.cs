using System;
using System.Collections;
using System.Collections.Generic;
using Inventor;
using InventorAssemblyGen.Core.Models;

namespace InventorAssemblyGen.Core.Services
{
    /// <summary>Read-only assembly inspector: hierarchy, materials, mass properties, constraints, interference findings.</summary>
    public sealed class AssemblyInspector
    {
        private readonly Application _app;

        public AssemblyInspector(Application app)
        {
            _app = app ?? throw new ArgumentNullException(nameof(app));
        }

        public AssemblyInspectionReport InspectActiveAssembly()
        {
            var report = new AssemblyInspectionReport();
            _Document active;
            try
            {
                active = _app.ActiveDocument;
            }
            catch
            {
                report.Status = VerificationStatus.Blocked;
                report.Message = "Active Inventor document is unavailable.";
                return report;
            }

            if (active == null || active.DocumentType != DocumentTypeEnum.kAssemblyDocumentObject)
            {
                report.Status = VerificationStatus.Blocked;
                report.Message = "Open an assembly document to inspect.";
                return report;
            }

            return InspectAssembly((AssemblyDocument)active);
        }

        public AssemblyInspectionReport InspectAssembly(AssemblyDocument assembly)
        {
            var report = new AssemblyInspectionReport();
            if (assembly == null)
            {
                report.Status = VerificationStatus.Blocked;
                report.Message = "Assembly document is unavailable.";
                return report;
            }

            report.SourceAssemblyPath = Safe(() => assembly.FullFileName, string.Empty);
            report.SourceRevision = Safe(() => assembly.PropertySets["Design Tracking Properties"]["Revision Number"].Value?.ToString(), string.Empty);

            AssemblyComponentDefinition componentDefinition = assembly.ComponentDefinition;
            FillMassProperties(componentDefinition, report);
            WalkOccurrences(componentDefinition.Occurrences, string.Empty, report);
            ReadConstraints(componentDefinition, report);
            TryAnalyzeInterference(componentDefinition, report);

            report.Status = VerificationStatus.Pass;
            report.Message = "Assembly inspection completed (read-only).";
            return report;
        }

        private static void FillMassProperties(AssemblyComponentDefinition definition, AssemblyInspectionReport report)
        {
            try
            {
                MassProperties mp = definition.MassProperties;
                Point center = mp.CenterOfMass;
                report.AssemblyMassProperties.Area = mp.Area;
                report.AssemblyMassProperties.Volume = mp.Volume;
                report.AssemblyMassProperties.Mass = mp.Mass;
                report.AssemblyMassProperties.CenterOfMassX = center.X;
                report.AssemblyMassProperties.CenterOfMassY = center.Y;
                report.AssemblyMassProperties.CenterOfMassZ = center.Z;
            }
            catch (Exception ex)
            {
                report.Warnings.Add("Could not read assembly mass properties: " + ex.Message);
            }
        }

        private static void WalkOccurrences(IEnumerable occurrences, string parentPath, AssemblyInspectionReport report)
        {
            foreach (ComponentOccurrence occurrence in occurrences)
            {
                string path = string.IsNullOrWhiteSpace(parentPath) ? occurrence.Name : parentPath + "/" + occurrence.Name;
                var snapshot = new ComponentOccurrenceSnapshot
                {
                    Name = occurrence.Name,
                    Path = path,
                    Suppressed = Safe(() => occurrence.Suppressed, false),
                    Grounded = Safe(() => occurrence.Grounded, false),
                    DocumentType = Safe(() => occurrence.DefinitionDocumentType.ToString(), string.Empty),
                    DocumentName = Safe(() => occurrence.Definition?.Document?.DisplayName, string.Empty),
                    UnresolvedReference = Safe(() => occurrence.ReferencedDocumentDescriptor.ReferenceMissing, false),
                    Material = ReadMaterial(occurrence),
                    Mass = ReadOccurrenceMass(occurrence)
                };

                report.Components.Add(snapshot);

                try
                {
                    if (occurrence.SubOccurrences != null && occurrence.SubOccurrences.Count > 0)
                        WalkOccurrences(occurrence.SubOccurrences, path, report);
                }
                catch
                {
                    // Keep read-only traversal resilient.
                }
            }
        }

        private static void ReadConstraints(AssemblyComponentDefinition definition, AssemblyInspectionReport report)
        {
            try
            {
                foreach (AssemblyConstraint constraint in definition.Constraints)
                {
                    report.Constraints.Add(new ConstraintSnapshot
                    {
                        Name = constraint.Name,
                        Type = constraint.Type.ToString(),
                        OccurrenceOne = Safe(() => constraint.OccurrenceOne?.Name, string.Empty),
                        OccurrenceTwo = Safe(() => constraint.OccurrenceTwo?.Name, string.Empty)
                    });
                }
            }
            catch (Exception ex)
            {
                report.Warnings.Add("Could not read assembly constraints: " + ex.Message);
            }
        }

        private static void TryAnalyzeInterference(AssemblyComponentDefinition definition, AssemblyInspectionReport report)
        {
            try
            {
                object raw = definition.GetType().InvokeMember(
                    "AnalyzeInterference",
                    System.Reflection.BindingFlags.InvokeMethod |
                    System.Reflection.BindingFlags.Public |
                    System.Reflection.BindingFlags.Instance,
                    null,
                    definition,
                    null);

                if (raw is IEnumerable enumerable)
                {
                    foreach (object item in enumerable)
                    {
                        report.Interferences.Add(new InterferenceSnapshot
                        {
                            OccurrenceOne = ReadProperty(item, "OccurrenceOne", "Name"),
                            OccurrenceTwo = ReadProperty(item, "OccurrenceTwo", "Name"),
                            InterferenceVolume = ReadDouble(item, "Volume")
                        });
                    }
                }
            }
            catch (Exception ex)
            {
                report.Warnings.Add("Interference analysis not available through current automation surface: " + ex.Message);
            }
        }

        private static string ReadMaterial(ComponentOccurrence occurrence)
        {
            try
            {
                object definition = occurrence.Definition;
                object material = definition?.GetType().InvokeMember(
                    "Material",
                    System.Reflection.BindingFlags.GetProperty |
                    System.Reflection.BindingFlags.Public |
                    System.Reflection.BindingFlags.Instance,
                    null,
                    definition,
                    null);
                return material?.GetType().InvokeMember(
                    "Name",
                    System.Reflection.BindingFlags.GetProperty |
                    System.Reflection.BindingFlags.Public |
                    System.Reflection.BindingFlags.Instance,
                    null,
                    material,
                    null)?.ToString();
            }
            catch
            {
                return string.Empty;
            }
        }

        private static double? ReadOccurrenceMass(ComponentOccurrence occurrence)
        {
            try
            {
                MassProperties mp = occurrence.MassProperties;
                return mp.Mass;
            }
            catch
            {
                return null;
            }
        }

        private static string ReadProperty(object instance, string propertyName, string nestedName)
        {
            try
            {
                object nested = instance?.GetType().InvokeMember(
                    propertyName,
                    System.Reflection.BindingFlags.GetProperty |
                    System.Reflection.BindingFlags.Public |
                    System.Reflection.BindingFlags.Instance,
                    null,
                    instance,
                    null);
                return nested?.GetType().InvokeMember(
                    nestedName,
                    System.Reflection.BindingFlags.GetProperty |
                    System.Reflection.BindingFlags.Public |
                    System.Reflection.BindingFlags.Instance,
                    null,
                    nested,
                    null)?.ToString();
            }
            catch
            {
                return string.Empty;
            }
        }

        private static double? ReadDouble(object instance, string propertyName)
        {
            try
            {
                object value = instance?.GetType().InvokeMember(
                    propertyName,
                    System.Reflection.BindingFlags.GetProperty |
                    System.Reflection.BindingFlags.Public |
                    System.Reflection.BindingFlags.Instance,
                    null,
                    instance,
                    null);
                if (value is double d)
                    return d;
                if (value != null && double.TryParse(value.ToString(), out double parsed))
                    return parsed;
            }
            catch
            {
            }

            return null;
        }

        private static T Safe<T>(Func<T> read, T fallback)
        {
            try { return read(); }
            catch { return fallback; }
        }
    }
}

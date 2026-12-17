using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Inventor;
using InventorAssemblyGen.Core.Models;
using InventorAssemblyGen.Core.Services;

namespace InventorAssemblyGen.Core.Builders
{
    public sealed record MachineBuildResult(bool IsComplete, string AssemblyPath, IReadOnlyList<string> PartPaths)
    {
        /// <summary>True when the user stopped the build between steps; <see cref="PartPaths"/> lists what was saved.</summary>
        public bool Cancelled { get; init; }
    }

    /// <summary>Build progress: step <see cref="Step"/> of <see cref="Total"/> (parts, then the assembly).</summary>
    public sealed record BuildProgress(int Step, int Total, string Name);

    /// <summary>
    /// Creates native Inventor part and assembly documents from a validated design plan.
    /// Generation stops at the first failed part or feature, and existing files are never overwritten.
    /// </summary>
    public sealed class MachineDesignBuilder
    {
        private readonly Application _app;
        private readonly TraceWriter _trace;

        public MachineDesignBuilder(Application inventorApp, TraceWriter trace = null)
        {
            _app = inventorApp ?? throw new ArgumentNullException(nameof(inventorApp));
            _trace = trace ?? new TraceWriter();
        }

        public MachineBuildResult Build(MachineDesignPlan plan, string outputDirectory, GenerationReport report)
        {
            // No yield callback, so nothing below actually suspends: this runs synchronously as before.
            return BuildCoreAsync(plan, outputDirectory, report, null, CancellationToken.None, null).GetAwaiter().GetResult();
        }

        /// <summary>
        /// Builds like <see cref="Build"/> but reports progress before each step and awaits
        /// <paramref name="yieldBetweenSteps"/> after each saved part, so a UI on Inventor's thread can repaint
        /// and process Stop. A stop takes effect between steps; files already saved are kept.
        /// </summary>
        public Task<MachineBuildResult> BuildAsync(
            MachineDesignPlan plan,
            string outputDirectory,
            GenerationReport report,
            IProgress<BuildProgress> progress,
            CancellationToken cancellationToken,
            Func<Task> yieldBetweenSteps)
        {
            return BuildCoreAsync(plan, outputDirectory, report, progress, cancellationToken, yieldBetweenSteps);
        }

        internal static bool ShouldStopBeforeStep(CancellationToken cancellationToken) => cancellationToken.IsCancellationRequested;

        private async Task<MachineBuildResult> BuildCoreAsync(
            MachineDesignPlan plan,
            string outputDirectory,
            GenerationReport report,
            IProgress<BuildProgress> progress,
            CancellationToken cancellationToken,
            Func<Task> yieldBetweenSteps)
        {
            ArgumentNullException.ThrowIfNull(plan);
            ArgumentNullException.ThrowIfNull(report);
            if (string.IsNullOrWhiteSpace(outputDirectory))
                throw new ArgumentException("An output folder is required.", nameof(outputDirectory));

            DesignPlanValidationResult validation = DesignPlanValidator.Validate(plan);
            if (!validation.IsValid)
                throw new ArgumentException("The design plan is invalid: " + string.Join(" ", validation.Errors), nameof(plan));

            var commandDispatcher = new InventorCommandDispatcher();
            commandDispatcher.ApplyToPlan(plan, report);

            string root = System.IO.Path.GetFullPath(outputDirectory);
            System.IO.Directory.CreateDirectory(root);

            var partPaths = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (PartDesign part in plan.Parts)
                partPaths[part.Id] = System.IO.Path.Combine(root, DesignPlanValidator.FileStem(part.Name) + ".ipt");
            string assemblyPath = System.IO.Path.Combine(root, DesignPlanValidator.FileStem(plan.Assemblies[0].Name) + ".iam");

            foreach (string path in partPaths.Values.Append(assemblyPath))
            {
                if (System.IO.File.Exists(path))
                    throw new System.IO.IOException($"'{path}' already exists. Choose an empty output folder; existing files are never overwritten.");
            }

            var savedParts = new List<string>();
            var featureBuilder = new PartFeatureBuilder(_app);
            int total = plan.Parts.Count + 1;
            int step = 0;
            foreach (PartDesign part in plan.Parts)
            {
                // Report, then let the UI paint it and process Stop, before Inventor is busy with this part.
                progress?.Report(new BuildProgress(++step, total, part.Name));
                if (yieldBetweenSteps != null)
                    await yieldBetweenSteps();
                if (ShouldStopBeforeStep(cancellationToken))
                    return Stopped(report, savedParts);

                var document = (PartDocument)_app.Documents.Add(DocumentTypeEnum.kPartDocumentObject, "", false);
                try
                {
                    featureBuilder.Build(document, part, report);
                    ApplyPartParameters(document, part, report);
                    ApplyEngineeringParameters(document, $"Part '{part.Name}'", report);
                    document.SaveAs(partPaths[part.Id], false);
                    savedParts.Add(partPaths[part.Id]);
                    _trace.Write($"Saved part '{part.Name}'.");
                }
                catch (Exception ex)
                {
                    _trace.Write($"Part '{part.Name}' failed: {ex}");
                    report.Add("Part", part.Name, GenerationStatus.Failed, ex.Message);
                    return new MachineBuildResult(false, null, savedParts);
                }
                finally
                {
                    document.Close(true);
                }
            }

            progress?.Report(new BuildProgress(++step, total, plan.Assemblies[0].Name));
            if (yieldBetweenSteps != null)
                await yieldBetweenSteps();
            if (ShouldStopBeforeStep(cancellationToken))
                return Stopped(report, savedParts);

            TransientGeometry tg = _app.TransientGeometry;
            var assembly = (AssemblyDocument)_app.Documents.Add(DocumentTypeEnum.kAssemblyDocumentObject, "", false);
            var openedParts = new List<PartDocument>();
            try
            {
                foreach (OccurrenceDesign occurrence in plan.Occurrences)
                {
                    var partDocument = (PartDocument)_app.Documents.Open(partPaths[occurrence.PartId], false);
                    openedParts.Add(partDocument);

                    Matrix placement = tg.CreateMatrix();
                    placement.SetTranslation(tg.CreateVector(
                        InventorUnits.ToInventorLength(occurrence.Translation.X),
                        InventorUnits.ToInventorLength(occurrence.Translation.Y),
                        InventorUnits.ToInventorLength(occurrence.Translation.Z)), true);

                    ComponentOccurrence created = assembly.ComponentDefinition.Occurrences.AddByComponentDefinition(
                        (ComponentDefinition)partDocument.ComponentDefinition,
                        placement);
                    created.Name = occurrence.Name;
                    report.Add("Occurrence", occurrence.Name, GenerationStatus.Completed, "Placed at the planned translation.");
                }

                ApplyEngineeringParameters(assembly, $"Assembly '{plan.Name}'", report);
                assembly.SaveAs(assemblyPath, false);
                report.Add("Assembly", plan.Name, GenerationStatus.Completed, $"Saved '{assemblyPath}'.");
                return new MachineBuildResult(true, assemblyPath, savedParts);
            }
            catch (Exception ex)
            {
                _trace.Write($"Assembly '{plan.Name}' failed: {ex}");
                report.Add("Assembly", plan.Name, GenerationStatus.Failed, ex.Message);
                return new MachineBuildResult(false, null, savedParts);
            }
            finally
            {
                assembly.Close(true);
                foreach (PartDocument opened in openedParts)
                    opened.Close(true);
            }
        }

        private static MachineBuildResult Stopped(GenerationReport report, List<string> savedParts)
        {
            report.Add("Build", "Stopped", GenerationStatus.Failed,
                $"Stopped by the user after {savedParts.Count} saved part(s); saved files were kept.");
            return new MachineBuildResult(false, null, savedParts) { Cancelled = true };
        }

        private static void ApplyPartParameters(PartDocument document, PartDesign part, GenerationReport report)
        {
            if (part?.Parameters == null || part.Parameters.Count == 0)
                return;

            UserParameters userParameters = document.ComponentDefinition.Parameters.UserParameters;
            foreach (KeyValuePair<string, string> parameter in part.Parameters)
            {
                try
                {
                    UserParameter existing = null;
                    try
                    {
                        existing = userParameters[parameter.Key];
                    }
                    catch
                    {
                        // not existing yet
                    }

                    if (existing == null)
                    {
                        userParameters.AddByExpression(parameter.Key, parameter.Value, null);
                    }
                    else
                    {
                        existing.Expression = parameter.Value;
                    }

                    report.Add("Parameter", part.Name, GenerationStatus.Completed,
                        $"Set '{parameter.Key}' = '{parameter.Value}'.");
                }
                catch (Exception ex)
                {
                    report.Add("Parameter", part.Name, GenerationStatus.Failed,
                        $"Could not set '{parameter.Key}' = '{parameter.Value}': {ex.Message}");
                }
            }
        }

        private static void ApplyEngineeringParameters(PartDocument document, string scope, GenerationReport report)
        {
            ApplyEngineeringParametersCore(document.ComponentDefinition.MassProperties, GetOrCreateUserPropertySet(document.PropertySets), scope, report);
        }

        private static void ApplyEngineeringParameters(AssemblyDocument document, string scope, GenerationReport report)
        {
            ApplyEngineeringParametersCore(document.ComponentDefinition.MassProperties, GetOrCreateUserPropertySet(document.PropertySets), scope, report);
        }

        /// <summary>
        /// Returns the user-defined ("Custom") property set, creating it only when it is truly absent.
        /// The set is matched by its fixed internal id or name: its display name differs between Inventor
        /// versions and languages (Inventor 2027 does not show "Inventor User Defined Properties"), and adding
        /// a set that already exists fails with E_INVALIDARG.
        /// </summary>
        private static PropertySet GetOrCreateUserPropertySet(PropertySets propertySets)
        {
            const string setName = "Inventor User Defined Properties";
            const string setInternalName = "{D5CDD505-2E9C-101B-9397-08002B2CF9AE}";
            foreach (PropertySet set in propertySets)
            {
                if (string.Equals(set.InternalName, setInternalName, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(set.Name, setName, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(set.DisplayName, setName, StringComparison.OrdinalIgnoreCase))
                    return set;
            }
            return propertySets.Add(setName, setInternalName);
        }

        private static void ApplyEngineeringParametersCore(MassProperties massProperties, PropertySet properties, string scope, GenerationReport report)
        {
            Point center = massProperties.CenterOfMass;
            double area = massProperties.Area;
            double volume = massProperties.Volume;
            double mass = massProperties.Mass;
            double density = volume > 0 ? mass / volume : 0;
            double compactness = area > 0 ? volume / area : 0;

            SetCustomProperty(properties, "IAG_Area_cm2", area);
            SetCustomProperty(properties, "IAG_Volume_cm3", volume);
            SetCustomProperty(properties, "IAG_Mass", mass);
            SetCustomProperty(properties, "IAG_Density_mass_per_cm3", density);
            SetCustomProperty(properties, "IAG_CenterOfMass_X_cm", center.X);
            SetCustomProperty(properties, "IAG_CenterOfMass_Y_cm", center.Y);
            SetCustomProperty(properties, "IAG_CenterOfMass_Z_cm", center.Z);
            SetCustomProperty(properties, "IAG_Compactness_VolumeOverArea", compactness);

            report.Add("Engineering", scope, GenerationStatus.Completed,
                "Added Inventor mass-property parameters (area, volume, mass, density, center of mass, compactness).");
        }

        private static void SetCustomProperty(PropertySet properties, string name, object value)
        {
            try
            {
                Property property = properties[name];
                property.Value = value;
            }
            catch
            {
                properties.Add(value, name);
            }
        }
    }
}

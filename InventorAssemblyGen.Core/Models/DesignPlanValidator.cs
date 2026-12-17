using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace InventorAssemblyGen.Core.Models
{
    public sealed class DesignPlanValidationResult
    {
        public List<string> Errors { get; } = new List<string>();
        public List<string> Warnings { get; } = new List<string>();
        public bool IsValid => Errors.Count == 0;
    }

    /// <summary>Checks a design plan before any Inventor document is touched.</summary>
    public static class DesignPlanValidator
    {
        private const double MinimumOutlineArea = 1e-6;
        private const string ConceptWarning =
            "Concept layout only: it has not been checked for stiffness, safety, interference, or manufacturability.";

        public static DesignPlanValidationResult Validate(MachineDesignPlan plan)
        {
            var result = new DesignPlanValidationResult();
            if (plan == null)
            {
                result.Errors.Add("The design plan is missing.");
                return result;
            }

            if (plan.SchemaVersion != MachineDesignSchema.CurrentVersion)
                result.Errors.Add($"Unsupported or missing schema version {plan.SchemaVersion}; this release reads version {MachineDesignSchema.CurrentVersion}.");
            if (plan.Status != MachineDesignSchema.ConceptStatus)
                result.Errors.Add("Status must be 'Concept'; generated designs are never labelled validated or fabrication-ready.");
            if (plan.Units != MachineDesignSchema.MillimetreUnits)
                result.Errors.Add("Units must be 'mm'.");
            if (FileStem(plan.Name) == null)
                result.Errors.Add("The design needs a name containing at least one letter or digit.");

            ValidateParts(plan, result);
            ValidateAssembly(plan, result);
            ValidateCommandProgram(plan, result);

            result.Warnings.Add(ConceptWarning);
            if (plan.UnresolvedDecisions != null && plan.UnresolvedDecisions.Count > 0)
                result.Warnings.Add($"{plan.UnresolvedDecisions.Count} unresolved engineering decision(s) must be reviewed before fabrication.");
            return result;
        }

        /// <summary>Returns a file-name-safe stem for a display name, or null when nothing usable remains.</summary>
        public static string FileStem(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
                return null;

            char[] invalid = Path.GetInvalidFileNameChars();
            char[] safe = name
                .Select(c => Array.IndexOf(invalid, c) >= 0 || char.IsWhiteSpace(c) ? '_' : c)
                .ToArray();
            string stem = new string(safe).Trim('_', '.');
            return stem.Length == 0 ? null : stem;
        }

        private static void ValidateParts(MachineDesignPlan plan, DesignPlanValidationResult result)
        {
            if (plan.Parts == null || plan.Parts.Count == 0)
            {
                result.Errors.Add("The design must contain at least one part.");
                return;
            }

            var partIds = new HashSet<string>(StringComparer.Ordinal);
            var partStems = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var featureIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (PartDesign part in plan.Parts)
            {
                if (part == null)
                {
                    result.Errors.Add("A part entry is empty.");
                    continue;
                }

                string label = $"Part '{part.Name ?? part.Id}'";
                if (string.IsNullOrWhiteSpace(part.Id) || !partIds.Add(part.Id))
                    result.Errors.Add($"{label}: part ids must be unique and non-empty.");

                string stem = FileStem(part.Name);
                if (stem == null || !partStems.Add(stem))
                    result.Errors.Add($"{label}: part names must be unique and contain at least one letter or digit.");

                if (part.Kind != DesignPartKind.Machined)
                    result.Errors.Add($"{label}: {part.Kind} parts are not supported in this release; only Machined solids can be generated.");

                bool hasLegacyFeatures = part.Features != null && part.Features.Count > 0;
                bool hasProgramFeatures = HasFeatureCommandForPart(plan, part.Id);
                if (!hasLegacyFeatures && !hasProgramFeatures)
                {
                    result.Errors.Add($"{label}: at least one feature is required (legacy Features or Program feature command).");
                    continue;
                }

                if (hasLegacyFeatures)
                {
                    ValidateFeatures(part, label, featureIds, result);
                }
            }
        }

        private static void ValidateFeatures(PartDesign part, string label, HashSet<string> featureIds, DesignPlanValidationResult result)
        {
            bool hasBody = false;
            foreach (ModelingOperation feature in part.Features)
            {
                if (feature == null)
                {
                    result.Errors.Add($"{label}: feature entries cannot be empty.");
                    continue;
                }

                string featureLabel = $"{label}, feature '{feature.Id}'";
                if (string.IsNullOrWhiteSpace(feature.Id) || !featureIds.Add(feature.Id))
                    result.Errors.Add($"{featureLabel}: feature ids must be unique across the design.");

                BodyOperation operation;
                switch (feature)
                {
                    case ExtrudeOperation extrude:
                        operation = extrude.Operation;
                        ValidateExtrude(extrude, featureLabel, result);
                        break;
                    case RevolveOperation revolve:
                        operation = revolve.Operation;
                        ValidateRevolve(revolve, featureLabel, result);
                        break;
                    case HoleOperation hole:
                        operation = BodyOperation.Cut;
                        ValidateHole(hole, featureLabel, result);
                        break;
                    default:
                        result.Errors.Add($"{featureLabel}: unsupported feature type.");
                        continue;
                }

                if (!hasBody && operation != BodyOperation.NewBody)
                    result.Errors.Add($"{featureLabel}: the first feature of a part must create a new body.");
                if (operation == BodyOperation.NewBody)
                    hasBody = true;
            }
        }

        private static void ValidateExtrude(ExtrudeOperation extrude, string label, DesignPlanValidationResult result)
        {
            ProfileDefinition profile = extrude.Profile;
            if (profile == null)
            {
                result.Errors.Add($"{label}: a profile is required.");
                return;
            }

            if (!IsFinite(profile.OriginX) || !IsFinite(profile.OriginY))
                result.Errors.Add($"{label}: profile origin must be finite.");

            switch (profile.Shape)
            {
                case DesignProfileShape.Rectangle:
                    if (!IsPositive(profile.Width) || !IsPositive(profile.Depth))
                        result.Errors.Add($"{label}: rectangle width and depth must be positive.");
                    break;
                case DesignProfileShape.Circle:
                    if (!IsPositive(profile.Diameter))
                        result.Errors.Add($"{label}: circle diameter must be positive.");
                    break;
                default:
                    result.Errors.Add($"{label}: unsupported profile shape.");
                    break;
            }

            if (!IsPositive(extrude.Distance))
                result.Errors.Add($"{label}: extrusion distance must be positive.");
        }

        private static void ValidateRevolve(RevolveOperation revolve, string label, DesignPlanValidationResult result)
        {
            if (revolve.Points == null || revolve.Points.Count < 3)
            {
                result.Errors.Add($"{label}: a revolve outline needs at least three points.");
                return;
            }

            if (revolve.Points.Any(p => p == null || !IsFinite(p.X) || !IsFinite(p.Y)))
            {
                result.Errors.Add($"{label}: outline coordinates must be finite numbers.");
                return;
            }

            if (revolve.Points.Any(p => p.X < 0))
                result.Errors.Add($"{label}: outline radius (X) cannot be negative.");

            for (int i = 0; i < revolve.Points.Count; i++)
            {
                ProfilePoint start = revolve.Points[i];
                ProfilePoint end = revolve.Points[(i + 1) % revolve.Points.Count];
                if (start.X == end.X && start.Y == end.Y)
                {
                    result.Errors.Add($"{label}: consecutive outline points must be distinct.");
                    return;
                }
            }

            if (Math.Abs(SignedArea(revolve.Points)) < MinimumOutlineArea)
                result.Errors.Add($"{label}: outline encloses no area.");
        }

        private static void ValidateHole(HoleOperation hole, string label, DesignPlanValidationResult result)
        {
            if (hole == null)
            {
                result.Errors.Add($"{label}: hole payload is missing.");
                return;
            }

            if (!IsPositive(hole.Diameter))
                result.Errors.Add($"{label}: Diameter must be positive.");
            if (!IsPositive(hole.Depth))
                result.Errors.Add($"{label}: Depth must be positive.");
            if (!Enum.IsDefined(typeof(DesignSketchPlane), hole.Plane))
                result.Errors.Add($"{label}: Plane must be XY, XZ, or YZ.");
            if (!IsFinite(hole.CenterX) || !IsFinite(hole.CenterY))
                result.Errors.Add($"{label}: CenterX and CenterY must be finite.");
        }

        private static void ValidateAssembly(MachineDesignPlan plan, DesignPlanValidationResult result)
        {
            if (plan.Assemblies == null || plan.Assemblies.Count != 1)
            {
                result.Errors.Add("Exactly one top-level assembly is supported in this release.");
            }
            else if (FileStem(plan.Assemblies[0]?.Name) == null)
            {
                result.Errors.Add("The top-level assembly needs a name containing at least one letter or digit.");
            }

            HashSet<string> partIds = plan.Parts?
                .Where(p => p != null)
                .Select(p => p.Id)
                .ToHashSet(StringComparer.Ordinal)
                ?? new HashSet<string>(StringComparer.Ordinal);

            if (plan.Occurrences == null || plan.Occurrences.Count == 0)
            {
                result.Errors.Add("The assembly must place at least one part occurrence.");
                return;
            }

            var occurrenceIds = new HashSet<string>(StringComparer.Ordinal);
            var occurrenceNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var placedParts = new HashSet<string>(StringComparer.Ordinal);
            foreach (OccurrenceDesign occurrence in plan.Occurrences)
            {
                if (occurrence == null)
                {
                    result.Errors.Add("An occurrence entry is empty.");
                    continue;
                }

                string label = $"Occurrence '{occurrence.Name ?? occurrence.Id}'";
                if (string.IsNullOrWhiteSpace(occurrence.Id) || !occurrenceIds.Add(occurrence.Id))
                    result.Errors.Add($"{label}: occurrence ids must be unique and non-empty.");
                if (string.IsNullOrWhiteSpace(occurrence.Name) || !occurrenceNames.Add(occurrence.Name))
                    result.Errors.Add($"{label}: occurrence names must be unique and non-empty.");

                if (!partIds.Contains(occurrence.PartId))
                    result.Errors.Add($"{label}: references unknown part '{occurrence.PartId}'.");
                else
                    placedParts.Add(occurrence.PartId);

                PlacementMm t = occurrence.Translation;
                if (t == null || !IsFinite(t.X) || !IsFinite(t.Y) || !IsFinite(t.Z))
                    result.Errors.Add($"{label}: translation must have finite X, Y, and Z values.");
            }

            foreach (PartDesign part in plan.Parts ?? new List<PartDesign>())
            {
                if (part != null && !placedParts.Contains(part.Id))
                    result.Warnings.Add($"Part '{part.Name}' is defined but not placed in the assembly.");
            }
        }

        private static bool HasFeatureCommandForPart(MachineDesignPlan plan, string partId)
        {
            if (string.IsNullOrWhiteSpace(partId))
                return false;

            IReadOnlyList<InventorCommand> steps = plan.Program?.Steps;
            if (steps == null || steps.Count == 0)
                return false;

            return steps.OfType<FeatureInventorCommand>()
                .Any(step => string.Equals(step.PartId, partId, StringComparison.Ordinal));
        }

        private static void ValidateCommandProgram(MachineDesignPlan plan, DesignPlanValidationResult result)
        {
            CommandProgram program = plan.Program;
            if (program == null || program.Steps == null || program.Steps.Count == 0)
                return;

            if (!string.IsNullOrWhiteSpace(program.CapabilityProfile) &&
                !string.Equals(program.CapabilityProfile, InventorCapabilityCatalog.ProfileVersion, StringComparison.Ordinal))
            {
                result.Warnings.Add(
                    $"Command program capability profile '{program.CapabilityProfile}' differs from runtime profile '{InventorCapabilityCatalog.ProfileVersion}'.");
            }

            HashSet<string> partIds = plan.Parts?
                .Where(p => p != null && !string.IsNullOrWhiteSpace(p.Id))
                .Select(p => p.Id)
                .ToHashSet(StringComparer.Ordinal)
                ?? new HashSet<string>(StringComparer.Ordinal);

            HashSet<string> assemblyIds = plan.Assemblies?
                .Where(a => a != null && !string.IsNullOrWhiteSpace(a.Id))
                .Select(a => a.Id)
                .ToHashSet(StringComparer.Ordinal)
                ?? new HashSet<string>(StringComparer.Ordinal);

            var commandIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (InventorCommand command in program.Steps)
            {
                if (command == null)
                {
                    result.Errors.Add("Program command entries cannot be empty.");
                    continue;
                }

                string label = $"Program command '{command.Id}'";
                if (string.IsNullOrWhiteSpace(command.Id) || !commandIds.Add(command.Id))
                    result.Errors.Add($"{label}: command ids must be unique and non-empty.");

                if (string.IsNullOrWhiteSpace(command.OperationId))
                {
                    result.Errors.Add($"{label}: OperationId is required.");
                }
                else if (!InventorCapabilityCatalog.IsAllowedOperation(command.OperationId))
                {
                    result.Errors.Add($"{label}: operation '{command.OperationId}' is not in the allow-list.");
                }

                foreach (string dependencyId in command.DependsOn ?? new List<string>())
                {
                    if (string.IsNullOrWhiteSpace(dependencyId))
                        result.Errors.Add($"{label}: dependency ids must be non-empty.");
                    else if (dependencyId == command.Id)
                        result.Errors.Add($"{label}: a command cannot depend on itself.");
                }

                if (command is FeatureInventorCommand featureCommand)
                {
                    if (string.IsNullOrWhiteSpace(featureCommand.PartId) || !partIds.Contains(featureCommand.PartId))
                        result.Errors.Add($"{label}: references unknown part '{featureCommand.PartId}'.");
                    if (featureCommand.Feature == null)
                        result.Errors.Add($"{label}: feature payload is required.");
                }
                else if (command is PlacementInventorCommand placementCommand)
                {
                    if (string.IsNullOrWhiteSpace(placementCommand.AssemblyId) || !assemblyIds.Contains(placementCommand.AssemblyId))
                        result.Errors.Add($"{label}: references unknown assembly '{placementCommand.AssemblyId}'.");
                    if (string.IsNullOrWhiteSpace(placementCommand.PartId) || !partIds.Contains(placementCommand.PartId))
                        result.Errors.Add($"{label}: references unknown part '{placementCommand.PartId}'.");
                }
                else if (command is ConstraintInventorCommand constraintCommand)
                {
                    if (string.IsNullOrWhiteSpace(constraintCommand.AssemblyId) || !assemblyIds.Contains(constraintCommand.AssemblyId))
                        result.Errors.Add($"{label}: references unknown assembly '{constraintCommand.AssemblyId}'.");
                    if (string.IsNullOrWhiteSpace(constraintCommand.Occurrence1) ||
                        !plan.Occurrences.Any(occ => string.Equals(occ?.Id, constraintCommand.Occurrence1, StringComparison.Ordinal)))
                    {
                        result.Errors.Add($"{label}: references unknown occurrence '{constraintCommand.Occurrence1}'.");
                    }
                    if (string.IsNullOrWhiteSpace(constraintCommand.Occurrence2) ||
                        !plan.Occurrences.Any(occ => string.Equals(occ?.Id, constraintCommand.Occurrence2, StringComparison.Ordinal)))
                    {
                        result.Errors.Add($"{label}: references unknown occurrence '{constraintCommand.Occurrence2}'.");
                    }
                    if (string.IsNullOrWhiteSpace(constraintCommand.Reference1) || string.IsNullOrWhiteSpace(constraintCommand.Reference2))
                    {
                        result.Errors.Add($"{label}: Reference1 and Reference2 are required for deterministic constraint solving.");
                    }
                }
                else if (command is ParameterInventorCommand parameterCommand)
                {
                    if (string.IsNullOrWhiteSpace(parameterCommand.PartId) || !partIds.Contains(parameterCommand.PartId))
                        result.Errors.Add($"{label}: references unknown part '{parameterCommand.PartId}'.");
                    if (string.IsNullOrWhiteSpace(parameterCommand.Name))
                        result.Errors.Add($"{label}: parameter name is required.");
                    if (string.IsNullOrWhiteSpace(parameterCommand.Expression))
                        result.Errors.Add($"{label}: parameter expression is required.");
                }
            }

            foreach (InventorCommand command in program.Steps.Where(step => step != null))
            {
                foreach (string dependencyId in command.DependsOn ?? new List<string>())
                {
                    if (!string.IsNullOrWhiteSpace(dependencyId) && !commandIds.Contains(dependencyId))
                    {
                        result.Errors.Add($"Program command '{command.Id}': dependency '{dependencyId}' does not exist.");
                    }
                }
            }
        }

        private static double SignedArea(IReadOnlyList<ProfilePoint> points)
        {
            double sum = 0;
            for (int i = 0; i < points.Count; i++)
            {
                ProfilePoint a = points[i];
                ProfilePoint b = points[(i + 1) % points.Count];
                sum += a.X * b.Y - b.X * a.Y;
            }
            return sum / 2;
        }

        private static bool IsFinite(double value) => double.IsFinite(value);

        private static bool IsPositive(double value) => double.IsFinite(value) && value > 0;
    }
}

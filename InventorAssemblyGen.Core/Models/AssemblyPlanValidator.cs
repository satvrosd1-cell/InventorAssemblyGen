using System;
using System.Collections.Generic;
using System.IO;

namespace InventorAssemblyGen.Core.Models
{
    public static class AssemblyPlanValidator
    {
        public static AssemblyPlan Validate(AssemblyPlan plan, string outputDirectory)
        {
            if (plan == null)
                throw new ArgumentNullException(nameof(plan));
            if (string.IsNullOrWhiteSpace(outputDirectory))
                throw new ArgumentException("An output directory is required.", nameof(outputDirectory));
            if (string.IsNullOrWhiteSpace(plan.Name))
                throw new ArgumentException("The assembly plan must have a name.", nameof(plan));
            if (plan.Parts == null || plan.Parts.Count == 0)
                throw new ArgumentException("The assembly plan must contain at least one part.", nameof(plan));
            if (plan.SubAssemblies == null)
                throw new ArgumentException("The subassembly collection cannot be null.", nameof(plan));
            if (plan.TopAssembly == null)
                throw new ArgumentException("The top-level assembly definition is required.", nameof(plan));

            ValidateSchema(plan);

            string root = Path.GetFullPath(outputDirectory);
            string rootPrefix = root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            plan.OutputDirectory = root;

            var partNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var outputPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var part in plan.Parts)
            {
                if (part == null || string.IsNullOrWhiteSpace(part.Name))
                    throw new ArgumentException("Every part must have a name.", nameof(plan));
                if (!partNames.Add(part.Name))
                    throw new ArgumentException($"Duplicate part name: '{part.Name}'.", nameof(plan));
                if (!Enum.IsDefined(typeof(PartType), part.Type))
                    throw new ArgumentException($"Unsupported part type for '{part.Name}'.", nameof(plan));
                ValidateDimensions(part);
                ValidatePlacement(part);
                ValidateCadDefinition(part);

                string defaultName = SafeFileName(part.Name) + ".ipt";
                part.FilePath = ResolveOutputPath(part.FilePath, defaultName, root, rootPrefix);
                if (!outputPaths.Add(part.FilePath))
                    throw new ArgumentException($"Multiple plan items target the same file: '{part.FilePath}'.", nameof(plan));
            }

            var subAssemblyNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var subAssembly in plan.SubAssemblies)
            {
                if (subAssembly == null || string.IsNullOrWhiteSpace(subAssembly.Name))
                    throw new ArgumentException("Every subassembly must have a name.", nameof(plan));
                if (!subAssemblyNames.Add(subAssembly.Name))
                    throw new ArgumentException($"Duplicate subassembly name: '{subAssembly.Name}'.", nameof(plan));
                if (subAssembly.SubAssemblyNames != null && subAssembly.SubAssemblyNames.Count != 0)
                    throw new ArgumentException("Nested subassemblies are not supported by the current generator.", nameof(plan));
                if (subAssembly.PartNames == null)
                    throw new ArgumentException($"Part list for subassembly '{subAssembly.Name}' cannot be null.", nameof(plan));
                foreach (string partName in subAssembly.PartNames)
                {
                    if (!partNames.Contains(partName))
                        throw new ArgumentException($"Subassembly '{subAssembly.Name}' references unknown part '{partName}'.", nameof(plan));
                }

                subAssembly.FilePath = ResolveOutputPath(
                    subAssembly.FilePath,
                    SafeFileName(subAssembly.Name) + ".iam",
                    root,
                    rootPrefix);
                if (!outputPaths.Add(subAssembly.FilePath))
                    throw new ArgumentException($"Multiple plan items target the same file: '{subAssembly.FilePath}'.", nameof(plan));
            }

            if (string.IsNullOrWhiteSpace(plan.TopAssembly.Name))
                plan.TopAssembly.Name = plan.Name;
            if (plan.TopAssembly.PartNames == null || plan.TopAssembly.SubAssemblyNames == null)
                throw new ArgumentException("Top-level assembly reference lists cannot be null.", nameof(plan));
            foreach (string partName in plan.TopAssembly.PartNames)
            {
                if (!partNames.Contains(partName))
                    throw new ArgumentException($"Top-level assembly references unknown part '{partName}'.", nameof(plan));
            }
            foreach (string subAssemblyName in plan.TopAssembly.SubAssemblyNames)
            {
                if (!subAssemblyNames.Contains(subAssemblyName))
                    throw new ArgumentException($"Top-level assembly references unknown subassembly '{subAssemblyName}'.", nameof(plan));
            }

            plan.TopAssembly.FilePath = ResolveOutputPath(
                plan.TopAssembly.FilePath,
                SafeFileName(plan.Name) + ".iam",
                root,
                rootPrefix);
            if (!outputPaths.Add(plan.TopAssembly.FilePath))
                throw new ArgumentException($"Multiple plan items target the same file: '{plan.TopAssembly.FilePath}'.", nameof(plan));

            return plan;
        }

        private static string ResolveOutputPath(string requestedPath, string defaultFileName, string root, string rootPrefix)
        {
            string candidate = string.IsNullOrWhiteSpace(requestedPath)
                ? Path.Combine(root, defaultFileName)
                : Path.GetFullPath(Path.IsPathRooted(requestedPath) ? requestedPath : Path.Combine(root, requestedPath));

            string fullPath = Path.GetFullPath(candidate);
            if (!fullPath.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException($"Generated file path escapes the output directory: '{requestedPath}'.");
            return fullPath;
        }

        private static string SafeFileName(string name)
        {
            var invalid = Path.GetInvalidFileNameChars();
            var safe = new char[name.Length];
            for (int i = 0; i < name.Length; i++)
            {
                char character = name[i];
                safe[i] = Array.IndexOf(invalid, character) >= 0 || character == ' ' ? '_' : character;
            }

            string result = new string(safe).Trim('_', '.');
            if (string.IsNullOrWhiteSpace(result))
                throw new ArgumentException("Names must contain at least one valid filename character.");
            return result;
        }

        private static void ValidateDimensions(PartDefinition part)
        {
            if (part.Dimensions == null)
                throw new ArgumentException($"Dimensions for part '{part.Name}' are required.");

            if (part.Type == PartType.Box &&
                (!IsPositiveFinite(part.Dimensions.Width) ||
                 !IsPositiveFinite(part.Dimensions.Depth) ||
                 !IsPositiveFinite(part.Dimensions.Height)))
            {
                throw new ArgumentException($"Box dimensions for part '{part.Name}' must be finite positive values.");
            }

            if (part.Type == PartType.Cylinder &&
                (!IsPositiveFinite(part.Dimensions.Radius) || !IsPositiveFinite(part.Dimensions.Length)))
            {
                throw new ArgumentException($"Cylinder radius and length for part '{part.Name}' must be finite positive values.");
            }
        }

        private static void ValidatePlacement(PartDefinition part)
        {
            if (part?.Offset == null)
                return;

            if (!IsFinite(part.Offset.X) || !IsFinite(part.Offset.Y) || !IsFinite(part.Offset.Z))
                throw new ArgumentException($"Placement offset values for part '{part.Name}' must be finite millimetre numbers.");
        }

        private static void ValidateSchema(AssemblyPlan plan)
        {
            if (plan.CadSchemaVersion != CadSchema.CurrentVersion)
                throw new ArgumentException($"Unsupported CAD schema version '{plan.CadSchemaVersion}'.");

            if (!string.Equals(plan.Units, CadSchema.Millimetres, StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException($"Unsupported assembly units '{plan.Units}'. Use '{CadSchema.Millimetres}'.");
        }

        private static void ValidateCadDefinition(PartDefinition part)
        {
            CadPartDefinition definition = part?.CadDefinition;
            if (definition == null || definition.Features == null || definition.Features.Count == 0)
                return;

            if (definition.SchemaVersion != CadSchema.CurrentVersion)
                throw new ArgumentException($"Part '{part.Name}' uses unsupported CAD schema version '{definition.SchemaVersion}'.");

            if (!string.Equals(definition.Units, CadSchema.Millimetres, StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException($"Part '{part.Name}' uses unsupported units '{definition.Units}'. Use '{CadSchema.Millimetres}'.");

            var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (CadFeatureOperation feature in definition.Features)
            {
                if (feature == null)
                    throw new ArgumentException($"Part '{part.Name}' contains an empty feature entry.");
                if (string.IsNullOrWhiteSpace(feature.Id))
                    throw new ArgumentException($"Part '{part.Name}' contains a feature without an Id.");
                if (!ids.Add(feature.Id))
                    throw new ArgumentException($"Part '{part.Name}' contains duplicate feature Id '{feature.Id}'.");

                switch (feature)
                {
                    case CadProfileExtrudeOperation extrude:
                        ValidateProfileOperation(part.Name, extrude, isCut: false);
                        break;
                    case CadProfileCutOperation cut:
                        ValidateProfileOperation(part.Name, cut, isCut: true);
                        break;
                    default:
                        throw new NotSupportedException($"Part '{part.Name}' uses unsupported feature type '{feature.GetType().Name}'.");
                }
            }

            foreach (CadFeatureOperation feature in definition.Features)
            {
                foreach (string dependency in feature.DependsOn ?? new List<string>())
                {
                    if (!ids.Contains(dependency))
                        throw new ArgumentException($"Feature '{feature.Id}' in part '{part.Name}' depends on unknown feature '{dependency}'.");
                }
            }
        }

        private static void ValidateProfileOperation(string partName, CadProfileOperationBase operation, bool isCut)
        {
            if (operation == null)
                throw new ArgumentException($"Part '{partName}' contains an empty profile operation.");

            if (!IsPositiveFinite(operation.Distance))
                throw new ArgumentException($"Profile operation '{operation.Id}' in part '{partName}' must have a finite positive distance.");

            if (operation.Shape == CadProfileShape.Rectangle)
            {
                if (!IsPositiveFinite(operation.Width) || !IsPositiveFinite(operation.Depth))
                    throw new ArgumentException($"Rectangle profile operation '{operation.Id}' in part '{partName}' requires finite positive Width and Depth.");
            }
            else if (operation.Shape == CadProfileShape.Circle)
            {
                if (!IsPositiveFinite(operation.Diameter))
                    throw new ArgumentException($"Circle profile operation '{operation.Id}' in part '{partName}' requires a finite positive Diameter.");
            }
            else
            {
                throw new NotSupportedException($"Profile operation '{operation.Id}' in part '{partName}' uses unsupported shape '{operation.Shape}'.");
            }

            if (!isCut && operation.DependsOn?.Count > 0)
            {
                // supported but not required; no-op to document intent
            }
        }

        private static bool IsPositiveFinite(double value)
        {
            return double.IsFinite(value) && value > 0;
        }

        private static bool IsFinite(double value)
        {
            return double.IsFinite(value);
        }
    }
}

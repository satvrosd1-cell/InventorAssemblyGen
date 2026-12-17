using System;
using System.Collections.Generic;
using System.Linq;
using InventorAssemblyGen.Core.Models;

namespace InventorAssemblyGen.Core.Services
{
    /// <summary>Expands command-style plans into executable part features and placements.</summary>
    internal sealed class InventorCommandDispatcher
    {
        public void ApplyToPlan(MachineDesignPlan plan, GenerationReport report)
        {
            if (plan?.Program?.Steps == null || plan.Program.Steps.Count == 0)
                return;

            var context = new CommandExecutionContext(plan);
            IReadOnlyList<InventorCommand> ordered = TopologicalOrder(plan.Program.Steps);
            foreach (InventorCommand command in ordered)
            {
                switch (command)
                {
                    case FeatureInventorCommand featureCommand:
                        ApplyFeatureCommand(context, featureCommand, report);
                        break;
                    case PlacementInventorCommand placementCommand:
                        context.UpsertOccurrence(placementCommand);
                        report?.Add("Program", placementCommand.Id, GenerationStatus.Completed, "Placement command expanded to occurrence placement.");
                        break;
                    case ConstraintInventorCommand constraintCommand:
                        ApplyConstraintCommand(context, constraintCommand, report);
                        break;
                    case ParameterInventorCommand parameterCommand:
                        ApplyParameterCommand(context, parameterCommand, report);
                        break;
                    case GenericInventorCommand genericCommand:
                        report?.Add("Program", genericCommand.Id, GenerationStatus.Completed, "Generic command acknowledged for upcoming tool-dispatch execution stage.");
                        break;
                    default:
                        throw new NotSupportedException($"Unsupported command kind '{command?.GetType().Name}'.");
                }
            }
        }

        private static void ApplyFeatureCommand(CommandExecutionContext context, FeatureInventorCommand command, GenerationReport report)
        {
            PartDesign part = context.GetPart(command.PartId)
                ?? throw new InvalidOperationException($"Feature command '{command.Id}' references unknown part '{command.PartId}'.");
            if (command.Feature == null)
                throw new InvalidOperationException($"Feature command '{command.Id}' is missing a feature payload.");

            bool exists = part.Features.Any(feature => string.Equals(feature.Id, command.Feature.Id, StringComparison.Ordinal));
            if (!exists)
            {
                part.Features.Add(command.Feature);
            }

            report?.Add("Program", command.Id, GenerationStatus.Completed, $"Feature command expanded into part '{part.Name}'.");
        }

        private static void ApplyConstraintCommand(CommandExecutionContext context, ConstraintInventorCommand command, GenerationReport report)
        {
            if (context.GetOccurrence(command.Occurrence1) == null)
                throw new InvalidOperationException($"Constraint command '{command.Id}' references unknown occurrence '{command.Occurrence1}'.");
            if (context.GetOccurrence(command.Occurrence2) == null)
                throw new InvalidOperationException($"Constraint command '{command.Id}' references unknown occurrence '{command.Occurrence2}'.");

            string description =
                $"Constraint intent captured ({command.Type}) between {command.Occurrence1}:{command.ReferenceKind1}/{command.Reference1} and {command.Occurrence2}:{command.ReferenceKind2}/{command.Reference2}.";
            report?.Add("Program", command.Id, GenerationStatus.Completed, description);
        }

        private static void ApplyParameterCommand(CommandExecutionContext context, ParameterInventorCommand command, GenerationReport report)
        {
            PartDesign part = context.GetPart(command.PartId)
                ?? throw new InvalidOperationException($"Parameter command '{command.Id}' references unknown part '{command.PartId}'.");
            if (string.IsNullOrWhiteSpace(command.Name))
                throw new InvalidOperationException($"Parameter command '{command.Id}' requires a parameter name.");
            if (string.IsNullOrWhiteSpace(command.Expression))
                throw new InvalidOperationException($"Parameter command '{command.Id}' requires a parameter expression.");

            part.Parameters[command.Name] = command.Expression;
            report?.Add("Program", command.Id, GenerationStatus.Completed,
                $"Parameter '{command.Name}' mapped to part '{part.Name}' with expression '{command.Expression}'.");
        }

        private static IReadOnlyList<InventorCommand> TopologicalOrder(IReadOnlyList<InventorCommand> steps)
        {
            var byId = steps
                .Where(step => step != null)
                .ToDictionary(step => step.Id, StringComparer.Ordinal);
            var visiting = new HashSet<string>(StringComparer.Ordinal);
            var visited = new HashSet<string>(StringComparer.Ordinal);
            var ordered = new List<InventorCommand>();

            foreach (InventorCommand step in byId.Values)
            {
                Visit(step, byId, visiting, visited, ordered);
            }

            return ordered;
        }

        private static void Visit(
            InventorCommand current,
            Dictionary<string, InventorCommand> byId,
            HashSet<string> visiting,
            HashSet<string> visited,
            List<InventorCommand> ordered)
        {
            if (visited.Contains(current.Id))
                return;
            if (!visiting.Add(current.Id))
                throw new InvalidOperationException($"Command dependency cycle detected at '{current.Id}'.");

            foreach (string dependencyId in current.DependsOn ?? new List<string>())
            {
                if (byId.TryGetValue(dependencyId, out InventorCommand dependency))
                    Visit(dependency, byId, visiting, visited, ordered);
            }

            visiting.Remove(current.Id);
            visited.Add(current.Id);
            ordered.Add(current);
        }
    }
}

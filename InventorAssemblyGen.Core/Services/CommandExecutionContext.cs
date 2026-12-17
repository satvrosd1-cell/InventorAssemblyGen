using System;
using System.Collections.Generic;
using System.Linq;
using InventorAssemblyGen.Core.Models;

namespace InventorAssemblyGen.Core.Services
{
    /// <summary>State holder for command-program expansion into executable plan content.</summary>
    internal sealed class CommandExecutionContext
    {
        private readonly MachineDesignPlan _plan;

        public CommandExecutionContext(MachineDesignPlan plan)
        {
            _plan = plan ?? throw new ArgumentNullException(nameof(plan));
        }

        public PartDesign GetPart(string partId)
        {
            return _plan.Parts.FirstOrDefault(part => string.Equals(part.Id, partId, StringComparison.Ordinal));
        }

        public OccurrenceDesign GetOccurrence(string occurrenceId)
        {
            return _plan.Occurrences.FirstOrDefault(occ => string.Equals(occ.Id, occurrenceId, StringComparison.Ordinal));
        }

        public void UpsertOccurrence(PlacementInventorCommand command)
        {
            OccurrenceDesign occurrence = GetOccurrence(command.OccurrenceId);
            if (occurrence == null)
            {
                occurrence = new OccurrenceDesign
                {
                    Id = command.OccurrenceId,
                    Name = command.OccurrenceId,
                    PartId = command.PartId,
                    Translation = new PlacementMm()
                };
                _plan.Occurrences.Add(occurrence);
            }

            occurrence.PartId = command.PartId;
            occurrence.Translation.X = command.Translation?.X ?? 0;
            occurrence.Translation.Y = command.Translation?.Y ?? 0;
            occurrence.Translation.Z = command.Translation?.Z ?? 0;
        }
    }
}

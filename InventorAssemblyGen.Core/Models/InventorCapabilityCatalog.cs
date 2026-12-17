using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace InventorAssemblyGen.Core.Models
{
    public enum InventorToolCategory
    {
        Document,
        Sketch,
        Feature,
        Assembly,
        Parameter,
        Query
    }

    public sealed class InventorToolDefinition
    {
        public string Id { get; set; }
        public InventorToolCategory Category { get; set; }
        public string Description { get; set; }
        public List<string> RequiredInputs { get; set; } = new List<string>();
    }

    /// <summary>Allow-listed Inventor operations the LLM can target through structured plans.</summary>
    public static class InventorCapabilityCatalog
    {
        public const string ProfileVersion = "2027.1";

        public static IReadOnlyList<InventorToolDefinition> Tools { get; } = new List<InventorToolDefinition>
        {
            new InventorToolDefinition { Id = "Document.NewPart", Category = InventorToolCategory.Document, Description = "Create a new part document.", RequiredInputs = { "PartId", "Name" } },
            new InventorToolDefinition { Id = "Document.NewAssembly", Category = InventorToolCategory.Document, Description = "Create a new assembly document.", RequiredInputs = { "AssemblyId", "Name" } },
            new InventorToolDefinition { Id = "Sketch.Create", Category = InventorToolCategory.Sketch, Description = "Create a planar sketch on XY/XZ/YZ.", RequiredInputs = { "PartId", "Plane", "SketchId" } },
            new InventorToolDefinition { Id = "Sketch.Rectangle", Category = InventorToolCategory.Sketch, Description = "Add a rectangle profile to a sketch.", RequiredInputs = { "SketchId", "OriginX", "OriginY", "Width", "Depth" } },
            new InventorToolDefinition { Id = "Sketch.Circle", Category = InventorToolCategory.Sketch, Description = "Add a circle profile to a sketch.", RequiredInputs = { "SketchId", "OriginX", "OriginY", "Diameter" } },
            new InventorToolDefinition { Id = "Feature.Extrude", Category = InventorToolCategory.Feature, Description = "Create an extrude feature from a sketch profile.", RequiredInputs = { "PartId", "SketchId", "Distance", "Operation" } },
            new InventorToolDefinition { Id = "Feature.Revolve", Category = InventorToolCategory.Feature, Description = "Create a revolve feature from closed profile points.", RequiredInputs = { "PartId", "Plane", "Points", "Operation" } },
            new InventorToolDefinition { Id = "Feature.Hole", Category = InventorToolCategory.Feature, Description = "Create a drilled hole feature.", RequiredInputs = { "PartId", "Plane", "CenterX", "CenterY", "Diameter", "Depth" } },
            new InventorToolDefinition { Id = "Feature.Fillet", Category = InventorToolCategory.Feature, Description = "Create edge fillets by radius.", RequiredInputs = { "PartId", "Radius", "Targets" } },
            new InventorToolDefinition { Id = "Feature.Chamfer", Category = InventorToolCategory.Feature, Description = "Create edge chamfers by distance.", RequiredInputs = { "PartId", "Distance", "Targets" } },
            new InventorToolDefinition { Id = "Assembly.PlaceOccurrence", Category = InventorToolCategory.Assembly, Description = "Place a part occurrence in assembly space.", RequiredInputs = { "AssemblyId", "OccurrenceId", "PartId", "X", "Y", "Z" } },
            new InventorToolDefinition { Id = "Assembly.ConstraintMate", Category = InventorToolCategory.Assembly, Description = "Create mate constraint between two occurrences.", RequiredInputs = { "AssemblyId", "Occurrence1", "Occurrence2", "Distance" } },
            new InventorToolDefinition { Id = "Assembly.ConstraintAlign", Category = InventorToolCategory.Assembly, Description = "Create align/flush constraint between occurrences.", RequiredInputs = { "AssemblyId", "Occurrence1", "Occurrence2", "Offset" } },
            new InventorToolDefinition { Id = "Assembly.ConstraintInsert", Category = InventorToolCategory.Assembly, Description = "Create insert constraint for cylindrical interfaces.", RequiredInputs = { "AssemblyId", "Occurrence1", "Occurrence2" } },
            new InventorToolDefinition { Id = "Parameter.Set", Category = InventorToolCategory.Parameter, Description = "Set or override a named user parameter.", RequiredInputs = { "PartId", "Name", "Expression" } },
            new InventorToolDefinition { Id = "Query.ListParts", Category = InventorToolCategory.Query, Description = "Return current part ids/names for context checks.", RequiredInputs = { "AssemblyId" } }
        };

        public static string ToPromptText()
        {
            var builder = new StringBuilder();
            builder.AppendLine($"CapabilityProfile: {ProfileVersion}");
            builder.AppendLine("Use only these operation ids:");
            foreach (InventorToolDefinition tool in Tools)
            {
                builder.Append("- ")
                    .Append(tool.Id)
                    .Append(" (")
                    .Append(tool.Category)
                    .Append("): ")
                    .Append(tool.Description)
                    .Append(" Required=")
                    .Append(string.Join(",", tool.RequiredInputs))
                    .AppendLine();
            }
            return builder.ToString().TrimEnd();
        }

        public static bool IsAllowedOperation(string operationId)
        {
            return Tools.Any(tool => tool.Id == operationId);
        }
    }
}

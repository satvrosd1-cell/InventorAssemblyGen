using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace InventorAssemblyGen.Core.Models
{
    public static class MachineDesignSchema
    {
        public const int CurrentVersion = 1;
        public const string ConceptStatus = "Concept";
        public const string MillimetreUnits = "mm";
    }

    /// <summary>Provider-neutral, versioned machine concept that the Inventor builder turns into documents.</summary>
    public sealed class MachineDesignPlan
    {
        public int SchemaVersion { get; set; }
        public string Status { get; set; }
        public string Name { get; set; }
        public string Units { get; set; }
        public MachineRequirements Requirements { get; set; } = new MachineRequirements();
        public List<string> Assumptions { get; set; } = new List<string>();
        public List<string> UnresolvedDecisions { get; set; } = new List<string>();
        public List<PartDesign> Parts { get; set; } = new List<PartDesign>();
        public List<AssemblyDesign> Assemblies { get; set; } = new List<AssemblyDesign>();
        public List<OccurrenceDesign> Occurrences { get; set; } = new List<OccurrenceDesign>();

        /// <summary>
        /// Optional command program that allows the LLM to describe ordered Inventor operations.
        /// Existing feature-based plans remain valid when this is empty.
        /// </summary>
        public CommandProgram Program { get; set; } = new CommandProgram();
    }

    public sealed class MachineRequirements
    {
        public string IntendedUse { get; set; }
        public string WorkpieceMaterial { get; set; }
        public double? MaxWorkDiameter { get; set; }
        public double? MaxWorkLength { get; set; }
        public FourthAxisKind? FourthAxis { get; set; }
    }

    public enum FourthAxisKind { Y, C }

    public enum DesignPartKind { Machined, SheetMetal, Purchased }

    public enum DesignSketchPlane { XY, XZ, YZ }

    public enum DesignProfileShape { Rectangle, Circle }

    public enum BodyOperation { NewBody, Join, Cut }

    public sealed class PartDesign
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public DesignPartKind Kind { get; set; }
        public string Material { get; set; }
        public List<ModelingOperation> Features { get; set; } = new List<ModelingOperation>();
        [JsonConverter(typeof(ParameterMapConverter))]
        public Dictionary<string, string> Parameters { get; set; } = new Dictionary<string, string>();
    }

    [JsonPolymorphic(TypeDiscriminatorPropertyName = "Kind")]
    [JsonDerivedType(typeof(ExtrudeOperation), "Extrude")]
    [JsonDerivedType(typeof(RevolveOperation), "Revolve")]
    [JsonDerivedType(typeof(HoleOperation), "Hole")]
    public abstract class ModelingOperation
    {
        public string Id { get; set; }
    }

    /// <summary>Extrudes a rectangle or circle sketched on an origin plane. Sizes are millimetres in that plane's axes.</summary>
    public sealed class ExtrudeOperation : ModelingOperation
    {
        public ProfileDefinition Profile { get; set; }
        public double Distance { get; set; }
        public bool Symmetric { get; set; }
        public BodyOperation Operation { get; set; }
    }

    public sealed class ProfileDefinition
    {
        public DesignSketchPlane Plane { get; set; }
        public DesignProfileShape Shape { get; set; }
        public double OriginX { get; set; }
        public double OriginY { get; set; }
        public double Width { get; set; }
        public double Depth { get; set; }
        public double Diameter { get; set; }
    }

    /// <summary>
    /// Revolves a closed outline 360 degrees about the vertical (Y) axis of its sketch plane.
    /// Each point is X = radius (never negative) and Y = position along that axis, in millimetres.
    /// </summary>
    public sealed class RevolveOperation : ModelingOperation
    {
        public DesignSketchPlane Plane { get; set; }
        public List<ProfilePoint> Points { get; set; } = new List<ProfilePoint>();
        public BodyOperation Operation { get; set; }
    }

    public sealed class ProfilePoint
    {
        public double X { get; set; }
        public double Y { get; set; }
    }

    /// <summary>Creates a circular cut by sketching a circle and extruding it by depth.</summary>
    public sealed class HoleOperation : ModelingOperation
    {
        public DesignSketchPlane Plane { get; set; }
        public double CenterX { get; set; }
        public double CenterY { get; set; }
        public double Diameter { get; set; }
        public double Depth { get; set; }
    }

    public sealed class AssemblyDesign
    {
        public string Id { get; set; }
        public string Name { get; set; }
    }

    public sealed class OccurrenceDesign
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string PartId { get; set; }
        public PlacementMm Translation { get; set; } = new PlacementMm();
    }

    public sealed class PlacementMm
    {
        public double X { get; set; }
        public double Y { get; set; }
        public double Z { get; set; }
    }

    public sealed class CommandProgram
    {
        public string CapabilityProfile { get; set; } = InventorCapabilityCatalog.ProfileVersion;
        public List<InventorCommand> Steps { get; set; } = new List<InventorCommand>();
    }

    [JsonConverter(typeof(TolerantInventorCommandConverter))]
    public abstract class InventorCommand
    {
        public string Id { get; set; }
        public string OperationId { get; set; }
        public List<string> DependsOn { get; set; } = new List<string>();
    }

    public sealed class GenericInventorCommand : InventorCommand
    {
        public Dictionary<string, JsonElement> Args { get; set; } = new Dictionary<string, JsonElement>();
    }

    public sealed class FeatureInventorCommand : InventorCommand
    {
        public string PartId { get; set; }
        public ModelingOperation Feature { get; set; }
    }

    public sealed class PlacementInventorCommand : InventorCommand
    {
        public string AssemblyId { get; set; }
        public string OccurrenceId { get; set; }
        public string PartId { get; set; }
        public PlacementMm Translation { get; set; } = new PlacementMm();
    }

    public enum AssemblyReferenceKind
    {
        WorkPlane,
        WorkAxis,
        Face,
        Edge
    }

    public sealed class ConstraintInventorCommand : InventorCommand
    {
        public string AssemblyId { get; set; }
        public string Occurrence1 { get; set; }
        public string Occurrence2 { get; set; }
        public AssemblyReferenceKind ReferenceKind1 { get; set; }
        public string Reference1 { get; set; }
        public AssemblyReferenceKind ReferenceKind2 { get; set; }
        public string Reference2 { get; set; }
        public ConstraintType Type { get; set; }
        public double Distance { get; set; }
        public double Offset { get; set; }
    }

    public sealed class ParameterInventorCommand : InventorCommand
    {
        public string PartId { get; set; }
        public string Name { get; set; }
        public string Expression { get; set; }
    }
}

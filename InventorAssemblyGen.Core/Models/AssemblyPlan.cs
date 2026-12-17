using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace InventorAssemblyGen.Core.Models
{
    /// <summary>
    /// Represents a part to be created in the assembly.
    /// </summary>
    public class PartDefinition
    {
        /// <summary>Unique name identifier for this part.</summary>
        public string Name { get; set; }

        /// <summary>Display name shown in Inventor.</summary>
        public string DisplayName { get; set; }

        /// <summary>File path where the .ipt will be saved.</summary>
        public string FilePath { get; set; }

        /// <summary>Part type: Box, Cylinder, or Custom.</summary>
        public PartType Type { get; set; }

        /// <summary>Dimensions for the part geometry.</summary>
        public PartDimensions Dimensions { get; set; } = new PartDimensions();

        /// <summary>User-defined parameters for the part.</summary>
        public Dictionary<string, string> Parameters { get; set; } = new();

        /// <summary>Feature-based CAD definition (versioned, extensible). Legacy Box/Cylinder dimensions remain supported.</summary>
        public CadPartDefinition CadDefinition { get; set; } = new CadPartDefinition();

        /// <summary>Material name (e.g., "Steel", "Aluminum").</summary>
        public string Material { get; set; }

        /// <summary>Subassemblies that this part belongs to.</summary>
        public List<string> ParentSubassemblies { get; set; } = new();

        /// <summary>
        /// Optional placement offset in millimetres (X,Y,Z) used when placing this part in an assembly.
        /// </summary>
        public PositionVector Offset { get; set; } = new PositionVector();

        /// <summary>
        /// Direct access to the feature list for parts using feature-based CAD definition.
        /// </summary>
        public List<CadFeatureOperation> Features { get => CadDefinition.Features; set => CadDefinition.Features = value; }
    }

    public enum PartType
    {
        Box,
        Cylinder,
        Custom
    }

    public class PartDimensions
    {
        public double Width { get; set; } = 100.0;
        public double Depth { get; set; } = 100.0;
        public double Height { get; set; } = 50.0;
        public double Radius { get; set; } = 25.0;
        public double Length { get; set; } = 100.0;
    }

    /// <summary>
    /// Represents a subassembly containing parts or other subassemblies.
    /// </summary>
    public class SubAssemblyDefinition
    {
        /// <summary>Unique name identifier.</summary>
        public string Name { get; set; }

        /// <summary>Display name shown in Inventor.</summary>
        public string DisplayName { get; set; }

        /// <summary>File path where the .iam will be saved.</summary>
        public string FilePath { get; set; }

        /// <summary>Parts contained in this subassembly.</summary>
        public List<string> PartNames { get; set; } = new();

        /// <summary>Child subassemblies.</summary>
        public List<string> SubAssemblyNames { get; set; } = new();

        /// <summary>Constraints for placing parts within this subassembly.</summary>
        public List<ConstraintDefinition> Constraints { get; set; } = new();
    }

    /// <summary>
    /// Represents a constraint between two occurrences in an assembly.
    /// </summary>
    public class ConstraintDefinition
    {
        /// <summary>Name of the first occurrence.</summary>
        public string Occurrence1 { get; set; }

        /// <summary>Name of the second occurrence (null for base-placed parts).</summary>
        public string Occurrence2 { get; set; }

        /// <summary>Constraint type: Mate, Align, Insert, Angle.</summary>
        public ConstraintType Type { get; set; }

        /// <summary>Distance for mate/align constraints (mm). Default: 0.</summary>
        public double Distance { get; set; }

        /// <summary>Angle for angle constraints (degrees).</summary>
        public double Angle { get; set; }

        /// <summary>Offset for the constraint.</summary>
        public double Offset { get; set; }
    }

    public enum ConstraintType
    {
        Mate,
        Align,
        Insert,
        Angle,
        Coincident,
        Tangent
    }

    /// <summary>
    /// Top-level assembly definition — the root of the assembly tree.
    /// </summary>
    public class TopAssemblyDefinition
    {
        /// <summary>Unique name identifier.</summary>
        public string Name { get; set; }

        /// <summary>Display name shown in Inventor.</summary>
        public string DisplayName { get; set; }

        /// <summary>File path where the .iam will be saved.</summary>
        public string FilePath { get; set; }

        /// <summary>Parts directly in the top assembly.</summary>
        public List<string> PartNames { get; set; } = new();

        /// <summary>Subassemblies in the top assembly.</summary>
        public List<string> SubAssemblyNames { get; set; } = new();

        /// <summary>Constraints for the top-level assembly.</summary>
        public List<ConstraintDefinition> Constraints { get; set; } = new();

        /// <summary>Base position for first-placed parts (origin placement).</summary>
        public PositionBase BasePlacement { get; set; } = new PositionBase();
    }

    /// <summary>
    /// Specifies how the first occurrence is placed in an assembly.
    /// </summary>
    public class PositionBase
    {
        public bool UseOrigin { get; set; } = true;
        public double X { get; set; }
        public double Y { get; set; }
        public double Z { get; set; }
        public double Roll { get; set; }
        public double Pitch { get; set; }
        public double Yaw { get; set; }
    }

    /// <summary>
    /// Simple translation vector in millimetres.
    /// </summary>
    public class PositionVector
    {
        public double X { get; set; }
        public double Y { get; set; }
        public double Z { get; set; }
    }

    public static class CadSchema
    {
        public const int CurrentVersion = 1;
        public const string Millimetres = "mm";
    }

    public enum CadFeatureKind
    {
        ProfileExtrude,
        ProfileCut,
        Revolve,
        Sweep,
        Loft,
        Hole,
        Fillet,
        Chamfer,
        Pattern
    }

    public enum CadProfileShape
    {
        Rectangle,
        Circle
    }

    public enum CadSketchPlane
    {
        XY,
        XZ,
        YZ
    }

    public sealed class CadPartDefinition
    {
        public int SchemaVersion { get; set; } = CadSchema.CurrentVersion;
        public string Units { get; set; } = CadSchema.Millimetres;
        public List<CadFeatureOperation> Features { get; set; } = new();
    }

    [JsonPolymorphic(TypeDiscriminatorPropertyName = "Kind")]
    [JsonDerivedType(typeof(CadProfileExtrudeOperation), "ProfileExtrude")]
    [JsonDerivedType(typeof(CadProfileCutOperation), "ProfileCut")]
    public abstract class CadFeatureOperation
    {
        public string Id { get; set; }
        public List<string> DependsOn { get; set; } = new();
    }

    public abstract class CadProfileOperationBase : CadFeatureOperation
    {
        public CadSketchPlane Plane { get; set; }
        public CadProfileShape Shape { get; set; }
        public double OriginX { get; set; }
        public double OriginY { get; set; }
        public double Width { get; set; }
        public double Depth { get; set; }
        public double Diameter { get; set; }
        public double Distance { get; set; }
        public bool Symmetric { get; set; }
    }

    public sealed class CadProfileExtrudeOperation : CadProfileOperationBase { }

    public sealed class CadProfileCutOperation : CadProfileOperationBase { }

    /// <summary>
    /// The complete assembly plan parsed from a user description.
    /// </summary>
    public class AssemblyPlan
    {
        public string Name { get; set; }
        public string DisplayName { get; set; }
        public string OutputDirectory { get; set; }

        public int CadSchemaVersion { get; set; } = CadSchema.CurrentVersion;
        public string Units { get; set; } = CadSchema.Millimetres;

        public List<PartDefinition> Parts { get; set; } = new();
        public List<SubAssemblyDefinition> SubAssemblies { get; set; } = new();
        public TopAssemblyDefinition TopAssembly { get; set; } = new();
    }
}

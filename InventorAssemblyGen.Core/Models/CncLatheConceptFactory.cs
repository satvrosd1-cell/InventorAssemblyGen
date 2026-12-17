using System;
using System.Collections.Generic;

namespace InventorAssemblyGen.Core.Models
{
    /// <summary>
    /// Builds an original four-axis CNC lathe layout as a validated concept plan.
    /// Dimensions are preliminary layout values for review, not engineered or validated machine data.
    /// </summary>
    public static class CncLatheConceptFactory
    {
        private const double DefaultWorkDiameter = 80;
        private const double DefaultWorkLength = 150;
        private const double BedDepth = 350;
        private const double BedHeight = 60;
        private const double HeadstockWidth = 200;
        private const double HeadstockDepth = 220;
        private const double HeadstockHeight = 160;
        private const double SlideHeight = 30;
        private const double TurretHeight = 50;

        public static MachineDesignPlan Create(MachineRequirements requirements)
        {
            if (requirements == null)
                throw new ArgumentNullException(nameof(requirements));
            if (requirements.FourthAxis == null)
                throw new ArgumentException("Choose whether the fourth axis is a Y-axis or a C-axis before generating a lathe concept.", nameof(requirements));

            var assumptions = new List<string>();
            double workDiameter = PositiveOrDefault(requirements.MaxWorkDiameter, DefaultWorkDiameter, "maximum work diameter", assumptions);
            double workLength = PositiveOrDefault(requirements.MaxWorkLength, DefaultWorkLength, "maximum work length", assumptions);
            FourthAxisKind axis = requirements.FourthAxis.Value;

            double chuckRadius = Math.Max(40, workDiameter / 2 + 20);
            double bedLength = Math.Max(600, workLength * 3);
            double headstockX = -bedLength / 2 + 150;
            double turretZ = BedHeight + SlideHeight;
            double headstockTopZ = BedHeight + HeadstockHeight;
            double turretDiameter = Math.Max(160, 2 * chuckRadius);

            assumptions.Add("Dimensions are preliminary layout values for review, not engineered values.");
            assumptions.Add("The layout is original and does not reproduce any manufacturer's machine.");
            assumptions.Add($"Chuck envelope radius is max(40 mm, work radius + 20 mm) = {chuckRadius:0.#} mm and scales the spindle nose.");
            assumptions.Add($"Bed length is max(600 mm, 3 x maximum work length) = {bedLength:0.#} mm.");
            assumptions.Add("Each part is sketched around its own origin; occurrence translations place it in the assembly.");

            var parts = new List<PartDesign>
            {
                BoxPart("bed", "Bed", -bedLength / 2, -BedDepth / 2, bedLength, BedDepth, BedHeight),
                BoxPart("headstock_housing", "Headstock Housing", -HeadstockWidth / 2, -HeadstockDepth / 2, HeadstockWidth, HeadstockDepth, HeadstockHeight),
                SpindleNosePart(chuckRadius),
                BoxPart("x_slide", "X Slide", -130, -70, 260, 140, SlideHeight),
                CirclePart("turret_body", "Turret Body", turretDiameter, TurretHeight)
            };

            var occurrences = new List<OccurrenceDesign>
            {
                Occurrence("bed", "Bed", 0, 0, 0),
                Occurrence("headstock_housing", "Headstock Housing", headstockX, 0, BedHeight),
                Occurrence("spindle_nose", "Spindle Nose", headstockX, 0, headstockTopZ),
                Occurrence("x_slide", "X Slide", 0, 0, BedHeight),
                Occurrence("turret_body", "Turret Body", 0, 0, turretZ)
            };

            if (axis == FourthAxisKind.Y)
            {
                parts.Add(BoxPart("y_slide", "Y Slide", -60, -50, 120, 100, SlideHeight));
                occurrences.Add(Occurrence("y_slide", "Y Slide", 0, 0, turretZ + TurretHeight));
            }
            else
            {
                parts.Add(CirclePart("c_axis_housing", "C Axis Housing", 2 * chuckRadius + 40, 50));
                occurrences.Add(Occurrence("c_axis_housing", "C Axis Housing", headstockX, 0, headstockTopZ));
            }

            string name = $"Original_4Axis_Lathe_Concept_{axis}";
            var plan = new MachineDesignPlan
            {
                SchemaVersion = MachineDesignSchema.CurrentVersion,
                Status = MachineDesignSchema.ConceptStatus,
                Name = name,
                Units = MachineDesignSchema.MillimetreUnits,
                Requirements = new MachineRequirements
                {
                    IntendedUse = requirements.IntendedUse,
                    WorkpieceMaterial = requirements.WorkpieceMaterial,
                    MaxWorkDiameter = workDiameter,
                    MaxWorkLength = workLength,
                    FourthAxis = axis
                },
                Assumptions = assumptions,
                UnresolvedDecisions = UnresolvedFor(axis),
                Parts = parts,
                Assemblies = new List<AssemblyDesign> { new AssemblyDesign { Id = "lathe_assembly", Name = name } },
                Occurrences = occurrences
            };

            DesignPlanValidationResult validation = DesignPlanValidator.Validate(plan);
            if (!validation.IsValid)
                throw new InvalidOperationException("The lathe concept factory produced an invalid plan: " + string.Join(" ", validation.Errors));
            return plan;
        }

        private static double PositiveOrDefault(double? value, double fallback, string description, List<string> assumptions)
        {
            if (value == null)
            {
                assumptions.Add($"No {description} was given; assumed {fallback:0.#} mm.");
                return fallback;
            }

            if (!double.IsFinite(value.Value) || value.Value <= 0)
                throw new ArgumentException($"The {description} must be a finite positive value in millimetres.");
            return value.Value;
        }

        private static List<string> UnresolvedFor(FourthAxisKind axis)
        {
            var items = new List<string>
            {
                "Spindle motor, bearings, chuck, and drive are purchased safety-critical modules; select and rate them with a qualified engineer.",
                "Axis drives (ball screws, linear guides, servo motors) are not sized; perform load, stiffness, and deflection calculations.",
                "Guarding, interlocks, emergency stop, electrical protection, and coolant and chip containment are not represented.",
                "Sheet-metal enclosure panels are not generated by this release.",
                "Interference and collision checks between components have not been performed.",
                "Confirm the coordinate convention: Z is the spindle axis in this concept, while production lathes often use a horizontal spindle."
            };
            items.Add(axis == FourthAxisKind.Y
                ? "Y-axis slide travel, drive, and mounting are not sized."
                : "C-axis indexing drive, encoder, and clamping are not sized; the C-axis control must be a certified purchased module.");
            return items;
        }

        private static PartDesign BoxPart(string id, string name, double originX, double originY, double width, double depth, double height)
        {
            return MachinedPart(id, name, new ExtrudeOperation
            {
                Id = id + "_block",
                Profile = new ProfileDefinition
                {
                    Plane = DesignSketchPlane.XY,
                    Shape = DesignProfileShape.Rectangle,
                    OriginX = originX,
                    OriginY = originY,
                    Width = width,
                    Depth = depth
                },
                Distance = height,
                Operation = BodyOperation.NewBody
            });
        }

        private static PartDesign CirclePart(string id, string name, double diameter, double height)
        {
            return MachinedPart(id, name, new ExtrudeOperation
            {
                Id = id + "_disk",
                Profile = new ProfileDefinition
                {
                    Plane = DesignSketchPlane.XY,
                    Shape = DesignProfileShape.Circle,
                    Diameter = diameter
                },
                Distance = height,
                Operation = BodyOperation.NewBody
            });
        }

        private static PartDesign SpindleNosePart(double chuckRadius)
        {
            return MachinedPart("spindle_nose", "Spindle Nose", new RevolveOperation
            {
                Id = "spindle_outline",
                Plane = DesignSketchPlane.XZ,
                Points = new List<ProfilePoint>
                {
                    At(0, 0),
                    At(chuckRadius, 0),
                    At(chuckRadius, 30),
                    At(0.75 * chuckRadius, 30),
                    At(0.75 * chuckRadius, 110),
                    At(0.5 * chuckRadius, 110),
                    At(0.5 * chuckRadius, 140),
                    At(0, 140)
                },
                Operation = BodyOperation.NewBody
            });
        }

        private static PartDesign MachinedPart(string id, string name, ModelingOperation feature)
        {
            return new PartDesign
            {
                Id = id,
                Name = name,
                Kind = DesignPartKind.Machined,
                Material = "Steel (to be confirmed)",
                Features = new List<ModelingOperation> { feature }
            };
        }

        private static OccurrenceDesign Occurrence(string partId, string name, double x, double y, double z)
        {
            return new OccurrenceDesign
            {
                Id = "occ_" + partId,
                Name = name,
                PartId = partId,
                Translation = new PlacementMm { X = x, Y = y, Z = z }
            };
        }

        private static ProfilePoint At(double x, double y) => new ProfilePoint { X = x, Y = y };
    }
}

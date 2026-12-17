using System;
using System.Collections.Generic;
using System.Linq;

namespace InventorAssemblyGen.Core.Models
{
    internal static class DomainBlueprintFactory
    {
        public static bool TryCreate(IReadOnlyList<string> prompts, out MachineDesignPlan plan)
        {
            string text = string.Join("\n", prompts ?? Array.Empty<string>()).ToLowerInvariant();
            if (text.Contains("bike") || text.Contains("bicycle"))
            {
                plan = CreateBikeConcept();
                return true;
            }

            if (text.Contains("vw engine") || text.Contains("volkswagen engine") || text.Contains("engine"))
            {
                plan = CreateVwInlineFourConcept();
                return true;
            }

            plan = null;
            return false;
        }

        private static MachineDesignPlan CreateBikeConcept()
        {
            var parts = new List<PartDesign>
            {
                Tube("frame_top_tube", "Frame Top Tube", 520, 30),
                Tube("frame_down_tube", "Frame Down Tube", 620, 42),
                Tube("seat_tube", "Seat Tube", 460, 34),
                Tube("head_tube", "Head Tube", 140, 46),
                Tube("fork", "Fork Steerer", 280, 30),
                Wheel("front_wheel", "Front Wheel", 680, 30),
                Wheel("rear_wheel", "Rear Wheel", 680, 30),
                Tube("handlebar", "Handlebar", 720, 25),
                Tube("seatpost", "Seatpost", 260, 28),
                Wheel("chainring", "Chainring", 180, 8),
                Tube("crank_axle", "Crank Axle", 140, 24)
            };

            var occurrences = new List<OccurrenceDesign>
            {
                Occ("occ_frame_top_tube", "FrameTopTube:1", "frame_top_tube", 0, 600, 400),
                Occ("occ_frame_down_tube", "FrameDownTube:1", "frame_down_tube", 0, 520, 300),
                Occ("occ_seat_tube", "SeatTube:1", "seat_tube", -220, 560, 320),
                Occ("occ_head_tube", "HeadTube:1", "head_tube", 240, 620, 360),
                Occ("occ_fork", "ForkSteerer:1", "fork", 260, 510, 355),
                Occ("occ_front_wheel", "FrontWheel:1", "front_wheel", 560, 340, 355),
                Occ("occ_rear_wheel", "RearWheel:1", "rear_wheel", -560, 340, 355),
                Occ("occ_handlebar", "Handlebar:1", "handlebar", 260, 700, 355),
                Occ("occ_seatpost", "Seatpost:1", "seatpost", -220, 760, 320),
                Occ("occ_chainring", "Chainring:1", "chainring", -180, 360, 300),
                Occ("occ_crank_axle", "CrankAxle:1", "crank_axle", -180, 360, 300)
            };

            return new MachineDesignPlan
            {
                SchemaVersion = MachineDesignSchema.CurrentVersion,
                Status = MachineDesignSchema.ConceptStatus,
                Name = "Bike_Assembly",
                Units = MachineDesignSchema.MillimetreUnits,
                Requirements = new MachineRequirements { IntendedUse = "Bicycle concept layout" },
                Assumptions = new List<string>
                {
                    "Road-bike style proportions were assumed.",
                    "Concept-level wheel/rim/tire are represented as simplified solids.",
                    "Drive chain, brake system, and fasteners are omitted in this stage."
                },
                UnresolvedDecisions = new List<string>
                {
                    "Select frame standard (road/MTB/BMX) and wheel size for final design.",
                    "Select bearing stack, headset geometry, and drivetrain interface standards."
                },
                Parts = parts,
                Assemblies = new List<AssemblyDesign> { new AssemblyDesign { Id = "assembly_bike", Name = "Bike Assembly" } },
                Occurrences = occurrences
            };
        }

        private static MachineDesignPlan CreateVwInlineFourConcept()
        {
            var parts = new List<PartDesign>
            {
                Box("block", "Engine Block", 520, 260, 360),
                Box("head", "Cylinder Head", 520, 210, 150),
                Tube("crankshaft", "Crankshaft", 480, 90),
                Tube("camshaft", "Camshaft", 460, 55),
                Tube("piston_1", "Piston 1", 90, 82),
                Tube("piston_2", "Piston 2", 90, 82),
                Tube("piston_3", "Piston 3", 90, 82),
                Tube("piston_4", "Piston 4", 90, 82),
                Tube("rod_1", "Connecting Rod 1", 155, 32),
                Tube("rod_2", "Connecting Rod 2", 155, 32),
                Tube("rod_3", "Connecting Rod 3", 155, 32),
                Tube("rod_4", "Connecting Rod 4", 155, 32),
                Wheel("flywheel", "Flywheel", 300, 48)
            };

            var occurrences = new List<OccurrenceDesign>
            {
                Occ("occ_block", "Block:1", "block", 0, 0, 0),
                Occ("occ_head", "Head:1", "head", 0, 280, 0),
                Occ("occ_crankshaft", "Crankshaft:1", "crankshaft", 0, 80, 0),
                Occ("occ_camshaft", "Camshaft:1", "camshaft", 0, 340, 0),
                Occ("occ_piston_1", "Piston1:1", "piston_1", -165, 185, 0),
                Occ("occ_piston_2", "Piston2:1", "piston_2", -55, 185, 0),
                Occ("occ_piston_3", "Piston3:1", "piston_3", 55, 185, 0),
                Occ("occ_piston_4", "Piston4:1", "piston_4", 165, 185, 0),
                Occ("occ_rod_1", "Rod1:1", "rod_1", -165, 132, 0),
                Occ("occ_rod_2", "Rod2:1", "rod_2", -55, 132, 0),
                Occ("occ_rod_3", "Rod3:1", "rod_3", 55, 132, 0),
                Occ("occ_rod_4", "Rod4:1", "rod_4", 165, 132, 0),
                Occ("occ_flywheel", "Flywheel:1", "flywheel", 300, 80, 0)
            };

            return new MachineDesignPlan
            {
                SchemaVersion = MachineDesignSchema.CurrentVersion,
                Status = MachineDesignSchema.ConceptStatus,
                Name = "VW_Inline4_Engine",
                Units = MachineDesignSchema.MillimetreUnits,
                Requirements = new MachineRequirements { IntendedUse = "VW-style inline-four engine concept" },
                Assumptions = new List<string>
                {
                    "Inline-four topology was used as default VW concept baseline.",
                    "Combustion chamber, ports, and valve train details are simplified in this stage.",
                    "Piston, rod, and crank geometry are represented by concept solids with engineering scale."
                },
                UnresolvedDecisions = new List<string>
                {
                    "Select exact VW engine family and bore/stroke targets.",
                    "Specify valvetrain architecture (SOHC/DOHC) and timing drive details."
                },
                Parts = parts,
                Assemblies = new List<AssemblyDesign> { new AssemblyDesign { Id = "assembly_engine", Name = "VW Engine Assembly" } },
                Occurrences = occurrences
            };
        }

        private static PartDesign Box(string id, string name, double width, double depth, double height)
        {
            return new PartDesign
            {
                Id = id,
                Name = name,
                Kind = DesignPartKind.Machined,
                Material = "Steel",
                Features = new List<ModelingOperation>
                {
                    new ExtrudeOperation
                    {
                        Id = id + "_extrude",
                        Profile = new ProfileDefinition
                        {
                            Plane = DesignSketchPlane.XY,
                            Shape = DesignProfileShape.Rectangle,
                            OriginX = -width / 2,
                            OriginY = -depth / 2,
                            Width = width,
                            Depth = depth
                        },
                        Distance = height,
                        Symmetric = false,
                        Operation = BodyOperation.NewBody
                    }
                }
            };
        }

        private static PartDesign Tube(string id, string name, double length, double diameter)
        {
            return new PartDesign
            {
                Id = id,
                Name = name,
                Kind = DesignPartKind.Machined,
                Material = "Steel",
                Features = new List<ModelingOperation>
                {
                    new ExtrudeOperation
                    {
                        Id = id + "_extrude",
                        Profile = new ProfileDefinition
                        {
                            Plane = DesignSketchPlane.XY,
                            Shape = DesignProfileShape.Circle,
                            OriginX = 0,
                            OriginY = 0,
                            Diameter = diameter
                        },
                        Distance = length,
                        Symmetric = false,
                        Operation = BodyOperation.NewBody
                    }
                }
            };
        }

        private static PartDesign Wheel(string id, string name, double diameter, double thickness)
        {
            return Tube(id, name, thickness, diameter);
        }

        private static OccurrenceDesign Occ(string id, string name, string partId, double x, double y, double z)
        {
            return new OccurrenceDesign
            {
                Id = id,
                Name = name,
                PartId = partId,
                Translation = new PlacementMm { X = x, Y = y, Z = z }
            };
        }
    }
}

using System;
using System.Collections.Generic;

namespace InventorAssemblyGen.Core.Models
{
    public enum VerificationStatus
    {
        Pass,
        Fail,
        Blocked,
        NotAnalyzed
    }

    public sealed class MassPropertiesSnapshot
    {
        public string LengthUnit { get; set; } = "cm";
        public string AreaUnit { get; set; } = "cm^2";
        public string VolumeUnit { get; set; } = "cm^3";
        public string MassUnit { get; set; } = "model-mass-unit";
        public double Area { get; set; }
        public double Volume { get; set; }
        public double Mass { get; set; }
        public double CenterOfMassX { get; set; }
        public double CenterOfMassY { get; set; }
        public double CenterOfMassZ { get; set; }
    }

    public sealed class ComponentOccurrenceSnapshot
    {
        public string Name { get; set; }
        public string Path { get; set; }
        public string DocumentName { get; set; }
        public string DocumentType { get; set; }
        public bool Suppressed { get; set; }
        public bool Grounded { get; set; }
        public bool UnresolvedReference { get; set; }
        public string Material { get; set; }
        public double? Mass { get; set; }
    }

    public sealed class ConstraintSnapshot
    {
        public string Name { get; set; }
        public string Type { get; set; }
        public string OccurrenceOne { get; set; }
        public string OccurrenceTwo { get; set; }
    }

    public sealed class InterferenceSnapshot
    {
        public string OccurrenceOne { get; set; }
        public string OccurrenceTwo { get; set; }
        public double? InterferenceVolume { get; set; }
    }

    public sealed class AssemblyInspectionReport
    {
        public VerificationStatus Status { get; set; }
        public DateTimeOffset TimestampUtc { get; set; } = DateTimeOffset.UtcNow;
        public string SourceAssemblyPath { get; set; }
        public string SourceRevision { get; set; }
        public bool ReadOnlyInspection { get; set; } = true;
        public MassPropertiesSnapshot AssemblyMassProperties { get; set; } = new MassPropertiesSnapshot();
        public List<ComponentOccurrenceSnapshot> Components { get; set; } = new List<ComponentOccurrenceSnapshot>();
        public List<ConstraintSnapshot> Constraints { get; set; } = new List<ConstraintSnapshot>();
        public List<InterferenceSnapshot> Interferences { get; set; } = new List<InterferenceSnapshot>();
        public List<string> Warnings { get; set; } = new List<string>();
        public string Message { get; set; }
    }
}

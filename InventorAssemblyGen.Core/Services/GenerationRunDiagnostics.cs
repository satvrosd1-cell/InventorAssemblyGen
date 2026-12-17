using System;
using System.Collections.Generic;

namespace InventorAssemblyGen.Core.Services
{
    public enum GenerationRunStatus
    {
        Succeeded,
        Failed,
        Blocked
    }

    public sealed class PlanGenerationDiagnostics
    {
        public string Provider { get; set; }
        public string Model { get; set; }
        public string RawModelResponse { get; set; }
        public string ExtractedPlanJson { get; set; }
        public bool ValidationPassed { get; set; }
        public List<string> ValidationErrors { get; set; } = new();
    }

    public sealed class ComponentGenerationSnapshot
    {
        public string PartName { get; set; }
        public string PartType { get; set; }
        public string GeometryStrategy { get; set; }
        public List<string> ExecutedFeatures { get; set; } = new();
        public string Dimensions { get; set; }
        public string Placement { get; set; }
        public string OutputFilePath { get; set; }
        public bool Succeeded { get; set; }
        public string Error { get; set; }
    }

    public sealed class GenerationRunDiagnostics
    {
        public string SchemaVersion { get; set; } = "1.0";
        public DateTimeOffset StartedAtUtc { get; set; }
        public DateTimeOffset EndedAtUtc { get; set; }
        public string RequestText { get; set; }
        public string OutputDirectory { get; set; }
        public PlanGenerationDiagnostics PlanDiagnostics { get; set; } = new();
        public List<ComponentGenerationSnapshot> Components { get; set; } = new();
        public List<string> Errors { get; set; } = new();
        public GenerationRunStatus Status { get; set; }
        public string Message { get; set; }
    }
}

using System;
using System.Collections.Generic;

namespace InventorAssemblyGen.Core.Models
{
    public sealed class EngineeringToolResponse
    {
        public string ToolName { get; set; }
        public AnalysisVerificationStatus VerificationStatus { get; set; }
        public string SourceAssemblyPath { get; set; }
        public string SourceRevision { get; set; }
        public DateTimeOffset TimestampUtc { get; set; } = DateTimeOffset.UtcNow;
        public List<AnalysisValue> Results { get; set; } = new List<AnalysisValue>();
        public List<string> Warnings { get; set; } = new List<string>();
        public List<string> Provenance { get; set; } = new List<string>();
        public string Summary { get; set; }
    }

    public static class EngineeringToolResponseFactory
    {
        public static EngineeringToolResponse FromInspection(AssemblyInspectionReport report)
        {
            return new EngineeringToolResponse
            {
                ToolName = "inspect_assembly",
                VerificationStatus = report.Status switch
                {
                    VerificationStatus.Pass => AnalysisVerificationStatus.PASS,
                    VerificationStatus.Fail => AnalysisVerificationStatus.FAIL,
                    VerificationStatus.Blocked => AnalysisVerificationStatus.BLOCKED,
                    _ => AnalysisVerificationStatus.NOT_ANALYZED
                },
                SourceAssemblyPath = report.SourceAssemblyPath,
                SourceRevision = report.SourceRevision,
                Warnings = report.Warnings,
                Summary = report.Message,
                Results = new List<AnalysisValue>
                {
                    new AnalysisValue { Name = "assembly_area", NumericValue = report.AssemblyMassProperties.Area, Unit = report.AssemblyMassProperties.AreaUnit },
                    new AnalysisValue { Name = "assembly_volume", NumericValue = report.AssemblyMassProperties.Volume, Unit = report.AssemblyMassProperties.VolumeUnit },
                    new AnalysisValue { Name = "assembly_mass", NumericValue = report.AssemblyMassProperties.Mass, Unit = report.AssemblyMassProperties.MassUnit },
                    new AnalysisValue { Name = "component_count", NumericValue = report.Components.Count, Unit = "count" },
                    new AnalysisValue { Name = "constraint_count", NumericValue = report.Constraints.Count, Unit = "count" },
                    new AnalysisValue { Name = "interference_count", NumericValue = report.Interferences.Count, Unit = "count" }
                }
            };
        }

        public static EngineeringToolResponse FromAnalysis(EngineeringAnalysisResult analysis)
        {
            return new EngineeringToolResponse
            {
                ToolName = "run_supported_stress_analysis",
                VerificationStatus = analysis.Status,
                SourceAssemblyPath = analysis.SourceAssemblyPath,
                SourceRevision = analysis.SourceRevision,
                Results = analysis.Values,
                Warnings = analysis.Warnings,
                Provenance = analysis.Provenance,
                Summary = analysis.Message
            };
        }

        public static EngineeringToolResponse FromCapability(InventorCapabilityReport report)
        {
            var status = report.Status switch
            {
                CapabilityStatus.Pass => AnalysisVerificationStatus.PASS,
                CapabilityStatus.Warning => AnalysisVerificationStatus.NOT_ANALYZED,
                CapabilityStatus.Blocked => AnalysisVerificationStatus.BLOCKED,
                _ => AnalysisVerificationStatus.FAIL
            };

            return new EngineeringToolResponse
            {
                ToolName = "detect_inventor_capabilities",
                VerificationStatus = status,
                SourceAssemblyPath = report.ActiveDocument?.FullFileName,
                Results = new List<AnalysisValue>
                {
                    new AnalysisValue { Name = "session_available", TextValue = report.SessionAvailable.ToString(), Unit = "bool" },
                    new AnalysisValue { Name = "native_stress_environment_visible", TextValue = report.NativeStressEnvironmentVisible.ToString(), Unit = "bool" },
                    new AnalysisValue { Name = "nastran_detected", TextValue = report.NastranAddInDetected.ToString(), Unit = "bool" },
                    new AnalysisValue { Name = "nastran_loaded", TextValue = report.NastranAddInLoaded.ToString(), Unit = "bool" },
                    new AnalysisValue { Name = "add_in_count", NumericValue = report.InstalledAddIns.Count, Unit = "count" }
                },
                Warnings = report.Warnings,
                Summary = report.Message,
                Provenance = report.DocumentedAutomationInterfaces
            };
        }
    }
}

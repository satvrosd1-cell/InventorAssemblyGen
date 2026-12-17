using System;
using System.Collections.Generic;

namespace InventorAssemblyGen.Core.Models
{
    public enum AnalysisVerificationStatus
    {
        PASS,
        FAIL,
        BLOCKED,
        NOT_ANALYZED
    }

    public sealed class AnalysisValue
    {
        public string Name { get; set; }
        public double? NumericValue { get; set; }
        public string TextValue { get; set; }
        public string Unit { get; set; }
    }

    public sealed class EngineeringAnalysisResult
    {
        public string AnalysisType { get; set; }
        public AnalysisVerificationStatus Status { get; set; }
        public string SourceAssemblyPath { get; set; }
        public string SourceRevision { get; set; }
        public DateTimeOffset TimestampUtc { get; set; } = DateTimeOffset.UtcNow;
        public List<AnalysisValue> Values { get; set; } = new List<AnalysisValue>();
        public List<string> Warnings { get; set; } = new List<string>();
        public List<string> Provenance { get; set; } = new List<string>();
        public string Message { get; set; }
    }
}

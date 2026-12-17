using System;
using System.Collections.Generic;

namespace InventorAssemblyGen.Core.Models
{
    public enum CapabilityStatus
    {
        Pass,
        Blocked,
        Warning,
        Error
    }

    public sealed class InventorAddInCapability
    {
        public string DisplayName { get; set; }
        public string ClassIdString { get; set; }
        public bool IsLoaded { get; set; }
        public bool IsActivated { get; set; }
    }

    public sealed class InventorDocumentCapability
    {
        public bool HasActiveDocument { get; set; }
        public string DocumentType { get; set; }
        public string FullFileName { get; set; }
        public bool IsAssembly { get; set; }
        public bool IsPart { get; set; }
    }

    public sealed class InventorCapabilityReport
    {
        public CapabilityStatus Status { get; set; }
        public DateTimeOffset TimestampUtc { get; set; } = DateTimeOffset.UtcNow;
        public string InventorVersion { get; set; }
        public bool SessionAvailable { get; set; }
        public InventorDocumentCapability ActiveDocument { get; set; } = new InventorDocumentCapability();
        public bool NativeStressEnvironmentVisible { get; set; }
        public bool NastranAddInDetected { get; set; }
        public bool NastranAddInLoaded { get; set; }
        public List<string> AvailableEnvironmentNames { get; set; } = new List<string>();
        public List<InventorAddInCapability> InstalledAddIns { get; set; } = new List<InventorAddInCapability>();
        public List<string> DocumentedAutomationInterfaces { get; set; } = new List<string>();
        public List<string> Warnings { get; set; } = new List<string>();
        public string Message { get; set; }
    }
}

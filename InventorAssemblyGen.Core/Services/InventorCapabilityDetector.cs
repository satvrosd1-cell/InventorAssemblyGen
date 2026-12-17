using System;
using System.Collections.Generic;
using Inventor;
using InventorAssemblyGen.Core.Models;

namespace InventorAssemblyGen.Core.Services
{
    /// <summary>Detects runtime Inventor capabilities without modifying documents.</summary>
    public sealed class InventorCapabilityDetector
    {
        private readonly Application _app;

        public InventorCapabilityDetector(Application app)
        {
            _app = app ?? throw new ArgumentNullException(nameof(app));
        }

        public InventorCapabilityReport Detect()
        {
            var report = new InventorCapabilityReport
            {
                SessionAvailable = true,
                Status = CapabilityStatus.Pass
            };

            try
            {
                report.InventorVersion = _app.SoftwareVersion?.DisplayVersion;
            }
            catch
            {
                report.Warnings.Add("Could not read Inventor version.");
            }

            report.ActiveDocument = DetectActiveDocument();
            DetectEnvironments(report);
            DetectAddIns(report);
            PopulateDocumentedAutomationInterfaces(report);

            if (!report.ActiveDocument.HasActiveDocument)
            {
                report.Status = CapabilityStatus.Blocked;
                report.Message = "No active document in Inventor. Open a part or assembly for full capability checks.";
            }
            else
            {
                report.Message = "Capability detection completed.";
            }

            return report;
        }

        private InventorDocumentCapability DetectActiveDocument()
        {
            var doc = new InventorDocumentCapability();
            _Document active = null;
            try
            {
                active = _app.ActiveDocument;
            }
            catch
            {
                return doc;
            }

            if (active == null)
                return doc;

            doc.HasActiveDocument = true;
            doc.FullFileName = SafeFileName(active);
            doc.DocumentType = active.DocumentType.ToString();
            doc.IsAssembly = active.DocumentType == DocumentTypeEnum.kAssemblyDocumentObject;
            doc.IsPart = active.DocumentType == DocumentTypeEnum.kPartDocumentObject;
            return doc;
        }

        private void DetectEnvironments(InventorCapabilityReport report)
        {
            var names = new List<string>();
            try
            {
                Environments environments = _app.UserInterfaceManager?.Environments;
                if (environments != null)
                {
                    for (int i = 1; i <= environments.Count; i++)
                    {
                        Inventor.Environment env = environments[i];
                        string name = env?.DisplayName ?? env?.InternalName;
                        if (!string.IsNullOrWhiteSpace(name))
                            names.Add(name);
                    }
                }
            }
            catch
            {
                report.Warnings.Add("Could not enumerate Inventor environments.");
            }

            report.AvailableEnvironmentNames = names;
            report.NativeStressEnvironmentVisible = names.Exists(name =>
                name.IndexOf("stress", StringComparison.OrdinalIgnoreCase) >= 0);
        }

        private void DetectAddIns(InventorCapabilityReport report)
        {
            try
            {
                ApplicationAddIns addIns = _app.ApplicationAddIns;
                for (int i = 1; i <= addIns.Count; i++)
                {
                    ApplicationAddIn addIn = addIns[i];
                    var capability = new InventorAddInCapability
                    {
                        DisplayName = addIn.DisplayName,
                        ClassIdString = addIn.ClassIdString,
                        IsLoaded = IsLoaded(addIn),
                        IsActivated = addIn.Activated
                    };
                    report.InstalledAddIns.Add(capability);

                    if (!string.IsNullOrWhiteSpace(addIn.DisplayName) &&
                        addIn.DisplayName.IndexOf("nastran", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        report.NastranAddInDetected = true;
                        if (capability.IsLoaded || capability.IsActivated)
                            report.NastranAddInLoaded = true;
                    }
                }
            }
            catch
            {
                report.Warnings.Add("Could not enumerate Inventor add-ins.");
            }
        }

        private static string SafeFileName(_Document doc)
        {
            try { return doc.FullFileName; }
            catch { return string.Empty; }
        }

        private static bool IsLoaded(ApplicationAddIn addIn)
        {
            try
            {
                object value = addIn.LoadBehavior;
                if (value is int i)
                    return i != 0;
                if (value != null && int.TryParse(value.ToString(), out int parsed))
                    return parsed != 0;
            }
            catch
            {
            }

            return addIn.Activated;
        }

        private static void PopulateDocumentedAutomationInterfaces(InventorCapabilityReport report)
        {
            report.DocumentedAutomationInterfaces.Add("PartComponentDefinition.MassProperties");
            report.DocumentedAutomationInterfaces.Add("AssemblyComponentDefinition.MassProperties");
            report.DocumentedAutomationInterfaces.Add("AssemblyComponentDefinition.Constraints");
            report.DocumentedAutomationInterfaces.Add("AssemblyComponentDefinition.Occurrences");
            report.DocumentedAutomationInterfaces.Add("UserInterfaceManager.Environments");
            report.DocumentedAutomationInterfaces.Add("Application.ApplicationAddIns");
            report.DocumentedAutomationInterfaces.Add("Assembly-level interference APIs (version-dependent availability)");
            report.DocumentedAutomationInterfaces.Add("Stress Analysis API surface may be add-in/version dependent");
        }
    }
}

using System;
using Inventor;
using InventorAssemblyGen.Core.Models;

namespace InventorAssemblyGen.Core.Services
{
    /// <summary>Attempts native Inventor stress-analysis automation and reports limitations when unsupported.</summary>
    public sealed class StressAnalysisAdapter
    {
        private readonly Application _app;

        public StressAnalysisAdapter(Application app)
        {
            _app = app ?? throw new ArgumentNullException(nameof(app));
        }

        public EngineeringAnalysisResult RunLinearStaticOnActiveDocument()
        {
            var result = new EngineeringAnalysisResult
            {
                AnalysisType = "StressAnalysis.LinearStatic"
            };

            _Document active;
            try
            {
                active = _app.ActiveDocument;
            }
            catch
            {
                result.Status = AnalysisVerificationStatus.BLOCKED;
                result.Message = "Active Inventor document is unavailable.";
                return result;
            }

            if (active == null)
            {
                result.Status = AnalysisVerificationStatus.BLOCKED;
                result.Message = "No active document to analyze.";
                return result;
            }

            result.SourceAssemblyPath = Safe(() => active.FullFileName, string.Empty);
            result.SourceRevision = Safe(() => active.PropertySets["Design Tracking Properties"]["Revision Number"].Value?.ToString(), string.Empty);

            if (active.DocumentType != DocumentTypeEnum.kPartDocumentObject &&
                active.DocumentType != DocumentTypeEnum.kAssemblyDocumentObject)
            {
                result.Status = AnalysisVerificationStatus.BLOCKED;
                result.Message = "Stress analysis requires an active part or assembly document.";
                return result;
            }

            object componentDefinition = GetComponentDefinition(active);
            if (componentDefinition == null)
            {
                result.Status = AnalysisVerificationStatus.BLOCKED;
                result.Message = "Could not access component definition for the active document.";
                return result;
            }

            try
            {
                // Native stress automation is version/add-in dependent. Try reflective access first.
                object manager = GetProperty(componentDefinition, "StressAnalysisManager")
                    ?? GetProperty(componentDefinition, "SimulationManager")
                    ?? GetProperty(active, "StressAnalysisManager");

                if (manager == null)
                {
                    result.Status = AnalysisVerificationStatus.NOT_ANALYZED;
                    result.Message = "Native stress-analysis manager is not exposed in the current Inventor automation surface.";
                    result.Warnings.Add("Limitation: no documented/accessible API object for stress setup/solve was found at runtime.");
                    result.Provenance.Add("Checked reflective properties: StressAnalysisManager, SimulationManager.");
                    return result;
                }

                // Try documented-like operation names conservatively.
                bool solved = TryInvoke(manager, "Run") || TryInvoke(manager, "Solve") || TryInvoke(manager, "Compute");

                if (!solved)
                {
                    result.Status = AnalysisVerificationStatus.NOT_ANALYZED;
                    result.Message = "Stress analysis manager found, but no callable solve operation was exposed.";
                    result.Warnings.Add("Limitation: solver invocation methods were unavailable or incompatible in this installation.");
                    result.Provenance.Add("Attempted methods: Run, Solve, Compute.");
                    return result;
                }

                result.Status = AnalysisVerificationStatus.PASS;
                result.Message = "Native stress-analysis solve command was invoked successfully.";
                result.Provenance.Add("Native stress manager solve invoked via runtime automation.");
                return result;
            }
            catch (Exception ex)
            {
                result.Status = AnalysisVerificationStatus.FAIL;
                result.Message = "Stress analysis invocation failed.";
                result.Warnings.Add("Runtime exception during stress automation: " + ex.Message);
                result.Provenance.Add("Native automation path attempted before fallback/alternatives.");
                return result;
            }
        }

        private static object GetComponentDefinition(_Document document)
        {
            if (document is PartDocument part)
                return part.ComponentDefinition;
            if (document is AssemblyDocument asm)
                return asm.ComponentDefinition;
            return null;
        }

        private static object GetProperty(object instance, string propertyName)
        {
            if (instance == null)
                return null;

            try
            {
                return instance.GetType().InvokeMember(
                    propertyName,
                    System.Reflection.BindingFlags.GetProperty |
                    System.Reflection.BindingFlags.Public |
                    System.Reflection.BindingFlags.Instance,
                    null,
                    instance,
                    null);
            }
            catch
            {
                return null;
            }
        }

        private static bool TryInvoke(object instance, string methodName)
        {
            try
            {
                instance.GetType().InvokeMember(
                    methodName,
                    System.Reflection.BindingFlags.InvokeMethod |
                    System.Reflection.BindingFlags.Public |
                    System.Reflection.BindingFlags.Instance,
                    null,
                    instance,
                    null);
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static T Safe<T>(Func<T> read, T fallback)
        {
            try { return read(); }
            catch { return fallback; }
        }
    }
}

using System;
using Inventor;
using InventorAssemblyGen.Core.Models;

namespace InventorAssemblyGen.Core.Services
{
    /// <summary>Tool façade for LLM/agent orchestration over Inventor capability, inspection, analysis, and redesign workflows.</summary>
    public sealed class EngineeringAgentService
    {
        private readonly Application _app;

        public EngineeringAgentService(Application app)
        {
            _app = app ?? throw new ArgumentNullException(nameof(app));
        }

        public EngineeringToolResponse DetectInventorCapabilities()
        {
            InventorCapabilityReport report = new InventorCapabilityDetector(_app).Detect();
            return EngineeringToolResponseFactory.FromCapability(report);
        }

        public EngineeringToolResponse InspectAssembly()
        {
            AssemblyInspectionReport inspection = new AssemblyInspector(_app).InspectActiveAssembly();
            return EngineeringToolResponseFactory.FromInspection(inspection);
        }

        public EngineeringToolResponse RunSupportedStressAnalysis()
        {
            EngineeringAnalysisResult analysis = new StressAnalysisAdapter(_app).RunLinearStaticOnActiveDocument();
            return EngineeringToolResponseFactory.FromAnalysis(analysis);
        }

        public RedesignWorkflowResult RedesignAndReanalyze(RedesignWorkflowRequest request)
        {
            return new RedesignWorkflowService(_app).Execute(request);
        }
    }
}

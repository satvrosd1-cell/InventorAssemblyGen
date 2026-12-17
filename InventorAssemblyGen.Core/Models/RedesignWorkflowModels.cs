using System.Collections.Generic;

namespace InventorAssemblyGen.Core.Models
{
    public sealed class ParameterChangeRequest
    {
        public string Name { get; set; }
        public string Expression { get; set; }
    }

    public sealed class RedesignWorkflowRequest
    {
        public string SourceAssemblyPath { get; set; }
        public string WorkingDirectory { get; set; }
        public List<ParameterChangeRequest> ParameterChanges { get; set; } = new List<ParameterChangeRequest>();
        public bool RunInspectionAfterRegenerate { get; set; } = true;
        public bool RunStressAfterRegenerate { get; set; } = true;
    }

    public sealed class RedesignWorkflowResult
    {
        public string WorkingCopyAssemblyPath { get; set; }
        public List<EngineeringToolResponse> Responses { get; set; } = new List<EngineeringToolResponse>();
        public List<string> Warnings { get; set; } = new List<string>();
    }
}

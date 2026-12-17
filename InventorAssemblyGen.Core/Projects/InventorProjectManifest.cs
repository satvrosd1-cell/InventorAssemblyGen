using System.Collections.Generic;
using InventorAssemblyGen.Core.Models;

namespace InventorAssemblyGen.Core.Projects
{
    public sealed class InventorProjectManifest
    {
        public int SchemaVersion { get; set; } = 1;
        public string DisplayName { get; set; }
        public string Source { get; set; }
        public string Description { get; set; }
        public AssemblyPlan Plan { get; set; }
        public List<string> Files { get; set; } = new List<string>();
    }
}

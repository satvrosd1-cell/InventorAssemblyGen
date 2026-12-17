using System;
using System.Collections.Generic;

namespace InventorAssemblyGen.Core.Macros
{
    /// <summary>A saved script macro (spec 5.1). Serialised camelCase, e.g. "readOnly", "createdUtc".</summary>
    public sealed class MacroDefinition
    {
        public string Name { get; set; }
        public string Description { get; set; }
        public string Script { get; set; }
        public List<MacroParameter> Parameters { get; set; } = new List<MacroParameter>();
        public List<string> Tags { get; set; } = new List<string>();
        public bool ReadOnly { get; set; }
        public bool Verified { get; set; }
        public DateTime CreatedUtc { get; set; }
        public DateTime UpdatedUtc { get; set; }
        public MacroLastRun LastRun { get; set; }
    }

    public sealed class MacroParameter
    {
        public string Name { get; set; }
        /// <summary>string | number | integer | boolean</summary>
        public string Type { get; set; }
        /// <summary>Default value as a string (null = required).</summary>
        public string Default { get; set; }
        public string Description { get; set; }
    }

    public sealed class MacroLastRun
    {
        public DateTime Utc { get; set; }
        public bool Ok { get; set; }
        public string Error { get; set; }
    }
}

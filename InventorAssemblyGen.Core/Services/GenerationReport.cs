using System.Collections.Generic;
using System.Linq;

namespace InventorAssemblyGen.Core.Services
{
    public enum GenerationStatus { Completed, Failed }

    public sealed record GenerationEntry(string Scope, string Name, GenerationStatus Status, string Message);

    /// <summary>Operation-level record of a generation run. It never stores credentials.</summary>
    public sealed class GenerationReport
    {
        private readonly List<GenerationEntry> _entries = new List<GenerationEntry>();

        public IReadOnlyList<GenerationEntry> Entries => _entries;

        public bool HasFailures => _entries.Any(entry => entry.Status == GenerationStatus.Failed);

        public string CompletionMessage => HasFailures
            ? "Assembly created with issues. Review the activity log and diagnostics."
            : "Assembly created successfully.";

        public void Add(string scope, string name, GenerationStatus status, string message)
        {
            _entries.Add(new GenerationEntry(scope, name, status, message));
        }

        public void AddCompleted(string scope, string name, string message)
        {
            Add(scope, name, GenerationStatus.Completed, message);
        }

        public void AddFailed(string scope, string name, string message)
        {
            Add(scope, name, GenerationStatus.Failed, message);
        }
    }
}

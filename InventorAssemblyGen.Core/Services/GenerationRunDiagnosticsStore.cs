using System;
using System.IO;
using System.Text.Json;

namespace InventorAssemblyGen.Core.Services
{
    public sealed class GenerationRunDiagnosticsStore
    {
        private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions { WriteIndented = true };

        public string Save(string outputRoot, GenerationRunDiagnostics diagnostics)
        {
            ArgumentNullException.ThrowIfNull(diagnostics);
            if (string.IsNullOrWhiteSpace(outputRoot))
                throw new ArgumentException("A diagnostics output root is required.", nameof(outputRoot));

            string root = Path.GetFullPath(outputRoot);
            Directory.CreateDirectory(root);

            string diagnosticsFolder = Path.Combine(root, "diagnostics");
            Directory.CreateDirectory(diagnosticsFolder);

            string fileName = $"generation-run-{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.json";
            string path = Path.Combine(diagnosticsFolder, fileName);
            File.WriteAllText(path, JsonSerializer.Serialize(diagnostics, JsonOptions));
            return path;
        }
    }
}

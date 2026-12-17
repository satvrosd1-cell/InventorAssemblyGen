using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace InventorAssemblyGen.Core.Projects
{
    public sealed class InventorProjectStore
    {
        public const string ManifestFileName = "inventor-assembly-project.json";
        private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions { WriteIndented = true };

        public InventorProjectManifest Load(string projectRoot)
        {
            string root = Path.GetFullPath(projectRoot);
            string manifestPath = Path.Combine(root, ManifestFileName);
            if (!File.Exists(manifestPath))
                return null;

            InventorProjectManifest manifest = JsonSerializer.Deserialize<InventorProjectManifest>(
                File.ReadAllText(manifestPath),
                JsonOptions);
            if (manifest == null || manifest.SchemaVersion != 1)
                throw new InvalidDataException("The project manifest is empty or uses an unsupported schema version.");
            if (string.IsNullOrWhiteSpace(manifest.DisplayName))
                throw new InvalidDataException("The project manifest has no display name.");
            if (manifest.Files == null)
                throw new InvalidDataException("The project manifest file list cannot be null.");

            foreach (string file in manifest.Files)
            {
                string resolved = ResolveProjectFile(root, file);
                if (!File.Exists(resolved))
                    throw new FileNotFoundException($"Project manifest references a missing file: {file}", resolved);
            }

            return manifest;
        }

        public void Save(string projectRoot, InventorProjectManifest manifest)
        {
            if (manifest == null)
                throw new ArgumentNullException(nameof(manifest));
            if (string.IsNullOrWhiteSpace(manifest.DisplayName))
                throw new ArgumentException("A project display name is required.", nameof(manifest));

            string root = Path.GetFullPath(projectRoot);
            Directory.CreateDirectory(root);
            if (manifest.SchemaVersion != 1)
                throw new ArgumentException("Only project manifest schema version 1 is supported.", nameof(manifest));

            manifest.Files ??= new List<string>();
            foreach (string file in manifest.Files)
                ResolveProjectFile(root, file);

            string manifestPath = Path.Combine(root, ManifestFileName);
            string tempPath = manifestPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(tempPath, JsonSerializer.Serialize(manifest, JsonOptions));
                if (File.Exists(manifestPath))
                    File.Replace(tempPath, manifestPath, null);
                else
                    File.Move(tempPath, manifestPath);
            }
            finally
            {
                if (File.Exists(tempPath))
                    File.Delete(tempPath);
            }
        }

        public IReadOnlyList<string> DiscoverDocuments(string projectRoot)
        {
            string root = Path.GetFullPath(projectRoot);
            if (!Directory.Exists(root))
                throw new DirectoryNotFoundException($"Project folder does not exist: {root}");

            return Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
                .Where(path =>
                    string.Equals(Path.GetExtension(path), ".iam", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(Path.GetExtension(path), ".ipt", StringComparison.OrdinalIgnoreCase))
                .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }

        private static string ResolveProjectFile(string projectRoot, string relativeFile)
        {
            if (string.IsNullOrWhiteSpace(relativeFile) || Path.IsPathRooted(relativeFile))
                throw new ArgumentException("Project file references must be non-empty relative paths.", nameof(relativeFile));

            string root = Path.GetFullPath(projectRoot);
            string fullPath = Path.GetFullPath(Path.Combine(root, relativeFile));
            string prefix = root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (!fullPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException($"Project file path escapes the project root: '{relativeFile}'.", nameof(relativeFile));
            return fullPath;
        }
    }
}

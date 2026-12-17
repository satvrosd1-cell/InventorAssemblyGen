using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace InventorAssemblyGen.Core.Projects
{
    public sealed class RecentProjectsSnapshot
    {
        public IReadOnlyList<string> ProjectPaths { get; }
        public IReadOnlyList<string> Warnings { get; }

        public RecentProjectsSnapshot(IReadOnlyList<string> projectPaths, IReadOnlyList<string> warnings)
        {
            ProjectPaths = projectPaths;
            Warnings = warnings;
        }
    }

    public sealed class RecentProjectStore
    {
        private sealed class IndexDocument
        {
            public List<string> Projects { get; set; } = new List<string>();
        }

        private readonly string _indexPath;

        public RecentProjectStore(string indexPath)
        {
            _indexPath = Path.GetFullPath(indexPath ?? throw new ArgumentNullException(nameof(indexPath)));
        }

        public RecentProjectsSnapshot Load()
        {
            if (!File.Exists(_indexPath))
                return new RecentProjectsSnapshot(Array.Empty<string>(), Array.Empty<string>());

            IndexDocument document = JsonSerializer.Deserialize<IndexDocument>(File.ReadAllText(_indexPath));
            if (document?.Projects == null)
                throw new InvalidDataException("Recent project index is invalid.");

            var existing = new List<string>();
            var warnings = new List<string>();
            foreach (string project in document.Projects)
            {
                string fullPath = Path.GetFullPath(project);
                if (Directory.Exists(fullPath))
                    existing.Add(fullPath);
                else
                    warnings.Add($"Recent project folder is missing: {fullPath}");
            }

            return new RecentProjectsSnapshot(existing, warnings);
        }

        public void AddOrUpdate(string projectRoot)
        {
            string fullPath = Path.GetFullPath(projectRoot);
            if (!Directory.Exists(fullPath))
                throw new DirectoryNotFoundException($"Project folder does not exist: {fullPath}");

            RecentProjectsSnapshot snapshot = Load();
            var projects = snapshot.ProjectPaths
                .Where(path => !string.Equals(path, fullPath, StringComparison.OrdinalIgnoreCase))
                .ToList();
            projects.Insert(0, fullPath);

            SaveProjects(projects);
        }

        public void Remove(string projectRoot)
        {
            string fullPath = Path.GetFullPath(projectRoot ?? throw new ArgumentNullException(nameof(projectRoot)));
            RecentProjectsSnapshot snapshot = Load();
            List<string> projects = snapshot.ProjectPaths
                .Where(path => !string.Equals(path, fullPath, StringComparison.OrdinalIgnoreCase))
                .ToList();
            SaveProjects(projects);
        }

        private void SaveProjects(List<string> projects)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_indexPath));
            string tempPath = _indexPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(tempPath, JsonSerializer.Serialize(new IndexDocument { Projects = projects }));
                if (File.Exists(_indexPath))
                    File.Replace(tempPath, _indexPath, null);
                else
                    File.Move(tempPath, _indexPath);
            }
            finally
            {
                if (File.Exists(tempPath))
                    File.Delete(tempPath);
            }
        }
    }
}

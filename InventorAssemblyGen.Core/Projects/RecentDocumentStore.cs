using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace InventorAssemblyGen.Core.Projects
{
    public sealed class RecentDocumentStore
    {
        private sealed class IndexDocument
        {
            public List<string> Files { get; set; } = new List<string>();
        }

        private const int MaximumDocuments = 30;
        private readonly string _indexPath;

        public RecentDocumentStore(string indexPath)
        {
            _indexPath = Path.GetFullPath(indexPath ?? throw new ArgumentNullException(nameof(indexPath)));
        }

        public IReadOnlyList<string> Load()
        {
            if (!File.Exists(_indexPath))
                return Array.Empty<string>();

            IndexDocument document = JsonSerializer.Deserialize<IndexDocument>(File.ReadAllText(_indexPath));
            if (document?.Files == null)
                throw new InvalidDataException("Recent Inventor document index is invalid.");

            var files = new List<string>();
            foreach (string path in document.Files)
            {
                string fullPath = Path.GetFullPath(path);
                if (File.Exists(fullPath) &&
                    !files.Contains(fullPath, StringComparer.OrdinalIgnoreCase))
                    files.Add(fullPath);
            }

            return files;
        }

        public void AddOrUpdate(string documentPath)
        {
            string fullPath = Path.GetFullPath(documentPath ?? throw new ArgumentNullException(nameof(documentPath)));
            if (!File.Exists(fullPath))
                throw new FileNotFoundException($"Inventor document does not exist: {fullPath}", fullPath);

            List<string> files = Load()
                .Where(path => !string.Equals(path, fullPath, StringComparison.OrdinalIgnoreCase))
                .ToList();
            files.Insert(0, fullPath);
            Save(files.Take(MaximumDocuments).ToList());
        }

        private void Save(List<string> files)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_indexPath));
            string tempPath = _indexPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(tempPath, JsonSerializer.Serialize(new IndexDocument { Files = files }));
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

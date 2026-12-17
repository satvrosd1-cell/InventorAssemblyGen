using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Inventor;
using InventorAssemblyGen.Core.Projects;
using IOFile = System.IO.File;
using IOPath = System.IO.Path;

namespace InventorAssemblyGen.Core.Services
{
    /// <summary>
    /// Session and document operations exposed over MCP. Uses the real Inventor automation
    /// surface: <c>Application.SoftwareVersion</c> for the version, <c>Application.ApplicationAddIns</c>
    /// for the add-in list, and the app-level recent-document index for recents.
    /// </summary>
    public sealed class McpServerSessionService : IDisposable
    {
        private readonly Application _application;
        private bool _disposed;

        public McpServerSessionService(Application inventorApp)
        {
            _application = inventorApp ?? throw new ArgumentNullException(nameof(inventorApp));
        }

        public SessionStatusResponse GetStatus()
        {
            _Document active = Safe(() => _application.ActiveDocument, null);
            var response = new SessionStatusResponse
            {
                IsActive = active != null,
                ActiveDocument = active == null ? null : Describe(active),
                InventorVersion = GetVersionLabel(),
                AddIns = GetActiveAddIns()
            };

            return response;
        }

        public DocumentInfo OpenDocument(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
                throw new ArgumentException("Document path is required.", nameof(path));

            try
            {
                _Document document = _application.Documents.Open(path, false);
                if (document == null)
                    throw new InvalidOperationException($"Inventor could not open '{path}'.");

                return Describe(document);
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException($"Failed to open document: {ex.Message}", ex);
            }
        }

        public void CloseDocument()
        {
            _Document active = Safe(() => _application.ActiveDocument, null);
            if (active == null)
                return;

            try
            {
                active.Close(false);
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException($"Failed to close document: {ex.Message}", ex);
            }
        }

        public void SaveDocument()
        {
            _Document active = Safe(() => _application.ActiveDocument, null);
            if (active == null)
                throw new InvalidOperationException("No active document to save.");

            try
            {
                active.Save();
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException($"Failed to save document: {ex.Message}", ex);
            }
        }

        public RecentDocumentsResponse ListRecentDocuments()
        {
            var documents = new List<RecentDocumentInfo>();
            foreach (string path in GetRecentDocumentPaths())
            {
                documents.Add(new RecentDocumentInfo
                {
                    Name = IOPath.GetFileNameWithoutExtension(path),
                    FilePath = path,
                    LastOpened = null
                });
            }

            return new RecentDocumentsResponse { Documents = documents.ToArray() };
        }

        private DocumentInfo Describe(_Document document)
        {
            return new DocumentInfo
            {
                Name = Safe(() => document.DisplayName, string.Empty),
                FilePath = Safe(() => document.FullFileName, string.Empty),
                Type = GetDocumentType(document),
                IsAssembly = document.DocumentType == DocumentTypeEnum.kAssemblyDocumentObject
            };
        }

        /// <summary>
        /// Reads the recent-document index that the add-in maintains. The Inventor automation
        /// API does not expose the MRU list directly, so the on-disk index is the source of truth.
        /// </summary>
        private IEnumerable<string> GetRecentDocumentPaths()
        {
            string indexPath = IOPath.Combine(
                System.Environment.GetFolderPath(System.Environment.SpecialFolder.LocalApplicationData),
                "InventorAssemblyGen",
                "recent-documents.json");

            try
            {
                return new RecentDocumentStore(indexPath).Load();
            }
            catch
            {
                return Array.Empty<string>();
            }
        }

        private string GetVersionLabel()
        {
            try
            {
                SoftwareVersion version = _application.SoftwareVersion;
                return version == null ? string.Empty : version.DisplayVersion;
            }
            catch
            {
                return string.Empty;
            }
        }

        private static string GetDocumentType(_Document document)
        {
            switch (document.DocumentType)
            {
                case DocumentTypeEnum.kAssemblyDocumentObject: return "Assembly";
                case DocumentTypeEnum.kPartDocumentObject: return "Part";
                case DocumentTypeEnum.kDrawingDocumentObject: return "Drawing";
                default: return document.DocumentType.ToString();
            }
        }

        private string[] GetActiveAddIns()
        {
            var addins = new List<string>();
            try
            {
                ApplicationAddIns collection = _application.ApplicationAddIns;
                if (collection == null)
                    return addins.ToArray();

                for (int index = 1; index <= collection.Count; index++)
                {
                    ApplicationAddIn addin = collection[index];
                    if (addin == null)
                        continue;

                    // The automation surface reports activation state, not an Enabled flag.
                    if (addin.Activated && !string.IsNullOrWhiteSpace(addin.DisplayName))
                        addins.Add(addin.DisplayName);
                }
            }
            catch
            {
                // Add-in enumeration is best-effort.
            }

            return addins.ToArray();
        }

        private static T Safe<T>(Func<T> read, T fallback)
        {
            try { return read(); }
            catch { return fallback; }
        }

        public void Dispose()
        {
            if (!_disposed)
            {
                _disposed = true;
            }
        }
    }

    public sealed class SessionStatusResponse
    {
        public bool IsActive { get; set; }
        public DocumentInfo ActiveDocument { get; set; }
        public string InventorVersion { get; set; }
        public string[] AddIns { get; set; }
    }

    public sealed class DocumentInfo
    {
        public string Name { get; set; }
        public string FilePath { get; set; }
        public string Type { get; set; }
        public bool IsAssembly { get; set; }
    }

    public sealed class RecentDocumentsResponse
    {
        public RecentDocumentInfo[] Documents { get; set; } = Array.Empty<RecentDocumentInfo>();
    }

    public sealed class RecentDocumentInfo
    {
        public string Name { get; set; }
        public string FilePath { get; set; }
        public string LastOpened { get; set; }
    }
}

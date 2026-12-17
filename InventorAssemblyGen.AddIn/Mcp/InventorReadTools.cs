using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Inventor;
using InventorAssemblyGen.Core.Mcp;
using InventorAssemblyGen.Core.Projects;
using IOPath = System.IO.Path;

namespace InventorAssemblyGen.AddIn.Mcp
{
    /// <summary><c>inventor_read</c>: status, document, apiDocumentation, screenshot, activeCommand (spec §3.1).</summary>
    internal sealed class InventorReadTools
    {
        private static readonly Lazy<ApiDocIndex> ApiDocs =
            new Lazy<ApiDocIndex>(() => new ApiDocIndex(typeof(Inventor.Application).Assembly));

        private readonly Inventor.Application _app;
        private readonly RecentDocumentStore _recent;

        public InventorReadTools(Inventor.Application app, RecentDocumentStore recent)
        {
            _app = app;
            _recent = recent;
        }

        public McpToolResult Handle(JsonElement args)
        {
            string queryType = ToolArgs.RequireString(args, "queryType");
            switch (queryType)
            {
                case "status": return Status();
                case "document": return Document(args);
                case "apiDocumentation": return ApiDocumentation(args);
                case "screenshot":
                    byte[] png = ViewCapture.Capture(_app,
                        ToolArgs.GetString(args, "direction"),
                        ToolArgs.GetInt(args, "width"),
                        ToolArgs.GetInt(args, "height"),
                        ToolArgs.GetBool(args, "keepView"));
                    return new McpToolResult { Content = { McpContent.FromImage(png) } };
                case "activeCommand":
                    string command = ToolRules.ReadActiveCommand(() => _app.CommandManager.ActiveCommand);
                    return ToolArgs.JsonWithNulls(new
                    {
                        activeCommand = string.IsNullOrEmpty(command) ? null : command,
                        isDefaultCommand = !ToolRules.IsInteractiveCommand(command)
                    });
                default:
                    throw new ToolArgumentException($"Unknown queryType '{queryType}'.", "queryType");
            }
        }

        private static McpToolResult ApiDocumentation(JsonElement args)
        {
            string pattern = ToolArgs.RequireString(args, "searchPattern");
            string category = ToolArgs.GetString(args, "apiCategory") ?? "all";
            string filter = ToolArgs.GetString(args, "filter");
            ApiDocSearchResult result;
            try
            {
                result = ApiDocs.Value.Search(pattern, category, filter);
            }
            catch (ArgumentException ex)
            {
                // ApiDocIndex reports an invalid regex / category as ArgumentException.
                throw new ToolArgumentException(ex.Message, ex.ParamName);
            }
            return McpToolResult.Json(result);
        }

        private McpToolResult Status()
        {
            _Document doc = _app.ActiveDocument;
            return ToolArgs.JsonWithNulls(new
            {
                inventorVersion = _app.SoftwareVersion.DisplayVersion,
                activeDocument = doc == null ? null : new
                {
                    name = doc.DisplayName,
                    path = doc.FullFileName,
                    type = ToolRules.DescribeDocumentType(doc.DocumentType),
                    dirty = doc.Dirty
                },
                openDocumentCount = _app.Documents.VisibleDocuments.Count
            });
        }

        private McpToolResult Document(JsonElement args)
        {
            string operation = ToolArgs.RequireString(args, "operation");
            switch (operation)
            {
                case "open": return OpenDocuments();
                case "recent":
                    return McpToolResult.Json(new
                    {
                        documents = _recent.Load()
                            .Select(p => new { name = IOPath.GetFileName(p), path = p })
                            .ToList()
                    });
                case "search": return Search(ToolArgs.RequireString(args, "name"));
                default:
                    throw new ToolArgumentException($"Unknown document operation '{operation}'.", "operation");
            }
        }

        private McpToolResult OpenDocuments()
        {
            _Document active = _app.ActiveDocument;
            string activeId = active?.InternalName;
            var documents = new List<object>();
            foreach (_Document doc in _app.Documents.VisibleDocuments)
            {
                documents.Add(new
                {
                    name = doc.DisplayName,
                    path = doc.FullFileName,
                    isActive = activeId != null && doc.InternalName == activeId,
                    isModified = doc.Dirty
                });
            }
            return McpToolResult.Json(new { documents });
        }

        private McpToolResult Search(string name)
        {
            string workspace = ResolveWorkspace();
            var matches = new List<object>();
            bool truncated = false;
            foreach (string file in EnumerateWorkspaceFiles(workspace))
            {
                if (!ToolRules.MatchesDocumentSearch(file, name)) continue;
                if (matches.Count == ToolRules.DocumentSearchLimit) { truncated = true; break; }
                matches.Add(new { name = IOPath.GetFileName(file), path = file });
            }
            return McpToolResult.Json(new { workspace, documents = matches, truncated });
        }

        /// <summary>
        /// Recursive file listing that never descends into Inventor's OldVersions backup folders. Like the built-in
        /// recursion it skips inaccessible, hidden/system and reparse-point (junction/symlink) directories.
        /// </summary>
        private static IEnumerable<string> EnumerateWorkspaceFiles(string root)
        {
            var fileOptions = new EnumerationOptions { IgnoreInaccessible = true };
            var directoryOptions = new EnumerationOptions
            {
                IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint
            };
            var pending = new Stack<string>();
            pending.Push(root);
            while (pending.Count > 0)
            {
                string directory = pending.Pop();
                IEnumerable<string> files, subdirectories;
                try
                {
                    files = Directory.EnumerateFiles(directory, "*", fileOptions).ToList();
                    subdirectories = Directory.EnumerateDirectories(directory, "*", directoryOptions).ToList();
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    continue;
                }
                foreach (string file in files) yield return file;
                foreach (string sub in subdirectories.Reverse())
                    if (!ToolRules.SkipDirectoryInDocumentSearch(sub)) pending.Push(sub);
            }
        }

        private string ResolveWorkspace()
        {
            DesignProject project = _app.DesignProjectManager?.ActiveDesignProject;
            string workspace = project?.WorkspacePath;
            if (string.IsNullOrWhiteSpace(workspace))
                throw new ToolException(PipeErrorCodes.Unsupported,
                    "The active Inventor project has no workspace path, so there is nowhere to search. Open the document by full path instead.");
            if (!IOPath.IsPathRooted(workspace))
            {
                string projectDir = IOPath.GetDirectoryName(project.FullFileName ?? string.Empty);
                workspace = IOPath.GetFullPath(IOPath.Combine(projectDir ?? string.Empty, workspace));
            }
            if (!Directory.Exists(workspace))
                throw new ToolException(PipeErrorCodes.Unsupported,
                    $"The active project's workspace folder does not exist: {workspace}");
            return workspace;
        }
    }
}

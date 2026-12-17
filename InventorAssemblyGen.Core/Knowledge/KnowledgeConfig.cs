using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using InventorAssemblyGen.Core.Mcp;

namespace InventorAssemblyGen.Core.Knowledge
{
    public sealed class KnowledgeException : Exception
    {
        public string Code { get; }
        public KnowledgeException(string code, string message) : base(message) { Code = code; }
    }

    public sealed class KnowledgeConfig
    {
        public const string Example = "{\"folders\": [\"C:\\\\Standards\"]}";

        public IReadOnlyList<string> Folders { get; }

        public KnowledgeConfig(IEnumerable<string> folders)
        {
            Folders = (folders ?? Enumerable.Empty<string>()).Select(Path.GetFullPath).ToList();
        }

        public static KnowledgeConfig Load(string configPath)
        {
            if (!File.Exists(configPath))
                throw new KnowledgeException(PipeErrorCodes.Unsupported,
                    "Knowledge config not found at " + configPath + ". Create it with content like " + Example);
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(configPath));
                if (doc.RootElement.ValueKind != JsonValueKind.Object ||
                    !doc.RootElement.TryGetProperty("folders", out var arr) || arr.ValueKind != JsonValueKind.Array)
                    throw new KnowledgeException(PipeErrorCodes.Unsupported,
                        "Knowledge config " + configPath + " must be a JSON object with a \"folders\" array, e.g. " + Example);
                var folders = new List<string>();
                foreach (var e in arr.EnumerateArray())
                {
                    if (e.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(e.GetString()))
                        throw new KnowledgeException(PipeErrorCodes.Unsupported,
                            "Knowledge config " + configPath + ": every entry in \"folders\" must be a non-empty string.");
                    var entry = e.GetString();
                    if (!Path.IsPathFullyQualified(entry))
                        throw new KnowledgeException(PipeErrorCodes.Unsupported,
                            "Knowledge config " + configPath + ": folder \"" + entry + "\" is not an absolute path. Folders must be absolute paths, e.g. " + Example);
                    folders.Add(entry);
                }
                return new KnowledgeConfig(folders);
            }
            catch (JsonException ex)
            {
                throw new KnowledgeException(PipeErrorCodes.Unsupported,
                    "Knowledge config " + configPath + " is not valid JSON: " + ex.Message);
            }
            catch (IOException ex)
            {
                throw new KnowledgeException(PipeErrorCodes.Unsupported,
                    "Knowledge config " + configPath + " could not be read: " + ex.Message);
            }
        }
    }
}

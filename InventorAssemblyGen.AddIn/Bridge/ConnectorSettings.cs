#nullable enable
using System;
using System.IO;
using System.Text.Json;

namespace InventorAssemblyGen.AddIn.Bridge
{
    /// <summary>
    /// Per-user connector settings in <c>%LOCALAPPDATA%\InventorAssemblyGen\connector-settings.json</c>, e.g.
    /// <c>{ "autoApprove": true }</c>. Read on every call, so a change applies without restarting Inventor.
    /// A missing file, unreadable JSON or anything other than <c>true</c> means the default: autoApprove off.
    /// </summary>
    internal static class ConnectorSettings
    {
        public static string FilePath { get; set; } = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "InventorAssemblyGen", "connector-settings.json");

        /// <summary>
        /// True when the user turned on auto-approve: write/export tools skip the approval dialog (still audited) and
        /// run with Inventor's SilentOperation on, so Inventor's own prompts take their default answer.
        /// </summary>
        public static bool AutoApprove()
        {
            try
            {
                if (!File.Exists(FilePath))
                    return false;
                var options = new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip };
                using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(FilePath), options);
                return doc.RootElement.ValueKind == JsonValueKind.Object
                    && doc.RootElement.TryGetProperty("autoApprove", out JsonElement value)
                    && value.ValueKind == JsonValueKind.True;
            }
            catch (Exception)
            {
                return false;
            }
        }
    }
}

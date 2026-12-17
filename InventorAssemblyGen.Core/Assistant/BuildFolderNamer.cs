using System.IO;
using InventorAssemblyGen.Core.Models;

namespace InventorAssemblyGen.Core.Assistant
{
    /// <summary>Picks a new, unused subfolder for a build so existing files are never overwritten.</summary>
    public static class BuildFolderNamer
    {
        private const int MaxAttempts = 999;

        public static string NextFreeFolder(string saveFolder, string planName)
        {
            if (string.IsNullOrWhiteSpace(saveFolder) || !Directory.Exists(saveFolder))
                throw new DirectoryNotFoundException("The save folder is not available: " + saveFolder);

            string stem = DesignPlanValidator.FileStem(planName) ?? "Design";
            string candidate = Path.Combine(saveFolder, stem);
            for (int index = 2; Directory.Exists(candidate) || File.Exists(candidate); index++)
            {
                if (index > MaxAttempts)
                    throw new IOException($"Could not find a free folder name for '{stem}' in {saveFolder}.");
                candidate = Path.Combine(saveFolder, $"{stem} ({index})");
            }
            return candidate;
        }
    }
}

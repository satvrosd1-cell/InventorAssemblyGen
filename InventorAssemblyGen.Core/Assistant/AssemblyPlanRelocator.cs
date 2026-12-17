using System;
using System.IO;
using InventorAssemblyGen.Core.Models;

namespace InventorAssemblyGen.Core.Assistant
{
    /// <summary>
    /// The simple planner writes absolute file paths under the folder it was given. The assistant plans into a
    /// provisional folder and moves the plan to the real build folder (named after the plan) before building.
    /// </summary>
    public static class AssemblyPlanRelocator
    {
        public static void Relocate(AssemblyPlan plan, string fromRoot, string toRoot)
        {
            ArgumentNullException.ThrowIfNull(plan);
            string from = Path.GetFullPath(fromRoot);
            string to = Path.GetFullPath(toRoot);

            foreach (PartDefinition part in plan.Parts)
                part.FilePath = Move(part.FilePath, from, to);
            foreach (SubAssemblyDefinition subAssembly in plan.SubAssemblies)
                subAssembly.FilePath = Move(subAssembly.FilePath, from, to);
            if (plan.TopAssembly != null)
                plan.TopAssembly.FilePath = Move(plan.TopAssembly.FilePath, from, to);
            plan.OutputDirectory = to;
        }

        private static string Move(string path, string from, string to)
        {
            if (string.IsNullOrWhiteSpace(path))
                return path;
            string relative = Path.GetRelativePath(from, Path.GetFullPath(path));
            if (relative.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(relative))
                throw new ArgumentException($"'{path}' is not inside the plan folder '{from}'.", nameof(path));
            return Path.Combine(to, relative);
        }
    }
}

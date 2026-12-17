// Path allowlist of the modelling/export tools. Built-in folders from Contracts\CreatePaths plus
// folders the user adds in %LOCALAPPDATA%\InventorAssemblyGen\allowlist.json:
//   { "write": ["D:\\Work\\InventorOut"], "read": ["D:\\Library"] }
// No bridge tool can write that file. Entries that are not plain local folders (drive roots, the
// profile folder itself, UNC paths) are ignored.
#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using InventorAssemblyGen.Core.Mcp.Bridge;
using Inv = Inventor;

namespace InventorAssemblyGen.AddIn.Bridge
{
    internal static class CreatePolicy
    {
        // Not readonly only so the out-of-Inventor test host can point them at a scratch folder.
        // Nothing in the bridge protocol can change them.
        internal static string WriteRoot = CreatePaths.WriteRoot;
        internal static string ReadRoot = CreatePaths.ReadRoot;
        internal static string SettingsPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "InventorAssemblyGen", "allowlist.json");
        internal static Func<object, IModelBackend> BackendFactory = app => new InventorModelBackend((Inv.Application)app);

        public static IReadOnlyList<string> WriteRoots => Roots().Write;
        public static IReadOnlyList<string> ReadRoots => Roots().Read;

        private static (List<string> Write, List<string> Read) Roots()
        {
            var write = new List<string> { Clean(WriteRoot) };
            var read = new List<string>();
            try
            {
                Directory.CreateDirectory(Clean(WriteRoot)); // so a new document can be created there right away
            }
            catch (Exception ex)
            {
                Trace.TraceWarning($"[InventorAssemblyGen] Cannot create {WriteRoot}: {ex.Message}");
            }
            try
            {
                if (File.Exists(SettingsPath) && JsonNode.Parse(File.ReadAllText(SettingsPath)) is JsonObject settings)
                {
                    write.AddRange(Entries(settings, "write"));
                    read.AddRange(Entries(settings, "read"));
                }
            }
            catch (Exception ex)
            {
                Trace.TraceWarning($"[InventorAssemblyGen] Ignoring {SettingsPath}: {ex.Message}");
            }
            read.Add(Clean(ReadRoot));
            read.InsertRange(0, write); // every write folder is readable too
            return (write.Distinct(StringComparer.OrdinalIgnoreCase).ToList(), read.Distinct(StringComparer.OrdinalIgnoreCase).ToList());
        }

        private static IEnumerable<string> Entries(JsonObject settings, string key)
        {
            if (settings[key] is not JsonArray arr)
                yield break;
            string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile).TrimEnd('\\');
            foreach (JsonNode? n in arr)
            {
                string? p = (n as JsonValue)?.TryGetValue(out string? s) == true ? s : null;
                if (string.IsNullOrWhiteSpace(p) || !Path.IsPathFullyQualified(p) || p.StartsWith(@"\\", StringComparison.Ordinal))
                    continue;
                string full = Clean(p);
                if (full.Length <= 3 || string.Equals(full, profile, StringComparison.OrdinalIgnoreCase))
                    continue; // never a whole drive or the whole profile
                yield return full;
            }
        }

        private static string Clean(string root) => Path.GetFullPath(root).TrimEnd('\\');

        public static string Writable(string path, string argument, params string[] extensions)
        {
            string full = Normalize(path, argument, extensions);
            string root = WriteRoots.FirstOrDefault(r => IsUnder(full, r))
                ?? throw new ToolException($"'{argument}' must be in an allowlisted write folder ({string.Join("; ", WriteRoots)}), got '{full}'.", BridgeErrorCodes.PathNotAllowed);
            RequireNoLinks(full, root, argument);
            return full;
        }

        public static string Readable(string path, string argument, params string[] extensions)
        {
            string full = Normalize(path, argument, extensions);
            string root = ReadRoots.FirstOrDefault(r => IsUnder(full, r))
                ?? throw new ToolException($"'{argument}' must be in an allowlisted folder ({string.Join("; ", ReadRoots)}), got '{full}'.", BridgeErrorCodes.PathNotAllowed);
            RequireNoLinks(full, root, argument);
            return full;
        }

        public static bool IsWritable(string full) => WriteRoots.Any(r => IsUnder(full, r));

        public static bool IsUnder(string full, string root) =>
            full.StartsWith(Clean(root) + "\\", StringComparison.OrdinalIgnoreCase);

        private static string Normalize(string path, string argument, string[] extensions)
        {
            if (path.IndexOfAny(Path.GetInvalidPathChars()) >= 0 || path.IndexOfAny(new[] { '*', '?', '"', '<', '>', '|' }) >= 0)
                throw new ToolException($"'{argument}' contains characters that are not allowed in a path.", BridgeErrorCodes.PathNotAllowed);
            if (path.StartsWith(@"\\", StringComparison.Ordinal) || path.StartsWith("//", StringComparison.Ordinal))
                throw new ToolException($"'{argument}' must be a local path, not a UNC or device path.", BridgeErrorCodes.PathNotAllowed);
            if (!Path.IsPathFullyQualified(path))
                throw new ToolException($"'{argument}' must be a full path.", BridgeErrorCodes.PathNotAllowed);

            string full = Path.GetFullPath(path);
            if (full.IndexOf(':', 2) >= 0)
                throw new ToolException($"'{argument}' must not name an alternate data stream.", BridgeErrorCodes.PathNotAllowed);
            string ext = Path.GetExtension(full).ToLowerInvariant();
            if (extensions.Length > 0 && !extensions.Contains(ext))
                throw new ToolException($"'{argument}' must end with {string.Join(" or ", extensions)} (got '{Path.GetFileName(full)}').", BridgeErrorCodes.PathNotAllowed);
            if (Path.GetFileNameWithoutExtension(full).Trim().Length == 0)
                throw new ToolException($"'{argument}' has no file name.", BridgeErrorCodes.PathNotAllowed);
            return full;
        }

        /// <summary>No existing element between the root and the file may be a link (junction, symlink).</summary>
        private static void RequireNoLinks(string full, string root, string argument)
        {
            string rootFull = Clean(root);
            string? current = full;
            while (current is not null && current.Length >= rootFull.Length)
            {
                if (File.Exists(current) || Directory.Exists(current))
                {
                    if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                        throw new ToolException($"'{argument}' passes through a link ('{current}'); links are not allowed.", BridgeErrorCodes.PathNotAllowed);
                }
                if (string.Equals(current, rootFull, StringComparison.OrdinalIgnoreCase))
                    break;
                current = Path.GetDirectoryName(current);
            }
        }
    }
}

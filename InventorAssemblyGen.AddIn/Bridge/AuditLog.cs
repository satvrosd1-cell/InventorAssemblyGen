#nullable enable
using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json.Nodes;

namespace InventorAssemblyGen.AddIn.Bridge
{
    /// <summary>
    /// Append-only audit trail of write requests: %LOCALAPPDATA%\InventorAssemblyGen\audit\yyyy-MM-dd.jsonl,
    /// one JSON object per line. Files are only ever opened with FileMode.Append; nothing here
    /// truncates, rewrites or deletes them.
    /// </summary>
    internal static class AuditLog
    {
        private static readonly object Gate = new object();
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);

        public static string Folder { get; } = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "InventorAssemblyGen",
            "audit");

        public static string CurrentFile =>
            Path.Combine(Folder, DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + ".jsonl");

        /// <summary>Appends one entry. Throws when the log cannot be written; callers refuse the write then.</summary>
        public static string Append(string eventName, CallContext context, string tool, string? document, JsonObject arguments, JsonNode? detail)
        {
            var entry = new JsonObject
            {
                ["ts"] = DateTimeOffset.Now.ToString("o", CultureInfo.InvariantCulture),
                ["event"] = eventName,
                ["client"] = context.Client,
                ["requestId"] = context.RequestId,
                ["tool"] = tool,
                ["document"] = document,
                ["arguments"] = arguments.DeepClone(),
                ["detail"] = detail?.DeepClone(),
                ["user"] = Environment.UserName,
                ["pid"] = Environment.ProcessId
            };

            string path = CurrentFile;
            byte[] bytes = Utf8.GetBytes(entry.ToJsonString() + "\n");
            lock (Gate)
            {
                Directory.CreateDirectory(Folder);
                using (var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read))
                {
                    stream.Write(bytes, 0, bytes.Length);
                    stream.Flush(true);
                }
            }
            return path;
        }

        /// <summary>Best effort, for events after the change (or refusal) has already happened.</summary>
        public static void TryAppend(string eventName, CallContext context, string tool, string? document, JsonObject arguments, JsonNode? detail)
        {
            try
            {
                Append(eventName, context, tool, document, arguments, detail);
            }
            catch (Exception ex)
            {
                Trace.TraceError($"[InventorAssemblyGen] Audit log write failed ({eventName}, {tool}): {ex.Message}");
            }
        }
    }
}

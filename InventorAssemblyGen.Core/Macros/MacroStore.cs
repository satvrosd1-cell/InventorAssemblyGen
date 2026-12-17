using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Security.Cryptography;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using InventorAssemblyGen.Core.Mcp;

namespace InventorAssemblyGen.Core.Macros
{
    public sealed class MacroStoreException : Exception
    {
        public string Code { get; }
        public MacroStoreException(string code, string message) : base(message) { Code = code; }
    }

    public sealed class MacroListing
    {
        public List<MacroDefinition> Macros { get; } = new List<MacroDefinition>();
        public List<(string File, string Reason)> Invalid { get; } = new List<(string File, string Reason)>();
    }

    /// <summary>File-based macro library: one <c>&lt;name&gt;.json</c> per macro, atomic writes, deletes go to <c>.trash</c>.</summary>
    public sealed class MacroStore
    {
        private static readonly Regex NameRegex = new Regex(@"^[a-z0-9][a-z0-9-]{0,63}\z", RegexOptions.CultureInvariant);
        private const int MaxAttempts = 5;
        private const int RetryDelayMs = 50;

        private static readonly JsonSerializerOptions Options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            WriteIndented = true,
        };

        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);

        private readonly string _dir;
        private readonly object _writeLock = new object();

        private readonly string _mutexName;

        public MacroStore(string macrosDirectory)
        {
            _dir = macrosDirectory;
            // Claude Desktop and Claude Code can each run a Cli process on the same macros directory.
            string key = Path.GetFullPath(macrosDirectory).ToLowerInvariant();
            string hex = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
            _mutexName = @"Local\InventorAssemblyGen.Macros." + hex.Substring(0, 16);
        }

        private sealed class ProcessGuard : IDisposable
        {
            private readonly Mutex _mutex;
            public ProcessGuard(Mutex mutex) { _mutex = mutex; }
            public void Dispose() { try { _mutex.ReleaseMutex(); } finally { _mutex.Dispose(); } }
        }

        /// <summary>Serialises read-modify-write across processes; call inside the in-process lock (same thread).</summary>
        private ProcessGuard AcquireProcessGuard()
        {
            var mutex = new Mutex(false, _mutexName);
            try
            {
                try
                {
                    if (!mutex.WaitOne(TimeSpan.FromSeconds(30)))
                        throw new MacroStoreException(PipeErrorCodes.Unsupported, "The macro library is locked by another process; try again.");
                }
                catch (AbandonedMutexException) { /* previous owner died: we now hold it */ }
                return new ProcessGuard(mutex);
            }
            catch
            {
                mutex.Dispose();
                throw;
            }
        }

        public static bool IsValidName(string name) => name != null && NameRegex.IsMatch(name);

        private string PathOf(string name) => Path.Combine(_dir, name + ".json");
        private string TrashDir => Path.Combine(_dir, ".trash");

        private static void RequireValidName(string name)
        {
            if (!IsValidName(name))
                throw new MacroStoreException(PipeErrorCodes.InvalidArgs,
                    $"Invalid macro name '{name}'. Use lowercase letters, digits and '-' (1-64 chars, starting with a letter or digit).");
        }

        public MacroListing List(string tag = null)
        {
            var listing = new MacroListing();
            if (!Directory.Exists(_dir)) return listing;

            foreach (string file in Directory.EnumerateFiles(_dir).OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
            {
                string fileName = Path.GetFileName(file);
                if (!fileName.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) continue; // ignores *.tmp
                string stem = Path.GetFileNameWithoutExtension(fileName);
                try
                {
                    if (!IsValidName(stem))
                    {
                        listing.Invalid.Add((fileName, $"File name '{stem}' is not a valid macro name."));
                        continue;
                    }
                    MacroDefinition macro = ReadFile(file);
                    if (tag != null && !macro.Tags.Any(t => string.Equals(t, tag, StringComparison.OrdinalIgnoreCase)))
                        continue;
                    macro.Script = null;
                    listing.Macros.Add(macro);
                }
                catch (MacroStoreException ex)
                {
                    listing.Invalid.Add((fileName, ex.Message));
                }
                catch (IOException ex)
                {
                    listing.Invalid.Add((fileName, ex.Message));
                }
                catch (UnauthorizedAccessException ex)
                {
                    listing.Invalid.Add((fileName, ex.Message));
                }
            }
            return listing;
        }

        public MacroDefinition Get(string name)
        {
            RequireValidName(name);
            string path = PathOf(name);
            if (!File.Exists(path))
                throw new MacroStoreException(PipeErrorCodes.InvalidArgs, $"Unknown macro '{name}'.");
            return ReadFile(path);
        }

        public MacroDefinition Save(MacroDefinition macro, bool overwrite)
        {
            if (macro == null) throw new ArgumentNullException(nameof(macro));
            RequireValidName(macro.Name);
            lock (_writeLock)
            using (AcquireProcessGuard())
            {
                string path = PathOf(macro.Name);
                DateTime now = DateTime.UtcNow;
                DateTime created = now;
                if (File.Exists(path))
                {
                    if (!overwrite)
                        throw new MacroStoreException(PipeErrorCodes.ConfirmationRequired,
                            $"A macro named {macro.Name} exists; ask the user before overwriting.");
                    try { created = ReadFile(path).CreatedUtc; }
                    catch (MacroStoreException) { /* corrupt file being replaced: start fresh */ }
                }
                macro.CreatedUtc = created;
                macro.UpdatedUtc = now;
                macro.Parameters ??= new List<MacroParameter>();
                macro.Tags ??= new List<string>();
                WriteAtomic(path, macro, overwrite);
                return macro;
            }
        }

        public string Delete(string name, bool userConfirmed)
        {
            RequireValidName(name);
            lock (_writeLock)
            using (AcquireProcessGuard())
            {
                string path = PathOf(name);
                if (!File.Exists(path))
                    throw new MacroStoreException(PipeErrorCodes.InvalidArgs, $"Unknown macro '{name}'.");
                if (!userConfirmed)
                    throw new MacroStoreException(PipeErrorCodes.ConfirmationRequired,
                        $"Deleting macro {name} needs the user's confirmation.");
                Directory.CreateDirectory(TrashDir);
                string trash = Path.Combine(TrashDir, $"{name}.{DateTime.UtcNow.Ticks}.json");
                File.Move(path, trash);
                return trash;
            }
        }

        public void RecordRun(string name, MacroLastRun run)
        {
            lock (_writeLock)
            using (AcquireProcessGuard())
            {
                MacroDefinition macro = Get(name);
                macro.LastRun = run;
                WriteAtomic(PathOf(name), macro, true);
            }
        }

        private MacroDefinition ReadFile(string path)
        {
            string text = null;
            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    text = File.ReadAllText(path, Encoding.UTF8);
                    break;
                }
                catch (Exception ex) when ((ex is IOException || ex is UnauthorizedAccessException) && attempt < MaxAttempts && File.Exists(path))
                {
                    Thread.Sleep(RetryDelayMs); // a concurrent writer is replacing the file
                }
            }

            try
            {
                MacroDefinition macro = JsonSerializer.Deserialize<MacroDefinition>(text, Options);
                if (macro == null) throw new JsonException("File is empty or null.");
                macro.Parameters ??= new List<MacroParameter>();
                macro.Tags ??= new List<string>();
                return macro;
            }
            catch (JsonException ex)
            {
                throw new MacroStoreException(PipeErrorCodes.Unsupported,
                    $"Macro file '{path}' is corrupt: {ex.Message}");
            }
        }

        private void WriteAtomic(string finalPath, MacroDefinition macro, bool overwrite)
        {
            Directory.CreateDirectory(_dir);
            string tmp = $"{finalPath}.{Guid.NewGuid():N}.tmp";
            try
            {
                File.WriteAllText(tmp, JsonSerializer.Serialize(macro, Options), Utf8NoBom);
                for (int attempt = 1; ; attempt++)
                {
                    try
                    {
                        File.Move(tmp, finalPath, overwrite);
                        return;
                    }
                    catch (IOException) when (!overwrite && File.Exists(finalPath))
                    {
                        // Atomic create-only publish lost a race (another process created it first).
                        throw new MacroStoreException(PipeErrorCodes.ConfirmationRequired,
                            $"A macro named {macro.Name} exists; ask the user before overwriting.");
                    }
                    catch (Exception ex) when ((ex is IOException || ex is UnauthorizedAccessException) && attempt < MaxAttempts)
                    {
                        Thread.Sleep(RetryDelayMs);
                    }
                }
            }
            finally
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { }
            }
        }
    }
}

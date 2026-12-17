using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using InventorAssemblyGen.Core.Mcp;

namespace InventorAssemblyGen.Core.Knowledge
{
    public sealed class KnowledgeFolderInfo
    {
        public string Path { get; set; }
        public bool Exists { get; set; }
        public int Files { get; set; }
        public Dictionary<string, int> ByType { get; set; } = new Dictionary<string, int>();
        public int Ignored { get; set; }
    }

    public sealed class KnowledgeUnreadable
    {
        public string Path { get; set; }
        public string Reason { get; set; }
    }

    public sealed class KnowledgeListing
    {
        public List<KnowledgeFolderInfo> Folders { get; } = new List<KnowledgeFolderInfo>();
        public List<KnowledgeUnreadable> Unreadable { get; } = new List<KnowledgeUnreadable>();
    }

    public sealed class KnowledgeHit
    {
        public string Path { get; set; }
        public string Location { get; set; }
        public string Snippet { get; set; }
    }

    public sealed class KnowledgeChunk
    {
        public string Path { get; set; }
        public int Offset { get; set; }
        public int Length { get; set; }
        public int TotalLength { get; set; }
        public int? NextOffset { get; set; }
        public string Text { get; set; }
    }

    internal interface IDocumentTextExtractor
    {
        IReadOnlyList<(string Location, string Text)> Extract(string path);

        /// <summary>Joins extracted chunks back into the text returned by Read.</summary>
        string Join(IReadOnlyList<(string Location, string Text)> chunks) =>
            string.Concat(chunks.Select(c => c.Text));
    }

    internal sealed class TextFileExtractor : IDocumentTextExtractor
    {
        public const int WindowLines = 40;

        public IReadOnlyList<(string Location, string Text)> Extract(string path)
        {
            // UTF-8 with or without BOM; invalid bytes become U+FFFD.
            var text = File.ReadAllText(path, new UTF8Encoding(false));
            var chunks = new List<(string, string)>();
            var sb = new StringBuilder();
            int start = 1, line = 0, i = 0;
            while (i < text.Length)
            {
                int nl = text.IndexOf('\n', i);
                int end = nl < 0 ? text.Length : nl + 1;
                sb.Append(text, i, end - i);
                line++;
                i = end;
                if (line - start + 1 == WindowLines)
                {
                    chunks.Add(("lines " + start + "-" + line, sb.ToString()));
                    sb.Clear();
                    start = line + 1;
                }
            }
            if (sb.Length > 0) chunks.Add(("lines " + start + "-" + line, sb.ToString()));
            return chunks;
        }
    }

    public sealed class KnowledgeIndex
    {
        public const long MaxIndexedBytes = 20L * 1024 * 1024;
        public const int MaxReadChars = 100000;
        public const int MaxSearchLimit = 100;
        private const int SnippetChars = 300;
        private const string OutsideMessage = "Path is outside the configured knowledge folders";

        private static readonly string[] SupportedExtensions = { ".md", ".txt", ".csv", ".pdf" };

        private static readonly Dictionary<string, IDocumentTextExtractor> Extractors =
            new Dictionary<string, IDocumentTextExtractor>(StringComparer.OrdinalIgnoreCase)
            {
                [".md"] = new TextFileExtractor(),
                [".txt"] = new TextFileExtractor(),
                [".csv"] = new TextFileExtractor(),
                [".pdf"] = new PdfTextExtractor(),
            };

        private sealed class Entry
        {
            public DateTime LastWrite;
            public long Length;
            public string Failure; // too_large | no_text | unreadable: ...
            public IReadOnlyList<(string Location, string Text)> Chunks;
        }

        private readonly Func<KnowledgeConfig> _loadConfig;
        private readonly ConcurrentDictionary<string, Entry> _cache =
            new ConcurrentDictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);

        public KnowledgeIndex(Func<KnowledgeConfig> loadConfig)
        {
            _loadConfig = loadConfig;
        }

        internal enum WalkDecision { Recurse, SkipLink }

        private const FileAttributes RecallOnDataAccess = (FileAttributes)0x400000;
        private const FileAttributes RecallOnOpen = (FileAttributes)0x40000;
        private const int MaxDepth = 64;
        internal const string OnlineOnlyReason =
            "online_only: not downloaded; set the folder to \"Always keep on this device\" in OneDrive to index it";
        private const string OnlineOnlyReadMessage =
            "File is online-only (cloud placeholder) and was not downloaded; set it to \"Always keep on this device\" in OneDrive to read it.";

        /// <summary>
        /// Case- and accent-insensitive folding: canonical decomposition, combining marks dropped, invariant upper case
        /// (final sigma folds to the same letter as sigma). Letters with no canonical decomposition (Ø, Đ) stay distinct from
        /// their base letter. map, when given, receives for every folded char the index of its source char in s.
        /// (CompareInfo.IgnoreNonSpace is not used: on Windows it also folds Ø to O.)
        /// </summary>
        private static string Fold(string s, List<int> map)
        {
            var sb = new StringBuilder(s.Length);
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (c < 0x80) { sb.Append(char.ToUpperInvariant(c)); map?.Add(i); continue; }
                if (char.IsSurrogate(c)) { sb.Append(c); map?.Add(i); continue; }
                string decomposed;
                try { decomposed = c.ToString().Normalize(NormalizationForm.FormD); }
                catch (ArgumentException) { sb.Append(c); map?.Add(i); continue; } // noncharacters (U+FFFE/U+FFFF): keep as-is
                foreach (var d in decomposed)
                {
                    if (System.Globalization.CharUnicodeInfo.GetUnicodeCategory(d) == System.Globalization.UnicodeCategory.NonSpacingMark) continue;
                    sb.Append(char.ToUpperInvariant(d));
                    map?.Add(i);
                }
            }
            return sb.ToString();
        }

        /// <summary>A directory is followed unless it is a reparse point that has a link target (junction, symlink, mount point).
        /// Cloud-provider directories (OneDrive) are reparse points without a link target: they are ordinary directories.</summary>
        internal static WalkDecision ClassifyDirectory(FileAttributes attrs, bool hasLinkTarget) =>
            (attrs & FileAttributes.ReparsePoint) != 0 && hasLinkTarget ? WalkDecision.SkipLink : WalkDecision.Recurse;

        /// <summary>Cloud placeholder whose content is not on disk; opening it would make the provider download it.</summary>
        internal static bool IsOnlineOnly(FileAttributes attrs) => (attrs & (RecallOnDataAccess | RecallOnOpen)) != 0;

        /// <summary>True when the file is online-only. When the attributes cannot be read the file is treated as not openable
        /// (fail closed): failure receives "inaccessible: ..." and the caller must not open it.</summary>
        private static bool IsOnlineOnlyFile(string path, out string failure)
        {
            failure = null;
            try { return IsOnlineOnly(File.GetAttributes(path)); }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                failure = "inaccessible: " + ex.Message;
                return false;
            }
        }

        private enum WalkKind { File, DirectoryLink, BadFileLink, OnlineOnly, Unreadable }

        private readonly struct WalkItem
        {
            public readonly string Path; public readonly WalkKind Kind; public readonly string Reason;
            public WalkItem(string path, WalkKind kind, string reason = null) { Path = path; Kind = kind; Reason = reason; }
        }

        /// <summary>
        /// Walks a root manually. Directory reparse points with a link target (junctions, symlinked dirs) are reported but never
        /// followed; cloud directories (reparse point, no link target) are walked like ordinary ones. Online-only files are reported
        /// without being opened. Other file reparse points are resolved through the containment check: contained ones are returned
        /// as normal files, the rest as BadFileLink with a reason. Directories or entries that cannot be accessed are reported as
        /// Unreadable. Nothing is dropped silently.
        /// </summary>
        private IEnumerable<WalkItem> Walk(string dir, int depth = 0)
        {
            List<string> entries = null;
            string failure = null;
            try { entries = Directory.EnumerateFileSystemEntries(dir).ToList(); }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { failure = "inaccessible: " + ex.Message; }
            if (failure != null) { yield return new WalkItem(dir, WalkKind.Unreadable, failure); yield break; }

            foreach (var entry in entries)
            {
                FileAttributes attrs = 0;
                string attrFailure = null;
                try { attrs = File.GetAttributes(entry); }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { attrFailure = "inaccessible: " + ex.Message; }
                if (attrFailure != null) { yield return new WalkItem(entry, WalkKind.Unreadable, attrFailure); continue; }
                bool reparse = (attrs & FileAttributes.ReparsePoint) != 0;
                if ((attrs & FileAttributes.Directory) != 0)
                {
                    bool hasTarget = false;
                    string linkFailure = null;
                    if (reparse)
                    {
                        try { hasTarget = new DirectoryInfo(entry).ResolveLinkTarget(false) != null; }
                        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { linkFailure = "inaccessible: " + ex.Message; }
                    }
                    if (linkFailure != null) { yield return new WalkItem(entry, WalkKind.Unreadable, linkFailure); continue; }
                    if (ClassifyDirectory(attrs, hasTarget) == WalkDecision.SkipLink) { yield return new WalkItem(entry, WalkKind.DirectoryLink); continue; }
                    if (depth + 1 > MaxDepth) { yield return new WalkItem(entry, WalkKind.Unreadable, "too_deep"); continue; }
                    foreach (var item in Walk(entry, depth + 1)) yield return item;
                    continue;
                }
                if (IsOnlineOnly(attrs) && IsSupported(entry)) { yield return new WalkItem(entry, WalkKind.OnlineOnly, OnlineOnlyReason); continue; }
                if (!reparse || !IsSupported(entry)) { yield return new WalkItem(entry, WalkKind.File); continue; }

                string reason = null;
                try { ContainedPath(entry); }
                catch (KnowledgeException ex)
                {
                    reason = "reparse_point: " + (ex.Message == OutsideMessage
                        ? "target outside the configured knowledge folders" : ex.Message);
                }
                yield return reason == null
                    ? new WalkItem(entry, WalkKind.File)
                    : new WalkItem(entry, WalkKind.BadFileLink, reason);
            }
        }

        private static bool IsSupported(string path) =>
            SupportedExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

        public KnowledgeListing List()
        {
            var listing = new KnowledgeListing();
            foreach (var folder in _loadConfig().Folders)
            {
                var info = new KnowledgeFolderInfo { Path = folder, Exists = Directory.Exists(folder) };
                listing.Folders.Add(info);
                if (!info.Exists) continue;
                foreach (var item in Walk(folder))
                {
                    var file = item.Path;
                    if (item.Kind == WalkKind.DirectoryLink) { info.Ignored++; continue; }
                    if (item.Kind == WalkKind.Unreadable)
                    {
                        listing.Unreadable.Add(new KnowledgeUnreadable { Path = file, Reason = item.Reason });
                        continue;
                    }
                    if (!IsSupported(file)) { info.Ignored++; continue; }
                    if (item.Kind == WalkKind.BadFileLink || item.Kind == WalkKind.OnlineOnly)
                    {
                        info.Files++;
                        var lext = Path.GetExtension(file).ToLowerInvariant();
                        info.ByType[lext] = info.ByType.TryGetValue(lext, out var ln) ? ln + 1 : 1;
                        listing.Unreadable.Add(new KnowledgeUnreadable { Path = file, Reason = item.Reason });
                        continue;
                    }
                    info.Files++;
                    var ext = Path.GetExtension(file).ToLowerInvariant();
                    info.ByType[ext] = info.ByType.TryGetValue(ext, out var n) ? n + 1 : 1;
                    var entry = Load(file);
                    if (entry?.Failure != null)
                        listing.Unreadable.Add(new KnowledgeUnreadable { Path = file, Reason = entry.Failure });
                }
            }
            return listing;
        }

        public IReadOnlyList<KnowledgeHit> Search(string query, int limit, string folder = null)
        {
            if (limit < 1 || limit > MaxSearchLimit)
                throw new KnowledgeException(PipeErrorCodes.InvalidArgs, "limit must be between 1 and " + MaxSearchLimit + ".");
            var terms = (query ?? "").Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
            if (terms.Length == 0)
                throw new KnowledgeException(PipeErrorCodes.InvalidArgs, "query must not be empty.");

            var roots = _loadConfig().Folders.ToList();
            if (!string.IsNullOrWhiteSpace(folder))
            {
                var wanted = TrimSeparators(Path.GetFullPath(folder));
                roots = roots.Where(r => string.Equals(TrimSeparators(r), wanted, StringComparison.OrdinalIgnoreCase)).ToList();
                if (roots.Count == 0)
                    throw new KnowledgeException(PipeErrorCodes.InvalidArgs, "Folder is not one of the configured knowledge folders: " + folder);
            }

            var scored = new List<(int Score, KnowledgeHit Hit)>();
            foreach (var root in roots)
            {
                if (!Directory.Exists(root)) continue;
                foreach (var item in Walk(root))
                {
                    if (item.Kind != WalkKind.File) continue;
                    var file = item.Path;
                    if (!IsSupported(file)) continue;
                    var entry = Load(file);
                    if (entry?.Chunks == null) continue;
                    foreach (var (location, text) in entry.Chunks)
                    {
                        int score = 0; int first = int.MaxValue; bool all = true;
                        var mapList = new List<int>(text.Length);
                        var folded = Fold(text, mapList);
                        var map = mapList;
                        foreach (var t in terms)
                        {
                            var ft = Fold(t, null);
                            int idx = ft.Length == 0 ? -1 : folded.IndexOf(ft, StringComparison.Ordinal);
                            if (idx < 0) { all = false; break; }
                            first = Math.Min(first, map[idx]);
                            for (; idx >= 0; idx = folded.IndexOf(ft, idx + ft.Length, StringComparison.Ordinal)) score++;
                        }
                        if (!all) continue;
                        scored.Add((score, new KnowledgeHit { Path = file, Location = location, Snippet = Snippet(text, first) }));
                    }
                }
            }
            return scored
                .OrderByDescending(s => s.Score)
                .ThenBy(s => s.Hit.Path, StringComparer.OrdinalIgnoreCase)
                .ThenBy(s => s.Hit.Location.Length)
                .ThenBy(s => s.Hit.Location, StringComparer.Ordinal)
                .Take(limit)
                .Select(s => s.Hit)
                .ToList();
        }

        public KnowledgeChunk Read(string path, int offset, int maxChars)
        {
            if (maxChars < 1 || maxChars > MaxReadChars)
                throw new KnowledgeException(PipeErrorCodes.InvalidArgs, "maxChars must be between 1 and " + MaxReadChars + ".");
            if (offset < 0)
                throw new KnowledgeException(PipeErrorCodes.InvalidArgs, "offset must not be negative.");
            if (string.IsNullOrWhiteSpace(path))
                throw new KnowledgeException(PipeErrorCodes.InvalidArgs, "path is required.");

            var full = ContainedPath(path);
            if (!File.Exists(full))
                throw new KnowledgeException(PipeErrorCodes.InvalidArgs, "File not found: " + path);
            var ext = Path.GetExtension(full).ToLowerInvariant();
            if (!IsSupported(full) || !Extractors.ContainsKey(ext))
                throw new KnowledgeException(PipeErrorCodes.Unsupported, "Unsupported file type: " + ext);
            if (IsOnlineOnlyFile(full, out var attrFailure))
                throw new KnowledgeException(PipeErrorCodes.Unsupported, OnlineOnlyReadMessage);
            if (attrFailure != null)
                throw new KnowledgeException(PipeErrorCodes.Unsupported, "File could not be read (" + attrFailure + ").");

            var entry = Load(full);
            if (entry == null)
                throw new KnowledgeException(PipeErrorCodes.InvalidArgs, "File not found: " + path);
            if (entry.Failure != null)
            {
                if (entry.Failure == "too_large")
                    throw new KnowledgeException(PipeErrorCodes.Unsupported, "File is larger than 20 MB and is not indexed.");
                if (entry.Failure == "no_text")
                    throw new KnowledgeException(PipeErrorCodes.Unsupported, ext == ".pdf"
                        ? "PDF has no extractable text (probably scanned); OCR is not supported."
                        : "File has no text.");
                throw new KnowledgeException(PipeErrorCodes.Unsupported, "File could not be read (" + entry.Failure + ").");
            }

            var text = Extractors[ext].Join(entry.Chunks);
            if (offset > text.Length)
                throw new KnowledgeException(PipeErrorCodes.InvalidArgs, "offset is beyond the end of the document (length " + text.Length + ").");
            int len = Math.Min(maxChars, text.Length - offset);
            int next = offset + len;
            return new KnowledgeChunk
            {
                Path = full,
                Offset = offset,
                Length = len,
                TotalLength = text.Length,
                NextOffset = next < text.Length ? next : (int?)null,
                Text = text.Substring(offset, len),
            };
        }

        // ---- internals ----

        private Entry Load(string file)
        {
            var ext = Path.GetExtension(file).ToLowerInvariant();
            if (!Extractors.TryGetValue(ext, out var extractor)) return null;
            // never open an online-only file (that would download it); if its attributes can't be read, don't open it either
            if (IsOnlineOnlyFile(file, out var attrFailure)) return new Entry { Failure = OnlineOnlyReason };
            if (attrFailure != null) return new Entry { Failure = attrFailure };
            FileInfo fi;
            try { fi = new FileInfo(file); if (!fi.Exists) return null; }
            catch (Exception ex) { return new Entry { Failure = "unreadable: " + ex.Message }; }

            if (_cache.TryGetValue(file, out var cached) && cached.LastWrite == fi.LastWriteTimeUtc && cached.Length == fi.Length)
                return cached;

            var entry = new Entry { LastWrite = fi.LastWriteTimeUtc, Length = fi.Length };
            if (fi.Length > MaxIndexedBytes) entry.Failure = "too_large";
            else
            {
                try
                {
                    var chunks = extractor.Extract(file);
                    if (chunks.All(c => string.IsNullOrWhiteSpace(c.Text))) entry.Failure = "no_text";
                    else entry.Chunks = chunks;
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    // Possibly transient (file locked, sharing violation): report but never cache.
                    return new Entry { LastWrite = entry.LastWrite, Length = entry.Length, Failure = "unreadable: " + ex.Message };
                }
                catch (Exception ex)
                {
                    entry.Failure = "unreadable: " + ex.Message;
                }
            }
            _cache[file] = entry;
            return entry;
        }

        private string ContainedPath(string path)
        {
            try
            {
                var full = Path.GetFullPath(path);
                var cur = full;
                for (int depth = 0; depth < 16; depth++)
                {
                    var root = FindRoot(cur);
                    if (root == null) throw new KnowledgeException(PipeErrorCodes.InvalidArgs, OutsideMessage);
                    var next = ResolveFirstReparsePoint(cur, root);
                    if (next == null) return full;
                    cur = next; // re-check the resolved path from scratch (it may cross further links)
                }
                throw new KnowledgeException(PipeErrorCodes.InvalidArgs, OutsideMessage);
            }
            catch (KnowledgeException) { throw; }
            catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException)
            {
                throw new KnowledgeException(PipeErrorCodes.InvalidArgs, "Invalid path: " + ex.Message);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                throw new KnowledgeException(PipeErrorCodes.Unsupported, "Path could not be accessed: " + ex.Message);
            }
        }

        private string FindRoot(string full)
        {
            foreach (var rootRaw in _loadConfig().Folders)
            {
                var root = TrimSeparators(rootRaw) + Path.DirectorySeparatorChar;
                if (full.StartsWith(root, StringComparison.OrdinalIgnoreCase)) return root;
            }
            return null;
        }

        /// <summary>Resolves the shallowest reparse point between root and path; null when there is none.</summary>
        private static string ResolveFirstReparsePoint(string full, string root)
        {
            var parts = new List<string>();
            for (var c = full; c != null && c.Length >= root.Length; c = Path.GetDirectoryName(c)) parts.Add(c);
            parts.Reverse();
            foreach (var cur in parts)
            {
                FileAttributes attrs;
                try { attrs = File.GetAttributes(cur); }
                catch (FileNotFoundException) { return null; }
                catch (DirectoryNotFoundException) { return null; }
                if ((attrs & FileAttributes.ReparsePoint) == 0) continue;
                if (IsOnlineOnly(attrs)) continue; // cloud placeholder: not a link, and probing it must not hydrate it
                FileSystemInfo fsi = (attrs & FileAttributes.Directory) != 0 ? new DirectoryInfo(cur) : new FileInfo(cur);
                var target = fsi.ResolveLinkTarget(returnFinalTarget: true);
                if (target == null) continue; // not a symlink/junction (e.g. a cloud placeholder): the content is local-transparent
                var rest = full.Substring(cur.Length).TrimStart(Path.DirectorySeparatorChar);
                return rest.Length == 0 ? target.FullName : Path.GetFullPath(Path.Combine(target.FullName, rest));
            }
            return null;
        }

        private static string TrimSeparators(string p) =>
            p.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        private static string Snippet(string text, int pos)
        {
            int start = Math.Max(0, pos - SnippetChars / 3);
            int len = Math.Min(SnippetChars, text.Length - start);
            var s = text.Substring(start, len);
            var sb = new StringBuilder(s.Length);
            bool space = false;
            foreach (var ch in s)
            {
                if (char.IsWhiteSpace(ch)) { space = true; continue; }
                if (space && sb.Length > 0) sb.Append(' ');
                space = false;
                sb.Append(ch);
            }
            return sb.ToString();
        }
    }
}

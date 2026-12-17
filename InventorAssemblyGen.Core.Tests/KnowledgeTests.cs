using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using InventorAssemblyGen.Core.Knowledge;
using InventorAssemblyGen.Core.Mcp;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;

namespace InventorAssemblyGen.Core.Tests;

internal static class KnowledgeTests
{
    private sealed class SkipTestException : Exception
    {
        public SkipTestException(string reason) : base(reason) { }
    }

    public static int RunAll()
    {
        int failures = 0;
        var tests = new (string Name, Action Body)[]
        {
            (nameof(Knowledge_ListCountsByType), Knowledge_ListCountsByType),
            (nameof(Knowledge_SearchRequiresAllTermsInOneChunk), Knowledge_SearchRequiresAllTermsInOneChunk),
            (nameof(Knowledge_SearchOrdersByTermFrequencyThenPath), Knowledge_SearchOrdersByTermFrequencyThenPath),
            (nameof(Knowledge_SearchRespectsLimitAndFolder), Knowledge_SearchRespectsLimitAndFolder),
            (nameof(Knowledge_ReadChunksWithNextOffset), Knowledge_ReadChunksWithNextOffset),
            (nameof(Knowledge_ReadRejectsMaxCharsAbove100000), Knowledge_ReadRejectsMaxCharsAbove100000),
            (nameof(Knowledge_RejectsParentTraversal), Knowledge_RejectsParentTraversal),
            (nameof(Knowledge_RejectsSymlinkOutsideRoot), Knowledge_RejectsSymlinkOutsideRoot),
            (nameof(Knowledge_RejectsJunctionOutsideRoot), Knowledge_RejectsJunctionOutsideRoot),
            (nameof(Knowledge_TransientLockIsNotSticky), Knowledge_TransientLockIsNotSticky),
            (nameof(Knowledge_NestedJunctionOutsideRootIsRejected), Knowledge_NestedJunctionOutsideRootIsRejected),
            (nameof(Knowledge_SiblingPrefixFolderIsOutside), Knowledge_SiblingPrefixFolderIsOutside),
            (nameof(Knowledge_ReadOfLockedFileIsKnowledgeException), Knowledge_ReadOfLockedFileIsKnowledgeException),
            (nameof(Knowledge_TooLargeFileListedNotIndexed), Knowledge_TooLargeFileListedNotIndexed),
            (nameof(Knowledge_MissingConfigIsUnsupportedWithExample), Knowledge_MissingConfigIsUnsupportedWithExample),
            (nameof(Knowledge_MalformedConfigIsUnsupported), Knowledge_MalformedConfigIsUnsupported),
            (nameof(Knowledge_SearchTreatsQueryLiterally), Knowledge_SearchTreatsQueryLiterally),
            (nameof(Knowledge_MissingFolderDoesNotBreakOthers), Knowledge_MissingFolderDoesNotBreakOthers),
            (nameof(Knowledge_ReadsUtf8WithAndWithoutBom), Knowledge_ReadsUtf8WithAndWithoutBom),
            (nameof(Knowledge_PdfSearchReportsPage), Knowledge_PdfSearchReportsPage),
            (nameof(Knowledge_PdfWithoutTextIsNoText), Knowledge_PdfWithoutTextIsNoText),
            (nameof(Knowledge_CorruptPdfIsUnreadable), Knowledge_CorruptPdfIsUnreadable),
            (nameof(Knowledge_PdfReadHasPageMarkers), Knowledge_PdfReadHasPageMarkers),
            (nameof(Knowledge_JunctionDirectoryIsNotFollowedAndCounted), Knowledge_JunctionDirectoryIsNotFollowedAndCounted),
            (nameof(Knowledge_FileSymlinkOutsideRootIsListedUnreadable), Knowledge_FileSymlinkOutsideRootIsListedUnreadable),
            (nameof(Knowledge_FileSymlinkInsideRootIsIndexed), Knowledge_FileSymlinkInsideRootIsIndexed),
            (nameof(Knowledge_RelativeFolderEntryIsRejected), Knowledge_RelativeFolderEntryIsRejected),
            (nameof(Knowledge_ClassifyDirectoryDecisions), Knowledge_ClassifyDirectoryDecisions),
            (nameof(Knowledge_IsOnlineOnlyFlags), Knowledge_IsOnlineOnlyFlags),
            (nameof(Knowledge_NestedFoldersAreWalked), Knowledge_NestedFoldersAreWalked),
            (nameof(Knowledge_TooDeepIsReported), Knowledge_TooDeepIsReported),
            (nameof(Knowledge_SearchIsAccentAndCaseInsensitive), Knowledge_SearchIsAccentAndCaseInsensitive),
            (nameof(Knowledge_InaccessibleSubfolderIsReported), Knowledge_InaccessibleSubfolderIsReported),
            (nameof(Knowledge_InaccessibleRootIsReported), Knowledge_InaccessibleRootIsReported),
            (nameof(Knowledge_SearchSurvivesNoncharacters), Knowledge_SearchSurvivesNoncharacters),
        };
        foreach (var (name, body) in tests)
        {
            try
            {
                var task = Task.Run(body);
                if (!task.Wait(TimeSpan.FromSeconds(60))) throw new TimeoutException("test timed out");
                Console.WriteLine($"PASS {name}");
            }
            catch (Exception ex)
            {
                var inner = ex is AggregateException a ? a.InnerException ?? ex : ex;
                if (inner is SkipTestException)
                {
                    Console.WriteLine($"SKIPPED {name}: {inner.Message}");
                    continue;
                }
                failures++;
                Console.Error.WriteLine($"FAIL {name}: {inner.Message}");
            }
        }
        return failures;
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static string TempDir()
    {
        var d = Path.Combine(Path.GetTempPath(), "kn-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(d);
        return d;
    }

    private static void Cleanup(params string[] dirs)
    {
        foreach (var d in dirs)
            try { Directory.Delete(d, true); } catch { }
    }

    private static KnowledgeIndex Index(params string[] folders) =>
        new KnowledgeIndex(() => new KnowledgeConfig(folders));

    private static string Lines(int count, Dictionary<int, string> special = null)
    {
        var sb = new StringBuilder();
        for (int i = 1; i <= count; i++)
            sb.Append(special != null && special.TryGetValue(i, out var s) ? s : "filler line " + i).Append('\n');
        return sb.ToString();
    }

    private static KnowledgeException Throws(Action a)
    {
        try { a(); }
        catch (KnowledgeException ex) { return ex; }
        throw new InvalidOperationException("expected KnowledgeException");
    }

    static void Knowledge_ListCountsByType()
    {
        var root = TempDir();
        try
        {
            File.WriteAllText(Path.Combine(root, "a.md"), "alpha");
            File.WriteAllText(Path.Combine(root, "b.txt"), "beta");
            File.WriteAllText(Path.Combine(root, "c.csv"), "x,y");
            File.WriteAllText(Path.Combine(root, "d.dwg"), "binary");
            var l = Index(root).List();
            Assert(l.Folders.Count == 1, "folders");
            var f = l.Folders[0];
            Assert(f.Exists && f.Files == 3 && f.Ignored == 1, $"files={f.Files} ignored={f.Ignored}");
            Assert(f.ByType[".md"] == 1 && f.ByType[".txt"] == 1 && f.ByType[".csv"] == 1, "bytype");
        }
        finally { Cleanup(root); }
    }

    static void Knowledge_SearchRequiresAllTermsInOneChunk()
    {
        var root = TempDir();
        try
        {
            File.WriteAllText(Path.Combine(root, "near.md"), Lines(60, new() { [5] = "torque spec", [30] = "bolt grade" }));
            File.WriteAllText(Path.Combine(root, "far.md"), Lines(80, new() { [5] = "washer spec", [60] = "nut grade" }));
            var hits = Index(root).Search("torque bolt", 20);
            Assert(hits.Count == 1 && hits[0].Location == "lines 1-40" && hits[0].Path.EndsWith("near.md"), "near: " + hits.Count);
            Assert(Index(root).Search("washer nut", 20).Count == 0, "far should not match");
        }
        finally { Cleanup(root); }
    }

    static void Knowledge_SearchOrdersByTermFrequencyThenPath()
    {
        var root = TempDir();
        try
        {
            File.WriteAllText(Path.Combine(root, "a.md"), "gear once");
            File.WriteAllText(Path.Combine(root, "c.md"), "gear gear gear");
            File.WriteAllText(Path.Combine(root, "b.md"), "gear gear gear");
            var hits = Index(root).Search("gear", 20);
            var names = string.Join(",", hits.Select(h => Path.GetFileName(h.Path)));
            Assert(names == "b.md,c.md,a.md", names);
        }
        finally { Cleanup(root); }
    }

    static void Knowledge_SearchRespectsLimitAndFolder()
    {
        var r1 = TempDir(); var r2 = TempDir();
        try
        {
            for (int i = 0; i < 5; i++) File.WriteAllText(Path.Combine(r1, $"f{i}.md"), "widget");
            File.WriteAllText(Path.Combine(r2, "z.md"), "widget");
            var idx = Index(r1, r2);
            Assert(idx.Search("widget", 3).Count == 3, "limit");
            var inR2 = idx.Search("widget", 20, r2);
            Assert(inR2.Count == 1 && inR2[0].Path.EndsWith("z.md"), "folder filter");
            Assert(idx.Search("widget", 20).Count == 6, "all");
            Assert(Throws(() => idx.Search("widget", 0)).Code == PipeErrorCodes.InvalidArgs, "limit 0");
            Assert(Throws(() => idx.Search("widget", 101)).Code == PipeErrorCodes.InvalidArgs, "limit 101");
        }
        finally { Cleanup(r1, r2); }
    }

    static void Knowledge_ReadChunksWithNextOffset()
    {
        var root = TempDir();
        try
        {
            var p = Path.Combine(root, "big.txt");
            File.WriteAllText(p, new string('x', 50000));
            var idx = Index(root);
            var c1 = idx.Read(p, 0, 20000);
            Assert(c1.Offset == 0 && c1.Length == 20000 && c1.TotalLength == 50000 && c1.NextOffset == 20000, "c1");
            var c2 = idx.Read(p, 20000, 20000);
            Assert(c2.Length == 20000 && c2.NextOffset == 40000, "c2");
            var c3 = idx.Read(p, 40000, 20000);
            Assert(c3.Length == 10000 && c3.NextOffset == null && c3.Text.Length == 10000, "c3");
        }
        finally { Cleanup(root); }
    }

    static void Knowledge_ReadRejectsMaxCharsAbove100000()
    {
        var root = TempDir();
        try
        {
            var p = Path.Combine(root, "a.txt");
            File.WriteAllText(p, "hello");
            var ex = Throws(() => Index(root).Read(p, 0, 100001));
            Assert(ex.Code == PipeErrorCodes.InvalidArgs, ex.Code);
            Assert(Index(root).Read(p, 0, 100000).Text == "hello", "100000 allowed");
        }
        finally { Cleanup(root); }
    }

    static void Knowledge_RejectsParentTraversal()
    {
        var root = TempDir(); var outside = TempDir();
        try
        {
            var secret = Path.Combine(outside, "secret.txt");
            File.WriteAllText(secret, "secret");
            var sneaky = Path.Combine(root, "..", Path.GetFileName(outside), "secret.txt");
            var ex = Throws(() => Index(root).Read(sneaky, 0, 100));
            Assert(ex.Code == PipeErrorCodes.InvalidArgs && ex.Message.Contains("Path is outside the configured knowledge folders"), ex.Code + ": " + ex.Message);
        }
        finally { Cleanup(root, outside); }
    }

    static void Knowledge_RejectsSymlinkOutsideRoot()
    {
        var root = TempDir(); var outside = TempDir();
        try
        {
            var target = Path.Combine(outside, "secret.txt");
            File.WriteAllText(target, "secret");
            var link = Path.Combine(root, "link.txt");
            try { File.CreateSymbolicLink(link, target); }
            catch (Exception ex) when (ex is UnauthorizedAccessException || ex is IOException)
            {
                throw new SkipTestException("cannot create symbolic link: " + ex.Message);
            }
            var e = Throws(() => Index(root).Read(link, 0, 100));
            Assert(e.Code == PipeErrorCodes.InvalidArgs && e.Message.Contains("Path is outside the configured knowledge folders"), e.Code + ": " + e.Message);
            Assert(Index(root).Search("secret", 20).Count == 0, "symlink must not be indexed");
        }
        finally { Cleanup(root, outside); }
    }

    static void Knowledge_RejectsJunctionOutsideRoot()
    {
        var root = TempDir(); var outside = TempDir();
        try
        {
            File.WriteAllText(Path.Combine(outside, "secret.txt"), "secret");
            var junction = Path.Combine(root, "jct");
            var psi = new System.Diagnostics.ProcessStartInfo("cmd.exe", "/c mklink /J \"" + junction + "\" \"" + outside + "\"")
            { CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            using (var pr = System.Diagnostics.Process.Start(psi)) { pr.WaitForExit(); }
            if (!Directory.Exists(junction)) throw new SkipTestException("cannot create directory junction");
            var e = Throws(() => Index(root).Read(Path.Combine(junction, "secret.txt"), 0, 100));
            Assert(e.Code == PipeErrorCodes.InvalidArgs && e.Message.Contains("outside"), e.Code + ": " + e.Message);
            Assert(Index(root).Search("secret", 20).Count == 0, "junction must not be indexed");
        }
        finally
        {
            try { Directory.Delete(Path.Combine(root, "jct")); } catch { }
            Cleanup(root, outside);
        }
    }

    private static void MakeJunction(string link, string target)
    {
        var psi = new System.Diagnostics.ProcessStartInfo("cmd.exe", "/c mklink /J \"" + link + "\" \"" + target + "\"")
        { CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        using (var pr = System.Diagnostics.Process.Start(psi)) { pr.WaitForExit(); }
        if (!Directory.Exists(link)) throw new SkipTestException("cannot create directory junction " + link);
    }

    static void Knowledge_TransientLockIsNotSticky()
    {
        var root = TempDir();
        try
        {
            var p = Path.Combine(root, "locked.txt");
            File.WriteAllText(p, "needle");
            var idx = Index(root);
            using (new FileStream(p, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                var l = idx.List();
                Assert(l.Unreadable.Count == 1 && l.Unreadable[0].Reason.StartsWith("unreadable: "), "locked reported");
                Assert(idx.Search("needle", 20).Count == 0, "locked not searchable");
            }
            Assert(idx.List().Unreadable.Count == 0, "no longer unreadable after release");
            Assert(idx.Search("needle", 20).Count == 1, "indexed after release");
        }
        finally { Cleanup(root); }
    }

    static void Knowledge_ReadOfLockedFileIsKnowledgeException()
    {
        var root = TempDir();
        try
        {
            var p = Path.Combine(root, "locked.txt");
            File.WriteAllText(p, "needle");
            using (new FileStream(p, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                var ex = Throws(() => Index(root).Read(p, 0, 100));
                Assert(ex.Code == PipeErrorCodes.Unsupported && ex.Message.Contains("unreadable"), ex.Code + ": " + ex.Message);
            }
            Assert(Index(root).Read(p, 0, 100).Text == "needle", "readable after release");
        }
        finally { Cleanup(root); }
    }

    static void Knowledge_NestedJunctionOutsideRootIsRejected()
    {
        var root = TempDir(); var outside = TempDir();
        try
        {
            // outside\sub\secret.txt; root\j1 -> outside; root\j2 -> root\j1\sub.
            // The final target of j2 textually lies under root but physically is outside.
            Directory.CreateDirectory(Path.Combine(outside, "sub"));
            File.WriteAllText(Path.Combine(outside, "sub", "secret.txt"), "secret");
            MakeJunction(Path.Combine(root, "j1"), outside);
            MakeJunction(Path.Combine(root, "j2"), Path.Combine(root, "j1", "sub"));
            var e = Throws(() => Index(root).Read(Path.Combine(root, "j2", "secret.txt"), 0, 100));
            Assert(e.Code == PipeErrorCodes.InvalidArgs && e.Message.Contains("Path is outside the configured knowledge folders"), e.Code + ": " + e.Message);
        }
        finally
        {
            foreach (var j in new[] { "j2", "j1" }) try { Directory.Delete(Path.Combine(root, j)); } catch { }
            Cleanup(root, outside);
        }
    }

    static void Knowledge_SiblingPrefixFolderIsOutside()
    {
        var baseDir = TempDir();
        try
        {
            var std = Path.Combine(baseDir, "Std"); var std2 = Path.Combine(baseDir, "Std2");
            Directory.CreateDirectory(std); Directory.CreateDirectory(std2);
            File.WriteAllText(Path.Combine(std2, "x.txt"), "x");
            var e = Throws(() => Index(std).Read(Path.Combine(std2, "x.txt"), 0, 100));
            Assert(e.Code == PipeErrorCodes.InvalidArgs && e.Message.Contains("outside"), e.Code + ": " + e.Message);
        }
        finally { Cleanup(baseDir); }
    }

    static void Knowledge_TooLargeFileListedNotIndexed()
    {
        var root = TempDir();
        try
        {
            var p = Path.Combine(root, "huge.txt");
            using (var fs = new FileStream(p, FileMode.Create)) fs.SetLength(20L * 1024 * 1024 + 1);
            var idx = Index(root);
            var l = idx.List();
            Assert(l.Folders[0].Files == 1, "counted");
            Assert(l.Unreadable.Count == 1 && l.Unreadable[0].Reason == "too_large" && l.Unreadable[0].Path == p, "unreadable");
            Assert(idx.Search("x", 20).Count == 0, "not searched");
            Assert(Throws(() => idx.Read(p, 0, 100)).Code == PipeErrorCodes.Unsupported, "read code");
        }
        finally { Cleanup(root); }
    }

    static void Knowledge_MissingConfigIsUnsupportedWithExample()
    {
        var cfg = Path.Combine(Path.GetTempPath(), "nope-" + Guid.NewGuid().ToString("N"), "knowledge.json");
        var ex = Throws(() => KnowledgeConfig.Load(cfg));
        Assert(ex.Code == PipeErrorCodes.Unsupported, ex.Code);
        Assert(ex.Message.Contains(cfg) && ex.Message.Contains("{\"folders\": [\"C:\\\\Standards\"]}"), ex.Message);
    }

    static void Knowledge_MalformedConfigIsUnsupported()
    {
        var root = TempDir();
        try
        {
            var cfg = Path.Combine(root, "knowledge.json");
            File.WriteAllText(cfg, "{ not json");
            Assert(Throws(() => KnowledgeConfig.Load(cfg)).Code == PipeErrorCodes.Unsupported, "malformed");
            File.WriteAllText(cfg, "{\"folders\": [\"" + root.Replace("\\", "\\\\") + "\"]}");
            var c = KnowledgeConfig.Load(cfg);
            Assert(c.Folders.Count == 1 && c.Folders[0] == Path.GetFullPath(root), "valid");
        }
        finally { Cleanup(root); }
    }

    static void Knowledge_RelativeFolderEntryIsRejected()
    {
        var root = TempDir();
        try
        {
            var cfg = Path.Combine(root, "knowledge.json");
            foreach (var bad in new[] { "Standards", "C:", "../x" })
            {
                File.WriteAllText(cfg, "{\"folders\": [\"" + bad + "\"]}");
                var e = Throws(() => KnowledgeConfig.Load(cfg));
                Assert(e.Code == PipeErrorCodes.Unsupported && e.Message.Contains(bad) && e.Message.Contains("absolute"), bad + ": " + e.Message);
            }
        }
        finally { Cleanup(root); }
    }

    static void Knowledge_JunctionDirectoryIsNotFollowedAndCounted()
    {
        var root = TempDir(); var outside = TempDir();
        try
        {
            File.WriteAllText(Path.Combine(outside, "secret.txt"), "secret");
            File.WriteAllText(Path.Combine(root, "a.md"), "alpha");
            MakeJunction(Path.Combine(root, "jct"), outside);
            var l = Index(root).List();
            Assert(l.Folders[0].Files == 1, "only a.md counted, got " + l.Folders[0].Files);
            Assert(l.Folders[0].Ignored == 1, "junction counted under ignored, got " + l.Folders[0].Ignored);
            Assert(Index(root).Search("secret", 20).Count == 0, "junction not followed");
        }
        finally
        {
            try { Directory.Delete(Path.Combine(root, "jct")); } catch { }
            Cleanup(root, outside);
        }
    }

    static void Knowledge_FileSymlinkOutsideRootIsListedUnreadable()
    {
        var root = TempDir(); var outside = TempDir();
        try
        {
            var target = Path.Combine(outside, "secret.txt");
            File.WriteAllText(target, "secret");
            var link = Path.Combine(root, "link.txt");
            try { File.CreateSymbolicLink(link, target); }
            catch (Exception ex) when (ex is UnauthorizedAccessException || ex is IOException)
            {
                throw new SkipTestException("cannot create symbolic link: " + ex.Message);
            }
            var l = Index(root).List();
            Assert(l.Unreadable.Count == 1 && l.Unreadable[0].Path == link, "link listed unreadable");
            Assert(l.Unreadable[0].Reason == "reparse_point: target outside the configured knowledge folders", l.Unreadable[0].Reason);
            Assert(l.Folders[0].Files == 1, "counted as a file");
        }
        finally { Cleanup(root, outside); }
    }

    static void Knowledge_FileSymlinkInsideRootIsIndexed()
    {
        var root = TempDir();
        try
        {
            var target = Path.Combine(root, "real.txt");
            File.WriteAllText(target, "needle");
            var link = Path.Combine(root, "link.txt");
            try { File.CreateSymbolicLink(link, target); }
            catch (Exception ex) when (ex is UnauthorizedAccessException || ex is IOException)
            {
                throw new SkipTestException("cannot create symbolic link: " + ex.Message);
            }
            var l = Index(root).List();
            Assert(l.Unreadable.Count == 0 && l.Folders[0].Files == 2, "both indexed, files=" + l.Folders[0].Files);
        }
        finally { Cleanup(root); }
    }

    static void Knowledge_SearchTreatsQueryLiterally()
    {
        var root = TempDir();
        try
        {
            File.WriteAllText(Path.Combine(root, "t.md"), "Thread M8x1.25 (fine)\nBore Ø20 [H7]\n");
            var idx = Index(root);
            Assert(idx.Search("M8x1.25 (fine)", 20).Count == 1, "paren query");
            Assert(idx.Search("[H7]", 20).Count == 1, "bracket query");
            Assert(idx.Search("M8x1x25", 20).Count == 0, "dot is not a wildcard");
        }
        finally { Cleanup(root); }
    }

    static void Knowledge_MissingFolderDoesNotBreakOthers()
    {
        var root = TempDir();
        var missing = Path.Combine(Path.GetTempPath(), "missing-" + Guid.NewGuid().ToString("N"));
        try
        {
            File.WriteAllText(Path.Combine(root, "a.md"), "needle");
            var idx = Index(missing, root);
            var l = idx.List();
            Assert(l.Folders.Count == 2 && !l.Folders[0].Exists && l.Folders[1].Exists && l.Folders[1].Files == 1, "list");
            Assert(idx.Search("needle", 20).Count == 1, "search");
        }
        finally { Cleanup(root); }
    }

    static void Knowledge_ReadsUtf8WithAndWithoutBom()
    {
        var root = TempDir();
        try
        {
            var text = "Ø20 ±0.01 °";
            var bom = Path.Combine(root, "bom.txt");
            var nobom = Path.Combine(root, "nobom.txt");
            File.WriteAllText(bom, text, new UTF8Encoding(true));
            File.WriteAllText(nobom, text, new UTF8Encoding(false));
            var idx = Index(root);
            Assert(idx.Search("±0.01", 20).Count == 2, "both found");
            var a = idx.Read(bom, 0, 100).Text; var b = idx.Read(nobom, 0, 100).Text;
            Assert(a == text && b == text, $"'{a}' vs '{b}'");
        }
        finally { Cleanup(root); }
    }

    private static void WritePdf(string path, params string[] pageTexts)
    {
        var b = new PdfDocumentBuilder();
        var font = b.AddStandard14Font(Standard14Font.Helvetica);
        foreach (var t in pageTexts)
        {
            var page = b.AddPage(595, 842);
            if (!string.IsNullOrEmpty(t)) page.AddText(t, 12, new PdfPoint(50, 700), font);
        }
        File.WriteAllBytes(path, b.Build());
    }

    static void Knowledge_PdfSearchReportsPage()
    {
        var root = TempDir();
        try
        {
            var p = Path.Combine(root, "spec.pdf");
            WritePdf(p, "intro text here", "torque 25 Nm for M8");
            var hits = Index(root).Search("torque 25 Nm", 20);
            Assert(hits.Count == 1 && hits[0].Location == "page 2" && hits[0].Path == p, "hits=" + hits.Count);
            Assert(Index(root).List().Folders[0].ByType[".pdf"] == 1, "bytype pdf");
        }
        finally { Cleanup(root); }
    }

    static void Knowledge_PdfWithoutTextIsNoText()
    {
        var root = TempDir();
        try
        {
            var p = Path.Combine(root, "scan.pdf");
            WritePdf(p, "");
            var idx = Index(root);
            var l = idx.List();
            Assert(l.Unreadable.Count == 1 && l.Unreadable[0].Reason == "no_text", "unreadable");
            var ex = Throws(() => idx.Read(p, 0, 100));
            Assert(ex.Code == PipeErrorCodes.Unsupported && ex.Message == "PDF has no extractable text (probably scanned); OCR is not supported.", ex.Code + ": " + ex.Message);
        }
        finally { Cleanup(root); }
    }

    static void Knowledge_CorruptPdfIsUnreadable()
    {
        var root = TempDir();
        try
        {
            File.WriteAllText(Path.Combine(root, "bad.pdf"), "%PDF-1.7 garbage");
            var l = Index(root).List();
            Assert(l.Unreadable.Count == 1 && l.Unreadable[0].Reason.StartsWith("unreadable: "), l.Unreadable.Count == 1 ? l.Unreadable[0].Reason : "none");
        }
        finally { Cleanup(root); }
    }

    static void Knowledge_PdfReadHasPageMarkers()
    {
        var root = TempDir();
        try
        {
            var p = Path.Combine(root, "m.pdf");
            WritePdf(p, "first page", "second page");
            var text = Index(root).Read(p, 0, 1000).Text;
            Assert(text.Contains("first page") && text.Contains("\n\f[page 2]\n") && text.Contains("second page"), text.Replace("\f", "<FF>"));
            Assert(text.IndexOf("first page") < text.IndexOf("[page 2]") && text.IndexOf("[page 2]") < text.IndexOf("second page"), "order");
        }
        finally { Cleanup(root); }
    }

    static void Knowledge_ClassifyDirectoryDecisions()
    {
        var d = FileAttributes.Directory;
        var rp = FileAttributes.Directory | FileAttributes.ReparsePoint;
        Assert(KnowledgeIndex.ClassifyDirectory(d, false) == KnowledgeIndex.WalkDecision.Recurse, "plain dir");
        Assert(KnowledgeIndex.ClassifyDirectory(rp, false) == KnowledgeIndex.WalkDecision.Recurse, "cloud dir (no link target) recurses");
        Assert(KnowledgeIndex.ClassifyDirectory(rp, true) == KnowledgeIndex.WalkDecision.SkipLink, "junction/symlink not followed");
    }

    static void Knowledge_IsOnlineOnlyFlags()
    {
        Assert(KnowledgeIndex.IsOnlineOnly((FileAttributes)0x401620), "placeholder 0x401620");
        Assert(KnowledgeIndex.IsOnlineOnly((FileAttributes)0x400000), "RecallOnDataAccess");
        Assert(KnowledgeIndex.IsOnlineOnly((FileAttributes)0x40000), "RecallOnOpen");
        Assert(!KnowledgeIndex.IsOnlineOnly(FileAttributes.Archive | FileAttributes.ReparsePoint), "hydrated reparse file");
        Assert(!KnowledgeIndex.IsOnlineOnly(FileAttributes.Normal), "normal");
    }

    static void Knowledge_NestedFoldersAreWalked()
    {
        var root = TempDir();
        try
        {
            var deep = Path.Combine(root, "a", "b");
            Directory.CreateDirectory(deep);
            File.WriteAllText(Path.Combine(deep, "n.md"), "nested needle");
            var idx = Index(root);
            Assert(idx.List().Folders[0].Files == 1, "nested counted");
            Assert(idx.Search("needle", 20).Count == 1, "nested searched");
        }
        finally { Cleanup(root); }
    }

    static void Knowledge_TooDeepIsReported()
    {
        var root = TempDir();
        try
        {
            var p = root;
            for (int i = 0; i < 70; i++) p = Path.Combine(p, "d");
            Directory.CreateDirectory(p);
            File.WriteAllText(Path.Combine(p, "x.md"), "deep");
            var l = Index(root).List();
            Assert(l.Unreadable.Any(u => u.Reason == "too_deep"), "too_deep reported: " + string.Join("|", l.Unreadable.Select(u => u.Reason)));
            Assert(l.Folders[0].Files == 0, "deep file not counted");
        }
        finally { Cleanup(root); }
    }

    static void Knowledge_SearchIsAccentAndCaseInsensitive()
    {
        var root = TempDir();
        try
        {
            File.WriteAllText(Path.Combine(root, "a.md"), "Η ΔΙΑΣΤΑΣΗ ΤΟΥ ΑΞΟΝΟΣ πρέπει να ελέγχεται.\n");
            File.WriteAllText(Path.Combine(root, "b.md"), "# Κανόνες σχεδίασης\n");
            File.WriteAllText(Path.Combine(root, "c.md"), "Bore Ø20 h6 and M8x1.25\n");
            var idx = Index(root);
            foreach (var q in new[] { "Διάσταση", "κανονες σχεδιασης", "διασταση αξονος", "ΚΑΝΟΝΕΣ" })
                Assert(idx.Search(q, 20).Count == 1, "should hit: " + q);
            Assert(idx.Search("Ø20", 20).Count == 1, "Ø20 hits");
            Assert(idx.Search("O20", 20).Count == 0, "O20 must not hit Ø20");
            Assert(idx.Search("M8x1x25", 20).Count == 0, "dot literal");
        }
        finally { Cleanup(root); }
    }

    static void Knowledge_SearchSurvivesNoncharacters()
    {
        var root = TempDir();
        try
        {
            File.WriteAllText(Path.Combine(root, "bad.md"), "before ￾ and ￿ after needle\n");
            File.WriteAllText(Path.Combine(root, "good.md"), "needle here\n");
            var idx = Index(root);
            Assert(idx.Search("needle", 20).Count == 2, "both files hit");
            Assert(idx.Search("￾ needle", 20).Count == 1, "query with U+FFFE");
            Assert(idx.Search("before￿", 20).Count == 0, "no throw, no hit");
        }
        finally { Cleanup(root); }
    }

    private static void WithDeniedList(string dir, Action body)
    {
        var info = new DirectoryInfo(dir);
        System.Security.AccessControl.FileSystemAccessRule rule;
        try
        {
            var user = System.Security.Principal.WindowsIdentity.GetCurrent().User;
            rule = new System.Security.AccessControl.FileSystemAccessRule(user,
                System.Security.AccessControl.FileSystemRights.ListDirectory,
                System.Security.AccessControl.AccessControlType.Deny);
            var sec = info.GetAccessControl();
            sec.AddAccessRule(rule);
            info.SetAccessControl(sec);
        }
        catch (Exception ex) { throw new SkipTestException("cannot set deny ACL: " + ex.Message); }
        try
        {
            bool blocked = false;
            try { Directory.EnumerateFileSystemEntries(dir).ToList(); } catch (UnauthorizedAccessException) { blocked = true; }
            if (!blocked) throw new SkipTestException("deny ACL did not block enumeration");
            body();
        }
        finally
        {
            try { var sec = info.GetAccessControl(); sec.RemoveAccessRule(rule); info.SetAccessControl(sec); } catch { }
        }
    }

    static void Knowledge_InaccessibleSubfolderIsReported()
    {
        var root = TempDir();
        try
        {
            var locked = Path.Combine(root, "locked");
            Directory.CreateDirectory(locked);
            File.WriteAllText(Path.Combine(root, "ok.md"), "fine");
            WithDeniedList(locked, () =>
            {
                var l = Index(root).List();
                Assert(l.Folders[0].Files == 1, "ok.md counted");
                Assert(l.Unreadable.Count == 1 && l.Unreadable[0].Path == locked && l.Unreadable[0].Reason.StartsWith("inaccessible: "),
                    string.Join("|", l.Unreadable.Select(u => u.Path + "=" + u.Reason)));
            });
        }
        finally { Cleanup(root); }
    }

    static void Knowledge_InaccessibleRootIsReported()
    {
        var root = TempDir();
        try
        {
            WithDeniedList(root, () =>
            {
                var l = Index(root).List();
                Assert(l.Unreadable.Count == 1 && l.Unreadable[0].Path == root && l.Unreadable[0].Reason.StartsWith("inaccessible: "),
                    string.Join("|", l.Unreadable.Select(u => u.Path + "=" + u.Reason)));
            });
        }
        finally { Cleanup(root); }
    }
}

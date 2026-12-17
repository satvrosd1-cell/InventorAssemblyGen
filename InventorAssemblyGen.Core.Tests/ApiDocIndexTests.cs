using System;
using System.Linq;
using InventorAssemblyGen.Core.Mcp;

namespace InventorAssemblyGen.Core.Tests;

internal static class ApiDocIndexTests
{
    public static int RunAll()
    {
        int failures = 0;
        var tests = new (string Name, Action Body)[]
        {
            (nameof(ApiDoc_FindsClassByName), ApiDoc_FindsClassByName),
            (nameof(ApiDoc_FindsMemberWithSignature), ApiDoc_FindsMemberWithSignature),
            (nameof(ApiDoc_RejectsInvalidRegex), ApiDoc_RejectsInvalidRegex),
            (nameof(ApiDoc_CapsResultsAndSetsNote), ApiDoc_CapsResultsAndSetsNote),
            (nameof(ApiDoc_BoundsMembersPerClass), ApiDoc_BoundsMembersPerClass),
            (nameof(ApiDoc_RejectsUnknownCategory), ApiDoc_RejectsUnknownCategory),
            (nameof(ApiDoc_SkipsEventAndUnderscoreTypes), ApiDoc_SkipsEventAndUnderscoreTypes),
        };
        foreach (var (name, body) in tests)
        {
            try { body(); Console.WriteLine($"PASS {name}"); }
            catch (Exception ex) { failures++; Console.Error.WriteLine($"FAIL {name}: {ex.Message}"); }
        }
        return failures;
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static ApiDocIndex Index() => new ApiDocIndex(typeof(Inventor.Application).Assembly);

    private static void ApiDoc_FindsClassByName()
    {
        var r = Index().Search("^PartComponentDefinition$", "class", null);
        Assert(r.Classes.Any(c => c.Name == "PartComponentDefinition"), "class found");
    }

    private static void ApiDoc_FindsMemberWithSignature()
    {
        var r = Index().Search("AddByDistanceExtent", "member", "ExtrudeFeatures");
        Assert(r.Members.Any(m => m.DeclaringType == "ExtrudeFeatures" && m.Signature.Contains("Profile")), "member signature");
    }

    private static void ApiDoc_RejectsInvalidRegex()
    {
        try { Index().Search("([", "all", null); }
        catch (ArgumentException) { return; }
        throw new InvalidOperationException("expected ArgumentException");
    }

    private static void ApiDoc_CapsResultsAndSetsNote()
    {
        var r = Index().Search("Feature", "all", null, 5);
        Assert(r.Classes.Count == 5 && r.Members.Count == 5, "capped at 5");
        Assert(r.Note == "Signatures only — descriptions are not in the interop assembly; use Autodesk help search for full docs.", "note");
        var e = Index().Search("^Extrude", "class", null);
        Assert(e.Classes.Any(c => c.Name == "ExtrudeFeatures" && c.Kind == "interface"), "ExtrudeFeatures interface");
        var en = Index().Search("^PartFeatureExtentDirectionEnum$", "class", null);
        Assert(en.Classes.Any(c => c.Kind == "enum"), "enum kind");
    }

    private static void ApiDoc_SkipsEventAndUnderscoreTypes()
    {
        var r = Index().Search(".*", "class", null, 100000);
        Assert(!r.Classes.Any(c => c.Name.StartsWith("_") || c.Name.EndsWith("_Event") || c.Name.Contains("Sink")), "skipped");
    }

    private static void ApiDoc_BoundsMembersPerClass()
    {
        var c = Index().Search("^PartComponentDefinition$", "class", null).Classes.Single();
        Assert(c.Members.Count <= 40, "<=40 members");
        Assert(c.MembersTruncated && c.MemberCount > 40, "truncated flag and total count");
    }

    private static void ApiDoc_RejectsUnknownCategory()
    {
        try { Index().Search("x", "method", null); }
        catch (ArgumentException) { return; }
        throw new InvalidOperationException("expected ArgumentException");
    }
}

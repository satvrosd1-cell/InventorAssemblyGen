using System;
using InventorAssemblyGen.AddIn.Mcp;
using Inventor;

namespace InventorAssemblyGen.Core.Tests;

internal static class ToolRulesTests
{
    public static int RunAll()
    {
        int failures = 0;
        var tests = new (string Name, Action Body)[]
        {
            (nameof(Rules_MapsDirections), Rules_MapsDirections),
            (nameof(Rules_CloseNeedsConfirmationWhenDirty), Rules_CloseNeedsConfirmationWhenDirty),
            (nameof(Rules_BlocksWritingScriptDuringActiveCommand), Rules_BlocksWritingScriptDuringActiveCommand),
            (nameof(Rules_ClampsTimeout), Rules_ClampsTimeout),
            (nameof(Rules_ResolvesImageSize), Rules_ResolvesImageSize),
            (nameof(Rules_DescribesDocumentType), Rules_DescribesDocumentType),
            (nameof(Rules_MatchesDocumentSearch), Rules_MatchesDocumentSearch),
            (nameof(Rules_DecidesScriptTransactionOutcome), Rules_DecidesScriptTransactionOutcome),
            (nameof(Rules_ChecksUndoRedoPreconditions), Rules_ChecksUndoRedoPreconditions),
            (nameof(Router_TimeoutComesFromScriptArgs), Router_TimeoutComesFromScriptArgs),
            (nameof(Rules_DescribesTransactionFinishFailure), Rules_DescribesTransactionFinishFailure),
            (nameof(Router_MapsOnlyToolArgumentExceptionToInvalidArgs), Router_MapsOnlyToolArgumentExceptionToInvalidArgs),
            (nameof(Rules_RefusesUndoRedoDuringActiveCommand), Rules_RefusesUndoRedoDuringActiveCommand),
            (nameof(Rules_CapsLongScriptText), Rules_CapsLongScriptText),
            (nameof(Rules_SkipsOldVersionsDuringDocumentSearch), Rules_SkipsOldVersionsDuringDocumentSearch),
            (nameof(Rules_DetectsChangesToOtherDocuments), Rules_DetectsChangesToOtherDocuments),
            (nameof(Rules_TreatsIdleSelectCommandAsNoCommand), Rules_TreatsIdleSelectCommandAsNoCommand),
            (nameof(Rules_TreatsFailedCommandReadAsNoCommand), Rules_TreatsFailedCommandReadAsNoCommand),
            (nameof(Rules_UndoNeverTouchesDocumentCreation), Rules_UndoNeverTouchesDocumentCreation),
            (nameof(Rules_UndoOnlyTargetsActiveDocument), Rules_UndoOnlyTargetsActiveDocument),
            (nameof(Rules_RedoOnlyTargetsActiveDocument), Rules_RedoOnlyTargetsActiveDocument),
            (nameof(UndoState_ReportsBothFlags), UndoState_ReportsBothFlags),
            (nameof(UndoState_ThrowingReadBecomesWarning), UndoState_ThrowingReadBecomesWarning),
            (nameof(Rules_RefusesSaveWithNeverSavedReferences), Rules_RefusesSaveWithNeverSavedReferences),
            (nameof(Rules_SaveMustReachTheDisk), Rules_SaveMustReachTheDisk),
        };
        foreach (var (name, body) in tests)
        {
            try
            {
                body();
                Console.WriteLine($"PASS {name}");
            }
            catch (Exception ex)
            {
                failures++;
                Console.Error.WriteLine($"FAIL {name}: {ex.Message}");
            }
        }
        return failures;
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static void Equal(string expected, string actual)
    {
        if (expected != actual) throw new InvalidOperationException($"expected '{expected}' but was '{actual}'");
    }

    static void UndoState_ReportsBothFlags()
    {
        var s = ToolRules.ReadUndoState(() => true, () => false);
        Assert(s.CanUndo == true && s.CanRedo == false && s.Warning == null, $"{s.CanUndo}/{s.CanRedo}/{s.Warning}");
    }

    static void UndoState_ThrowingReadBecomesWarning()
    {
        var s = ToolRules.ReadUndoState(() => true, () => throw new System.Runtime.InteropServices.COMException("boom"));
        Assert(s.CanUndo == null && s.CanRedo == null, $"{s.CanUndo}/{s.CanRedo}");
        Equal("Undo/redo succeeded but the remaining undo/redo state could not be read: boom", s.Warning);
    }

    static void Rules_MapsDirections()
    {
        Assert(ToolRules.TryMapDirection("iso-top-right", out var v) && v == ViewOrientationTypeEnum.kIsoTopRightViewOrientation, "iso");
        Assert(!ToolRules.TryMapDirection("current", out _), "current = no change");
        Assert(!ToolRules.TryMapDirection(null, out _), "null = no change");
        Assert(ToolRules.TryMapDirection("front", out v) && v == ViewOrientationTypeEnum.kFrontViewOrientation, "front");
        Assert(ToolRules.TryMapDirection("bottom", out v) && v == ViewOrientationTypeEnum.kBottomViewOrientation, "bottom");
        Assert(ToolRules.TryMapDirection("iso-bottom-left", out v) && v == ViewOrientationTypeEnum.kIsoBottomLeftViewOrientation, "iso-bottom-left");
        Assert(ToolRules.IsKnownDirection(null) && ToolRules.IsKnownDirection("current") && ToolRules.IsKnownDirection("left"), "known");
        Assert(!ToolRules.IsKnownDirection("sideways"), "unknown direction rejected");
    }

    static void Rules_CloseNeedsConfirmationWhenDirty()
    {
        Assert(ToolRules.DecideClose(true, false, false) == CloseAction.ConfirmationRequired, "dirty, unconfirmed");
        Assert(ToolRules.DecideClose(true, true, false) == CloseAction.SaveAndClose, "save");
        Assert(ToolRules.DecideClose(true, false, true) == CloseAction.DiscardAndClose, "discard");
        Assert(ToolRules.DecideClose(false, false, false) == CloseAction.Close, "clean");
        Assert(ToolRules.DecideClose(true, true, true) == CloseAction.ConfirmationRequired, "both flags on a dirty doc is ambiguous");
    }

    // Live Inventor 2027: Save() on an assembly with 900 never-saved parts returned without error and wrote nothing.
    static void Rules_RefusesSaveWithNeverSavedReferences()
    {
        Assert(ToolRules.CheckBeforeSave("Top", Array.Empty<string>()) == null, "all parts have files");
        var one = ToolRules.CheckBeforeSave("Top", new[] { "Door" });
        Equal("unsupported", one.Code);
        Assert(one.Message.Contains("Top") && one.Message.Contains("1 referenced") && one.Message.Contains("Door"), one.Message);
        var names = new string[25];
        for (int i = 0; i < names.Length; i++) names[i] = "Part" + i;
        var many = ToolRules.CheckBeforeSave("Top", names);
        Assert(many.Message.Contains("25 referenced") && many.Message.Contains("Part9"), many.Message);
        Assert(!many.Message.Contains("Part10") && many.Message.Contains("15 more"), "the list stays short: " + many.Message);
    }

    static void Rules_SaveMustReachTheDisk()
    {
        var t0 = new DateTime(2026, 11, 6, 4, 11, 16, DateTimeKind.Utc);
        var t1 = t0.AddMinutes(1);
        var none = Array.Empty<string>();
        Assert(ToolRules.CheckAfterSave("Top", true, t0, t1, false, none) == null, "dirty document, new timestamp");
        Assert(ToolRules.CheckAfterSave("Top", true, null, t1, false, none) == null, "file did not exist before");
        Assert(ToolRules.CheckAfterSave("Top", false, t0, t0, false, none) == null, "clean document has nothing to write");

        var unchanged = ToolRules.CheckAfterSave("Top", true, t0, t0, false, none);
        Equal("internal_error", unchanged.Code);
        Assert(unchanged.Message.Contains("not written"), unchanged.Message);
        Assert(ToolRules.CheckAfterSave("Top", true, t0, null, false, none) != null, "file gone after the save");
        Assert(ToolRules.CheckAfterSave("Top", true, t0, t1, true, none) != null, "still modified after the save");

        var parts = ToolRules.CheckAfterSave("Top", false, t0, t0, false, new[] { "Door" });
        Assert(parts != null && parts.Message.Contains("Door"), "a referenced part is still modified");
    }

    static void Rules_BlocksWritingScriptDuringActiveCommand()
    {
        Equal("command_active", ToolRules.ValidateScriptRequest(false, "PartExtrudeCmd"));
        Assert(ToolRules.ValidateScriptRequest(true, "PartExtrudeCmd") == null, "readOnly allowed");
        Assert(ToolRules.ValidateScriptRequest(false, "") == null && ToolRules.ValidateScriptRequest(false, null) == null, "no command");
    }

    // Live Inventor 2027 reports its idle selection tool (e.g. AppSelectNorthwestArrowCmd) as the active command.
    static void Rules_TreatsIdleSelectCommandAsNoCommand()
    {
        Assert(!ToolRules.IsInteractiveCommand("AppSelectNorthwestArrowCmd"), "idle select tool");
        Assert(!ToolRules.IsInteractiveCommand(null) && !ToolRules.IsInteractiveCommand(""), "no command");
        Assert(ToolRules.IsInteractiveCommand("PartExtrudeCmd"), "real command");
        Assert(ToolRules.ValidateScriptRequest(false, "AppSelectNorthwestArrowCmd") == null, "script allowed when idle");
        Assert(ToolRules.CheckUndoRedo(true, 1, undo: true, activeCommand: "AppSelectNorthwestArrowCmd") == null, "undo allowed when idle");
    }

    // Live Inventor 2027 throws COMException E_FAIL from CommandManager.ActiveCommand when no document is open.
    static void Rules_TreatsFailedCommandReadAsNoCommand()
    {
        string failed = ToolRules.ReadActiveCommand(() => throw new System.Runtime.InteropServices.COMException("Unspecified error", unchecked((int)0x80004005)));
        Assert(failed == null, "failed read = no command");
        Assert(ToolRules.ValidateScriptRequest(false, failed) == null, "script allowed after a failed read");
        Equal("PartExtrudeCmd", ToolRules.ReadActiveCommand(() => "PartExtrudeCmd"));
        bool otherErrorsSurface = false;
        try { ToolRules.ReadActiveCommand(() => throw new InvalidOperationException("not COM")); }
        catch (InvalidOperationException) { otherErrorsSurface = true; }
        Assert(otherErrorsSurface, "only COM failures count as no command");
    }

    static void Rules_ClampsTimeout()
    {
        Assert(ToolRules.ClampTimeoutSeconds(null) == 120 && ToolRules.ClampTimeoutSeconds(9999) == 600 && ToolRules.ClampTimeoutSeconds(0) == 1, "clamp");
        Assert(ToolRules.ClampTimeoutSeconds(30) == 30, "in range");
    }

    static void Rules_ResolvesImageSize()
    {
        Assert(ToolRules.ResolveImageSize(null, 800, "width") == 800, "default = view size");
        Assert(ToolRules.ResolveImageSize(null, 10, "width") == 32 && ToolRules.ResolveImageSize(null, 9000, "width") == 4096, "default clamped");
        Assert(ToolRules.ResolveImageSize(32, 800, "width") == 32 && ToolRules.ResolveImageSize(4096, 800, "width") == 4096, "bounds inclusive");
        Throws<ToolArgumentException>(() => ToolRules.ResolveImageSize(31, 800, "width"));
        Throws<ToolArgumentException>(() => ToolRules.ResolveImageSize(4097, 800, "height"));
    }

    static void Rules_DescribesDocumentType()
    {
        Equal("part", ToolRules.DescribeDocumentType(DocumentTypeEnum.kPartDocumentObject));
        Equal("assembly", ToolRules.DescribeDocumentType(DocumentTypeEnum.kAssemblyDocumentObject));
        Equal("drawing", ToolRules.DescribeDocumentType(DocumentTypeEnum.kDrawingDocumentObject));
        Equal("other", ToolRules.DescribeDocumentType(DocumentTypeEnum.kPresentationDocumentObject));
    }

    static void Rules_MatchesDocumentSearch()
    {
        Assert(ToolRules.MatchesDocumentSearch(@"C:\w\Shaft_Ø20.IPT", "shaft"), "case-insensitive, non-ascii");
        Assert(ToolRules.MatchesDocumentSearch(@"C:\w\Gearbox.iam", "BOX"), "assembly");
        Assert(!ToolRules.MatchesDocumentSearch(@"C:\w\shaft.step", "shaft"), "non-Inventor extension");
        Assert(!ToolRules.MatchesDocumentSearch(@"C:\shaft\other.ipt", "shaft"), "matches file name only, not folder");
        Assert(ToolRules.MatchesDocumentSearch(@"C:\w\a.dwg", "a") && ToolRules.MatchesDocumentSearch(@"C:\w\a.idw", "a") && ToolRules.MatchesDocumentSearch(@"C:\w\a.ipn", "a"), "all extensions");
        Assert(ToolRules.DocumentSearchLimit == 50, "cap");
    }

    static void Rules_DecidesScriptTransactionOutcome()
    {
        Equal("committed", ToolRules.ScriptTransactionOutcome(hasTransaction: true, readOnly: false, failed: false));
        Equal("aborted", ToolRules.ScriptTransactionOutcome(true, false, true));
        Equal("aborted", ToolRules.ScriptTransactionOutcome(true, true, false));
        Equal("none (no active document)", ToolRules.ScriptTransactionOutcome(false, false, false));
        Equal("none (no active document)", ToolRules.ScriptTransactionOutcome(false, true, true));
    }

    static void Rules_ChecksUndoRedoPreconditions()
    {
        Equal("no_active_document", ToolRules.CheckUndoRedo(hasDocument: false, available: 3, undo: true, activeCommand: null)?.Code);
        var nothing = ToolRules.CheckUndoRedo(true, 0, undo: false, activeCommand: null);
        Assert(nothing != null && nothing.Code == "unsupported" && nothing.Message.Contains("Nothing to redo"), nothing?.Message);
        Assert(ToolRules.CheckUndoRedo(true, 1, true, activeCommand: "") == null, "ok");
    }

    static void Rules_RefusesUndoRedoDuringActiveCommand()
    {
        var undo = ToolRules.CheckUndoRedo(true, 1, undo: true, activeCommand: "PartExtrudeCmd");
        Assert(undo != null && undo.Code == "command_active" && undo.Message.Contains("PartExtrudeCmd"), undo?.Message);
        Equal("command_active", ToolRules.CheckUndoRedo(true, 1, undo: false, activeCommand: "PartExtrudeCmd")?.Code);
        Equal("no_active_document", ToolRules.CheckUndoRedo(false, 1, undo: true, activeCommand: "PartExtrudeCmd")?.Code);
    }

    static void Rules_CapsLongScriptText()
    {
        Assert(ToolRules.MaxScriptTextLength == 100_000, "cap is 100,000 chars");
        Assert(ToolRules.CapScriptText(null) == null, "null stays null");
        Equal("short", ToolRules.CapScriptText("short"));
        string exact = new string('a', 100_000);
        Equal(exact, ToolRules.CapScriptText(exact));
        string capped = ToolRules.CapScriptText(new string('b', 100_250));
        Assert(capped.StartsWith(new string('b', 100_000)) && capped.EndsWith("…[truncated 250 chars]")
               && capped.Length == 100_000 + "…[truncated 250 chars]".Length, capped.Substring(99_990));
    }

    static void Rules_SkipsOldVersionsDuringDocumentSearch()
    {
        Assert(ToolRules.SkipDirectoryInDocumentSearch(@"C:\w\OldVersions"), "OldVersions skipped");
        Assert(ToolRules.SkipDirectoryInDocumentSearch(@"C:\w\Parts\oldversions\"), "case-insensitive, trailing separator");
        Assert(!ToolRules.SkipDirectoryInDocumentSearch(@"C:\w\OldVersionsArchive"), "only the exact name");
        Assert(!ToolRules.SkipDirectoryInDocumentSearch(@"C:\OldVersions\Parts"), "only the directory's own name");
    }

    static void Rules_DetectsChangesToOtherDocuments()
    {
        var a = new DocumentState(@"C:\w\a.ipt", false);
        var b = new DocumentState(@"C:\w\b.ipt", true);
        Assert(!ToolRules.OtherDocumentsChanged(new[] { a, b }, new[] { b, a }), "same set, any order");
        Assert(ToolRules.OtherDocumentsChanged(new[] { a }, new[] { a, b }), "document added");
        Assert(ToolRules.OtherDocumentsChanged(new[] { a, b }, new[] { a }), "document closed");
        Assert(ToolRules.OtherDocumentsChanged(new[] { a }, new[] { new DocumentState(@"C:\w\a.ipt", true) }), "became dirty");
        Assert(ToolRules.OtherDocumentsChanged(new[] { a }, new[] { new DocumentState(@"C:\w\c.ipt", false) }), "renamed / saved as");
        var unsaved = new DocumentState("", true);
        Assert(ToolRules.OtherDocumentsChanged(new[] { unsaved }, new[] { unsaved, unsaved }), "second unsaved new document");
    }

    static void Rules_UndoNeverTouchesDocumentCreation()
    {
        const string nothing = "Nothing to undo in the active document.";
        var creationOnly = ToolRules.CheckUndoTarget(true, new[] { (1, "Part1") }, "Part1");
        Assert(creationOnly != null && creationOnly.Code == "unsupported" && creationOnly.Message == nothing, creationOnly?.Message ?? "allowed");
        var empty = ToolRules.CheckUndoTarget(true, Array.Empty<(int, string)>(), "Part1");
        Assert(empty != null && empty.Code == "unsupported" && empty.Message == nothing, empty?.Message ?? "allowed");
        Assert(ToolRules.CheckUndoTarget(true, new[] { (1, "Part1"), (2, "Part1") }, "Part1") == null, "creation + one edit on active doc");
        Assert(ToolRules.CheckUndoTarget(true, new[] { (2, "Part1"), (1, "Part1") }, "Part1") == null, "order of the list does not matter");
        // Other documents' transactions do not count towards the active document's two.
        Equal("unsupported", ToolRules.CheckUndoTarget(true, new[] { (1, "Asm1"), (2, "Asm1"), (3, "Part1") }, "Part1")?.Code);
    }

    static void Rules_UndoOnlyTargetsActiveDocument()
    {
        var other = ToolRules.CheckUndoTarget(true, new[] { (1, "Part1"), (2, "Part1"), (3, "Part2") }, "Part1");
        Assert(other != null && other.Code == "unsupported" && other.Message == "Nothing to undo in the active document.", other?.Message ?? "allowed");
        Assert(ToolRules.CheckUndoTarget(true, new[] { (3, "Part2"), (4, "Part1"), (1, "Part1") }, "Part1") == null, "highest Id is the active doc's edit");
        Equal("unsupported", ToolRules.CheckUndoTarget(true, new[] { (1, "Part1"), (2, "Part1") }, null)?.Code);
        Equal("unsupported", ToolRules.CheckUndoTarget(true, new[] { (1, (string)null), (2, null) }, null)?.Code);
        Equal("unsupported", ToolRules.CheckUndoTarget(true, null, "Part1")?.Code);
    }

    static void Rules_RedoOnlyTargetsActiveDocument()
    {
        const string nothing = "Nothing to redo in the active document.";
        var empty = ToolRules.CheckUndoTarget(false, Array.Empty<(int, string)>(), "Part1");
        Assert(empty != null && empty.Code == "unsupported" && empty.Message == nothing, empty?.Message ?? "allowed");
        Assert(ToolRules.CheckUndoTarget(false, new[] { (5, "Part1") }, "Part1") == null, "single undone edit on active doc");
        Assert(ToolRules.CheckUndoTarget(false, new[] { (5, "Part1"), (4, "Part1") }, "Part1") == null, "two undone edits");
        var other = ToolRules.CheckUndoTarget(false, new[] { (5, "Part2") }, "Part1");
        Assert(other != null && other.Code == "unsupported" && other.Message == nothing, other?.Message ?? "allowed");
        // Undo walks committed transactions from the highest Id down, so the most recently undone transaction
        // (the one redo acts on) is the undone transaction with the LOWEST Id.
        Assert(ToolRules.CheckUndoTarget(false, new[] { (5, "Part2"), (4, "Part1") }, "Part1") == null, "next redo is the active doc's");
        Equal("unsupported", ToolRules.CheckUndoTarget(false, new[] { (5, "Part1"), (3, "Part2") }, "Part1")?.Code);
        Equal("unsupported", ToolRules.CheckUndoTarget(false, new[] { (5, "Part1") }, null)?.Code);
    }

    static void Router_TimeoutComesFromScriptArgs()
    {
        System.Text.Json.JsonElement J(string json) => System.Text.Json.JsonDocument.Parse(json).RootElement;
        Assert(ToolRouter.GetTimeout("inventor_execute", J("{\"featureType\":\"script\",\"object\":{\"timeoutSeconds\":30}}")).TotalSeconds == 35, "explicit +5");
        Assert(ToolRouter.GetTimeout("inventor_execute", J("{\"featureType\":\"script\",\"object\":{\"timeoutSeconds\":9999}}")).TotalSeconds == 605, "clamped +5");
        Assert(ToolRouter.GetTimeout("inventor_execute", J("{\"featureType\":\"script\",\"object\":{}}")).TotalSeconds == 125, "script default");
        Assert(ToolRouter.GetTimeout("inventor_execute", J("{\"featureType\":\"document\",\"object\":{}}")).TotalSeconds == 120, "document op");
        Assert(ToolRouter.GetTimeout("inventor_read", J("{}")).TotalSeconds == 60, "default for other tools");
        Assert(ToolRouter.GetTimeout("inventor_execute", default).TotalSeconds == 60, "missing args");
        foreach (string slow in new[] { "redesign_and_reanalyze", "run_supported_stress_analysis", "inspect_assembly", "check_interference", "get_mass_properties", "inventor_open_document" })
            Assert(ToolRouter.GetTimeout(slow, J("{}")).TotalSeconds == 600, slow + " gets 600 s");
        foreach (string quick in new[] { "inventor_get_status", "inventor_save_document", "cad_add_extrusion", "detect_inventor_capabilities" })
            Assert(ToolRouter.GetTimeout(quick, J("{}")).TotalSeconds == 60, quick + " gets 60 s");
    }

    static void Rules_DescribesTransactionFinishFailure()
    {
        string rolledBack = ToolRules.DescribeTransactionFailure(committing: true, finishError: "E1", rollbackError: null);
        Assert(rolledBack.Contains("could not be committed") && rolledBack.Contains("E1") && rolledBack.Contains("rolled back"), rolledBack);
        Assert(!rolledBack.Contains("may still be open"), rolledBack);
        string stuck = ToolRules.DescribeTransactionFailure(true, "E1", rollbackError: "E2");
        Assert(stuck.Contains("E2") && stuck.Contains("may still be open") && stuck.Contains("undo list"), stuck);
        string abortFailed = ToolRules.DescribeTransactionFailure(false, "E3", null);
        Assert(abortFailed.Contains("could not be aborted") && abortFailed.Contains("may still be open") && abortFailed.Contains("undo list"), abortFailed);
    }

    static void Router_MapsOnlyToolArgumentExceptionToInvalidArgs()
    {
        Assert(ToolRouter.ToErrorResult(new ToolArgumentException("bad", "x")).Content[0].Text.StartsWith("[invalid_args] bad"), "tool args");
        var com = ToolRouter.ToErrorResult(new ArgumentException("The parameter is incorrect."));
        Assert(com.IsError && com.Content[0].Text.StartsWith("[unsupported]") && com.Content[0].Text.Contains("parameter is incorrect"), com.Content[0].Text);
        Assert(ToolRouter.ToErrorResult(new ToolException("confirmation_required", "ask")).Content[0].Text == "[confirmation_required] ask", "tool exception");
        Assert(ToolRouter.ToErrorResult(new InvalidOperationException("boom")).Content[0].Text.StartsWith("[unsupported]"), "other");
    }

    private static void Throws<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new InvalidOperationException($"expected {typeof(T).Name}");
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using Inventor;
using InventorAssemblyGen.Core.Mcp;
using IOPath = System.IO.Path;

namespace InventorAssemblyGen.AddIn.Mcp
{
    public enum CloseAction { Close, SaveAndClose, DiscardAndClose, ConfirmationRequired }

    /// <summary>A tool failure with a specific pipe error code; mapped to an error result by <see cref="ToolRouter"/>.</summary>
    public sealed class ToolException : Exception
    {
        public ToolException(string code, string message) : base(message) { Code = code; }
        public string Code { get; }
    }

    /// <summary>Invalid tool arguments detected by our own validation; the only ArgumentException mapped to invalid_args.</summary>
    public sealed class ToolArgumentException : ArgumentException
    {
        public ToolArgumentException(string message, string paramName = null) : base(message, paramName) { }
    }

    /// <summary>What a script-result snapshot records about one open document.</summary>
    public readonly record struct DocumentState(string FullFileName, bool Dirty);

    public sealed class ToolRuleViolation
    {
        public ToolRuleViolation(string code, string message) { Code = code; Message = message; }
        public string Code { get; }
        public string Message { get; }
    }

    /// <summary>Pure decisions of the Inventor tools, kept free of live Inventor calls so they can be unit-tested.</summary>
    public static class ToolRules
    {
        public const int MinImageSize = 32;
        public const int MaxImageSize = 4096;
        public const int DefaultTimeoutSeconds = 120;
        public const int MaxTimeoutSeconds = 600;
        public const int DocumentSearchLimit = 50;
        public const string CurrentDirection = "current";

        public static readonly IReadOnlyList<string> DocumentSearchExtensions = new[] { ".ipt", ".iam", ".idw", ".dwg", ".ipn" };

        private static readonly Dictionary<string, ViewOrientationTypeEnum> Directions =
            new Dictionary<string, ViewOrientationTypeEnum>(StringComparer.OrdinalIgnoreCase)
            {
                ["front"] = ViewOrientationTypeEnum.kFrontViewOrientation,
                ["back"] = ViewOrientationTypeEnum.kBackViewOrientation,
                ["top"] = ViewOrientationTypeEnum.kTopViewOrientation,
                ["bottom"] = ViewOrientationTypeEnum.kBottomViewOrientation,
                ["left"] = ViewOrientationTypeEnum.kLeftViewOrientation,
                ["right"] = ViewOrientationTypeEnum.kRightViewOrientation,
                ["iso-top-right"] = ViewOrientationTypeEnum.kIsoTopRightViewOrientation,
                ["iso-top-left"] = ViewOrientationTypeEnum.kIsoTopLeftViewOrientation,
                ["iso-bottom-right"] = ViewOrientationTypeEnum.kIsoBottomRightViewOrientation,
                ["iso-bottom-left"] = ViewOrientationTypeEnum.kIsoBottomLeftViewOrientation
            };

        /// <summary>Maps a screenshot direction to a view orientation; <c>current</c>/null mean "do not change" and return false.</summary>
        public static bool TryMapDirection(string direction, out ViewOrientationTypeEnum value)
        {
            value = default;
            return direction != null && Directions.TryGetValue(direction, out value);
        }

        public static bool IsKnownDirection(string direction)
            => direction == null
               || string.Equals(direction, CurrentDirection, StringComparison.OrdinalIgnoreCase)
               || Directions.ContainsKey(direction);

        /// <summary>Close of a modified document needs exactly one explicit confirmation flag.</summary>
        public static CloseAction DecideClose(bool dirty, bool userConfirmedSaveAndClose, bool userConfirmedCloseWithoutSave)
        {
            if (!dirty) return CloseAction.Close;
            if (userConfirmedSaveAndClose && !userConfirmedCloseWithoutSave) return CloseAction.SaveAndClose;
            if (userConfirmedCloseWithoutSave && !userConfirmedSaveAndClose) return CloseAction.DiscardAndClose;
            return CloseAction.ConfirmationRequired;
        }

        /// <summary>
        /// Refuses a save while referenced documents have never had a file: with prompts off, Inventor's Save returns
        /// without error and writes nothing, not even the document it was called on.
        /// </summary>
        public static ToolRuleViolation CheckBeforeSave(string name, IReadOnlyList<string> neverSavedReferences)
        {
            if (neverSavedReferences == null || neverSavedReferences.Count == 0) return null;
            return new ToolRuleViolation(PipeErrorCodes.Unsupported,
                $"'{name}' was not saved: {neverSavedReferences.Count} referenced documents have never been saved ({NameList(neverSavedReferences)}). " +
                "Give them files first, or ask the user to save the assembly in Inventor.");
        }

        /// <summary>Confirms a save reached the disk: a modified document must get a new file timestamp, and nothing writable may stay modified.</summary>
        public static ToolRuleViolation CheckAfterSave(string name, bool wasDirty, DateTime? writtenBefore, DateTime? writtenAfter, bool stillDirty, IReadOnlyList<string> dirtyReferences)
        {
            if (wasDirty && (writtenAfter == null || writtenAfter == writtenBefore))
                return new ToolRuleViolation(PipeErrorCodes.InternalError, $"'{name}' was not written to disk: Inventor reported no error but the file did not change.");
            if (stillDirty)
                return new ToolRuleViolation(PipeErrorCodes.InternalError, $"'{name}' still has unsaved changes after the save.");
            if (dirtyReferences != null && dirtyReferences.Count > 0)
                return new ToolRuleViolation(PipeErrorCodes.InternalError,
                    $"'{name}' was saved, but {dirtyReferences.Count} referenced documents still have unsaved changes ({NameList(dirtyReferences)}).");
            return null;
        }

        private static string NameList(IReadOnlyList<string> names)
            => string.Join(", ", names.Take(10)) + (names.Count > 10 ? $" and {names.Count - 10} more" : "");

        /// <summary>
        /// Runs a read of <c>CommandManager.ActiveCommand</c>. Inventor throws COMException E_FAIL from it when no
        /// document is open, so a COM failure counts as no command (null).
        /// </summary>
        public static string ReadActiveCommand(Func<string> read)
        {
            try { return read(); }
            catch (COMException) { return null; }
        }

        /// <summary>
        /// True when <paramref name="activeCommand"/> is a real interactive command. Inventor reports its idle
        /// selection tool (e.g. <c>AppSelectNorthwestArrowCmd</c>) as the active command, so selection tools count as idle.
        /// </summary>
        public static bool IsInteractiveCommand(string activeCommand)
            => !string.IsNullOrEmpty(activeCommand)
               && activeCommand.IndexOf("Select", StringComparison.Ordinal) < 0;

        /// <summary>Returns <c>command_active</c> when a writing script would run during an active Inventor command, else null.</summary>
        public static string ValidateScriptRequest(bool readOnly, string activeCommand)
            => !readOnly && IsInteractiveCommand(activeCommand) ? PipeErrorCodes.CommandActive : null;

        public static int ClampTimeoutSeconds(int? requested)
            => Math.Clamp(requested ?? DefaultTimeoutSeconds, 1, MaxTimeoutSeconds);

        /// <summary>
        /// Requested screenshot size must be within 32–4096 (ArgumentException otherwise); when omitted, the view size
        /// is used, clamped into that range.
        /// </summary>
        public static int ResolveImageSize(int? requested, int viewSize, string name)
        {
            if (requested == null) return Math.Clamp(viewSize, MinImageSize, MaxImageSize);
            if (requested < MinImageSize || requested > MaxImageSize)
                throw new ToolArgumentException($"{name} must be between {MinImageSize} and {MaxImageSize} pixels (was {requested}).", name);
            return requested.Value;
        }

        public static string DescribeDocumentType(DocumentTypeEnum type)
        {
            switch (type)
            {
                case DocumentTypeEnum.kPartDocumentObject: return "part";
                case DocumentTypeEnum.kAssemblyDocumentObject: return "assembly";
                case DocumentTypeEnum.kDrawingDocumentObject: return "drawing";
                default: return "other";
            }
        }

        /// <summary>True when the file is an Inventor document whose file name contains <paramref name="name"/> (case-insensitive).</summary>
        public static bool MatchesDocumentSearch(string filePath, string name)
        {
            if (string.IsNullOrEmpty(filePath) || string.IsNullOrEmpty(name)) return false;
            string extension = IOPath.GetExtension(filePath);
            bool inventorFile = false;
            foreach (string candidate in DocumentSearchExtensions)
                if (string.Equals(candidate, extension, StringComparison.OrdinalIgnoreCase)) inventorFile = true;
            return inventorFile && IOPath.GetFileName(filePath).IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        /// <summary>Transaction field of the script result: committed only on success of a non-readOnly script.</summary>
        public static string ScriptTransactionOutcome(bool hasTransaction, bool readOnly, bool failed)
        {
            if (!hasTransaction) return "none (no active document)";
            return readOnly || failed ? "aborted" : "committed";
        }

        /// <summary>
        /// Message for a failed End/Abort of the script transaction. When committing failed, a rollback was attempted:
        /// <paramref name="rollbackError"/> is null if it succeeded. A failed Abort is not retried.
        /// </summary>
        public static string DescribeTransactionFailure(bool committing, string finishError, string rollbackError)
        {
            const string name = "'Claude script'";
            const string stillOpen = " The transaction may still be open; ask the user to check Inventor's undo list.";
            if (!committing)
                return $"The {name} transaction could not be aborted ({finishError}), so changes may remain.{stillOpen}";
            if (rollbackError == null)
                return $"The {name} transaction could not be committed ({finishError}); it was rolled back, so the document is unchanged.";
            return $"The {name} transaction could not be committed ({finishError}) and rolling it back also failed ({rollbackError}).{stillOpen}";
        }

        /// <summary>Script Output and ReturnValue text are each capped at this many characters.</summary>
        public const int MaxScriptTextLength = 100_000;

        /// <summary>Folder Inventor uses for backup copies; never searched.</summary>
        public const string OldVersionsFolderName = "OldVersions";

        /// <summary>Caps script text at <see cref="MaxScriptTextLength"/> chars, noting how many were cut.</summary>
        public static string CapScriptText(string text)
        {
            if (text == null || text.Length <= MaxScriptTextLength) return text;
            int keep = MaxScriptTextLength;
            if (char.IsHighSurrogate(text[keep - 1])) keep--; // do not split a surrogate pair
            return text.Substring(0, keep) + $"…[truncated {text.Length - keep} chars]";
        }

        /// <summary>True for directories the workspace document search must not descend into (Inventor's OldVersions backups).</summary>
        public static bool SkipDirectoryInDocumentSearch(string directory)
        {
            if (string.IsNullOrEmpty(directory)) return false;
            string name = IOPath.GetFileName(directory.TrimEnd(IOPath.DirectorySeparatorChar, IOPath.AltDirectorySeparatorChar));
            return string.Equals(name, OldVersionsFolderName, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Compares snapshots of the documents other than the script's active one: any document opened, closed,
        /// created, renamed/saved-as or changed in dirty state counts as a change.
        /// </summary>
        public static bool OtherDocumentsChanged(IReadOnlyCollection<DocumentState> before, IReadOnlyCollection<DocumentState> after)
        {
            before ??= Array.Empty<DocumentState>();
            after ??= Array.Empty<DocumentState>();
            if (before.Count != after.Count) return true;
            static IEnumerable<string> Keys(IEnumerable<DocumentState> docs)
                => docs.Select(d => (d.FullFileName ?? string.Empty).ToUpperInvariant() + "|" + (d.Dirty ? "1" : "0"))
                       .OrderBy(k => k, StringComparer.Ordinal);
            return !Keys(before).SequenceEqual(Keys(after), StringComparer.Ordinal);
        }

        /// <summary>Undo/redo preconditions: an active document, no active Inventor command, and something to undo/redo.</summary>
        public static ToolRuleViolation CheckUndoRedo(bool hasDocument, int available, bool undo, string activeCommand)
        {
            if (!hasDocument) return new ToolRuleViolation(PipeErrorCodes.NoActiveDocument, "No active document.");
            if (IsInteractiveCommand(activeCommand))
                return new ToolRuleViolation(PipeErrorCodes.CommandActive,
                    $"Inventor command '{activeCommand}' is active. Ask the user to finish or cancel it before {(undo ? "undo" : "redo")}.");
            if (available <= 0) return new ToolRuleViolation(PipeErrorCodes.Unsupported, undo ? "Nothing to undo." : "Nothing to redo.");
            return null;
        }

        public const string NothingToUndoInActiveDocument = "Nothing to undo in the active document.";
        public const string NothingToRedoInActiveDocument = "Nothing to redo in the active document.";

        /// <summary>
        /// Reads the undo/redo flags after a completed undo/redo. The operation has already happened, so a failing read
        /// (e.g. a COM error) must not turn it into an error: both flags become null and a warning explains why.
        /// </summary>
        public static (bool? CanUndo, bool? CanRedo, string Warning) ReadUndoState(Func<bool> canUndo, Func<bool> canRedo)
        {
            try
            {
                bool undo = canUndo();
                bool redo = canRedo();
                return (undo, redo, null);
            }
            catch (Exception ex)
            {
                return (null, null, "Undo/redo succeeded but the remaining undo/redo state could not be read: " + ex.Message);
            }
        }

        /// <summary>
        /// Keeps undo/redo inside the active document and never undoes the document's own creation/open.
        /// <paramref name="transactions"/> is <c>CommittedTransactions</c> (undo) or <c>UndoneTransactions</c> (redo),
        /// each as (Transaction.Id, key of Transaction.Document); <paramref name="activeDocKey"/> is the active
        /// document's key. Keys are <c>InternalName</c>; a null key (unreadable) never matches.
        /// <para>Undo: allowed only when the most recent committed transaction belongs to the active document AND the
        /// active document has at least 2 committed transactions (its earliest is its creation/open, never undone).</para>
        /// <para>Redo: allowed only when the most recently undone transaction belongs to the active document.</para>
        /// <para>ASSUMPTION (not verifiable without live Inventor): TransactionsEnumerator order is unknown, so recency is
        /// taken from <c>Transaction.Id</c>, assumed to increase with commit time. The most recent committed transaction is
        /// the one with the highest Id. Undo walks committed transactions from the highest Id down, so the most recently
        /// UNDONE transaction — the one redo acts on — is the undone transaction with the LOWEST Id.</para>
        /// </summary>
        public static ToolRuleViolation CheckUndoTarget(bool undo, IReadOnlyList<(int Id, string DocKey)> transactions, string activeDocKey)
        {
            var refused = new ToolRuleViolation(PipeErrorCodes.Unsupported,
                undo ? NothingToUndoInActiveDocument : NothingToRedoInActiveDocument);
            if (string.IsNullOrEmpty(activeDocKey) || transactions == null || transactions.Count == 0) return refused;

            bool IsActive((int Id, string DocKey) t) => string.Equals(t.DocKey, activeDocKey, StringComparison.Ordinal);

            if (undo)
            {
                var mostRecent = transactions.OrderByDescending(t => t.Id).First();
                if (!IsActive(mostRecent)) return refused;
                return transactions.Count(IsActive) >= 2 ? null : refused;
            }

            var nextToRedo = transactions.OrderBy(t => t.Id).First();
            return IsActive(nextToRedo) ? null : refused;
        }
    }
}

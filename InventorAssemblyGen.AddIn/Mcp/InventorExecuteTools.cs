using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Inventor;
using InventorAssemblyGen.Core.Mcp;
using IOFile = System.IO.File;

namespace InventorAssemblyGen.AddIn.Mcp
{
    /// <summary><c>inventor_execute</c>: C# scripts inside one undo transaction, and document open/close/save (spec §3.3).</summary>
    internal sealed class InventorExecuteTools
    {
        internal const string TransactionName = "Claude script";

        private const string OtherDocumentsWarning =
            "The script opened, closed, created or modified documents other than the active one (or saved/renamed them); " +
            "those changes are outside the 'Claude script' transaction and were not rolled back.";

        private readonly Inventor.Application _app;

        public InventorExecuteTools(Inventor.Application app)
        {
            _app = app;
        }

        public McpToolResult Handle(JsonElement args)
        {
            string featureType = ToolArgs.RequireString(args, "featureType");
            JsonElement obj = ToolArgs.RequireObject(args, "object");
            switch (featureType)
            {
                case "script": return RunScript(obj);
                case "document": return Document(obj);
                default:
                    throw new ToolArgumentException($"Unknown featureType '{featureType}'. Use 'script' or 'document'.", "featureType");
            }
        }

        // ---- script ----

        private McpToolResult RunScript(JsonElement obj)
        {
            string source = ToolArgs.RequireString(obj, "script");
            bool readOnly = ToolArgs.GetBool(obj, "readOnly");
            ToolArgs.GetInt(obj, "timeoutSeconds"); // validated here; enforced by the host via ToolRouter.GetTimeout

            if (ToolArgs.GetBool(obj, "compileOnly"))
            {
                // Compile-only never touches Inventor (no active-command check, no transaction, no _app access).
                ScriptCompileResult check = ScriptCompiler.Compile(source);
                if (!check.Success)
                    return McpToolResult.Error(PipeErrorCodes.CompileError,
                        "Script did not compile; nothing was run.\n" + string.Join("\n", check.Errors));
                return McpToolResult.Json(new { compiled = true, signatures = ScriptExecutor.FindRunSignatures(check) });
            }

            Dictionary<string, string> scriptArgs = GetScriptArgs(obj);

            // With args, the compiled assembly decides acceptance before any Inventor state is read.
            ScriptCompileResult compiled = null;
            if (scriptArgs != null)
            {
                McpToolResult early = CompileForArgs(source, out compiled);
                if (early != null) return early;
            }

            string activeCommand = ToolRules.ReadActiveCommand(() => _app.CommandManager.ActiveCommand);
            string blocked = ToolRules.ValidateScriptRequest(readOnly, activeCommand);
            if (blocked != null)
                return McpToolResult.Error(blocked,
                    $"Inventor command '{activeCommand}' is active. Ask the user to finish or cancel it before running a script that changes the model (or use readOnly).");

            if (compiled == null)
            {
                compiled = ScriptCompiler.Compile(source);
                if (!compiled.Success)
                    return McpToolResult.Error(PipeErrorCodes.CompileError,
                        "Script did not compile; nothing was run.\n" + string.Join("\n", compiled.Errors));
            }

            _Document doc = _app.ActiveDocument;
            bool? dirtyBefore = doc == null ? (bool?)null : doc.Dirty;
            string activeId = doc?.InternalName;
            List<DocumentState> othersBefore = SnapshotOtherDocuments(activeId);
            Transaction transaction = doc == null ? null : _app.TransactionManager.StartTransaction(doc, TransactionName);

            ScriptRun run;
            AppFlags flags = AppFlags.Capture(_app);
            try
            {
                // Auto-approve (connector-settings.json): Inventor's own prompts during the script take their defaults.
                if (InventorAssemblyGen.AddIn.Bridge.ConnectorSettings.AutoApprove())
                {
                    try { _app.SilentOperation = true; } catch (Exception) { }
                }
                run = Execute(compiled, scriptArgs);
            }
            finally
            {
                flags.Restore(_app); // a script must not leave screen updating, silent mode or user interaction changed
            }
            // Measured before End/Abort: tells whether the script itself modified the document (for readOnly, what was rolled back).
            bool? dirtyChanged = DirtyChanged(doc, dirtyBefore ?? false);
            List<DocumentState> othersAfter = SnapshotOtherDocuments(activeId);
            bool otherDocumentsChanged = othersBefore == null || othersAfter == null
                || ToolRules.OtherDocumentsChanged(othersBefore, othersAfter);
            if (otherDocumentsChanged)
                run.Warning = othersBefore == null || othersAfter == null
                    ? "The other open documents could not be checked; changes to them are not covered by the transaction."
                    : OtherDocumentsWarning;
            string outcome = ToolRules.ScriptTransactionOutcome(transaction != null, readOnly, run.Error != null);
            FinishTransaction(transaction, outcome, run);

            if (run.Error != null)
                return McpToolResult.Error(PipeErrorCodes.ScriptError,
                    run.Error + "\nTransaction: " + outcome + "." + RunDetails(run, includeError: false));

            var warnings = new List<string>();
            if (readOnly && transaction == null)
                warnings.Add("No active document: the script ran without a transaction, so any changes it made could not be rolled back.");
            if (run.Warning != null) warnings.Add(run.Warning);
            return McpToolResult.Json(new
            {
                output = run.Output,
                returnValue = run.ReturnValue,
                transaction = outcome,
                dirtyBefore,
                dirtyChanged,
                otherDocumentsChanged,
                warning = warnings.Count == 0 ? null : string.Join(" ", warnings)
            });
        }

        private static McpToolResult CompileForArgs(string source, out ScriptCompileResult compiled)
        {
            compiled = ScriptCompiler.Compile(source);
            if (!compiled.Success)
                return McpToolResult.Error(PipeErrorCodes.CompileError,
                    "Script did not compile; nothing was run.\n" + string.Join("\n", compiled.Errors));
            if (!ScriptExecutor.FindRunSignatures(compiled).Contains(ScriptExecutor.SignatureAppArgs))
                return McpToolResult.Error(PipeErrorCodes.InvalidArgs,
                    "Script does not accept args: declare public static object Run(Inventor.Application app, IReadOnlyDictionary<string,string> args).");
            return null;
        }

        /// <summary>Reads <c>object.args</c>: absent/null gives null; otherwise an object whose values are all JSON strings.</summary>
        private static Dictionary<string, string> GetScriptArgs(JsonElement obj)
        {
            if (!obj.TryGetProperty("args", out var v) || v.ValueKind == JsonValueKind.Null) return null;
            if (v.ValueKind != JsonValueKind.Object)
                throw new ToolArgumentException("object.args values must be strings.", "args");
            var map = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var p in v.EnumerateObject())
            {
                if (p.Value.ValueKind != JsonValueKind.String)
                    throw new ToolArgumentException("object.args values must be strings.", "args");
                map[p.Name] = p.Value.GetString();
            }
            return map;
        }

        private sealed class ScriptRun
        {
            public string Output;
            public string ReturnValue;
            public string Error;
            public string Warning;
        }

        /// <summary>Application flags a script might change; restored after every run, each restore on its own.</summary>
        private sealed class AppFlags
        {
            private bool? _screenUpdating;
            private bool? _silentOperation;
            private bool? _userInteractionDisabled;

            public static AppFlags Capture(Inventor.Application app)
            {
                var flags = new AppFlags();
                try { flags._screenUpdating = app.ScreenUpdating; } catch (Exception) { }
                try { flags._silentOperation = app.SilentOperation; } catch (Exception) { }
                try { flags._userInteractionDisabled = app.UserInterfaceManager.UserInteractionDisabled; } catch (Exception) { }
                return flags;
            }

            public void Restore(Inventor.Application app)
            {
                try { if (_screenUpdating.HasValue && app.ScreenUpdating != _screenUpdating.Value) app.ScreenUpdating = _screenUpdating.Value; } catch (Exception) { }
                try { if (_silentOperation.HasValue && app.SilentOperation != _silentOperation.Value) app.SilentOperation = _silentOperation.Value; } catch (Exception) { }
                try { if (_userInteractionDisabled.HasValue && app.UserInterfaceManager.UserInteractionDisabled != _userInteractionDisabled.Value) app.UserInterfaceManager.UserInteractionDisabled = _userInteractionDisabled.Value; } catch (Exception) { }
            }
        }

        /// <summary>
        /// Full file name and dirty flag of every open document except the active one (by internal name), or null
        /// if the document list itself cannot be read. A document whose properties cannot be read is recorded as such.
        /// </summary>
        private List<DocumentState> SnapshotOtherDocuments(string activeInternalName)
        {
            try
            {
                var states = new List<DocumentState>();
                foreach (_Document d in _app.Documents)
                {
                    try
                    {
                        if (activeInternalName != null && d.InternalName == activeInternalName) continue;
                        states.Add(new DocumentState(d.FullFileName, d.Dirty));
                    }
                    catch (Exception)
                    {
                        states.Add(new DocumentState("<unreadable document>", true));
                    }
                }
                return states;
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>
        /// Runs the script and immediately turns any exception into a string, so no reference into the
        /// collectible script AssemblyLoadContext outlives this call and the context can unload.
        /// </summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        private ScriptRun Execute(ScriptCompileResult compiled, IReadOnlyDictionary<string, string> args)
        {
            try
            {
                ScriptExecutionResult result = ScriptExecutor.Execute(compiled, _app, args);
                return new ScriptRun
                {
                    Output = ToolRules.CapScriptText(result.Output ?? string.Empty),
                    ReturnValue = ToolRules.CapScriptText(result.ReturnValue),
                    Error = result.Exception == null ? null : FormatException(result.Exception, result.ScriptLine)
                };
            }
            catch (Exception ex)
            {
                return new ScriptRun { Output = string.Empty, Error = FormatException(ex, null) };
            }
        }

        private static string FormatException(Exception ex, int? line)
            => ex.GetType().FullName + ": " + ex.Message + (line.HasValue ? " (script line " + line.Value + ")" : string.Empty);

        /// <summary>
        /// Ends or aborts the script transaction. If End fails, a best-effort Abort follows so the transaction is
        /// not left open; the error says whether that rollback worked. A failed Abort is reported as possibly still open.
        /// </summary>
        private static void FinishTransaction(Transaction transaction, string outcome, ScriptRun run)
        {
            if (transaction == null) return;
            bool committing = outcome == "committed";
            try
            {
                if (committing) transaction.End();
                else transaction.Abort();
            }
            catch (Exception finishError)
            {
                string rollbackError = null;
                if (committing)
                {
                    try { transaction.Abort(); }
                    catch (Exception ex) { rollbackError = ex.Message; }
                }
                throw new ToolException(PipeErrorCodes.Unsupported,
                    ToolRules.DescribeTransactionFailure(committing, finishError.Message, rollbackError) + RunDetails(run, includeError: true));
            }
        }

        /// <summary>Script error, output and return value appended to an error message so nothing the script reported is lost.</summary>
        private static string RunDetails(ScriptRun run, bool includeError)
        {
            string text = string.Empty;
            if (includeError && run.Error != null) text += "\nScript error: " + run.Error;
            if (run.Warning != null) text += "\nWarning: " + run.Warning;
            if (!string.IsNullOrEmpty(run.Output)) text += "\nOutput:\n" + run.Output;
            if (run.ReturnValue != null) text += "\nReturn value: " + run.ReturnValue;
            return text;
        }

        private static bool? DirtyChanged(_Document doc, bool dirtyBefore)
        {
            if (doc == null) return null;
            try { return doc.Dirty != dirtyBefore; }
            catch (Exception) { return null; } // the script may have closed the document
        }

        // ---- document ----

        private McpToolResult Document(JsonElement obj)
        {
            string operation = ToolArgs.RequireString(obj, "operation");
            switch (operation)
            {
                case "open": return Open(ToolArgs.RequireString(obj, "path"));
                case "close":
                    return Close(ToolArgs.GetBool(obj, "userConfirmedSaveAndClose"), ToolArgs.GetBool(obj, "userConfirmedCloseWithoutSave"));
                case "save": return Save();
                default:
                    throw new ToolArgumentException($"Unknown document operation '{operation}'. Use 'open', 'close' or 'save'.", "operation");
            }
        }

        private McpToolResult Open(string path)
        {
            if (!IOFile.Exists(path))
                throw new ToolArgumentException($"File not found: {path}", "path");
            _Document doc = _app.Documents.Open(path, true);
            ((Document)doc).Activate();
            return McpToolResult.Json(new
            {
                success = true,
                name = doc.DisplayName,
                path = doc.FullFileName,
                type = ToolRules.DescribeDocumentType(doc.DocumentType)
            });
        }

        private McpToolResult Close(bool confirmedSave, bool confirmedDiscard)
        {
            _Document doc = RequireActiveDocument();
            string name = doc.DisplayName;
            CloseAction action = ToolRules.DecideClose(doc.Dirty, confirmedSave, confirmedDiscard);
            switch (action)
            {
                case CloseAction.ConfirmationRequired:
                    throw new ToolException(PipeErrorCodes.ConfirmationRequired, confirmedSave && confirmedDiscard
                        ? $"'{name}' has unsaved changes and both confirmation flags were set; ask the user whether to save or discard, then set exactly one."
                        : $"'{name}' has unsaved changes. Ask the user whether to save or discard them, then retry with userConfirmedSaveAndClose or userConfirmedCloseWithoutSave.");
                case CloseAction.SaveAndClose:
                    Silently(() => { SaveOrThrow(doc); doc.Close(true); });
                    break;
                case CloseAction.DiscardAndClose:
                case CloseAction.Close:
                    Silently(() => doc.Close(true));
                    break;
            }
            return McpToolResult.Json(new
            {
                success = true,
                name,
                action = action == CloseAction.SaveAndClose ? "saved and closed"
                    : action == CloseAction.DiscardAndClose ? "closed without saving"
                    : "closed"
            });
        }

        internal McpToolResult Save()
        {
            _Document doc = RequireActiveDocument();
            bool written = doc.Dirty;
            Silently(() => SaveOrThrow(doc));
            return McpToolResult.Json(new { success = true, name = doc.DisplayName, path = doc.FullFileName, written });
        }

        private static void SaveOrThrow(_Document doc)
        {
            // A never-saved document would make Inventor show a Save As dialog on the UI thread; refuse instead.
            if (string.IsNullOrEmpty(doc.FullFileName))
                throw new ToolException(PipeErrorCodes.Unsupported,
                    $"'{doc.DisplayName}' has never been saved; Save As is not supported by this tool. Ask the user to save it in Inventor.");

            var references = new List<Document>();
            foreach (Document reference in doc.AllReferencedDocuments) references.Add(reference);
            var neverSaved = new List<string>();
            foreach (Document reference in references)
                if (string.IsNullOrEmpty(reference.FullFileName)) neverSaved.Add(reference.DisplayName);
            ThrowIfViolated(ToolRules.CheckBeforeSave(doc.DisplayName, neverSaved));

            string path = doc.FullFileName;
            bool wasDirty = doc.Dirty;
            DateTime? before = LastWrite(path);
            doc.Save();

            var dirtyReferences = new List<string>();
            foreach (Document reference in references)
                if (reference.Dirty && !IsReadOnlyFile(reference.FullFileName)) dirtyReferences.Add(reference.DisplayName);
            ThrowIfViolated(ToolRules.CheckAfterSave(doc.DisplayName, wasDirty, before, LastWrite(path), doc.Dirty, dirtyReferences));
        }

        private static void ThrowIfViolated(ToolRuleViolation violation)
        {
            if (violation != null) throw new ToolException(violation.Code, violation.Message);
        }

        private static DateTime? LastWrite(string path)
            => IOFile.Exists(path) ? IOFile.GetLastWriteTimeUtc(path) : (DateTime?)null;

        // Content Center and other library parts are read-only, so a save cannot write them.
        private static bool IsReadOnlyFile(string path)
            => IOFile.Exists(path) && (IOFile.GetAttributes(path) & System.IO.FileAttributes.ReadOnly) != 0;

        /// <summary>Runs Save/Close with <c>Application.SilentOperation</c> on, so no prompt can block Inventor's UI thread.</summary>
        private void Silently(Action action)
        {
            bool previous = _app.SilentOperation;
            _app.SilentOperation = true;
            try { action(); }
            finally { _app.SilentOperation = previous; }
        }

        private _Document RequireActiveDocument()
            => _app.ActiveDocument ?? throw new ToolException(PipeErrorCodes.NoActiveDocument, "No active document.");
    }
}

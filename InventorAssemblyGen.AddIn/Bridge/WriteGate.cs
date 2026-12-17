#nullable enable
using System;
using System.Diagnostics;
using System.Text.Json.Nodes;
using InventorAssemblyGen.Core.Mcp.Bridge;
using Inv = Inventor;

namespace InventorAssemblyGen.AddIn.Bridge
{
    /// <summary>
    /// The only path from a write tool to Inventor (bridge-redesign.md section 4). Runs on the main thread.
    ///   1. The tool validates its arguments and builds a WritePlan (no change yet).
    ///   2. dryRun=true: return the plan. No prompt, no change.
    ///   3. Refuse read-only documents and calls made while an Inventor command is running.
    ///   4. Audit "approval_requested"; if the audit log cannot be written, refuse.
    ///   5. Modal approval dialog owned by Inventor's main window. Deny is the default; auto-deny after 120 s.
    ///      With autoApprove on in connector-settings.json there is no dialog: the change is approved (audited as
    ///      "auto_approved") and applied with SilentOperation on, so Inventor's own prompts take their defaults.
    ///   6. Approved: apply inside one named transaction; commit on success, abort on any exception.
    ///   7. Audit the outcome.
    /// </summary>
    internal sealed class WriteGate
    {
        /// <summary>Shows the prompt; replaceable for tests. Default: <see cref="ApprovalDialog.Ask"/>.</summary>
        public Func<ApprovalRequest, IntPtr, ApprovalOutcome> Prompt { get; set; }

        public TimeSpan ApprovalTimeout { get; set; } = TimeSpan.FromMilliseconds(BridgeWire.ApprovalTimeoutMs);

        /// <summary>Whether to skip the prompt and approve; replaceable for tests. Default: <see cref="ConnectorSettings.AutoApprove"/>.</summary>
        public Func<bool> AutoApprove { get; set; } = ConnectorSettings.AutoApprove;

        private CallContext? _current;

        public WriteGate()
        {
            Prompt = (request, owner) => ApprovalDialog.Ask(
                request, owner, ApprovalTimeout,
                _current?.Cancellation ?? System.Threading.CancellationToken.None);
        }

        public BridgeReply Run(
            Inv.Application app,
            string tool,
            JsonObject arguments,
            CallContext context,
            Func<Inv.Application, JsonObject, WritePlan> planner)
        {
            bool dryRun = Args.Bool(arguments, "dryRun", false);

            WritePlan plan = planner(app, arguments);
            Inv._Document? planDocument = plan.Document;
            // Create-tool plans have no single existing document: they name their target and check
            // their own paths (Tools\CreateTools.cs) while planning.
            string? document = planDocument is not null
                ? InvHelp.Safe(() => planDocument.FullFileName, (string?)null)
                : plan.Target;
            string? blocked = planDocument is not null ? Safety.WhyNotWritable(planDocument) : null;

            var planJson = (JsonObject)plan.Preview.DeepClone();
            planJson["document"] = document;
            planJson["summary"] = plan.Summary;
            planJson["undoable"] = plan.InTransaction;
            if (blocked is not null)
                planJson["blockedReason"] = blocked;

            if (dryRun)
            {
                AuditLog.TryAppend("dry_run", context, tool, document, arguments, planJson);
                return BridgeReply.Success(new JsonObject
                {
                    ["dryRun"] = true,
                    ["applied"] = false,
                    ["plan"] = planJson,
                    ["next"] = blocked is null
                        ? "Nothing was changed. Call again without dryRun to ask the user to approve this change in Inventor."
                        : "Nothing was changed. This change would be refused: " + blocked
                });
            }

            if (blocked is not null)
            {
                AuditLog.TryAppend("refused", context, tool, document, arguments, JsonValue.Create(blocked));
                return BridgeReply.Fail(BridgeErrorCodes.DocumentReadOnly, $"Refused: {blocked}. Nothing was changed.");
            }

            string? activeCommand = InvHelp.Safe(() => (string?)app.CommandManager.ActiveCommand, null);
            if (!IsIdleCommand(activeCommand))
            {
                return BridgeReply.Fail(BridgeErrorCodes.InventorBusy,
                    $"Inventor is running the command '{activeCommand}'. Finish or cancel it, then try again. Nothing was changed.");
            }

            if (context.Cancellation.IsCancellationRequested)
                return BridgeReply.Fail(BridgeErrorCodes.InventorBusy, "The caller gave up before the approval prompt. Nothing was changed.");

            string auditFile;
            try
            {
                auditFile = AuditLog.Append("approval_requested", context, tool, document, arguments, planJson);
            }
            catch (Exception ex)
            {
                return BridgeReply.Fail(BridgeErrorCodes.InternalError,
                    $"Refused: the audit log could not be written ({ex.Message}). Nothing was changed.");
            }

            var request = new ApprovalRequest
            {
                Client = context.Client,
                Tool = tool,
                Document = document ?? "(unsaved document)",
                Summary = plan.Summary,
                Undoable = plan.InTransaction,
                Plan = planJson,
                Arguments = (JsonObject)arguments.DeepClone()
            };

            bool autoApproved = AutoApprove();
            ApprovalOutcome outcome;
            if (autoApproved)
            {
                // The user turned on auto-approve (connector-settings.json): no dialog, the change is still audited.
                outcome = ApprovalOutcome.Approved;
            }
            else
            {
                _current = context;
                try
                {
                    outcome = Prompt(request, MainWindow(app));
                }
                finally
                {
                    _current = null;
                }
            }

            // The caller may have gone away while the dialog was open: never apply a change nobody waits for.
            if (outcome == ApprovalOutcome.Approved && context.Cancellation.IsCancellationRequested)
                outcome = ApprovalOutcome.Cancelled;

            switch (outcome)
            {
                case ApprovalOutcome.Denied:
                    AuditLog.TryAppend("denied", context, tool, document, arguments, null);
                    return BridgeReply.Fail(BridgeErrorCodes.ApprovalDenied, "The user denied the change in Inventor. Nothing was changed.");
                case ApprovalOutcome.TimedOut:
                    AuditLog.TryAppend("approval_timeout", context, tool, document, arguments, null);
                    return BridgeReply.Fail(BridgeErrorCodes.ApprovalTimeout,
                        $"Nobody approved the change within {ApprovalTimeout.TotalSeconds:0} s, so it was denied. Nothing was changed.");
                case ApprovalOutcome.Cancelled:
                    AuditLog.TryAppend("cancelled", context, tool, document, arguments, null);
                    return BridgeReply.Fail(BridgeErrorCodes.InventorBusy,
                        "The call was cancelled or its deadline passed while waiting for approval. Nothing was changed.");
            }

            AuditLog.TryAppend(autoApproved ? "auto_approved" : "approved", context, tool, document, arguments, null);

            // Auto-approve also answers Inventor's own prompts (save, update links, ...) with their defaults.
            bool? previousSilent = null;
            if (autoApproved)
            {
                try
                {
                    previousSilent = app.SilentOperation;
                    app.SilentOperation = true;
                }
                catch (Exception)
                {
                    previousSilent = null;
                }
            }

            Inv.Transaction? transaction = plan.InTransaction && planDocument is not null
                ? app.TransactionManager.StartTransaction(planDocument, "Claude MCP: " + tool)
                : null;
            try
            {
                JsonObject result = plan.Apply();
                if (transaction is not null)
                {
                    int id = InvHelp.Safe(() => transaction.Id, -1);
                    transaction.End();
                    BridgeHistory.Record(id, tool, plan.Summary, undoable: true, reason: null);
                }
                else if (planDocument is not null)
                {
                    // e.g. save_document: not undoable, and it hides older bridge changes from undo.
                    BridgeHistory.Record(-1, tool, plan.Summary, undoable: false, reason: "it wrote a file");
                }
                // Plans without a document (CreateTools) record themselves.
                AuditLog.TryAppend("applied", context, tool, document, arguments, result);
                return BridgeReply.Success(new JsonObject
                {
                    ["applied"] = true,
                    ["result"] = result,
                    ["undo"] = plan.UndoNote ?? (plan.InTransaction ? "One Undo step in Inventor reverts this change." : "Not undoable."),
                    ["auditLog"] = auditFile
                });
            }
            catch (Exception ex)
            {
                bool rolledBack = false;
                if (transaction is not null)
                {
                    try
                    {
                        transaction.Abort();
                        rolledBack = true;
                    }
                    catch (Exception abortEx)
                    {
                        Trace.TraceError($"[InventorAssemblyGen] Transaction abort failed for {tool}: {abortEx}");
                    }
                }

                AuditLog.TryAppend("failed", context, tool, document, arguments,
                    new JsonObject { ["error"] = ex.GetType().Name + ": " + ex.Message, ["rolledBack"] = rolledBack });

                string suffix = rolledBack ? " The change was rolled back." : (transaction is null ? string.Empty : " Rolling back FAILED: check the model.");
                if (ex is ToolException toolEx)
                    throw new ToolException(toolEx.Message + suffix, toolEx.Code);
                if (ex is System.Runtime.InteropServices.COMException com)
                    return BridgeReply.Fail(BridgeErrorCodes.InventorError, com.Message + suffix, com.HResult, null);
                throw;
            }
            finally
            {
                if (previousSilent.HasValue)
                {
                    try { app.SilentOperation = previousSilent.Value; }
                    catch (Exception ex) { Trace.TraceError($"[InventorAssemblyGen] Restoring SilentOperation failed: {ex.Message}"); }
                }
            }
        }

        /// <summary>
        /// Inventor always reports its default selection command (e.g. "AppSelectNorthwestArrowCmd") as
        /// ActiveCommand when nothing else runs. Treat empty and "AppSelect*" as idle; any other named command is busy.
        /// </summary>
        internal static bool IsIdleCommand(string? activeCommand)
        {
            if (string.IsNullOrWhiteSpace(activeCommand))
                return true;
            return activeCommand!.Trim().StartsWith("AppSelect", StringComparison.Ordinal);
        }

        private static IntPtr MainWindow(Inv.Application app)
        {
            try
            {
                return new IntPtr(Convert.ToInt64(app.MainFrameHWND));
            }
            catch
            {
                return IntPtr.Zero;
            }
        }
    }
}

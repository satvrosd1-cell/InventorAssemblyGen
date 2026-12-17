using System;
using System.Collections.Generic;
using System.Text.Json;
using Inventor;
using InventorAssemblyGen.Core.Mcp;

namespace InventorAssemblyGen.AddIn.Mcp
{
    /// <summary>
    /// <c>inventor_update</c>: undo/redo via <c>TransactionManager.UndoTransaction/RedoTransaction</c> (spec §3.2).
    /// The 2027 interop has no CanUndo/CanRedo members. Availability is decided by
    /// <see cref="ToolRules.CheckUndoTarget"/> over <c>CommittedTransactions</c> / <c>UndoneTransactions</c>, so undo/redo
    /// only ever acts on the active document and never undoes the document's own creation/open transaction.
    /// </summary>
    internal sealed class InventorUpdateTools
    {
        private readonly Inventor.Application _app;

        public InventorUpdateTools(Inventor.Application app)
        {
            _app = app;
        }

        public McpToolResult Handle(JsonElement args)
        {
            string featureType = ToolArgs.RequireString(args, "featureType");
            bool undo;
            if (featureType == "undo") undo = true;
            else if (featureType == "redo") undo = false;
            else throw new ToolArgumentException($"Unknown featureType '{featureType}'. Use 'undo' or 'redo'.", "featureType");

            TransactionManager tm = _app.TransactionManager;
            Document active = _app.ActiveDocument;
            int committedBefore = tm.CommittedTransactions.Count;
            int undoneBefore = tm.UndoneTransactions.Count;

            ToolRuleViolation violation = ToolRules.CheckUndoRedo(
                active != null, undo ? committedBefore : undoneBefore, undo, ToolRules.ReadActiveCommand(() => _app.CommandManager.ActiveCommand));
            if (violation != null)
                throw new ToolException(violation.Code, violation.Message);

            string activeKey = DocumentKey(active);
            violation = ToolRules.CheckUndoTarget(undo, Snapshot(undo ? tm.CommittedTransactions : tm.UndoneTransactions), activeKey);
            if (violation != null)
                throw new ToolException(violation.Code, violation.Message);

            if (undo) tm.UndoTransaction();
            else tm.RedoTransaction();

            int committedAfter = tm.CommittedTransactions.Count;
            int undoneAfter = tm.UndoneTransactions.Count;
            if (committedAfter == committedBefore && undoneAfter == undoneBefore)
                throw new ToolException(PipeErrorCodes.Unsupported,
                    $"Inventor accepted the {featureType} request but its transaction lists did not change, so the {featureType} could not be confirmed.");

            var state = ToolRules.ReadUndoState(
                () => ToolRules.CheckUndoTarget(true, Snapshot(tm.CommittedTransactions), activeKey) == null,
                () => ToolRules.CheckUndoTarget(false, Snapshot(tm.UndoneTransactions), activeKey) == null);
            return ToolArgs.JsonWithNulls(new
            {
                success = true,
                message = undo ? "Undid the last transaction." : "Redid the last undone transaction.",
                canUndo = state.CanUndo,
                canRedo = state.CanRedo,
                warning = state.Warning
            });
        }

        /// <summary>(Id, document key) of every transaction; a transaction whose document cannot be read gets a null key.</summary>
        private static IReadOnlyList<(int Id, string DocKey)> Snapshot(TransactionsEnumerator transactions)
        {
            var list = new List<(int Id, string DocKey)>();
            foreach (Transaction t in transactions)
            {
                string key = null;
                try { key = DocumentKey(t.Document); }
                catch (Exception) { key = null; }
                list.Add((t.Id, key));
            }
            return list;
        }

        /// <summary>Document identity for undo/redo: <c>InternalName</c> (unique per document, also for unsaved ones); null if unreadable.</summary>
        private static string DocumentKey(_Document document)
        {
            if (document == null) return null;
            try { return document.InternalName; }
            catch (Exception) { return null; }
        }

        private static string DocumentKey(Document document)
        {
            if (document == null) return null;
            try { return document.InternalName; }
            catch (Exception) { return null; }
        }
    }
}

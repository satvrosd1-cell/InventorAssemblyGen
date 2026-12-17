// Engine of the general modelling tools (catalog: Contracts\BridgeToolCatalog.General.cs).
// Every modelling/export tool is a batch: planning validates all operations in order against a
// simulated state (documents, sketches and their entity ids, features, work features,
// occurrences, parameters) without changing anything; WriteGate shows the plan (dryRun) or asks
// the user ONCE; ApplyAll then runs: open phase -> modelling inside ONE global transaction ->
// commit -> file phase (new documents written, saves, save-as, close, export). The first failure
// stops the batch and Rollback undoes everything the batch did.
// Per-tool planning: OpPlanners.cs. Inventor calls: InventorModelBackend.cs (behind IModelBackend,
// so this engine is tested without Inventor by merge-work\BridgeHarness).
#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using InventorAssemblyGen.Core.Mcp.Bridge;
using Inv = Inventor;

namespace InventorAssemblyGen.AddIn.Bridge
{
    /// <summary>The Inventor side of the modelling tools. Handles are opaque Inventor objects.</summary>
    internal interface IModelBackend
    {
        /// <summary>Loaded document whose FullFileName equals <paramref name="fullPath"/>, or null.</summary>
        object? FindLoaded(string fullPath);

        /// <summary>"part", "assembly", "drawing" or another type name.</summary>
        string KindOf(object document);

        /// <summary>
        /// Names in a document by category: "feature", "sketch", "workplane", "workaxis", "occurrence",
        /// "parameter", or "sketchids:&lt;sketch&gt;" (entries "id=kind" registered by earlier bridge calls).
        /// </summary>
        ICollection<string> Names(object document, string category);

        bool IsDirty(object document);

        /// <summary>Suppresses Inventor dialogs until disposed.</summary>
        IDisposable Silent();

        object CreateDocument(bool assembly, bool visible);
        object Open(string path, bool visible);
        void SaveAs(object document, string path, bool copy);
        void Save(object document);
        void Close(object document);

        object StartGlobalTransaction(object anchor, string name);
        int TransactionId(object transaction);
        void EndTransaction(object transaction);
        void AbortTransaction(object transaction);
        int? LastCommittedTransactionId();
        void UndoLast();

        /// <summary>
        /// One modelling operation on <paramref name="document"/> with normalised arguments
        /// <paramref name="exec"/> (built by OpPlanners). <paramref name="related"/>: the definition
        /// document of add_occurrence when it was created in the same batch.
        /// </summary>
        JsonObject Model(string op, object document, JsonObject exec, object? related);

        /// <summary>An existing write tool (WriteTools.cs) run inside a batch; batch documents are resolvable by path.</summary>
        JsonObject ExistingTool(string tool, JsonObject arguments, IReadOnlyDictionary<string, object> batchDocuments);

        /// <summary>Writes <paramref name="document"/> to <paramref name="path"/>: 'step', 'ipt', 'iam', 'pdf' or 'dwg'.</summary>
        void Export(string format, object document, string path);

        /// <summary>
        /// Read-only Content Center lookup: the category path, the family and exactly one row matching
        /// <paramref name="row"/> must exist. Returns a short description of the row; throws ToolException otherwise.
        /// </summary>
        string ResolveContentCenterRow(string[] categoryPath, string family, IReadOnlyList<(string Column, string Value)> row);
    }

    /// <summary>Changes this bridge made in this Inventor session, newest last (for undo_last_bridge_operation).</summary>
    internal static class BridgeHistory
    {
        internal sealed class Entry
        {
            public int TransactionId;
            public string Tool = string.Empty;
            public string Summary = string.Empty;
            public bool Undoable;
            public string? Reason;
        }

        private static readonly List<Entry> Entries = new List<Entry>();

        public static void Record(int transactionId, string tool, string summary, bool undoable, string? reason)
        {
            lock (Entries)
            {
                Entries.Add(new Entry { TransactionId = transactionId, Tool = tool, Summary = summary, Undoable = undoable && transactionId >= 0, Reason = reason });
                if (Entries.Count > 500)
                    Entries.RemoveAt(0);
            }
        }

        public static Entry? Last
        {
            get { lock (Entries) return Entries.Count > 0 ? Entries[Entries.Count - 1] : null; }
        }

        public static void Remove(Entry entry)
        {
            lock (Entries) Entries.Remove(entry);
        }

        internal static void Clear()
        {
            lock (Entries) Entries.Clear();
        }
    }

    internal enum OpPhase
    {
        Open = 0,
        Model = 1,
        File = 2
    }

    /// <summary>One validated operation of a batch.</summary>
    internal sealed class PlannedOp
    {
        public int Index;
        public string Tool = string.Empty;
        public string Summary = string.Empty;
        public JsonObject Preview = new JsonObject();
        public OpPhase Phase = OpPhase.Model;
        public Func<BatchRuntime, JsonObject> Apply = _ => new JsonObject();
    }

    /// <summary>What a document will contain after each planned operation.</summary>
    internal sealed class DocPlan
    {
        private readonly Func<string, ICollection<string>>? _read;
        private readonly Dictionary<string, HashSet<string>> _names = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        private readonly Dictionary<string, Dictionary<string, string>> _sketchIds = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);

        public DocPlan(string path, string kind, Func<string, ICollection<string>>? read)
        {
            Path = path;
            Kind = kind;
            _read = read;
        }

        public string Path { get; }
        public string Kind { get; }
        public bool CreatedInBatch;
        public bool OpenedInBatch;
        public bool Closed;

        /// <summary>Changed by an earlier operation of the batch (so it has unsaved changes afterwards).</summary>
        public bool Modified;

        public HashSet<string> Names(string category)
        {
            if (!_names.TryGetValue(category, out HashSet<string>? set))
            {
                set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                if (_read is not null)
                    set.UnionWith(_read(category));
                _names[category] = set;
            }
            return set;
        }

        /// <summary>Entity ids of a sketch (id -> 'line', 'circle', 'arc', 'point', 'rectangle', 'polyline').</summary>
        public Dictionary<string, string> SketchIds(string sketch)
        {
            if (!_sketchIds.TryGetValue(sketch, out Dictionary<string, string>? ids))
            {
                ids = new Dictionary<string, string>(StringComparer.Ordinal);
                if (_read is not null)
                {
                    foreach (string entry in _read("sketchids:" + sketch))
                    {
                        int eq = entry.IndexOf('=');
                        if (eq > 0)
                            ids[entry.Substring(0, eq)] = entry.Substring(eq + 1);
                    }
                }
                _sketchIds[sketch] = ids;
            }
            return ids;
        }
    }

    /// <summary>Planning state of one batch. Nothing here changes Inventor.</summary>
    internal sealed class PlanState
    {
        public PlanState(IModelBackend backend, bool global)
        {
            Backend = backend;
            Global = global;
        }

        public IModelBackend Backend { get; }
        public bool Global { get; }
        public readonly Dictionary<string, DocPlan> Docs = new Dictionary<string, DocPlan>(StringComparer.OrdinalIgnoreCase);
        public readonly List<string> Created = new List<string>();
        public readonly List<string> Opened = new List<string>();
        public readonly List<string> FileTargets = new List<string>();
        public readonly Dictionary<string, int> Counts = new Dictionary<string, int>(StringComparer.Ordinal);
        public bool FilePhaseStarted;

        /// <summary>Document known to the batch or loaded in Inventor; null if neither.</summary>
        public DocPlan? Doc(string path)
        {
            if (Docs.TryGetValue(path, out DocPlan? doc))
                return doc;
            object? loaded = Backend.FindLoaded(path);
            if (loaded is null)
                return null;
            doc = new DocPlan(path, Backend.KindOf(loaded), category => Backend.Names(loaded, category));
            Docs[path] = doc;
            return doc;
        }

        public void Count(string tool) => Counts[tool] = Counts.TryGetValue(tool, out int n) ? n + 1 : 1;
    }

    /// <summary>State while a batch is applied, so it can be rolled back.</summary>
    internal sealed class BatchRuntime
    {
        public BatchRuntime(IModelBackend backend, bool global)
        {
            B = backend;
            Global = global;
        }

        public IModelBackend B { get; }
        public bool Global { get; }
        public readonly Dictionary<string, object> Docs = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        public readonly List<(string Path, object Doc, bool Assembly, bool Overwrite)> Created = new List<(string, object, bool, bool)>();
        public readonly List<(string Path, object Doc)> Opened = new List<(string, object)>();
        public readonly HashSet<object> ClosedByBatch = new HashSet<object>(ReferenceEqualityComparer.Instance);
        public readonly List<string> NewFiles = new List<string>();
        public readonly List<string> NewFolders = new List<string>();
        public readonly List<(string Backup, string Original)> Backups = new List<(string, string)>();
        public readonly List<string> Warnings = new List<string>();
        public object? Transaction;
        public int? CommittedTransactionId;
        public string TransactionState = "not started";
        public string BatchName = "Claude MCP: batch_apply";

        public object Doc(string path)
        {
            if (Docs.TryGetValue(path, out object? doc))
                return doc;
            object found = B.FindLoaded(path)
                ?? throw new ToolException($"'{path}' is no longer loaded in Inventor.", BridgeErrorCodes.DocumentNotFound);
            Docs[path] = found;
            return found;
        }

        public object? CreatedDoc(string path) =>
            Created.Where(c => string.Equals(c.Path, path, StringComparison.OrdinalIgnoreCase)).Select(c => c.Doc).FirstOrDefault();

        /// <summary>Global mode: starts the one transaction, anchored on the first document the batch models in.</summary>
        public void EnsureTransaction(object anchor)
        {
            if (!Global || TransactionState != "not started")
                return;
            try
            {
                Transaction = B.StartGlobalTransaction(anchor, BatchName);
                TransactionState = "started";
            }
            catch (Exception ex)
            {
                TransactionState = "unavailable";
                Warnings.Add("Inventor refused a global transaction (" + ex.Message + "); the batch ran without one. Rollback still closes and deletes what the batch created.");
            }
        }

        /// <summary>
        /// Writes a file through <paramref name="write"/>, recording what rollback needs: new folders,
        /// the new file, and a backup of a file it replaces (overwrite) or updates in place (save).
        /// </summary>
        public void WriteFile(string path, bool mayReplace, Action write)
        {
            if (!CreatePolicy.IsWritable(path))
                throw new ToolException($"Refusing to write outside the allowlisted folders: '{path}'.", BridgeErrorCodes.PathNotAllowed);

            string folder = Path.GetDirectoryName(path)!;
            var missing = new List<string>();
            for (string? f = folder; f is not null && !Directory.Exists(f); f = Path.GetDirectoryName(f))
                missing.Add(f);
            Directory.CreateDirectory(folder);
            missing.Reverse();
            NewFolders.AddRange(missing);

            bool existed = File.Exists(path);
            if (existed)
            {
                if (!mayReplace)
                    throw new ToolException($"'{path}' appeared on disk after planning; refusing to overwrite it.");
                string backupDir = Path.Combine(folder, "_replaced");
                Directory.CreateDirectory(backupDir);
                string backup = Path.Combine(backupDir,
                    Path.GetFileNameWithoutExtension(path) + "." + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture) + Path.GetExtension(path));
                File.Copy(path, backup);
                Backups.Add((backup, path));
            }

            write();
            if (!existed)
                NewFiles.Add(path);
        }
    }

    internal static partial class CreateTools
    {
        /// <summary>Tools implemented here (single call = batch of one). Declared before Planners: static fields initialise in order.</summary>
        public static readonly string[] OwnTools =
        {
            "create_document", "open_document", "save_document_as", "close_document",
            "create_sketch", "add_sketch_entities", "add_sketch_constraints", "add_sketch_dimensions",
            "extrude", "revolve", "hole", "fillet", "chamfer", "create_work_plane",
            "set_user_parameters", "set_iproperties", "add_occurrence", "place_content_center_part", "export_model", "export_drawing",
            "sheet_metal_convert", "sheet_metal_face", "sheet_metal_contour_flange", "sheet_metal_flange", "sheet_metal_cut", "sheet_metal_corner_round", "sheet_metal_flat_pattern",
            "create_drawing", "insert_fastener", "add_bolted_connection", "convert_to_weldment", "add_fillet_weld", "add_welding_symbol", "add_frame_member", "frame_end_cut", "add_pipe_run", "add_parallel_key", "create_shaft", "create_spring", "create_spur_gear", "add_spline", "create_cam", "create_belt_drive", "add_o_ring", "create_bevel_gear", "create_worm_drive", "create_cylindrical_cam"
        };

        public static IReadOnlyDictionary<string, Func<Inv.Application, JsonObject, WritePlan>> Planners { get; } = BuildPlanners();

        private static Dictionary<string, Func<Inv.Application, JsonObject, WritePlan>> BuildPlanners()
        {
            var planners = new Dictionary<string, Func<Inv.Application, JsonObject, WritePlan>>(StringComparer.Ordinal);
            foreach (string tool in OwnTools)
            {
                string name = tool;
                planners[name] = (app, a) => BuildPlan(app, name, new List<(string, JsonObject)> { (name, WithoutDryRun(a)) }, "global");
            }
            planners["batch_apply"] = (app, a) => BatchPlanFor(app, a);
            planners["undo_last_bridge_operation"] = (app, a) => UndoPlan(app);
            return planners;
        }

        private static JsonObject WithoutDryRun(JsonObject a)
        {
            var copy = (JsonObject)a.DeepClone();
            copy.Remove("dryRun");
            return copy;
        }

        internal static WritePlan BatchPlanFor(object app, JsonObject a)
        {
            if (a["operations"] is not JsonArray items)
                throw new ToolException("'operations' must be an array.");
            if (items.Count == 0)
                throw new ToolException("'operations' is empty.");
            if (items.Count > CreatePaths.MaxBatch)
                throw new ToolException($"'operations' has {items.Count} items; at most {CreatePaths.MaxBatch} are allowed per batch.");

            string transaction = (Args.Str(a, "transaction") ?? "global").ToLowerInvariant();
            if (transaction is not ("global" or "none"))
                throw new ToolException("'transaction' must be 'global' or 'none'.");

            var ops = new List<(string, JsonObject)>();
            for (int i = 0; i < items.Count; i++)
            {
                if (items[i] is not JsonObject item)
                    throw new ToolException($"operations[{i}] must be an object {{\"tool\":...,\"arguments\":{{...}}}}.");
                foreach (KeyValuePair<string, JsonNode?> pair in item)
                {
                    if (pair.Key is not ("tool" or "arguments"))
                        throw new ToolException($"operations[{i}]: unknown field '{pair.Key}' (only 'tool' and 'arguments').");
                }
                string tool = Args.Str(item, "tool") ?? throw new ToolException($"operations[{i}].tool is required.");
                if (!GeneralTools.BatchableTools.Contains(tool, StringComparer.Ordinal))
                    throw new ToolException($"operations[{i}].tool '{tool}' is not allowed in a batch. Allowed: {string.Join(", ", GeneralTools.BatchableTools)}.");
                JsonObject args = item["arguments"] as JsonObject
                    ?? throw new ToolException($"operations[{i}].arguments must be an object.");
                if (args.ContainsKey("dryRun"))
                    throw new ToolException($"operations[{i}]: 'dryRun' belongs on batch_apply, not on an operation.");
                string? problem = BridgeToolCatalog.Find(tool)!.ValidateArguments(args);
                if (problem is not null)
                    throw new ToolException($"operations[{i}] ({tool}): {problem}");
                ops.Add((tool, (JsonObject)args.DeepClone()));
            }
            return BuildPlan(app, "batch_apply", ops, transaction);
        }

        /// <summary>Validates every operation in order and returns one plan for the gate. Changes nothing.</summary>
        internal static WritePlan BuildPlan(object app, string callTool, List<(string Tool, JsonObject Args)> ops, string transaction)
        {
            IModelBackend backend = CreatePolicy.BackendFactory(app);
            bool global = transaction == "global";
            var state = new PlanState(backend, global);
            var planned = new List<PlannedOp>();
            for (int i = 0; i < ops.Count; i++)
            {
                PlannedOp op;
                try
                {
                    op = PlanOne(state, ops[i].Tool, ops[i].Args);
                    if (op.Phase == OpPhase.File)
                        state.FilePhaseStarted = true;
                    else if (op.Phase == OpPhase.Model && state.FilePhaseStarted)
                        throw new ToolException("modelling operations must come before file operations (save, save as, close, export) in a batch.");
                }
                catch (ToolException ex) when (ops.Count > 1)
                {
                    throw new ToolException($"operations[{i}] ({ops[i].Tool}): {ex.Message}", ex.Code);
                }
                op.Index = i;
                op.Tool = ops[i].Tool;
                state.Count(op.Tool);
                planned.Add(op);
            }

            var counts = new JsonObject();
            foreach (KeyValuePair<string, int> c in state.Counts)
                counts[c.Key] = c.Value;
            var steps = new JsonArray();
            foreach (PlannedOp op in planned)
                steps.Add($"{op.Index + 1}. {op.Summary}");
            List<string> files = state.Created.Concat(state.FileTargets).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            bool writesFiles = files.Count > 0;

            var preview = new JsonObject
            {
                ["operations"] = planned.Count,
                ["counts"] = counts,
                ["transaction"] = transaction,
                ["documentsCreated"] = Strings(state.Created),
                ["documentsOpened"] = Strings(state.Opened),
                ["filesWritten"] = Strings(files),
                ["undoableAfterwards"] = !writesFiles,
                ["steps"] = steps
            };
            if (planned.Count == 1)
                preview["operation"] = planned[0].Preview.DeepClone();

            string countText = string.Join(", ", counts.Select(c => $"{c.Value} {c.Key}"));
            string summary = planned.Count == 1
                ? planned[0].Summary
                : $"Run {planned.Count} operations ({countText}) in one batch" + (writesFiles ? $"; writes {files.Count} file(s)." : ".");
            List<string> targets = state.Docs.Values.Select(d => d.Path).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            string target = targets.Count == 1 ? targets[0] : $"{targets.Count} documents";
            string undo = writesFiles
                ? "Writes files, so it cannot be undone as one Undo step. If any step fails, the batch rolls itself back."
                : "Modelling only: one transaction; undo_last_bridge_operation (or one Undo in Inventor) reverts it. If any step fails, it is rolled back.";
            if (planned.Any(p => p.Tool == "add_fillet_weld"))
                undo = "Inventor's own Fillet Weld command makes the weld after the call returns: undo it in Inventor (Ctrl+Z) or delete it from the Welds group. undo_last_bridge_operation cannot reach it.";

            return new WritePlan(target, summary, preview, undo, () => ApplyAll(backend, planned, global, callTool, summary, writesFiles));
        }

        private static JsonArray Strings(IEnumerable<string> items) =>
            new JsonArray(items.Select(p => (JsonNode)JsonValue.Create(p)!).ToArray());

        // ------------------------------------------------------------------ apply + rollback

        private static JsonObject ApplyAll(IModelBackend backend, List<PlannedOp> planned, bool global, string callTool, string summary, bool writesFiles)
        {
            var rt = new BatchRuntime(backend, global) { BatchName = "Claude MCP: " + callTool };
            var results = new JsonArray();
            PlannedOp? current = null;
            string stage = "apply";
            using (backend.Silent())
            {
                try
                {
                    IEnumerable<PlannedOp> order = planned.Where(p => p.Phase == OpPhase.Open)
                        .Concat(planned.Where(p => p.Phase == OpPhase.Model));
                    foreach (PlannedOp op in order)
                    {
                        current = op;
                        results.Add(Result(op, op.Apply(rt)));
                    }
                    current = null;

                    stage = "commit";
                    if (rt.Transaction is not null)
                    {
                        int id = backend.TransactionId(rt.Transaction);
                        backend.EndTransaction(rt.Transaction);
                        rt.Transaction = null;
                        rt.CommittedTransactionId = id;
                        rt.TransactionState = "committed";
                    }

                    stage = "file";
                    if (global)
                    {
                        // New documents get their files now: parts before assemblies.
                        foreach (var c in rt.Created.Where(c => !c.Assembly).Concat(rt.Created.Where(c => c.Assembly)))
                        {
                            var doc = c;
                            rt.WriteFile(doc.Path, doc.Overwrite, () => backend.SaveAs(doc.Doc, doc.Path, false));
                        }
                    }
                    foreach (PlannedOp op in planned.Where(p => p.Phase == OpPhase.File))
                    {
                        current = op;
                        results.Add(Result(op, op.Apply(rt)));
                    }
                    current = null;

                    bool undoable = !writesFiles && rt.CommittedTransactionId.HasValue;
                    BridgeHistory.Record(rt.CommittedTransactionId ?? -1, callTool, summary, undoable,
                        undoable ? null : writesFiles ? "it wrote files" : "it ran without an Inventor transaction");

                    return new JsonObject
                    {
                        ["operations"] = planned.Count,
                        ["transaction"] = rt.TransactionState,
                        ["filesWritten"] = Strings(rt.NewFiles),
                        ["replacedFilesKeptIn"] = rt.Backups.Count > 0 ? Strings(rt.Backups.Select(b => b.Backup)) : null,
                        ["undoable"] = undoable,
                        ["warnings"] = Strings(rt.Warnings),
                        ["results"] = results
                    };
                }
                catch (Exception ex)
                {
                    string rollback = Rollback(rt);
                    string where = current is not null
                        ? $"Step {current.Index + 1} ({current.Tool}: {current.Summary}) failed"
                        : $"The {stage} stage failed";
                    string message = ex is ToolException ? ex.Message : ex.GetType().Name + ": " + ex.Message;
                    string hint = global && (rt.TransactionState == "started" || stage == "commit" || rt.CommittedTransactionId.HasValue)
                        ? " If Inventor rejects this inside a global transaction, retry with transaction='none'."
                        : string.Empty;
                    throw new ToolException($"{where}: {message}. Rolled back: {rollback}.{hint}",
                        ex is ToolException te ? te.Code : BridgeErrorCodes.InventorError);
                }
            }
        }

        private static JsonObject Result(PlannedOp op, JsonObject r)
        {
            r["step"] = op.Index + 1;
            r["tool"] = op.Tool;
            return r;
        }

        /// <summary>Undoes what the batch did, best effort, newest first. Returns what was done.</summary>
        internal static string Rollback(BatchRuntime rt)
        {
            var done = new List<string>();
            if (rt.Transaction is not null)
            {
                try
                {
                    rt.B.AbortTransaction(rt.Transaction);
                    done.Add("transaction aborted");
                }
                catch (Exception ex)
                {
                    done.Add("transaction abort FAILED (" + ex.Message + ")");
                }
                rt.Transaction = null;
            }
            else if (rt.CommittedTransactionId.HasValue)
            {
                // Failure in the file phase: the modelling was committed. Undo it if it is still Inventor's newest transaction.
                try
                {
                    if (rt.B.LastCommittedTransactionId() == rt.CommittedTransactionId)
                    {
                        rt.B.UndoLast();
                        done.Add("committed modelling undone");
                    }
                    else
                    {
                        done.Add("committed modelling NOT undone (no longer Inventor's newest transaction)");
                    }
                }
                catch (Exception ex)
                {
                    done.Add("undo of the committed modelling FAILED (" + ex.Message + ")");
                }
            }

            int closed = 0, closeFailed = 0;
            foreach (var c in Enumerable.Reverse(rt.Created).Select(c => (c.Path, c.Doc)).Concat(Enumerable.Reverse(rt.Opened)))
            {
                if (rt.ClosedByBatch.Contains(c.Doc))
                    continue;
                try
                {
                    rt.B.Close(c.Doc);
                    closed++;
                }
                catch
                {
                    closeFailed++; // already closed by the abort, or still referenced
                }
            }
            done.Add($"{closed} document(s) closed without saving" + (closeFailed > 0 ? $", {closeFailed} could not be closed" : string.Empty));

            int deleted = 0;
            foreach (string file in Enumerable.Reverse(rt.NewFiles))
            {
                try
                {
                    if (CreatePolicy.IsWritable(file) && File.Exists(file))
                    {
                        File.Delete(file);
                        deleted++;
                    }
                }
                catch (Exception ex)
                {
                    done.Add($"could not delete '{file}' ({ex.Message})");
                }
            }
            done.Add($"{deleted} file(s) deleted");

            foreach (var b in Enumerable.Reverse(rt.Backups))
            {
                try
                {
                    File.Copy(b.Backup, b.Original, overwrite: true);
                    File.Delete(b.Backup);
                    done.Add($"restored '{b.Original}'");
                }
                catch (Exception ex)
                {
                    done.Add($"could not restore '{b.Original}' from '{b.Backup}' ({ex.Message})");
                }
            }

            foreach (string folder in Enumerable.Reverse(rt.NewFolders))
            {
                try
                {
                    if (Directory.Exists(folder) && !Directory.EnumerateFileSystemEntries(folder).Any())
                        Directory.Delete(folder);
                }
                catch
                {
                    // an empty folder left behind is harmless
                }
            }
            return string.Join("; ", done);
        }

        // ------------------------------------------------------------------ undo_last_bridge_operation

        private static WritePlan UndoPlan(object app)
        {
            IModelBackend backend = CreatePolicy.BackendFactory(app);
            BridgeHistory.Entry entry = BridgeHistory.Last
                ?? throw new ToolException("This bridge has made no change in this Inventor session.");
            if (!entry.Undoable)
                throw new ToolException($"The last bridge operation ({entry.Tool}: {entry.Summary}) cannot be undone this way: {entry.Reason ?? "not undoable"}.");
            int? newest = backend.LastCommittedTransactionId();
            if (newest != entry.TransactionId)
                throw new ToolException($"The last bridge operation ({entry.Tool}) is no longer Inventor's newest transaction (the model changed since). Undo it in Inventor if needed.");

            return new WritePlan($"Inventor undo list (transaction {entry.TransactionId})",
                $"Undo the last bridge operation: {entry.Tool}: {entry.Summary}",
                new JsonObject { ["tool"] = entry.Tool, ["summary"] = entry.Summary, ["transactionId"] = entry.TransactionId },
                "Redo in Inventor restores it.",
                () =>
                {
                    backend.UndoLast();
                    BridgeHistory.Remove(entry);
                    return new JsonObject { ["undone"] = entry.Tool, ["summary"] = entry.Summary };
                });
        }
    }
}

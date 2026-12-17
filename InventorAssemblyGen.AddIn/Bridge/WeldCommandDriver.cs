// Drives Inventor's own Fillet Weld command (WeldmentFilletWeldCmd) for add_fillet_weld: the Inventor API
// can read weld beads but has no call that creates one. Found on Inventor 2027.2 (2026-12-17):
// - the command is greyed out until the Welds group is in edit (Welds.Edit());
// - its dialog is a plain Win32 dialog; face set 1 is active when it opens, the "2" button (id 3255) switches
//   to face set 2, CommandManager.DoSelect picks faces into the active set, the leg edit (id 3800) takes
//   text like "5 mm", OK is id 1;
// - the dialog opens while we pump messages inside a bridge call, but the command only commits after OK
//   once control is back in Inventor's own main loop. So the bridge call submits the first weld and
//   returns; a DispatcherTimer on the main thread watches for the bead, names it, submits the next joint
//   and finally leaves the Welds group. LastStatus (shown by weld_report) says how the last job ended.
// The control ids are undocumented and may change between Inventor versions: every step checks what it
// needs and cancels the command with a clear error when the dialog is not what it expects.
#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;
using System.Windows.Threading;
using InventorAssemblyGen.Core.Mcp.Bridge;
using Inv = Inventor;
using static InventorAssemblyGen.AddIn.Bridge.InvHelp;

namespace InventorAssemblyGen.AddIn.Bridge
{
    internal sealed class FilletWeldJob
    {
        internal const string CommandName = "WeldmentFilletWeldCmd";
        internal const int IdFaceSetTwo = 3255;
        internal const int IdLeg = 3800;
        internal const int IdOk = 1;
        internal const int IdCancel = 2;
        internal const int IdIntermittentLength = 3359;
        internal const int IdIntermittentPitch = 3362;
        internal const int IdIntermittentGap = 3363;
        internal const int IdIntermittentNumber = 3360;

        private static bool IsShown(IntPtr dialog, int id)
        {
            IntPtr h = Native.GetDlgItem(dialog, id);
            return h != IntPtr.Zero && Native.IsWindowVisible(h);
        }
        internal const int IdStartOffset = 3256;
        internal const int IdEndOffset = 3247;
        internal const int IdWeldingSymbol = 2708;

        private static readonly TimeSpan DialogTimeout = TimeSpan.FromSeconds(15);
        private static readonly TimeSpan FinishTimeout = TimeSpan.FromSeconds(30);

        /// <summary>One weld to make: the two face sets (assembly proxies), leg and optional name.</summary>
        internal sealed record Weld(IReadOnlyList<object> SetOne, IReadOnlyList<object> SetTwo, double LegMm, string? Name, string Label,
            double LengthMm = 0, double PitchMm = 0, double StartOffsetMm = 0, double EndOffsetMm = 0, bool Symbol = false);

        private readonly JsonArray _failed = new JsonArray();

        private static FilletWeldJob? _running;

        /// <summary>How the last add_fillet_weld job ended (or that it still runs); null before the first one.</summary>
        internal static JsonObject? LastStatus { get; private set; }

        private readonly Inv.Application _app;
        private readonly Inv.WeldmentComponentDefinition _cd;
        private readonly Queue<Weld> _queue;
        private readonly JsonArray _done = new JsonArray();
        private bool _enteredWelds;
        private DispatcherTimer? _timer;
        private Weld? _current;
        private int _beadsBefore;
        private HashSet<string> _paramsBefore = new HashSet<string>(StringComparer.Ordinal);
        private Stopwatch _clock = new Stopwatch();

        public FilletWeldJob(Inv.Application app, Inv.WeldmentComponentDefinition cd, IEnumerable<Weld> welds)
        {
            _app = app;
            _cd = cd;
            _queue = new Queue<Weld>(welds);
        }

        /// <summary>
        /// Checks the state, enters the Welds group and submits the first weld (dialog filled, OK posted).
        /// Throws, with nothing changed, when that cannot be done; the rest finishes after the call returns.
        /// </summary>
        public void Start()
        {
            if (_running is not null)
            {
                // A second call (e.g. the next add_fillet_weld of a batch) while welds are still being made in the
                // same weldment: queue its welds behind them instead of refusing.
                if (!_running._finishing && ReferenceEquals(_running._cd.Document, _cd.Document))
                {
                    foreach (Weld weld in _queue)
                        _running._queue.Enqueue(weld);
                    LastStatus = _running.Status("running");
                    return;
                }
                throw new ToolException("An earlier add_fillet_weld is still running in Inventor. Wait a few seconds and check weld_report.", BridgeErrorCodes.InventorBusy);
            }
            if (!WriteGate.IsIdleCommand(Safe(() => (string?)_app.CommandManager.ActiveCommand, null)))
                throw new ToolException($"Inventor is running the command '{_app.CommandManager.ActiveCommand}'. Finish or cancel it, then try again.", BridgeErrorCodes.InventorBusy);

            var document = (Inv._Document)_cd.Document;
            if (!ReferenceEquals(Safe(() => (object?)_app.ActiveDocument, null), _cd.Document))
            {
                // The command works on the active document only.
                Safe(() => { ((dynamic)document).Activate(); return true; }, false);
                if (!ReferenceEquals(Safe(() => (object?)_app.ActiveDocument, null), _cd.Document))
                    throw new ToolException($"Open '{Safe(() => document.DisplayName, "the weldment")}' in a window and make it the active document: Inventor's Fillet Weld command works on the active document only.");
            }

            if (!Safe(() => _app.ActiveEditObject is Inv.Welds, false))
            {
                _cd.Welds.Edit();
                _enteredWelds = true;
            }
            try
            {
                Submit(_queue.Dequeue());
            }
            catch
            {
                LeaveWelds();
                throw;
            }
            _running = this;
            LastStatus = Status("running");
            _timer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher.CurrentDispatcher) { Interval = TimeSpan.FromMilliseconds(150) };
            _timer.Tick += (_, _) => Tick();
            _timer.Start();
        }

        /// <summary>Runs the command for one weld up to the posted OK.</summary>
        private void Submit(Weld weld)
        {
            if (weld.SetOne.Count == 0 || weld.SetTwo.Count == 0)
                throw new ToolException($"{weld.Label}: a fillet weld needs faces in both face sets.");
            Inv.ControlDefinition control;
            try
            {
                control = _app.CommandManager.ControlDefinitions[CommandName];
            }
            catch (COMException)
            {
                throw new ToolException($"This Inventor has no '{CommandName}' command.", BridgeErrorCodes.InventorError);
            }
            if (!control.Enabled)
                throw new ToolException("Inventor's Fillet Weld command is greyed out even in the Welds group. Check that the weldment is the active document and not in another edit mode.", BridgeErrorCodes.InventorError);

            // Auto-approve sets SilentOperation, which keeps the command's dialog from opening.
            if (Safe(() => _app.SilentOperation, false))
                Safe(() => { _app.SilentOperation = false; return true; }, false);

            _current = weld;
            _beadsBefore = _cd.Welds.WeldBeads.Count;
            _paramsBefore = ParameterNames();
            control.Execute2(false);
            IntPtr dialog = IntPtr.Zero;
            bool posted = false;
            try
            {
                dialog = WaitForDialog();
                int i = 0;
                foreach (object face in weld.SetOne)
                    Select(face, $"face {++i} of face set 1");
                Click(dialog, IdFaceSetTwo);
                i = 0;
                foreach (object face in weld.SetTwo)
                    Select(face, $"face {++i} of face set 2");
                SetText(dialog, IdLeg, Mm(weld.LegMm));
                // The dialog keeps the last values it was given (intermittency, offsets, symbol), so every field is
                // set each time: empty intermittency fields mean a continuous weld.
                // The intermittency fields follow the weldment's standard: ANSI shows length + pitch (3362), ISO
                // shows length + gap e (3363) + number n (3360, left empty: Inventor fits as many as the joint takes).
                // Writing the pitch into the hidden ANSI field of an ISO weldment gives "Invalid input supplied".
                bool iso = IsShown(dialog, IdIntermittentGap) && !IsShown(dialog, IdIntermittentPitch);
                SetText(dialog, IdIntermittentLength, weld.LengthMm > 0 ? Mm(weld.LengthMm) : string.Empty);
                if (iso)
                {
                    SetText(dialog, IdIntermittentGap, weld.LengthMm > 0 ? Mm(weld.PitchMm - weld.LengthMm) : string.Empty);
                    SetText(dialog, IdIntermittentNumber, string.Empty);
                }
                else
                {
                    SetText(dialog, IdIntermittentPitch, weld.LengthMm > 0 ? Mm(weld.PitchMm) : string.Empty);
                }
                SetText(dialog, IdStartOffset, Mm(weld.StartOffsetMm));
                SetText(dialog, IdEndOffset, Mm(weld.EndOffsetMm));
                IntPtr box = Native.GetDlgItem(dialog, IdWeldingSymbol);
                if (box != IntPtr.Zero && (Native.SendMessage(box, Native.BM_GETCHECK, IntPtr.Zero, IntPtr.Zero) != IntPtr.Zero) != weld.Symbol)
                    Click(dialog, IdWeldingSymbol);
                IntPtr ok = Native.GetDlgItem(dialog, IdOk);
                if (ok == IntPtr.Zero || !Native.IsWindowEnabled(ok))
                    throw new ToolException($"{weld.Label}: Inventor's Fillet Weld dialog did not accept the faces (OK stays disabled).", BridgeErrorCodes.InventorError);
                posted = Native.PostMessage(ok, Native.BM_CLICK, IntPtr.Zero, IntPtr.Zero);
                if (!posted)
                    throw new ToolException($"{weld.Label}: could not press OK in Inventor's Fillet Weld dialog.", BridgeErrorCodes.InventorError);
                _clock = Stopwatch.StartNew();
            }
            finally
            {
                if (!posted)
                    Cancel(dialog);
            }
        }

        /// <summary>Main thread, from Inventor's own message loop: has the submitted weld been created, or did Inventor refuse it?</summary>
        private bool _ticking;

        private void Tick()
        {
            if (_ticking)
                return;
            _ticking = true;
            try
            {
                if (_current is null)
                {
                    TrySubmitNext();
                    return;
                }
                Weld weld = _current;
                // An error box from the command ("Weld Offset Failed", "Create Weld Feature" ...) blocks every later call:
                // keep its text, close it and cancel the command.
                string? error = CloseErrorDialogs();
                if (error is not null)
                {
                    Cancel(FindDialog());
                    Failed(weld, "Inventor: " + error);
                    Next();
                    return;
                }
                bool idle = WriteGate.IsIdleCommand(Safe(() => (string?)_app.CommandManager.ActiveCommand, null));
                int beads = Safe(() => _cd.Welds.WeldBeads.Count, _beadsBefore);
                if (beads > _beadsBefore && idle)
                {
                    Inv.WeldBead bead = _cd.Welds.WeldBeads[beads];
                    if (weld.Name is not null)
                        Safe(() => { bead.Name = weld.Name; return true; }, false);
                    _done.Add(new JsonObject
                    {
                        ["weld"] = weld.Label,
                        ["name"] = Safe(() => (string?)bead.Name, null),
                        ["length_mm"] = Math.Round(Safe(() => bead.BeadLength, 0) * 10, 2),
                        ["parameters"] = NewParameters(_paramsBefore)
                    });
                    Next();
                    return;
                }
                if (idle && _clock.Elapsed > TimeSpan.FromSeconds(3))
                {
                    // The command ended without a new bead and without an error box (Inventor may show none when silent).
                    Failed(weld, "Inventor's Fillet Weld command ended without creating the weld (no error text was shown).");
                    Next();
                    return;
                }
                if (_clock.Elapsed > FinishTimeout)
                {
                    string state = DialogTexts();
                    Cancel(FindDialog());
                    Failed(weld, $"Inventor's Fillet Weld command did not create the weld within {FinishTimeout.TotalSeconds:0} s" +
                        (state.Length > 0 ? $"; open dialogs: {state}" : "."));
                    Next();
                }
            }
            catch (Exception ex)
            {
                Trace.TraceError($"[InventorAssemblyGen] add_fillet_weld: {ex}");
                CloseErrorDialogs();
                Cancel(FindDialog());
                if (_current is not null)
                    Failed(_current, ex.Message);
                Next();
            }
            finally
            {
                _ticking = false;
            }
        }

        private void Failed(Weld weld, string error) =>
            _failed.Add(new JsonObject { ["weld"] = weld.Label, ["name"] = weld.Name, ["error"] = error });

        private Stopwatch _waiting = new Stopwatch();
        private Stopwatch _quiet = new Stopwatch();

        /// <summary>
        /// The current weld is finished: the next one is submitted from a later tick, once Inventor has no command,
        /// no Fillet Weld dialog and no error box for half a second (submitting straight after a cancelled command
        /// opened no dialog). Finishes when none is left.
        /// </summary>
        private void Next()
        {
            _current = null;
            if (_queue.Count == 0)
            {
                Finish(_failed.Count == 0 ? "done" : _done.Count == 0 ? "failed" : "partly failed", null);
                return;
            }
            _waiting = Stopwatch.StartNew();
            _quiet = new Stopwatch();
            LastStatus = Status("running");
        }

        private void TrySubmitNext()
        {
            string? stray = CloseErrorDialogs();
            bool idle = WriteGate.IsIdleCommand(Safe(() => (string?)_app.CommandManager.ActiveCommand, null));
            bool quiet = stray is null && idle && FindDialog() == IntPtr.Zero;
            if (!quiet)
            {
                _quiet.Reset();
                if (_waiting.Elapsed > TimeSpan.FromSeconds(10))
                {
                    // Something keeps a command running: stop it once and start waiting again.
                    Cancel(FindDialog());
                    _waiting = Stopwatch.StartNew();
                }
                return;
            }
            if (!_quiet.IsRunning)
                _quiet.Start();
            if (_quiet.Elapsed < TimeSpan.FromMilliseconds(500))
                return;

            Weld next = _queue.Dequeue();
            try
            {
                // Cancelling an error can leave the Welds group: enter it again.
                if (!Safe(() => _app.ActiveEditObject is Inv.Welds, false))
                {
                    _cd.Welds.Edit();
                    _enteredWelds = true;
                }
                Submit(next);
                LastStatus = Status("running");
            }
            catch (Exception ex)
            {
                CloseErrorDialogs();
                _current = null;
                Failed(next, ex.Message);
                Next();
            }
        }

        private bool _finishing;

        /// <summary>True when a weld still queued or being made has this name (or name-N), so a new call cannot reuse it.</summary>
        internal static bool IsQueuedName(string name)
        {
            FilletWeldJob? job = _running;
            if (job is null)
                return false;
            IEnumerable<Weld> welds = job._current is null ? job._queue : job._queue.Prepend(job._current);
            return welds.Any(w => w.Name is not null &&
                (string.Equals(w.Name, name, StringComparison.OrdinalIgnoreCase) ||
                 w.Name.StartsWith(name + "-", StringComparison.OrdinalIgnoreCase)));
        }

        private void Finish(string state, string? error)
        {
            _finishing = true;
            _timer?.Stop();
            _timer = null;
            LeaveWelds();
            _running = null;
            JsonObject status = Status(state);
            if (error is not null)
                status["error"] = error;
            LastStatus = status;
        }

        private JsonObject Status(string state) => new JsonObject
        {
            ["state"] = state,
            ["document"] = Safe(() => (string?)((Inv._Document)_cd.Document).FullFileName, null),
            ["made"] = _done.DeepClone(),
            ["failed"] = _failed.DeepClone(),
            ["pending"] = _queue.Count + (state == "running" && _current is not null ? 1 : 0),
            ["at"] = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)
        };

        /// <summary>
        /// Visible dialogs of this process other than the Fillet Weld dialog (error and warning boxes): their
        /// title and text, joined; each is closed (OK, else Cancel, else WM_CLOSE). Null when there are none.
        /// </summary>
        private string? CloseErrorDialogs()
        {
            var texts = new List<string>();
            foreach (IntPtr h in OtherDialogs())
            {
                texts.Add(DialogText(h));
                // Cancel first: OK on Inventor's "Create Weld Feature" error box accepts a broken weld.
                IntPtr button = Native.GetDlgItem(h, IdCancel);
                if (button == IntPtr.Zero || !Native.IsWindowVisible(button))
                    button = Native.GetDlgItem(h, IdOk);
                if (button != IntPtr.Zero && Native.IsWindowVisible(button))
                    Native.SendMessage(button, Native.BM_CLICK, IntPtr.Zero, IntPtr.Zero);
                else
                    Native.SendMessage(h, Native.WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
                Pump();
            }
            return texts.Count == 0 ? null : string.Join(" | ", texts);
        }

        private static string DialogTexts() => string.Join(" | ", OtherDialogs().Select(DialogText));

        private static List<IntPtr> OtherDialogs()
        {
            uint me = (uint)Environment.ProcessId;
            var list = new List<IntPtr>();
            Native.EnumWindows((h, _) =>
            {
                Native.GetWindowThreadProcessId(h, out uint pid);
                if (pid != me || !Native.IsWindowVisible(h))
                    return true;
                var cls = new StringBuilder(64);
                Native.GetClassName(h, cls, cls.Capacity);
                if (cls.ToString() == "#32770" && Native.GetDlgItem(h, IdFaceSetTwo) == IntPtr.Zero)
                    list.Add(h);
                return true;
            }, IntPtr.Zero);
            return list;
        }

        private static string DialogText(IntPtr dialog)
        {
            var title = new StringBuilder(256);
            Native.GetWindowText(dialog, title, title.Capacity);
            var parts = new List<string>();
            Native.EnumChildWindows(dialog, (h, _) =>
            {
                if (!Native.IsWindowVisible(h))
                    return true;
                var cls = new StringBuilder(64);
                Native.GetClassName(h, cls, cls.Capacity);
                string c = cls.ToString();
                if (c == "Static" || c == "Edit" || c.StartsWith("RichEdit", StringComparison.OrdinalIgnoreCase) || c == "SysListView32")
                {
                    var t = new StringBuilder(2048);
                    Native.GetWindowText(h, t, t.Capacity);
                    string s = t.ToString().Trim();
                    if (s.Length > 0)
                        parts.Add(s.Replace("\r", " ").Replace("\n", " "));
                }
                else if (c == "SysTreeView32")
                {
                    // Inventor's error report lists its messages in a tree.
                    parts.AddRange(TreeTexts(h));
                }
                return true;
            }, IntPtr.Zero);
            return (title.ToString() + ": " + string.Join(" ", parts)).Trim();
        }

        /// <summary>The text of every item of a tree view in this process (expanded or not), depth first.</summary>
        private static List<string> TreeTexts(IntPtr tree)
        {
            var texts = new List<string>();
            IntPtr buffer = Marshal.AllocHGlobal(1024 * 2);
            try
            {
                void Walk(IntPtr item, int depth)
                {
                    while (item != IntPtr.Zero && texts.Count < 50)
                    {
                        var tv = new Native.TVITEMW { mask = Native.TVIF_TEXT, hItem = item, pszText = buffer, cchTextMax = 1024 };
                        if (Native.SendMessage(tree, Native.TVM_GETITEMW, IntPtr.Zero, ref tv) != IntPtr.Zero)
                        {
                            string s = (Marshal.PtrToStringUni(buffer) ?? string.Empty).Trim();
                            if (s.Length > 0)
                                texts.Add(s.Replace("\r", " ").Replace("\n", " "));
                        }
                        if (depth < 6)
                            Walk(Native.SendMessage(tree, Native.TVM_GETNEXTITEM, (IntPtr)Native.TVGN_CHILD, item), depth + 1);
                        item = Native.SendMessage(tree, Native.TVM_GETNEXTITEM, (IntPtr)Native.TVGN_NEXT, item);
                    }
                }
                Walk(Native.SendMessage(tree, Native.TVM_GETNEXTITEM, (IntPtr)Native.TVGN_ROOT, IntPtr.Zero), 0);
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
            return texts;
        }

        private void LeaveWelds()
        {
            if (_enteredWelds)
            {
                // A cancelled command takes a moment to end; the Welds group can only be left once it has.
                var clock = Stopwatch.StartNew();
                while (!WriteGate.IsIdleCommand(Safe(() => (string?)_app.CommandManager.ActiveCommand, null)) && clock.Elapsed < TimeSpan.FromSeconds(3))
                {
                    Pump();
                    System.Threading.Thread.Sleep(20);
                }
                if (Safe(() => _app.ActiveEditObject is Inv.Welds, false))
                    Safe(() => { _cd.Welds.ExitEdit(); return true; }, false);
            }
            _enteredWelds = false;
        }

        private static string Mm(double v) => v.ToString("0.###", CultureInfo.InvariantCulture) + " mm";

        private void Pump() => Safe(() => { _app.UserInterfaceManager.DoEvents(); return true; }, false);

        private void Select(object face, string what)
        {
            try
            {
                _app.CommandManager.DoSelect(face);
            }
            catch (COMException ex)
            {
                throw new ToolException($"Inventor's Fillet Weld command refused {what} ({ex.Message}).", BridgeErrorCodes.InventorError);
            }
            Pump();
        }

        private void Cancel(IntPtr dialog)
        {
            if (dialog != IntPtr.Zero && Native.IsWindowVisible(dialog))
            {
                IntPtr cancel = Native.GetDlgItem(dialog, IdCancel);
                if (cancel != IntPtr.Zero)
                    Native.SendMessage(cancel, Native.BM_CLICK, IntPtr.Zero, IntPtr.Zero);
                Pump();
            }
            if (string.Equals(Safe(() => (string?)_app.CommandManager.ActiveCommand, null), CommandName, StringComparison.Ordinal))
                Safe(() => { _app.CommandManager.StopActiveCommand(); return true; }, false);
            Pump();
        }

        /// <summary>Waits, pumping messages, for the visible Fillet Weld dialog.</summary>
        private IntPtr WaitForDialog()
        {
            var clock = Stopwatch.StartNew();
            while (clock.Elapsed < DialogTimeout)
            {
                Pump();
                IntPtr found = FindDialog();
                if (found != IntPtr.Zero)
                    return found;
                System.Threading.Thread.Sleep(20);
            }
            throw new ToolException($"Inventor's Fillet Weld dialog did not open within {DialogTimeout.TotalSeconds:0} s.", BridgeErrorCodes.InventorError);
        }

        /// <summary>The visible Fillet Weld dialog of this process: a #32770 dialog with the face set 2, leg and OK controls.</summary>
        private static IntPtr FindDialog()
        {
            uint me = (uint)Environment.ProcessId;
            IntPtr result = IntPtr.Zero;
            Native.EnumWindows((h, _) =>
            {
                Native.GetWindowThreadProcessId(h, out uint pid);
                if (pid != me || !Native.IsWindowVisible(h))
                    return true;
                var cls = new StringBuilder(64);
                Native.GetClassName(h, cls, cls.Capacity);
                if (cls.ToString() != "#32770")
                    return true;
                if (Native.GetDlgItem(h, IdFaceSetTwo) == IntPtr.Zero || Native.GetDlgItem(h, IdLeg) == IntPtr.Zero || Native.GetDlgItem(h, IdOk) == IntPtr.Zero)
                    return true;
                var title = new StringBuilder(128);
                Native.GetWindowText(h, title, title.Capacity);
                if (result == IntPtr.Zero || title.ToString().IndexOf("Fillet", StringComparison.OrdinalIgnoreCase) >= 0)
                    result = h;
                return true;
            }, IntPtr.Zero);
            return result;
        }

        private void Click(IntPtr dialog, int id)
        {
            IntPtr button = Native.GetDlgItem(dialog, id);
            if (button == IntPtr.Zero)
                throw new ToolException($"Inventor's Fillet Weld dialog has no control {id}; this Inventor version's dialog differs from the one add_fillet_weld knows.", BridgeErrorCodes.InventorError);
            Native.SendMessage(button, Native.BM_CLICK, IntPtr.Zero, IntPtr.Zero);
            Pump();
        }

        private void SetText(IntPtr dialog, int id, string text)
        {
            IntPtr edit = Native.GetDlgItem(dialog, id);
            if (edit == IntPtr.Zero)
                throw new ToolException($"Inventor's Fillet Weld dialog has no control {id}; this Inventor version's dialog differs from the one add_fillet_weld knows.", BridgeErrorCodes.InventorError);
            Native.SendMessage(edit, Native.WM_SETTEXT, IntPtr.Zero, text);
            Pump();
        }

        private HashSet<string> ParameterNames()
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (Inv.Parameter p in _cd.Parameters)
                names.Add(Safe(() => p.Name, string.Empty));
            return names;
        }

        private string? NewParameters(HashSet<string> before)
        {
            var added = new List<string>();
            foreach (Inv.Parameter p in _cd.Parameters)
            {
                string n = Safe(() => p.Name, string.Empty);
                if (n.Length > 0 && !before.Contains(n))
                    added.Add($"{n} = {Safe(() => (string?)p.Expression, "?")}");
            }
            return added.Count == 0 ? null : string.Join(", ", added);
        }

        private static class Native
        {
            internal const int BM_CLICK = 0x00F5;
            internal const int WM_SETTEXT = 0x000C;
            internal const int WM_CLOSE = 0x0010;
            internal const int BM_GETCHECK = 0x00F0;
            internal const int TVM_GETNEXTITEM = 0x110A;
            internal const int TVM_GETITEMW = 0x113E;
            internal const int TVGN_ROOT = 0x0;
            internal const int TVGN_NEXT = 0x1;
            internal const int TVGN_CHILD = 0x4;
            internal const uint TVIF_TEXT = 0x1;

            [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
            internal struct TVITEMW
            {
                public uint mask;
                public IntPtr hItem;
                public uint state;
                public uint stateMask;
                public IntPtr pszText;
                public int cchTextMax;
                public int iImage;
                public int iSelectedImage;
                public int cChildren;
                public IntPtr lParam;
            }

            [DllImport("user32.dll", CharSet = CharSet.Unicode)]
            internal static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, ref TVITEMW lParam);

            [DllImport("user32.dll")]
            internal static extern bool EnumChildWindows(IntPtr parent, EnumWindowsProc callback, IntPtr lParam);

            internal delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

            [DllImport("user32.dll")]
            internal static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);

            [DllImport("user32.dll")]
            internal static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

            [DllImport("user32.dll")]
            internal static extern bool IsWindowVisible(IntPtr hWnd);

            [DllImport("user32.dll")]
            internal static extern bool IsWindowEnabled(IntPtr hWnd);

            [DllImport("user32.dll", CharSet = CharSet.Unicode)]
            internal static extern int GetClassName(IntPtr hWnd, StringBuilder name, int max);

            [DllImport("user32.dll", CharSet = CharSet.Unicode)]
            internal static extern int GetWindowText(IntPtr hWnd, StringBuilder text, int max);

            [DllImport("user32.dll")]
            internal static extern IntPtr GetDlgItem(IntPtr dialog, int id);

            [DllImport("user32.dll")]
            internal static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

            [DllImport("user32.dll", CharSet = CharSet.Unicode)]
            internal static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, string lParam);

            [DllImport("user32.dll")]
            internal static extern bool PostMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);
        }
    }
}

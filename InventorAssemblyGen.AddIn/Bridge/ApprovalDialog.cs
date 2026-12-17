#nullable enable
using System;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace InventorAssemblyGen.AddIn.Bridge
{
    internal enum ApprovalOutcome
    {
        Approved,
        Denied,
        TimedOut,
        Cancelled
    }

    /// <summary>What the user is asked to approve.</summary>
    internal sealed class ApprovalRequest
    {
        public string Client = string.Empty;
        public string Tool = string.Empty;
        public string Document = string.Empty;
        public string Summary = string.Empty;
        public bool Undoable;
        public JsonObject Plan = new JsonObject();
        public JsonObject Arguments = new JsonObject();
    }

    /// <summary>
    /// Modal approval prompt owned by Inventor's main window (bridge-redesign.md section 4).
    /// Deny is the default button and the Escape/close action; there is no "always allow".
    /// The dialog denies by itself after the timeout and closes when the caller gives up.
    /// Must be shown on Inventor's main thread.
    /// </summary>
    internal sealed class ApprovalDialog : Window
    {
        private static readonly JsonSerializerOptions Indented = new JsonSerializerOptions { WriteIndented = true };

        private readonly DispatcherTimer _timer;
        private readonly TextBlock _countdown;
        private readonly DateTime _deadline;
        private ApprovalOutcome _outcome = ApprovalOutcome.Denied;

        private ApprovalDialog(ApprovalRequest request, TimeSpan timeout)
        {
            Title = "Approve change to Inventor model?";
            Width = 640;
            SizeToContent = SizeToContent.Height;
            MaxHeight = 760;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            _deadline = DateTime.UtcNow + timeout;

            var root = new StackPanel { Margin = new Thickness(14) };
            root.Children.Add(new TextBlock
            {
                Text = "An MCP client asks to change the model. Nothing changes unless you click Approve.",
                TextWrapping = TextWrapping.Wrap,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 0, 0, 10)
            });

            var grid = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            AddRow(grid, 0, "Client", request.Client);
            AddRow(grid, 1, "Tool", request.Tool);
            AddRow(grid, 2, "Document", request.Document);
            AddRow(grid, 3, "Change", request.Summary);
            AddRow(grid, 4, "Undo", request.Undoable
                ? "One Undo step in Inventor (Ctrl+Z) reverts it."
                : "Cannot be undone in Inventor.");
            root.Children.Add(grid);

            root.Children.Add(Caption("Planned change"));
            root.Children.Add(JsonBox(request.Plan, 160));
            root.Children.Add(Caption("Raw arguments"));
            root.Children.Add(JsonBox(request.Arguments, 120));

            _countdown = new TextBlock { Margin = new Thickness(0, 8, 0, 8), Foreground = Brushes.DimGray };
            root.Children.Add(_countdown);

            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var approve = new Button { Content = "_Approve", MinWidth = 90, Margin = new Thickness(0, 0, 8, 0), Padding = new Thickness(8, 3, 8, 3) };
            var deny = new Button { Content = "_Deny", MinWidth = 90, IsDefault = true, IsCancel = true, Padding = new Thickness(8, 3, 8, 3) };
            approve.Click += (s, e) => Finish(ApprovalOutcome.Approved);
            deny.Click += (s, e) => Finish(ApprovalOutcome.Denied);
            buttons.Children.Add(approve);
            buttons.Children.Add(deny);
            root.Children.Add(buttons);

            Content = new ScrollViewer { Content = root, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            Loaded += (s, e) => deny.Focus();

            _timer = new DispatcherTimer(DispatcherPriority.Normal, Dispatcher) { Interval = TimeSpan.FromSeconds(1) };
            _timer.Tick += (s, e) => Tick();
            UpdateCountdown();
        }

        /// <summary>
        /// Shows the dialog modally over <paramref name="ownerHwnd"/> and returns the outcome.
        /// <paramref name="cancellation"/> closes it with <see cref="ApprovalOutcome.Cancelled"/>.
        /// </summary>
        public static ApprovalOutcome Ask(ApprovalRequest request, IntPtr ownerHwnd, TimeSpan timeout, CancellationToken cancellation)
        {
            if (cancellation.IsCancellationRequested)
                return ApprovalOutcome.Cancelled;

            var dialog = new ApprovalDialog(request, timeout);
            if (ownerHwnd != IntPtr.Zero)
            {
                new WindowInteropHelper(dialog).Owner = ownerHwnd;
                if (IsIconic(ownerHwnd))
                {
                    // Inventor is minimised: do not steal focus, flash the taskbar button instead.
                    dialog.ShowActivated = false;
                    FlashOwner(ownerHwnd);
                }
            }

            using (cancellation.Register(() => dialog.Dispatcher.BeginInvoke(new Action(() => dialog.Finish(ApprovalOutcome.Cancelled)))))
            {
                dialog._timer.Start();
                try
                {
                    dialog.ShowDialog();
                }
                finally
                {
                    dialog._timer.Stop();
                }
            }
            return dialog._outcome;
        }

        private void Finish(ApprovalOutcome outcome)
        {
            if (!IsVisible)
                return;
            _outcome = outcome;
            _timer.Stop();
            Close();
        }

        private void Tick()
        {
            if (DateTime.UtcNow >= _deadline)
                Finish(ApprovalOutcome.TimedOut);
            else
                UpdateCountdown();
        }

        private void UpdateCountdown()
        {
            int seconds = Math.Max(0, (int)Math.Ceiling((_deadline - DateTime.UtcNow).TotalSeconds));
            _countdown.Text = $"Denied automatically in {seconds} s. Enter or Esc = Deny.";
        }

        private static void AddRow(Grid grid, int row, string label, string value)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var name = new TextBlock { Text = label + ":", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 2, 10, 2) };
            var text = new TextBox
            {
                Text = value ?? string.Empty,
                IsReadOnly = true,
                BorderThickness = new Thickness(0),
                Background = Brushes.Transparent,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 2, 0, 2)
            };
            Grid.SetRow(name, row);
            Grid.SetRow(text, row);
            Grid.SetColumn(text, 1);
            grid.Children.Add(name);
            grid.Children.Add(text);
        }

        private static TextBlock Caption(string text) =>
            new TextBlock { Text = text, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 6, 0, 2) };

        private static TextBox JsonBox(JsonNode node, double maxHeight) => new TextBox
        {
            Text = node.ToJsonString(Indented),
            IsReadOnly = true,
            FontFamily = new FontFamily("Consolas"),
            TextWrapping = TextWrapping.NoWrap,
            MaxHeight = maxHeight,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto
        };

        private static void FlashOwner(IntPtr hwnd)
        {
            var info = new FLASHWINFO
            {
                cbSize = (uint)Marshal.SizeOf<FLASHWINFO>(),
                hwnd = hwnd,
                dwFlags = 0x00000003 | 0x0000000C, // FLASHW_ALL | FLASHW_TIMERNOFG
                uCount = 0,
                dwTimeout = 0
            };
            FlashWindowEx(ref info);
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct FLASHWINFO
        {
            public uint cbSize;
            public IntPtr hwnd;
            public uint dwFlags;
            public uint uCount;
            public uint dwTimeout;
        }

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool FlashWindowEx(ref FLASHWINFO info);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool IsIconic(IntPtr hWnd);
    }
}

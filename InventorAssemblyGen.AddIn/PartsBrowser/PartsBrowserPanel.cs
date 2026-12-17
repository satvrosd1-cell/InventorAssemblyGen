// Parts Browser: a docked web panel inside Inventor for McMaster-Carr and TraceParts. The person
// searches and clicks the site's own CAD download; the panel catches STEP/IPT files (and zips of them),
// asks for the part number and names in PublishPartDialog, and publishes the part into a Content Center
// library (by default "Stavros Library") through publish_to_content_center's planner. No scraping: the
// person does the browsing, the panel only handles the files the person downloads.
// Uses Inventor's own WebView2 assemblies (Inventor 2027\Bin, already loaded by Inventor) with a private
// profile in %LOCALAPPDATA%\InventorAssemblyGen\PartsBrowser, so site sign-ins persist.
#nullable enable
using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using System.Windows.Forms;
using InventorAssemblyGen.AddIn.Bridge;
using InventorAssemblyGen.Core.Mcp.Bridge;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using Inv = Inventor;

namespace InventorAssemblyGen.AddIn.PartsBrowser
{
    internal sealed class PartsBrowserPanel : UserControl
    {
        public static string DownloadFolder { get; } = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Inventor AI", "Downloads");

        private static readonly string ProfileFolder = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "InventorAssemblyGen", "PartsBrowser");

        private readonly Inv.Application _app;
        private readonly WebView2 _web = new WebView2 { Dock = DockStyle.Fill };
        private readonly ToolStripTextBox _address = new ToolStripTextBox { AutoSize = false, Width = 260 };
        private readonly Label _status = new Label { Dock = DockStyle.Bottom, Height = 40, Padding = new Padding(4), AutoEllipsis = true };
        private bool _started;
        private ParentSizer? _sizer;

        public PartsBrowserPanel(Inv.Application app)
        {
            _app = app ?? throw new ArgumentNullException(nameof(app));
            // Flow layout: the docked panel is narrow, so the buttons wrap instead of hiding in an overflow menu.
            var bar = new ToolStrip { Dock = DockStyle.Top, GripStyle = ToolStripGripStyle.Hidden, LayoutStyle = ToolStripLayoutStyle.Flow };
            bar.Items.Add(new ToolStripButton("◀", null, (s, e) => { if (_web.CanGoBack) _web.GoBack(); }) { ToolTipText = "Back" });
            bar.Items.Add(new ToolStripButton("▶", null, (s, e) => { if (_web.CanGoForward) _web.GoForward(); }) { ToolTipText = "Forward" });
            bar.Items.Add(new ToolStripButton("⟳", null, (s, e) => _web.Reload()) { ToolTipText = "Reload" });
            foreach ((string name, string url) in VendorDownload.Sites)
                bar.Items.Add(new ToolStripButton(name, null, (s, e) => Go(url)));
            bar.Items.Add(new ToolStripButton("Downloads", null, (s, e) => OpenDownloads()) { ToolTipText = "Open the downloads folder" });
            _address.KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Enter)
                {
                    e.SuppressKeyPress = true;
                    Go(_address.Text);
                }
            };
            bar.Items.Add(_address);
            Controls.Add(_web);
            Controls.Add(bar);
            Controls.Add(_status);
            SetStatus("Search McMaster-Carr or TraceParts, then use the site's CAD download (STEP). The part is published into " + ContentFamilyXml.StavrosLibraryName + ".");
        }

        protected override async void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            if (_started)
                return;
            _started = true;
            try
            {
                Directory.CreateDirectory(ProfileFolder);
                CoreWebView2Environment env = await CoreWebView2Environment.CreateAsync(null, ProfileFolder);
                await _web.EnsureCoreWebView2Async(env);
                CoreWebView2 core = _web.CoreWebView2;
                core.DownloadStarting += OnDownloadStarting;
                core.NewWindowRequested += (s, a) =>
                {
                    // Keep pop-ups (CAD viewers, download pages) inside the panel.
                    a.Handled = true;
                    core.Navigate(a.Uri);
                };
                core.SourceChanged += (s, a) => _address.Text = core.Source;
                core.Navigate(VendorDownload.Sites[0].Url);
            }
            catch (Exception ex)
            {
                Trace.TraceError("[InventorAssemblyGen] Parts Browser could not start WebView2: " + ex);
                SetStatus("The browser could not start: " + ex.Message);
            }
        }

        /// <summary>Call after the panel is placed in Inventor's dockable window: it does not resize its child, so the panel follows the host's size.</summary>
        public void FitToHost()
        {
            _sizer ??= ParentSizer.Attach(this);
        }

        private void Go(string url)
        {
            url = (url ?? string.Empty).Trim();
            if (url.Length == 0 || _web.CoreWebView2 is null)
                return;
            if (!url.Contains("://", StringComparison.Ordinal))
                url = url.Contains('.') && !url.Contains(' ') ? "https://" + url : "https://www.mcmaster.com/" + Uri.EscapeDataString(url) + "/";
            try
            {
                _web.CoreWebView2.Navigate(url);
            }
            catch (ArgumentException)
            {
                SetStatus("Not a web address: " + url);
            }
        }

        private void OpenDownloads()
        {
            Directory.CreateDirectory(DownloadFolder);
            Process.Start(new ProcessStartInfo("explorer.exe", "\"" + DownloadFolder + "\"") { UseShellExecute = true });
        }

        private void SetStatus(string text)
        {
            if (InvokeRequired)
                BeginInvoke(new Action(() => _status.Text = text));
            else
                _status.Text = text;
        }

        private void OnDownloadStarting(object? sender, CoreWebView2DownloadStartingEventArgs e)
        {
            if (!VendorDownload.IsCadOrZip(e.ResultFilePath))
                return; // any other download goes the normal way
            Directory.CreateDirectory(DownloadFolder);
            string target = VendorDownload.FreePath(DownloadFolder, Path.GetFileName(e.ResultFilePath));
            e.ResultFilePath = target;
            e.Handled = true; // no download bubble: the panel reports progress
            string page = _web.CoreWebView2.Source;
            string title = _web.CoreWebView2.DocumentTitle;
            CoreWebView2DownloadOperation op = e.DownloadOperation;
            SetStatus("Downloading " + Path.GetFileName(target) + "...");
            op.StateChanged += (s, a) =>
            {
                if (op.State == CoreWebView2DownloadState.Completed)
                    BeginInvoke(new Action(() => OnDownloaded(op.ResultFilePath, page, title)));
                else if (op.State == CoreWebView2DownloadState.Interrupted)
                    SetStatus("Download failed: " + op.InterruptReason);
            };
        }

        private void OnDownloaded(string file, string page, string title)
        {
            string? cad = null;
            try
            {
                cad = string.Equals(Path.GetExtension(file), ".zip", StringComparison.OrdinalIgnoreCase) ? FromZip(file) : file;
                if (cad is null)
                {
                    SetStatus("Saved " + Path.GetFileName(file) + ": it holds no STEP or IPT file.");
                    return;
                }
                VendorPartGuess guess = VendorDownload.Guess(Path.GetFileName(cad), page, title);
                using var dialog = new PublishPartDialog(_app, cad, guess);
                if (dialog.ShowDialog(this) != DialogResult.OK)
                {
                    SetStatus("Saved " + cad + " (not published).");
                    return;
                }
                JsonObject args = dialog.Arguments();
                WritePlan plan = ContentLibraryTools.Planners["publish_to_content_center"](_app, args);
                SetStatus("Publishing " + (string?)args["family"] + "...");
                Cursor = Cursors.WaitCursor;
                JsonObject result;
                try
                {
                    result = plan.Apply();
                }
                finally
                {
                    Cursor = Cursors.Default;
                }
                Trace.TraceInformation("[InventorAssemblyGen] Parts Browser published: " + result.ToJsonString());
                string category = string.Join(" > ", ((JsonArray?)result["category_path"] ?? new JsonArray()).Select(n => (string?)n));
                SetStatus($"Published '{(string?)result["family"]}' in {(string?)result["library"]}. Place it with Place from Content Center > {category}.");
            }
            catch (ToolException ex)
            {
                Refuse(cad ?? file, ex.Message);
            }
            catch (Exception ex) when (ex is COMException or IOException or InvalidDataException or UnauthorizedAccessException)
            {
                Trace.TraceError("[InventorAssemblyGen] Parts Browser publish failed: " + ex);
                Refuse(cad ?? file, ex.Message);
            }
        }

        private void Refuse(string file, string message)
        {
            SetStatus("Not published: " + message);
            MessageBox.Show(this, message + "\n\nThe download is kept in " + file + ".", "Parts Browser", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        /// <summary>Extracts a zip next to itself and returns its CAD file (asks when there are several), or null.</summary>
        private string? FromZip(string zip)
        {
            string folder = Path.Combine(Path.GetDirectoryName(zip)!, Path.GetFileNameWithoutExtension(zip));
            Directory.CreateDirectory(folder);
            ZipFile.ExtractToDirectory(zip, folder, overwriteFiles: true);
            string[] cad = Directory.GetFiles(folder, "*", SearchOption.AllDirectories).Where(VendorDownload.IsCad).ToArray();
            if (cad.Length <= 1)
                return cad.FirstOrDefault();
            using var pick = new OpenFileDialog
            {
                Title = "The download holds several CAD files: pick the part to publish",
                InitialDirectory = folder,
                Filter = "CAD files (*.stp;*.step;*.ipt)|*.stp;*.step;*.ipt",
            };
            return pick.ShowDialog(this) == DialogResult.OK ? pick.FileName : null;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _sizer?.ReleaseHandle();
                _web.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    /// <summary>Listens to the native host window of a control and keeps the control filling its client area.</summary>
    internal sealed class ParentSizer : NativeWindow
    {
        private const int WmSize = 0x0005;
        private readonly Control _child;

        private ParentSizer(Control child) => _child = child;

        [DllImport("user32.dll")] private static extern IntPtr GetParent(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr hWnd, out Rect rect);

        [StructLayout(LayoutKind.Sequential)]
        private struct Rect { public int Left, Top, Right, Bottom; }

        public static ParentSizer? Attach(Control child)
        {
            IntPtr parent = GetParent(child.Handle);
            if (parent == IntPtr.Zero)
                return null;
            var sizer = new ParentSizer(child);
            sizer.AssignHandle(parent);
            sizer.Fit();
            return sizer;
        }

        private void Fit()
        {
            if (Handle != IntPtr.Zero && GetClientRect(Handle, out Rect r) && r.Right > 0 && r.Bottom > 0)
                _child.Bounds = new Rectangle(0, 0, r.Right - r.Left, r.Bottom - r.Top);
        }

        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);
            if (m.Msg == WmSize)
                Fit();
        }
    }
}

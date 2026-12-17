using System.Drawing;
using System.Windows;
using System.Windows.Forms;

namespace InventorAssemblyGen.Launcher
{
    /// <summary>
    /// Helper for managing system tray icon and context menu.
    /// </summary>
    public static class TrayIconHelper
    {
        private static NotifyIcon? _notifyIcon;
        private static Window? _wpfWindow;

        public static void Initialize(Window window)
        {
            _wpfWindow = window;
            _notifyIcon = new NotifyIcon
            {
                Visible = true,
                Text = "Inventor Assembly Generator",
                Icon = SystemIcons.Application
            };

            var contextMenu = new ContextMenuStrip();
            contextMenu.Items.Add(new ToolStripMenuItem("Open Window", null, (s, e) => ShowWindow()));
            contextMenu.Items.Add(new ToolStripSeparator());
            contextMenu.Items.Add(new ToolStripMenuItem("Exit", null, (s, e) => Exit()));
            _notifyIcon.ContextMenuStrip = contextMenu;

            _notifyIcon.DoubleClick += (s, e) => ShowWindow();

            // Handle form closing to cleanup tray icon
            _wpfWindow.Closed += (s, e) => Cleanup();
        }

        public static void ShowWindow()
        {
            if (_wpfWindow != null)
            {
                _wpfWindow.Dispatcher.Invoke(() =>
                {
                    if (_wpfWindow.IsVisible)
                    {
                        _wpfWindow.WindowState = WindowState.Normal;
                        _wpfWindow.Activate();
                    }
                    else
                    {
                        _wpfWindow.Show();
                        _wpfWindow.Activate();
                    }
                });
            }
            if (_notifyIcon != null)
                _notifyIcon.Visible = false;
        }

        public static void HideToTray()
        {
            if (_notifyIcon != null)
                _notifyIcon.Visible = true;
            if (_wpfWindow != null)
            {
                _wpfWindow.Dispatcher.Invoke(() => _wpfWindow.Hide());
            }
        }

        public static void Exit()
        {
            if (_wpfWindow != null)
            {
                _wpfWindow.Dispatcher.Invoke(() => _wpfWindow.Close());
            }
            Cleanup();
            System.Windows.Application.Current?.Shutdown();
        }

        public static void Cleanup()
        {
            if (_notifyIcon != null)
            {
                _notifyIcon.Dispose();
                _notifyIcon = null;
            }
        }
    }
}

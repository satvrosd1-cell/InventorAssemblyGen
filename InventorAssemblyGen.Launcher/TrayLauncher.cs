using System;
using System.Windows;
using System.Windows.Forms;
using InventorAssemblyGen.AddIn;
using InventorAssemblyGen.Core;

namespace InventorAssemblyGen.Launcher
{
    /// <summary>
    /// Manages the persistent tray-based launcher lifecycle.
    /// Connects to Inventor, creates the WPF window, and keeps it alive via tray icon.
    /// </summary>
    public class TrayLauncher : IDisposable
    {
        private readonly InventorConnector _connector;
        private readonly InventorAssemblyWindow _window;
        private bool _disposed = false;

        public TrayLauncher()
        {
            _connector = new InventorConnector();
            if (!_connector.IsConnected)
            {
                // Try to start Inventor
                var result = System.Windows.Forms.MessageBox.Show(
                    "Inventor is not running. Start it now?",
                    "Inventor Not Found",
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Question);

                if (result == DialogResult.Yes)
                {
                    try
                    {
                        _connector = new InventorConnector();
                    }
                    catch
                    {
                        System.Windows.Forms.MessageBox.Show(
                            "Cannot start Inventor. Please launch Inventor manually and try again.",
                            "Error",
                            MessageBoxButtons.OK,
                            MessageBoxIcon.Error);
                        throw;
                    }
                }
                else
                {
                    throw new ApplicationException("User cancelled. Exiting.");
                }
            }

            _window = new InventorAssemblyWindow(_connector.Application);
        }

        public void Run()
        {
            var app = new System.Windows.Application();

            // Handle window events
            _window.Closing += (s, e) =>
            {
                // Don't actually close - minimize to tray instead
                e.Cancel = true;
                _window.Hide();
                TrayIconHelper.ShowWindow();
            };

            _window.StateChanged += (s, e) =>
            {
                if (_window.WindowState == WindowState.Minimized)
                {
                    _window.Hide();
                    TrayIconHelper.ShowWindow();
                }
            };

            // Initialize tray icon
            TrayIconHelper.Initialize(_window);

            // Show window first time
            _window.Show();
            _window.Activate();

            // Run WPF message loop - this keeps the app alive
            app.Run(_window);

            // Cleanup on exit
            TrayIconHelper.Cleanup();
            _connector.Dispose();
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _connector?.Dispose();
            TrayIconHelper.Cleanup();
        }
    }
}

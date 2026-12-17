using System;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Threading;
using Inventor;
using InventorAssemblyGen.AddIn.Mcp;
using InventorAssemblyGen.AddIn.PartsBrowser;
using InventorAssemblyGen.Core.Projects;

namespace InventorAssemblyGen.AddIn
{
    /// <summary>
    /// Add-in server — called by Inventor when the add-in is activated/deactivated.
    /// Based on the VSIX Inventor Automation API template (PluginServer.cs).
    /// </summary>
    [Guid("4A3B7C8D-1E2F-4A5B-9C6D-8E7F9A0B1C2D")]
    [ComVisible(true)]
    [ClassInterface(ClassInterfaceType.None)]
    public class PluginServer : ApplicationAddInServer
    {
        private const string AddInId = "{4A3B7C8D-1E2F-4A5B-9C6D-8E7F9A0B1C2D}";
        private const string ButtonId = "InventorAssemblyGen.OpenAssistant";
        private const string TabId = "InventorAssemblyGen.Tab";
        private const string PanelId = "InventorAssemblyGen.Panel";
        private const string BrowserButtonId = "InventorAssemblyGen.PartsBrowser";
        private const string BrowserWindowId = "InventorAssemblyGen.PartsBrowserWindow";

        private InventorAssemblyWindow _window;
        private Inventor.InventorServer _inventorServer;
        private Inventor.Application _application;
        private Inventor.ApplicationEventsSink_Event _applicationEvents;
        private RecentDocumentStore _recentDocuments;
        private ButtonDefinition _buttonDefinition;
        private McpAddInHost _mcpHost;
        private ButtonDefinition _browserButton;
        private DockableWindow _browserWindow;
        private PartsBrowserPanel _browserPanel;

        public dynamic Automation => null;

        public void Activate(ApplicationAddInSite addInSiteObject, bool firstTime)
        {
            Trace.TraceInformation("[InventorAssemblyGen] Activating add-in...");
            
            _inventorServer = addInSiteObject.InventorServer;
            _application = addInSiteObject.Application;
            _recentDocuments = new RecentDocumentStore(System.IO.Path.Combine(
                System.Environment.GetFolderPath(System.Environment.SpecialFolder.LocalApplicationData),
                "InventorAssemblyGen",
                "recent-documents.json"));
            StartMcpHost();
            AddRibbonButton("Assembly");
            AddRibbonButton("Part");
            _applicationEvents = (Inventor.ApplicationEventsSink_Event)_application.ApplicationEvents;
            _applicationEvents.OnOpenDocument += ApplicationEvents_OnOpenDocument;
            for (int index = 1; index <= _application.Documents.Count; index++)
                RecordRecentDocument(_application.Documents[index].FullFileName);
        }

        public void Deactivate()
        {
            Trace.TraceInformation("[InventorAssemblyGen] Deactivating add-in...");
            
            if (_window != null)
            {
                _window.Close();
                _window = null;
            }

            StopMcpHost();

            if (_applicationEvents != null)
                _applicationEvents.OnOpenDocument -= ApplicationEvents_OnOpenDocument;
            if (_buttonDefinition != null)
                _buttonDefinition.OnExecute -= ButtonDefinition_OnExecute;
            if (_browserButton != null)
                _browserButton.OnExecute -= BrowserButton_OnExecute;
            try { _browserPanel?.Dispose(); } catch (Exception ex) { Trace.TraceError($"[InventorAssemblyGen] Parts Browser dispose: {ex}"); }
            _browserPanel = null;
            _browserWindow = null;
            _browserButton = null;
            _inventorServer = null;
            _application = null;
            _applicationEvents = null;
            _recentDocuments = null;
            _buttonDefinition = null;

            GC.Collect();
            GC.WaitForPendingFinalizers();
        }

        private void StartMcpHost()
        {
            try
            {
                _mcpHost = new McpAddInHost(_application, _recentDocuments, Dispatcher.CurrentDispatcher);
                _mcpHost.Start();
            }
            catch (Exception ex)
            {
                Trace.TraceError($"[InventorAssemblyGen] Could not start MCP pipe server: {ex}");
                try { _mcpHost?.Dispose(); } catch { }
                _mcpHost = null;
            }
        }

        private void StopMcpHost()
        {
            try
            {
                _mcpHost?.Dispose();
            }
            catch (Exception ex)
            {
                Trace.TraceError($"[InventorAssemblyGen] Could not stop MCP pipe server: {ex}");
            }
            _mcpHost = null;
        }

        public void ExecuteCommand(int commandId)
        {
            ShowAssistant();
        }

        private void ApplicationEvents_OnOpenDocument(
            Inventor._Document documentObject,
            string fullDocumentName,
            EventTimingEnum beforeOrAfter,
            NameValueMap context,
            out HandlingCodeEnum handlingCode)
        {
            handlingCode = HandlingCodeEnum.kEventNotHandled;
            if (beforeOrAfter == EventTimingEnum.kAfter)
                RecordRecentDocument(fullDocumentName);
        }

        private void RecordRecentDocument(string documentPath)
        {
            if (string.IsNullOrWhiteSpace(documentPath) || !System.IO.File.Exists(documentPath))
                return;

            try
            {
                _recentDocuments?.AddOrUpdate(documentPath);
                _window?.RefreshRecentDocuments();
            }
            catch (Exception ex)
            {
                Trace.TraceError($"[InventorAssemblyGen] Could not record recent Inventor document '{documentPath}': {ex}");
                _window?.ReportRecentDocumentError(documentPath, ex);
            }
        }

        private void ShowAssistant()
        {
            if (_application == null)
                return;

            if (_window == null || !_window.IsVisible)
            {
                _window = new InventorAssemblyWindow(_application, _recentDocuments);
                _window.Closed += (sender, args) =>
                {
                    if (ReferenceEquals(_window, sender))
                        _window = null;
                };
                new WindowInteropHelper(_window).Owner = new IntPtr(Convert.ToInt64(_application.MainFrameHWND));
                _window.Show();
            }
            else
            {
                _window.Activate();
            }
        }

        private void AddRibbonButton(string ribbonName)
        {
            try
            {
                Ribbon ribbon = _application.UserInterfaceManager.Ribbons[ribbonName];
                                RibbonTab tab;
                                try
                                {
                                    tab = ribbon.RibbonTabs[TabId];
                                }
                                catch
                                {
                                    tab = ribbon.RibbonTabs.Add("Assembly Generator", TabId, AddInId, "", false, false);
                                }

                                RibbonPanel panel;
                                try
                                {
                                    panel = tab.RibbonPanels[PanelId];
                                }
                                catch
                                {
                                    panel = tab.RibbonPanels.Add("Assistant", PanelId, AddInId, "", false);
                                }

                if (_buttonDefinition == null)
                {
                    try
                    {
                        _buttonDefinition = (ButtonDefinition)_application.CommandManager.ControlDefinitions[ButtonId];
                    }
                    catch
                    {
                        _buttonDefinition = _application.CommandManager.ControlDefinitions.AddButtonDefinition(
                            "Open Assistant",
                            ButtonId,
                            CommandTypesEnum.kNonShapeEditCmdType,
                            AddInId,
                            "Open the Inventor Assembly Generator assistant.",
                            "Open Assembly Generator",
                            null,
                            null,
                            ButtonDisplayEnum.kDisplayTextInLearningMode);
                    }
                }
                _buttonDefinition.OnExecute -= ButtonDefinition_OnExecute;
                _buttonDefinition.OnExecute += ButtonDefinition_OnExecute;

                try
                {
                    panel.CommandControls.AddButton(_buttonDefinition, false);
                }
                catch (COMException)
                {
                    Trace.TraceInformation($"[InventorAssemblyGen] Ribbon button already exists on '{ribbonName}'.");
                }

                if (_browserButton == null)
                {
                    try
                    {
                        _browserButton = (ButtonDefinition)_application.CommandManager.ControlDefinitions[BrowserButtonId];
                    }
                    catch
                    {
                        _browserButton = _application.CommandManager.ControlDefinitions.AddButtonDefinition(
                            "Parts Browser",
                            BrowserButtonId,
                            CommandTypesEnum.kNonShapeEditCmdType,
                            AddInId,
                            "Search McMaster-Carr and TraceParts inside Inventor; downloaded STEP parts are published into Content Center.",
                            "Parts Browser",
                            null,
                            null,
                            ButtonDisplayEnum.kDisplayTextInLearningMode);
                    }
                }
                _browserButton.OnExecute -= BrowserButton_OnExecute;
                _browserButton.OnExecute += BrowserButton_OnExecute;
                try
                {
                    panel.CommandControls.AddButton(_browserButton, false);
                }
                catch (COMException)
                {
                    Trace.TraceInformation($"[InventorAssemblyGen] Parts Browser button already exists on '{ribbonName}'.");
                }
            }
            catch (Exception ex)
            {
                Trace.TraceError($"[InventorAssemblyGen] Could not add ribbon button to '{ribbonName}': {ex}");
                throw;
            }
        }

        private void ButtonDefinition_OnExecute(NameValueMap context)
        {
            ShowAssistant();
        }

        private void BrowserButton_OnExecute(NameValueMap context)
        {
            try
            {
                ShowPartsBrowser();
            }
            catch (Exception ex)
            {
                Trace.TraceError($"[InventorAssemblyGen] Could not open the Parts Browser: {ex}");
                System.Windows.Forms.MessageBox.Show("The Parts Browser could not open: " + ex.Message, "Parts Browser");
            }
        }

        /// <summary>Shows the docked Parts Browser (created on first use; the browser starts when its window gets a handle).</summary>
        private void ShowPartsBrowser()
        {
            if (_application == null)
                return;
            if (_browserWindow == null)
            {
                DockableWindows windows = _application.UserInterfaceManager.DockableWindows;
                bool isNew = false;
                try
                {
                    _browserWindow = windows[BrowserWindowId];
                }
                catch
                {
                    _browserWindow = windows.Add(AddInId, BrowserWindowId, "Parts Browser");
                    isNew = true;
                }
                _browserPanel = new PartsBrowserPanel(_application) { Size = new System.Drawing.Size(420, 700) };
                _browserPanel.CreateControl();
                _browserWindow.AddChild(_browserPanel.Handle);
                _browserPanel.FitToHost();
                _browserWindow.ShowVisibilityCheckBox = true;
                if (isNew)
                {
                    _browserWindow.DockingState = DockingStateEnum.kDockRight;
                    _browserWindow.Width = 560; // later sizes are the user's, kept by Inventor
                }
            }
            _browserWindow.Visible = true;
        }
    }
}


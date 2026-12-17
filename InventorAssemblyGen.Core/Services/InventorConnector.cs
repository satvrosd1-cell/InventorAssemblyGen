using System;
using System.Runtime.InteropServices;
using Inventor;

namespace InventorAssemblyGen.Core
{
    /// <summary>
    /// Connects to a running Inventor instance or creates a new one.
    /// Based on the VSIX Inventor Automation API template (debugPluginLocally/InventorConnector.cs).
    /// </summary>
    public class InventorConnector : IDisposable
    {
        private Application _instance;
        private bool _createdByUs;
        private const string ProgId = "Inventor.Application";

        public Application Application => _instance;
        public bool IsConnected => _instance != null;
        public dynamic InventorServer => _instance as InventorServer;

        public InventorConnector()
        {
            Connect();
        }

        /// <summary>
        /// Connects to Inventor and returns it as InventorServer for automation.
        /// </summary>
        public InventorServer GetInventorServer()
        {
            Connect();
            _instance.SilentOperation = true;
            return _instance as InventorServer;
        }

        /// <summary>
        /// Connects to running Inventor or creates a new instance.
        /// </summary>
        private void Connect()
        {
            if (_instance == null)
            {
                _instance = TryConnectToRunningInstance();
                if (_instance == null)
                {
                    _instance = TryCreateInstance();
                    _createdByUs = _instance != null;
                }
                if (_instance == null)
                    throw new ApplicationException("Could not connect to Inventor. Make sure Autodesk Inventor 2027 is installed.");
            }
        }

        private static Application TryCreateInstance()
        {
            Application app = null;
            try
            {
                Type type = Type.GetTypeFromProgID(ProgId);
                app = Activator.CreateInstance(type) as Application;
                if (app != null)
                {
                    app.Visible = true;
                }
                return app;
            }
            catch
            {
                return null;
            }
        }

        private static Application TryConnectToRunningInstance()
        {
            Application app = null;
            try
            {
                app = Marshal2.GetActiveObject(ProgId) as Application;
                return app;
            }
            catch
            {
                return null;
            }
        }

        public void Dispose()
        {
            if (_instance != null)
            {
                Marshal.ReleaseComObject(_instance);
                _instance = null;
            }
        }
    }
}

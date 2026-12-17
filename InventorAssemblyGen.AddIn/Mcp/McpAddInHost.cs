using System;
using System.Diagnostics;
using System.Text.Json;
using System.Threading;
using System.Windows.Threading;
using InventorAssemblyGen.Core.Mcp;
using InventorAssemblyGen.Core.Projects;

namespace InventorAssemblyGen.AddIn.Mcp
{
    /// <summary>
    /// Hosts the MCP named-pipe server inside the add-in: each request is marshalled onto Inventor's UI thread
    /// and run through <see cref="ToolRouter"/>. Tool errors travel as MCP results (Ok = true).
    /// </summary>
    public sealed class McpAddInHost : IDisposable
    {
        private readonly ToolRouter _router;
        private readonly Func<string, JsonElement, CancellationToken, McpToolResult> _handle;
        private readonly UiThreadInvoker _invoker;
        private readonly PipeServerHost _server;

        public McpAddInHost(Inventor.Application app, RecentDocumentStore recent, Dispatcher dispatcher)
            : this(CreateRouter(app, recent, dispatcher, out var router), a => dispatcher.BeginInvoke(a), PipeProtocol.PipeName)
        {
            _router = router;
        }

        /// <summary>Seam for tests: any tool handler, any UI-thread post function, any pipe name.</summary>
        public McpAddInHost(Func<string, JsonElement, McpToolResult> handle, Action<Action> post, string pipeName)
            : this(Wrap(handle ?? throw new ArgumentNullException(nameof(handle))), post, pipeName)
        {
        }

        /// <summary>
        /// Seam for tests, and the production path: the handler also gets a token that is cancelled when the pipe
        /// client that sent the request disconnects.
        /// </summary>
        public McpAddInHost(Func<string, JsonElement, CancellationToken, McpToolResult> handle, Action<Action> post, string pipeName)
        {
            _handle = handle ?? throw new ArgumentNullException(nameof(handle));
            _invoker = new UiThreadInvoker(post);
            _server = new PipeServerHost(pipeName, OnRequest);
        }

        private static Func<string, JsonElement, CancellationToken, McpToolResult> Wrap(Func<string, JsonElement, McpToolResult> handle)
            => (tool, args, _) => handle(tool, args);

        private static Func<string, JsonElement, CancellationToken, McpToolResult> CreateRouter(
            Inventor.Application app, RecentDocumentStore recent, Dispatcher dispatcher, out ToolRouter router)
        {
            if (dispatcher == null) throw new ArgumentNullException(nameof(dispatcher));
            router = new ToolRouter(app, recent);
            return router.Handle;
        }

        public void Start()
        {
            _server.Start();
            Trace.TraceInformation("[InventorAssemblyGen] MCP pipe server started.");
        }

        private PipeResponse OnRequest(PipeRequest req, CancellationToken callerGone)
        {
            var result = _invoker.Invoke(() => _handle(req.Tool, req.Args, callerGone), ToolRouter.GetTimeout(req.Tool, req.Args),
                callerGone, ToolRouter.StillRunningMessage(req.Tool));
            return new PipeResponse { Id = req.Id, Ok = true, Result = result };
        }

        public void Dispose()
        {
            try { _server.Dispose(); }
            catch (Exception ex) { Trace.TraceError($"[InventorAssemblyGen] Error stopping MCP pipe server: {ex}"); }
            try { _router?.Dispose(); }
            catch (Exception ex) { Trace.TraceError($"[InventorAssemblyGen] Error disposing MCP tool router: {ex}"); }
            Trace.TraceInformation("[InventorAssemblyGen] MCP pipe server stopped.");
        }
    }
}

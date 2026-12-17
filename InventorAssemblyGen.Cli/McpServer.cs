using System;
using System.IO;
using System.Threading;
using InventorAssemblyGen.Core.Knowledge;
using InventorAssemblyGen.Core.Macros;
using InventorAssemblyGen.Core.Mcp;

namespace InventorAssemblyGen.Cli
{
    /// <summary>
    /// Stdio bridge: MCP JSON-RPC on stdin/stdout. inventor_macro and inventor_knowledge are served locally
    /// (file access only, never COM); every other tools/call is forwarded to the add-in pipe.
    /// </summary>
    internal sealed class McpServer : IDisposable
    {
        private readonly AddInPipeClient _client;
        private readonly McpRequestHandler _handler;

        public McpServer(AddInPipeClient client)
        {
            _client = client;
            var router = new LocalToolRouter(
                new MacroStore(LocalToolPaths.MacrosDirectory),
                new KnowledgeIndex(() => KnowledgeConfig.Load(LocalToolPaths.KnowledgeConfigPath)),
                client.Call);
            _handler = new McpRequestHandler(router.Call);
        }

        public void Run(TextReader input, TextWriter output, CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                var line = McpStdioTransport.ReadMessage(input);
                if (line == null) break;

                string response;
                try
                {
                    response = _handler.HandleLine(line);
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine($"[mcp-server] {ex}");
                    continue;
                }

                if (response != null)
                    McpStdioTransport.WriteMessage(output, response);
            }
        }

        public void Dispose() => _client.Dispose();
    }
}

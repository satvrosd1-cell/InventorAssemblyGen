using System;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Threading;

namespace InventorAssemblyGen.Core.Mcp
{
    /// <summary>
    /// Calls the add-in over the named pipe. Each call opens its own connection, sends one request, reads one
    /// response and disconnects, so the single-instance server is never held by an idle client.
    /// </summary>
    public sealed class AddInPipeClient : IDisposable
    {
        private const string UnavailableMessage =
            "Inventor add-in not running — start Inventor 2027 with the InventorAssemblyGen add-in loaded.";
        private const string BusyMessage = "Another MCP client is using Inventor right now; try again.";
        private const string NoResponseMessage = "No response from the Inventor add-in.";

        /// <summary>Longest server-side wait (600 s script maximum) plus 30 s of slack.</summary>
        public static readonly TimeSpan DefaultResponseTimeout = TimeSpan.FromSeconds(630);

        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);

        private readonly string _pipeName;
        private readonly TimeSpan _connectTimeout;
        private readonly TimeSpan _responseTimeout;

        public AddInPipeClient(string pipeName = PipeProtocol.PipeName, TimeSpan? connectTimeout = null, TimeSpan? responseTimeout = null)
        {
            _pipeName = pipeName;
            _connectTimeout = connectTimeout ?? TimeSpan.FromSeconds(3);
            _responseTimeout = responseTimeout ?? DefaultResponseTimeout;
        }

        public McpToolResult Call(string tool, JsonElement args)
        {
            // CurrentUserOnly: the connection is refused unless the pipe is owned by the current user.
            using var pipe = new NamedPipeClientStream(".", _pipeName, PipeDirection.InOut,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            try
            {
                pipe.Connect((int)_connectTimeout.TotalMilliseconds);
            }
            catch (TimeoutException)
            {
                // The pipe exists but no instance is free: the single server instance is serving another client.
                return PipeExists()
                    ? McpToolResult.Error(PipeErrorCodes.Busy, BusyMessage)
                    : McpToolResult.Error(PipeErrorCodes.AddInUnavailable, UnavailableMessage);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                return McpToolResult.Error(PipeErrorCodes.AddInUnavailable, UnavailableMessage);
            }

            using var cts = new CancellationTokenSource(_responseTimeout);
            try
            {
                using var reader = new StreamReader(pipe, Utf8NoBom, false, 64 * 1024, true);
                using var writer = new StreamWriter(pipe, Utf8NoBom, 64 * 1024, true) { AutoFlush = false };
                var request = new PipeRequest { Id = Guid.NewGuid().ToString("N"), Tool = tool, Args = args };
                writer.Write(PipeProtocol.Serialize(request));
                writer.Write('\n');
                writer.FlushAsync(cts.Token).GetAwaiter().GetResult();
                var line = reader.ReadLineAsync(cts.Token).AsTask().GetAwaiter().GetResult();
                if (line == null) throw new IOException("Pipe closed by server.");
                var response = PipeProtocol.ParseResponse(line);
                if (response.Ok)
                    return response.Result ?? new McpToolResult();
                return McpToolResult.Error(
                    response.Error?.Code ?? PipeErrorCodes.InternalError,
                    response.Error?.Message ?? "Unknown error.");
            }
            catch (OperationCanceledException)
            {
                return McpToolResult.Error(PipeErrorCodes.Timeout, NoResponseMessage);
            }
            catch (Exception ex) when (ex is IOException || ex is ObjectDisposedException)
            {
                return McpToolResult.Error(PipeErrorCodes.AddInUnavailable, UnavailableMessage);
            }
            catch (JsonException ex)
            {
                return McpToolResult.Error(PipeErrorCodes.InternalError, "Malformed response from add-in: " + ex.Message);
            }
        }

        /// <summary>
        /// True when the pipe name is listed under \\.\pipe\. Enumerating the pipe namespace does not open the pipe,
        /// so it cannot take the server's only instance.
        /// </summary>
        private bool PipeExists()
        {
            try
            {
                foreach (string path in Directory.EnumerateFiles(@"\\.\pipe\"))
                {
                    if (string.Equals(Path.GetFileName(path), _pipeName, StringComparison.OrdinalIgnoreCase))
                        return true;
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
            }
            return false;
        }

        /// <summary>Nothing to release: connections live only for the duration of one call.</summary>
        public void Dispose()
        {
        }
    }
}

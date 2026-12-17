using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace InventorAssemblyGen.Core.Mcp
{
    public sealed class PipeServerHost : IDisposable
    {
        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false);
        private static readonly TimeSpan MinCreateBackoff = TimeSpan.FromMilliseconds(100);
        private static readonly TimeSpan MaxCreateBackoff = TimeSpan.FromSeconds(5);

        /// <summary>How often the connection is checked for a client that went away while a request is being handled.</summary>
        internal static readonly TimeSpan DisconnectPollInterval = TimeSpan.FromMilliseconds(100);

        private readonly string _pipeName;
        private readonly Func<PipeRequest, CancellationToken, PipeResponse> _handler;
        private readonly CancellationTokenSource _cts = new CancellationTokenSource();
        private readonly object _sync = new object();
        private Thread _thread;
        private NamedPipeServerStream _current;
        private bool _disposed;

        public PipeServerHost(string pipeName, Func<PipeRequest, PipeResponse> handler)
            : this(pipeName, Wrap(handler ?? throw new ArgumentNullException(nameof(handler))))
        {
        }

        /// <summary>
        /// The handler's token is cancelled when the client that sent the request disconnects (or the host stops)
        /// before the handler returns, so work nobody waits for any more can stop instead of being applied.
        /// </summary>
        public PipeServerHost(string pipeName, Func<PipeRequest, CancellationToken, PipeResponse> handler)
        {
            _pipeName = pipeName ?? throw new ArgumentNullException(nameof(pipeName));
            _handler = handler ?? throw new ArgumentNullException(nameof(handler));
        }

        private static Func<PipeRequest, CancellationToken, PipeResponse> Wrap(Func<PipeRequest, PipeResponse> handler)
            => (request, _) => handler(request);

        public void Start()
        {
            lock (_sync)
            {
                if (_thread != null || _disposed) return;
                _thread = new Thread(Loop) { IsBackground = true, Name = "InventorAssemblyGen.PipeServer" };
                _thread.Start();
            }
        }

        /// <summary>
        /// One instance, current user only. The owner is set to the user's SID explicitly (an elevated process would
        /// otherwise default to BUILTIN\Administrators), so clients connecting with PipeOptions.CurrentUserOnly accept it.
        /// FirstPipeInstance makes creation fail instead of joining a pipe that another process already owns.
        /// </summary>
        private NamedPipeServerStream CreateServerStream()
        {
            SecurityIdentifier user = WindowsIdentity.GetCurrent().User;
            var security = new PipeSecurity();
            security.SetOwner(user);
            security.AddAccessRule(new PipeAccessRule(user, PipeAccessRights.FullControl, AccessControlType.Allow));
            return NamedPipeServerStreamAcl.Create(
                _pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous | PipeOptions.FirstPipeInstance, 0, 0, security);
        }

        /// <summary>
        /// Creates the next server instance. On failure (name taken by another process, transient OS error) it backs
        /// off 100 ms doubling up to 5 s, and traces only the first failure, a changed error, and the recovery.
        /// Returns null when cancelled.
        /// </summary>
        private NamedPipeServerStream CreateWithBackoff(CancellationToken token, ref string lastError)
        {
            TimeSpan delay = MinCreateBackoff;
            while (!token.IsCancellationRequested)
            {
                try
                {
                    var server = CreateServerStream();
                    if (lastError != null)
                    {
                        Trace.TraceInformation($"[InventorAssemblyGen] MCP pipe '{_pipeName}' is available again.");
                        lastError = null;
                    }
                    return server;
                }
                catch (Exception ex)
                {
                    string error = ex.GetType().Name + ": " + ex.Message;
                    if (error != lastError)
                    {
                        Trace.TraceWarning($"[InventorAssemblyGen] Cannot create MCP pipe '{_pipeName}' ({error}); retrying.");
                        lastError = error;
                    }
                    if (token.WaitHandle.WaitOne(delay)) return null;
                    delay = TimeSpan.FromTicks(Math.Min(delay.Ticks * 2, MaxCreateBackoff.Ticks));
                }
            }
            return null;
        }

        private void Loop()
        {
            var token = _cts.Token;
            string lastCreateError = null;
            while (!token.IsCancellationRequested)
            {
                NamedPipeServerStream server = null;
                try
                {
                    server = CreateWithBackoff(token, ref lastCreateError);
                    if (server == null) return;
                    lock (_sync)
                    {
                        if (_disposed) { server.Dispose(); return; }
                        _current = server;
                    }
                    server.WaitForConnectionAsync(token).GetAwaiter().GetResult();
                    Serve(server, token);
                }
                catch (OperationCanceledException) { }
                catch (Exception) when (token.IsCancellationRequested) { }
                catch (Exception)
                {
                    // Transient failure while serving (client vanished): back off briefly and accept again.
                    if (token.WaitHandle.WaitOne(100)) return;
                }
                finally
                {
                    lock (_sync) { if (ReferenceEquals(_current, server)) _current = null; }
                    try { server?.Dispose(); } catch { }
                }
            }
        }

        private void Serve(NamedPipeServerStream server, CancellationToken token)
        {
            using var reader = new StreamReader(server, Utf8NoBom, false, 64 * 1024, true);
            using var writer = new StreamWriter(server, Utf8NoBom, 64 * 1024, true);
            while (!token.IsCancellationRequested && server.IsConnected)
            {
                var line = reader.ReadLineAsync(token).AsTask().GetAwaiter().GetResult();
                if (line == null) return;
                if (line.Length == 0) continue;
                PipeResponse response;
                using (var call = CancellationTokenSource.CreateLinkedTokenSource(token))
                using (new DisconnectWatch(server, call))
                {
                    response = Handle(line, call.Token);
                }
                writer.Write(PipeProtocol.Serialize(response));
                writer.Write('\n');
                writer.Flush();
            }
        }

        private PipeResponse Handle(string line, CancellationToken cancellation)
        {
            PipeRequest request;
            try
            {
                request = PipeProtocol.ParseRequest(line);
            }
            catch (Exception ex)
            {
                return Fail(string.Empty, PipeErrorCodes.InvalidArgs, "Malformed request: " + ex.Message);
            }
            try
            {
                var response = _handler(request, cancellation) ?? new PipeResponse { Ok = true, Result = new McpToolResult() };
                response.Id = request.Id;
                return response;
            }
            catch (Exception ex)
            {
                return Fail(request.Id, PipeErrorCodes.InternalError, ex.Message);
            }
        }

        /// <summary>
        /// While a request is being handled nothing reads the pipe, so a client that closes its end is not noticed by
        /// the stream. This polls the pipe (PeekNamedPipe reads nothing) and cancels the call when the client is gone.
        /// </summary>
        private sealed class DisconnectWatch : IDisposable
        {
            private const int ErrorBrokenPipe = 109;
            private const int ErrorNoData = 232;
            private const int ErrorPipeNotConnected = 233;

            private readonly NamedPipeServerStream _server;
            private readonly CancellationTokenSource _call;
            private readonly Timer _timer;
            private readonly object _gate = new object();
            private bool _stopped;

            public DisconnectWatch(NamedPipeServerStream server, CancellationTokenSource call)
            {
                _server = server;
                _call = call;
                _timer = new Timer(_ => Poll(), null, DisconnectPollInterval, DisconnectPollInterval);
            }

            private void Poll()
            {
                lock (_gate)
                {
                    if (_stopped || _call.IsCancellationRequested) return;
                    bool gone;
                    try
                    {
                        gone = !_server.IsConnected || ClientClosed(_server.SafePipeHandle);
                    }
                    catch (Exception)
                    {
                        gone = true; // the stream was disposed or broken: nobody can receive the response
                    }
                    if (!gone) return;
                    try { _call.Cancel(); } catch (Exception) { }
                }
            }

            private static bool ClientClosed(SafePipeHandle handle)
            {
                if (PeekNamedPipe(handle, IntPtr.Zero, 0, IntPtr.Zero, out _, IntPtr.Zero)) return false;
                int error = Marshal.GetLastWin32Error();
                return error == ErrorBrokenPipe || error == ErrorNoData || error == ErrorPipeNotConnected;
            }

            public void Dispose()
            {
                lock (_gate) { _stopped = true; }
                _timer.Dispose();
            }

            [DllImport("kernel32.dll", SetLastError = true)]
            [return: MarshalAs(UnmanagedType.Bool)]
            private static extern bool PeekNamedPipe(SafePipeHandle hNamedPipe, IntPtr lpBuffer, uint nBufferSize,
                IntPtr lpBytesRead, out uint lpTotalBytesAvail, IntPtr lpBytesLeftThisMessage);
        }

        private static PipeResponse Fail(string id, string code, string message)
            => new PipeResponse { Id = id, Ok = false, Error = new PipeError { Code = code, Message = message } };

        public void Dispose()
        {
            NamedPipeServerStream current;
            Thread thread;
            lock (_sync)
            {
                if (_disposed) return;
                _disposed = true;
                current = _current;
                thread = _thread;
            }
            try { _cts.Cancel(); } catch { }
            try { current?.Dispose(); } catch { }
            if (thread != null && thread != Thread.CurrentThread) thread.Join(TimeSpan.FromSeconds(2));
        }
    }
}

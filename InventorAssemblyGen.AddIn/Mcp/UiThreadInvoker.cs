using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using InventorAssemblyGen.Core.Mcp;

namespace InventorAssemblyGen.AddIn.Mcp
{
    /// <summary>
    /// Runs work on the Inventor UI thread via a caller-supplied post function. One item at a time.
    /// If the wait times out before the posted item has started, the item is abandoned: when the UI thread
    /// reaches it, it skips the work and frees the invoker. Only work that had already started keeps running
    /// after a timeout, and further calls report "busy" until it finishes.
    /// </summary>
    /// <remarks>
    /// Remaining gap: an abandoned item frees the invoker only when the UI thread eventually runs it. If the
    /// dispatcher shuts down with the item still queued, the invoker stays busy; that only happens while
    /// Inventor (and with it this add-in) is shutting down.
    /// </remarks>
    public sealed class UiThreadInvoker
    {
        private const int Pending = 0;
        private const int Started = 1;
        private const int Abandoned = 2;

        /// <summary>What a timeout says by default about work that had already started.</summary>
        public const string DefaultStillRunningMessage = "the script may still be running inside Inventor and cannot be safely aborted.";

        private readonly Action<Action> _post;
        private int _running;

        public UiThreadInvoker(Action<Action> post)
        {
            _post = post ?? throw new ArgumentNullException(nameof(post));
        }

        public McpToolResult Invoke(Func<McpToolResult> work, TimeSpan timeout)
            => Invoke(work, timeout, CancellationToken.None, null);

        /// <summary>
        /// <paramref name="callerGone"/> is cancelled when nobody waits for the result any more: an item that has not
        /// started yet is then abandoned; started work keeps being waited for (it observes the token itself).
        /// <paramref name="stillRunningMessage"/> completes "Timed out after Ns; ..." when started work outlives the timeout.
        /// </summary>
        public McpToolResult Invoke(Func<McpToolResult> work, TimeSpan timeout, CancellationToken callerGone, string stillRunningMessage = null)
        {
            if (Interlocked.CompareExchange(ref _running, 1, 0) != 0)
                return McpToolResult.Error(PipeErrorCodes.Busy, "Inventor is still running a previous request.");

            var done = new TaskCompletionSource<McpToolResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            var state = new int[] { Pending };
            try
            {
                _post(() =>
                {
                    if (Interlocked.CompareExchange(ref state[0], Started, Pending) != Pending)
                    {
                        // The caller already gave up waiting: never start the work, just free the invoker.
                        Volatile.Write(ref _running, 0);
                        return;
                    }
                    McpToolResult result;
                    try { result = work(); }
                    catch (Exception ex) { result = McpToolResult.Error(PipeErrorCodes.InternalError, ex.Message); }
                    Volatile.Write(ref _running, 0);
                    done.TrySetResult(result ?? McpToolResult.Text(string.Empty));
                });
            }
            catch (Exception ex)
            {
                Volatile.Write(ref _running, 0);
                return McpToolResult.Error(PipeErrorCodes.InternalError, ex.Message);
            }

            var waited = Stopwatch.StartNew();
            bool finished;
            try
            {
                finished = done.Task.Wait(timeout, callerGone);
            }
            catch (OperationCanceledException)
            {
                if (Interlocked.CompareExchange(ref state[0], Abandoned, Pending) == Pending)
                    return McpToolResult.Error(PipeErrorCodes.Timeout,
                        "The caller went away before Inventor started the request; it was cancelled and will not run.");
                TimeSpan left = timeout - waited.Elapsed;
                finished = done.Task.Wait(left > TimeSpan.Zero ? left : TimeSpan.Zero);
            }
            if (finished)
                return done.Task.Result;

            int seconds = (int)Math.Round(timeout.TotalSeconds);
            if (Interlocked.CompareExchange(ref state[0], Abandoned, Pending) == Pending)
                return McpToolResult.Error(PipeErrorCodes.Timeout,
                    $"Timed out after {seconds}s waiting for Inventor to become free; the request was cancelled and will not run.");
            if (done.Task.IsCompleted)
                return done.Task.Result; // finished in the instant between the wait and the abandon attempt
            return McpToolResult.Error(PipeErrorCodes.Timeout,
                $"Timed out after {seconds}s; " + (stillRunningMessage ?? DefaultStillRunningMessage));
        }
    }
}

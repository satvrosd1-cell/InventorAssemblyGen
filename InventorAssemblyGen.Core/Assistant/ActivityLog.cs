using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace InventorAssemblyGen.Core.Assistant
{
    /// <summary>
    /// Keeps the most recent log entries in memory and appends them to the log file in batches on a
    /// background task, so callers (the UI thread included) never wait on disk.
    /// </summary>
    public sealed class ActivityLog : IDisposable
    {
        private readonly string _filePath;
        private readonly int _capacity;
        private readonly Action<string, string> _appendText;
        private readonly Queue<string> _recent = new Queue<string>();
        private readonly Channel<object> _pending = Channel.CreateUnbounded<object>(new UnboundedChannelOptions { SingleReader = true });
        private readonly Task _writer;
        private string _lastFailure;

        public ActivityLog(string filePath, int capacity = 500, Action<string, string> appendText = null)
        {
            _filePath = filePath;
            _capacity = capacity;
            _appendText = appendText ?? AppendToFile;
            _writer = Task.Run(WriteLoopAsync);
        }

        /// <summary>Raised on the background task when the log file cannot be written (once per distinct message).</summary>
        public event Action<string> WriteFailed;

        public void Write(string text)
        {
            string entry = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {text}";
            lock (_recent)
            {
                _recent.Enqueue(entry);
                while (_recent.Count > _capacity)
                    _recent.Dequeue();
            }
            _pending.Writer.TryWrite(entry);
        }

        public IReadOnlyList<string> Snapshot()
        {
            lock (_recent)
                return _recent.ToArray();
        }

        /// <summary>Completes when everything written so far has reached the file (or failed to).</summary>
        public Task FlushAsync()
        {
            var flushed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            if (!_pending.Writer.TryWrite(flushed))
                flushed.TrySetResult();
            return flushed.Task;
        }

        public void Dispose()
        {
            _pending.Writer.TryComplete();
            _writer.Wait(TimeSpan.FromSeconds(2));
        }

        private async Task WriteLoopAsync()
        {
            var batch = new StringBuilder();
            var waiters = new List<TaskCompletionSource>();
            while (await _pending.Reader.WaitToReadAsync().ConfigureAwait(false))
            {
                while (_pending.Reader.TryRead(out object item))
                {
                    if (item is TaskCompletionSource waiter)
                        waiters.Add(waiter);
                    else
                        batch.Append((string)item).Append(Environment.NewLine);
                }

                if (batch.Length > 0)
                {
                    try
                    {
                        _appendText(_filePath, batch.ToString());
                        _lastFailure = null;
                    }
                    catch (Exception ex)
                    {
                        // Any failure is reported, never allowed to stop the writer: a dead writer would leave
                        // FlushAsync callers waiting and make Dispose throw while the window closes.
                        if (!string.Equals(_lastFailure, ex.Message, StringComparison.Ordinal))
                        {
                            _lastFailure = ex.Message;
                            WriteFailed?.Invoke($"Could not write activity log '{_filePath}': {ex.Message}");
                        }
                    }
                    batch.Clear();
                }

                foreach (TaskCompletionSource waiter in waiters)
                    waiter.TrySetResult();
                waiters.Clear();
            }
        }

        private static void AppendToFile(string path, string text)
        {
            string directory = Path.GetDirectoryName(Path.GetFullPath(path));
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);
            File.AppendAllText(path, text);
        }
    }
}

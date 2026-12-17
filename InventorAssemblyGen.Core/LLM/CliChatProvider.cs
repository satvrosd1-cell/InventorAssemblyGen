using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace InventorAssemblyGen.Core.LLM
{
    /// <summary>The AI command-line tools the assistant can use instead of an HTTP API.</summary>
    public enum CliKind { Claude, Codex, Gemini }

    /// <summary>Result of one command-line run.</summary>
    public sealed record CliRunResult(int ExitCode, string StandardOutput, string StandardError);

    /// <summary>Runs a program with arguments and text on standard input. Replaced by a fake in tests.</summary>
    public interface ICliRunner
    {
        Task<CliRunResult> RunAsync(string fileName, IReadOnlyList<string> arguments, string standardInput,
            string workingDirectory, CancellationToken cancellationToken);
    }

    /// <summary>Runs the process for real; on cancellation or timeout the whole process tree is killed.</summary>
    public sealed class ProcessCliRunner : ICliRunner
    {
        public static readonly ProcessCliRunner Instance = new ProcessCliRunner();

        public TimeSpan Timeout { get; set; } = TimeSpan.FromMinutes(10);

        public async Task<CliRunResult> RunAsync(string fileName, IReadOnlyList<string> arguments, string standardInput,
            string workingDirectory, CancellationToken cancellationToken)
        {
            var info = new ProcessStartInfo(fileName)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
                WorkingDirectory = workingDirectory ?? Path.GetTempPath()
            };
            foreach (string argument in arguments)
                info.ArgumentList.Add(argument);
            // Plain text, no colours or spinners.
            info.Environment["NO_COLOR"] = "1";
            info.Environment["CI"] = "1";

            using var process = new Process { StartInfo = info };
            try
            {
                process.Start();
            }
            catch (Win32Exception ex)
            {
                throw new FileNotFoundException($"Could not start '{fileName}': {ex.Message}", fileName, ex);
            }

            Task<string> stdout = process.StandardOutput.ReadToEndAsync();
            Task<string> stderr = process.StandardError.ReadToEndAsync();
            try
            {
                using var writer = new StreamWriter(process.StandardInput.BaseStream, new UTF8Encoding(false));
                await writer.WriteAsync(standardInput ?? string.Empty).ConfigureAwait(false);
            }
            catch (IOException)
            {
                // The program exited (or closed its input) before reading everything; its output still tells why.
            }

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(Timeout);
            try
            {
                await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { } catch (Win32Exception) { }
                cancellationToken.ThrowIfCancellationRequested();
                throw new TimeoutException($"{Path.GetFileName(fileName)} did not answer within {Timeout.TotalMinutes:0} minutes.");
            }
            return new CliRunResult(process.ExitCode, await stdout.ConfigureAwait(false), await stderr.ConfigureAwait(false));
        }
    }

    /// <summary>Finds the AI command-line tools on this PC.</summary>
    public static class CliLocator
    {
        public static string DisplayName(CliKind kind) => kind switch
        {
            CliKind.Claude => "Claude Code CLI",
            CliKind.Codex => "Codex CLI",
            CliKind.Gemini => "Gemini CLI",
            _ => kind.ToString()
        };

        public static string InstallHint(CliKind kind) => kind switch
        {
            CliKind.Claude => "Install Claude Code (https://claude.com/claude-code) and sign in once by running 'claude' in a terminal.",
            CliKind.Codex => "Install the Codex CLI (npm install -g @openai/codex) or the ChatGPT extension for VS Code, and sign in once.",
            CliKind.Gemini => "Install the Gemini CLI (npm install -g @google/gemini-cli) and sign in once by running 'gemini' in a terminal.",
            _ => string.Empty
        };

        /// <summary>Finds the tool on PATH, in the usual install folders, or (Codex) inside the VS Code extension.</summary>
        public static string Find(CliKind kind) =>
            Find(kind,
                (Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(Path.PathSeparator),
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData));

        internal static string Find(CliKind kind, IEnumerable<string> pathDirectories, string userProfile, string appData)
        {
            string[] names = kind switch
            {
                CliKind.Claude => new[] { "claude.exe", "claude.cmd" },
                CliKind.Codex => new[] { "codex.exe", "codex.cmd" },
                CliKind.Gemini => new[] { "gemini.cmd", "gemini.exe" },
                _ => Array.Empty<string>()
            };

            var directories = new List<string>(pathDirectories.Where(d => !string.IsNullOrWhiteSpace(d)).Select(d => d.Trim().Trim('"')));
            if (!string.IsNullOrEmpty(userProfile))
                directories.Add(Path.Combine(userProfile, ".local", "bin"));
            if (!string.IsNullOrEmpty(appData))
                directories.Add(Path.Combine(appData, "npm"));

            foreach (string directory in directories)
            {
                foreach (string name in names)
                {
                    string candidate;
                    try
                    {
                        candidate = Path.Combine(directory, name);
                    }
                    catch (ArgumentException)
                    {
                        continue;
                    }
                    if (File.Exists(candidate))
                        return candidate;
                }
            }

            if (kind == CliKind.Codex && !string.IsNullOrEmpty(userProfile))
            {
                string extensions = Path.Combine(userProfile, ".vscode", "extensions");
                if (Directory.Exists(extensions))
                {
                    return Directory.GetDirectories(extensions, "openai.chatgpt-*")
                        .OrderByDescending(d => d, StringComparer.OrdinalIgnoreCase)
                        .Select(d => Path.Combine(d, "bin", "windows-x86_64", "codex.exe"))
                        .FirstOrDefault(File.Exists);
                }
            }
            return null;
        }
    }

    /// <summary>
    /// Uses an AI command-line tool (Claude Code, Codex or Gemini CLI) as the chat model, with the sign-in the
    /// user already has in that tool. Each call runs the tool once in its non-interactive mode with its own
    /// file and shell tools turned off: the conversation goes in on standard input, the answer comes back.
    /// </summary>
    public sealed class CliChatProvider : IChatProvider
    {
        public const string DefaultModel = "default";

        private const string ClaudeSystemPrompt =
            "You are the AI assistant inside an Autodesk Inventor add-in. Answer the request on standard input. " +
            "Follow the instructions it contains, including any required output format. Do not use tools.";

        private readonly CliKind _kind;
        private readonly string _executable;
        private readonly string _model;
        private readonly ICliRunner _runner;

        public CliChatProvider(CliKind kind, string executable, string model, ICliRunner runner = null)
        {
            _kind = kind;
            _executable = executable;
            _model = string.IsNullOrWhiteSpace(model) ? DefaultModel : model.Trim();
            _runner = runner ?? ProcessCliRunner.Instance;
        }

        public string DisplayName => CliLocator.DisplayName(_kind);

        /// <summary>The CLIs send the conversation to their cloud service.</summary>
        public bool IsRemote => true;

        public static IReadOnlyList<string> Models(CliKind kind) => kind switch
        {
            CliKind.Claude => new[] { DefaultModel, "sonnet", "opus", "haiku" },
            CliKind.Gemini => new[] { DefaultModel, "gemini-2.5-pro", "gemini-2.5-flash" },
            _ => new[] { DefaultModel }
        };

        public Task<IReadOnlyList<string>> GetModelsAsync(CancellationToken cancellationToken = default)
        {
            RequireExecutable();
            return Task.FromResult(Models(_kind));
        }

        public async Task<string> CompleteAsync(IReadOnlyList<ChatMessage> messages, CancellationToken cancellationToken = default)
        {
            ChatWire.ValidateMessages(messages);
            RequireExecutable();

            string prompt = RenderPrompt(messages);
            string workDir = Path.Combine(Path.GetTempPath(), "InventorAssemblyGen-cli", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(workDir);
            try
            {
                string lastMessageFile = Path.Combine(workDir, "reply.txt");
                IReadOnlyList<string> arguments = BuildArguments(_kind, _model, lastMessageFile);
                CliRunResult result = await _runner.RunAsync(_executable, arguments, prompt, workDir, cancellationToken).ConfigureAwait(false);

                string reply = _kind == CliKind.Codex && File.Exists(lastMessageFile)
                    ? File.ReadAllText(lastMessageFile, Encoding.UTF8)
                    : result.StandardOutput;
                reply = (reply ?? string.Empty).Trim();

                if (result.ExitCode != 0 || reply.Length == 0)
                {
                    string detail = LastLines(string.IsNullOrWhiteSpace(result.StandardError) ? result.StandardOutput : result.StandardError, 6);
                    throw new InvalidOperationException(
                        $"{DisplayName} failed (exit code {result.ExitCode})" +
                        (detail.Length > 0 ? ": " + detail : ".") +
                        " If it asks you to sign in, run it once in a terminal.");
                }
                return reply;
            }
            finally
            {
                try { Directory.Delete(workDir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }

        /// <summary>Command-line arguments for one non-interactive run. The prompt is always sent on standard input.</summary>
        internal static IReadOnlyList<string> BuildArguments(CliKind kind, string model, string lastMessageFile)
        {
            bool useDefault = string.IsNullOrWhiteSpace(model) || model == DefaultModel;
            var args = new List<string>();
            switch (kind)
            {
                case CliKind.Claude:
                    args.AddRange(new[] { "-p", "--output-format", "text", "--tools", "", "--strict-mcp-config", "--no-session-persistence", "--system-prompt", ClaudeSystemPrompt });
                    if (!useDefault)
                        args.AddRange(new[] { "--model", model });
                    break;
                case CliKind.Codex:
                    args.AddRange(new[] { "exec", "--skip-git-repo-check", "--sandbox", "read-only", "--color", "never", "--ephemeral", "-o", lastMessageFile });
                    if (!useDefault)
                        args.AddRange(new[] { "-m", model });
                    args.Add("-");
                    break;
                case CliKind.Gemini:
                    args.AddRange(new[] { "--approval-mode", "plan", "-o", "text", "-p", " " });
                    if (!useDefault)
                        args.AddRange(new[] { "-m", model });
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(kind));
            }
            return args;
        }

        /// <summary>Flattens the conversation into one prompt: instructions, earlier turns, then the request to answer.</summary>
        internal static string RenderPrompt(IReadOnlyList<ChatMessage> messages)
        {
            string system = string.Join("\n\n", messages.Where(m => m.Role == ChatRole.System).Select(m => m.Content.Trim()));
            List<ChatMessage> turns = messages.Where(m => m.Role != ChatRole.System).ToList();
            var text = new StringBuilder();
            if (system.Length > 0)
                text.Append("<instructions>\n").Append(system).Append("\n</instructions>\n\n");

            if (turns.Count == 1)
            {
                text.Append(turns[0].Content.Trim());
                return text.ToString();
            }

            text.Append("<conversation>\n");
            foreach (ChatMessage turn in turns)
                text.Append(turn.Role == ChatRole.User ? "User: " : "Assistant: ").Append(turn.Content.Trim()).Append("\n\n");
            text.Append("</conversation>\n\n");
            text.Append("Write the Assistant's next reply to the last User message. Reply with the text of that reply only.");
            return text.ToString();
        }

        private void RequireExecutable()
        {
            if (string.IsNullOrWhiteSpace(_executable) || !File.Exists(_executable))
                throw new FileNotFoundException($"{DisplayName} was not found on this PC. {CliLocator.InstallHint(_kind)}");
        }

        private static string LastLines(string text, int count)
        {
            if (string.IsNullOrWhiteSpace(text))
                return string.Empty;
            string[] lines = text.Replace("\r", string.Empty).Split('\n').Where(l => l.Trim().Length > 0).ToArray();
            return string.Join(" ", lines.Skip(Math.Max(0, lines.Length - count))).Trim();
        }
    }

    /// <summary>Registers the Inventor MCP server in the AI command-line tools, so they can drive Inventor too.</summary>
    public static class CliConnector
    {
        public const string ServerName = "inventor";

        /// <summary>The installed MCP server (written by the one-click installer).</summary>
        public static string DefaultServerPath => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "InventorAssemblyGen", "Cli", "InventorAssemblyGen.Cli.exe");

        /// <summary>Remove (if present) then add, so a moved server path is updated. Only the 'inventor' entry is touched.</summary>
        internal static IReadOnlyList<IReadOnlyList<string>> Commands(CliKind kind, string serverPath) => kind switch
        {
            CliKind.Claude => new IReadOnlyList<string>[]
            {
                new[] { "mcp", "remove", "--scope", "user", ServerName },
                new[] { "mcp", "add", "--scope", "user", ServerName, "--", serverPath, "mcp-server" }
            },
            CliKind.Codex => new IReadOnlyList<string>[]
            {
                new[] { "mcp", "remove", ServerName },
                new[] { "mcp", "add", ServerName, "--", serverPath, "mcp-server" }
            },
            CliKind.Gemini => new IReadOnlyList<string>[]
            {
                new[] { "mcp", "remove", "--scope", "user", ServerName },
                new[] { "mcp", "add", "--scope", "user", ServerName, serverPath, "mcp-server" }
            },
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        };

        /// <summary>Connects every installed CLI. Returns one line per CLI saying what happened.</summary>
        public static async Task<IReadOnlyList<string>> ConnectAllAsync(string serverPath, Func<CliKind, string> find = null,
            ICliRunner runner = null, CancellationToken cancellationToken = default)
        {
            find ??= CliLocator.Find;
            runner ??= ProcessCliRunner.Instance;
            var lines = new List<string>();
            if (!File.Exists(serverPath))
            {
                lines.Add($"The Inventor MCP server is not installed at {serverPath}. Run the one-click installer first.");
                return lines;
            }

            foreach (CliKind kind in new[] { CliKind.Claude, CliKind.Codex, CliKind.Gemini })
            {
                string name = CliLocator.DisplayName(kind);
                string exe = find(kind);
                if (exe == null)
                {
                    lines.Add($"{name}: not installed, skipped.");
                    continue;
                }
                IReadOnlyList<IReadOnlyList<string>> commands = Commands(kind, serverPath);
                // The remove step fails harmlessly when there is no entry yet.
                await runner.RunAsync(exe, commands[0], string.Empty, null, cancellationToken).ConfigureAwait(false);
                CliRunResult add = await runner.RunAsync(exe, commands[1], string.Empty, null, cancellationToken).ConfigureAwait(false);
                if (add.ExitCode == 0)
                {
                    lines.Add($"{name}: connected (MCP server '{ServerName}').");
                }
                else
                {
                    string detail = (string.IsNullOrWhiteSpace(add.StandardError) ? add.StandardOutput : add.StandardError ?? string.Empty).Trim();
                    lines.Add($"{name}: could not connect (exit code {add.ExitCode}){(detail.Length > 0 ? ": " + detail : ".")}");
                }
            }
            return lines;
        }
    }
}

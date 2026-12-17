using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using InventorAssemblyGen.Core.LLM;

namespace InventorAssemblyGen.Core.Tests;

internal static class CliChatTests
{
    public static int RunAll()
    {
        int failures = 0;
        var tests = new (string Name, Action Body)[]
        {
            (nameof(Cli_ClaudeArgumentsTurnToolsOffAndSendPromptOnStdin), Cli_ClaudeArgumentsTurnToolsOffAndSendPromptOnStdin),
            (nameof(Cli_CodexRunsReadOnlyAndReadsLastMessageFile), Cli_CodexRunsReadOnlyAndReadsLastMessageFile),
            (nameof(Cli_GeminiUsesPlanModeAndModel), Cli_GeminiUsesPlanModeAndModel),
            (nameof(Cli_ConversationIsRenderedWithInstructionsAndTurns), Cli_ConversationIsRenderedWithInstructionsAndTurns),
            (nameof(Cli_NonZeroExitReportsStderr), Cli_NonZeroExitReportsStderr),
            (nameof(Cli_MissingExecutableSaysHowToInstall), Cli_MissingExecutableSaysHowToInstall),
            (nameof(Cli_LocatorFindsPathAndVsCodeCodex), Cli_LocatorFindsPathAndVsCodeCodex),
            (nameof(Cli_ConnectorRegistersOnlyInstalledCliAndOnlyInventorEntry), Cli_ConnectorRegistersOnlyInstalledCliAndOnlyInventorEntry),
        };
        foreach (var (name, body) in tests)
        {
            try
            {
                body();
                Console.WriteLine($"PASS {name}");
            }
            catch (Exception ex)
            {
                failures++;
                Console.WriteLine($"FAIL {name}: {ex.Message}");
            }
        }
        return failures;
    }

    private sealed class FakeRunner : ICliRunner
    {
        public readonly List<(string File, IReadOnlyList<string> Args, string Stdin, string WorkDir)> Calls = new();
        public Func<IReadOnlyList<string>, CliRunResult> Respond = _ => new CliRunResult(0, "ok", "");

        public Task<CliRunResult> RunAsync(string fileName, IReadOnlyList<string> arguments, string standardInput,
            string workingDirectory, CancellationToken cancellationToken)
        {
            Calls.Add((fileName, arguments.ToList(), standardInput, workingDirectory));
            return Task.FromResult(Respond(arguments));
        }
    }

    private static string FakeExe()
    {
        string path = Path.Combine(Path.GetTempPath(), "iag-cli-test-" + Guid.NewGuid().ToString("N") + ".exe");
        File.WriteAllText(path, "");
        return path;
    }

    private static readonly ChatMessage[] OneTurn = { new ChatMessage(ChatRole.User, "Make a bracket.") };

    private static void Cli_ClaudeArgumentsTurnToolsOffAndSendPromptOnStdin()
    {
        string exe = FakeExe();
        var runner = new FakeRunner { Respond = _ => new CliRunResult(0, "  Here it is.\n", "") };
        string reply = new CliChatProvider(CliKind.Claude, exe, "sonnet", runner).CompleteAsync(OneTurn).GetAwaiter().GetResult();
        Assert(reply == "Here it is.", "Reply is trimmed stdout: " + reply);
        var args = runner.Calls.Single().Args;
        Assert(args[0] == "-p", "Print mode.");
        int tools = args.ToList().IndexOf("--tools");
        Assert(tools >= 0 && args[tools + 1] == "", "Built-in tools are turned off.");
        Assert(args.Contains("--strict-mcp-config"), "No MCP servers in chat mode.");
        Assert(args.Contains("--system-prompt"), "Coding persona replaced.");
        Assert(args.SkipWhile(a => a != "--model").ElementAtOrDefault(1) == "sonnet", "Model passed.");
        Assert(runner.Calls[0].Stdin == "Make a bracket.", "Prompt goes on stdin, not the command line.");
        Assert(!args.Any(a => a.Contains("bracket")), "Prompt text never appears in the arguments.");
        Assert(!Directory.Exists(runner.Calls[0].WorkDir), "Temporary working folder is removed.");

        runner.Calls.Clear();
        new CliChatProvider(CliKind.Claude, exe, CliChatProvider.DefaultModel, runner).CompleteAsync(OneTurn).GetAwaiter().GetResult();
        Assert(!runner.Calls.Single().Args.Contains("--model"), "Default model passes no --model.");
        File.Delete(exe);
    }

    private static void Cli_CodexRunsReadOnlyAndReadsLastMessageFile()
    {
        string exe = FakeExe();
        var runner = new FakeRunner();
        runner.Respond = args =>
        {
            string file = args[args.ToList().IndexOf("-o") + 1];
            File.WriteAllText(file, "Final answer.");
            return new CliRunResult(0, "progress noise", "");
        };
        string reply = new CliChatProvider(CliKind.Codex, exe, "default", runner).CompleteAsync(OneTurn).GetAwaiter().GetResult();
        Assert(reply == "Final answer.", "Codex reply comes from the last-message file: " + reply);
        var a = runner.Calls.Single().Args;
        Assert(a[0] == "exec" && a.Contains("--skip-git-repo-check") && a.Last() == "-", "exec reading stdin.");
        Assert(a.SkipWhile(x => x != "--sandbox").ElementAtOrDefault(1) == "read-only", "Read-only sandbox.");
        File.Delete(exe);
    }

    private static void Cli_GeminiUsesPlanModeAndModel()
    {
        var a = CliChatProvider.BuildArguments(CliKind.Gemini, "gemini-2.5-pro", null);
        Assert(a.SkipWhile(x => x != "--approval-mode").ElementAtOrDefault(1) == "plan", "Read-only plan mode.");
        Assert(a.Contains("-p"), "Headless mode.");
        Assert(a.SkipWhile(x => x != "-m").ElementAtOrDefault(1) == "gemini-2.5-pro", "Model passed.");
    }

    private static void Cli_ConversationIsRenderedWithInstructionsAndTurns()
    {
        string prompt = CliChatProvider.RenderPrompt(new[]
        {
            new ChatMessage(ChatRole.System, "Answer as JSON."),
            new ChatMessage(ChatRole.User, "A table."),
            new ChatMessage(ChatRole.Assistant, "How big?"),
            new ChatMessage(ChatRole.User, "1 m."),
        });
        Assert(prompt.StartsWith("<instructions>\nAnswer as JSON.\n</instructions>"), "Instructions first.");
        int u1 = prompt.IndexOf("User: A table."), a1 = prompt.IndexOf("Assistant: How big?"), u2 = prompt.IndexOf("User: 1 m.");
        Assert(u1 > 0 && a1 > u1 && u2 > a1, "Turns in order.");
        Assert(prompt.TrimEnd().EndsWith("Reply with the text of that reply only."), "Ends with the request to answer.");
    }

    private static void Cli_NonZeroExitReportsStderr()
    {
        string exe = FakeExe();
        var runner = new FakeRunner { Respond = _ => new CliRunResult(1, "", "Please log in first.") };
        try
        {
            new CliChatProvider(CliKind.Claude, exe, "default", runner).CompleteAsync(OneTurn).GetAwaiter().GetResult();
            throw new Exception("Expected an error.");
        }
        catch (InvalidOperationException ex)
        {
            Assert(ex.Message.Contains("exit code 1") && ex.Message.Contains("Please log in first."), ex.Message);
        }
        File.Delete(exe);
    }

    private static void Cli_MissingExecutableSaysHowToInstall()
    {
        try
        {
            new CliChatProvider(CliKind.Gemini, null, "default", new FakeRunner()).GetModelsAsync().GetAwaiter().GetResult();
            throw new Exception("Expected FileNotFoundException.");
        }
        catch (FileNotFoundException ex)
        {
            Assert(ex.Message.Contains("Gemini CLI was not found") && ex.Message.Contains("npm install"), ex.Message);
        }
    }

    private static void Cli_LocatorFindsPathAndVsCodeCodex()
    {
        string root = Path.Combine(Path.GetTempPath(), "iag-cli-loc-" + Guid.NewGuid().ToString("N"));
        try
        {
            string bin = Directory.CreateDirectory(Path.Combine(root, "bin")).FullName;
            File.WriteAllText(Path.Combine(bin, "claude.exe"), "");
            string ext = Directory.CreateDirectory(Path.Combine(root, ".vscode", "extensions", "openai.chatgpt-26.2.1-win32-x64", "bin", "windows-x86_64")).FullName;
            File.WriteAllText(Path.Combine(ext, "codex.exe"), "");

            Assert(CliLocator.Find(CliKind.Claude, new[] { bin }, root, null) == Path.Combine(bin, "claude.exe"), "Claude on PATH.");
            Assert(CliLocator.Find(CliKind.Codex, new[] { bin }, root, null) == Path.Combine(ext, "codex.exe"), "Codex inside the VS Code extension.");
            Assert(CliLocator.Find(CliKind.Gemini, new[] { bin }, root, null) == null, "Gemini not installed.");
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    private static void Cli_ConnectorRegistersOnlyInstalledCliAndOnlyInventorEntry()
    {
        string server = FakeExe();
        var runner = new FakeRunner();
        IReadOnlyList<string> lines = CliConnector.ConnectAllAsync(server, k => k == CliKind.Gemini ? null : "C:\\x\\" + k + ".exe", runner)
            .GetAwaiter().GetResult();
        Assert(lines.Count == 3, "One line per CLI.");
        Assert(lines[0].StartsWith("Claude Code CLI: connected") && lines[1].StartsWith("Codex CLI: connected"), string.Join(" | ", lines));
        Assert(lines[2] == "Gemini CLI: not installed, skipped.", lines[2]);
        Assert(runner.Calls.Count == 4, "remove + add for each installed CLI.");
        Assert(runner.Calls.All(c => c.Args.Contains(CliConnector.ServerName)), "Every command names only the 'inventor' entry.");
        var claudeAdd = runner.Calls[1].Args;
        Assert(claudeAdd.Take(4).SequenceEqual(new[] { "mcp", "add", "--scope", "user" }) && claudeAdd.SkipWhile(a => a != "--").Skip(1).SequenceEqual(new[] { server, "mcp-server" }),
            "Claude add: user scope, our server, mcp-server.");

        IReadOnlyList<string> missing = CliConnector.ConnectAllAsync(server + ".missing", k => "x", runner).GetAwaiter().GetResult();
        Assert(missing.Single().Contains("Run the one-click installer"), "No server installed.");
        File.Delete(server);
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition)
            throw new Exception(message);
    }
}

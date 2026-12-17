using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using InventorAssemblyGen.Core.Assistant;
using InventorAssemblyGen.Core.LLM;
using InventorAssemblyGen.Core.Models;

namespace InventorAssemblyGen.Core.Tests;

internal static class AssistantTests
{
    public static int RunAll()
    {
        int failures = 0;
        var tests = new (string Name, Action Body)[]
        {
            (nameof(ModelCatalog_HidesEmbeddingModels), ModelCatalog_HidesEmbeddingModels),
            (nameof(ModelCatalog_KeepsPreferredElseFirst), ModelCatalog_KeepsPreferredElseFirst),
            (nameof(BuildFolderNamer_AddsSuffixWhenTaken), BuildFolderNamer_AddsSuffixWhenTaken),
            (nameof(BuildFolderNamer_SanitisesName), BuildFolderNamer_SanitisesName),
            (nameof(BuildFolderNamer_MissingSaveFolderThrows), BuildFolderNamer_MissingSaveFolderThrows),
            (nameof(ErrorText_ConnectionRefused), ErrorText_ConnectionRefused),
            (nameof(ErrorText_PromptTemplate400), ErrorText_PromptTemplate400),
            (nameof(ErrorText_Unauthorized), ErrorText_Unauthorized),
            (nameof(ErrorText_TimeoutAndCutOff), ErrorText_TimeoutAndCutOff),
            (nameof(ErrorText_PlanRejected), ErrorText_PlanRejected),
            (nameof(ErrorText_FileExists), ErrorText_FileExists),
            (nameof(ErrorText_Unknown), ErrorText_Unknown),
            (nameof(Fallback_OnlyLmStudioParseOrInvalid), Fallback_OnlyLmStudioParseOrInvalid),
            (nameof(Settings_LoadsOldFile), Settings_LoadsOldFile),
            (nameof(Settings_CorruptOrEmptyFileGivesDefaults), Settings_CorruptOrEmptyFileGivesDefaults),
            (nameof(Settings_SaveRoundTripsAndLeavesNoTmp), Settings_SaveRoundTripsAndLeavesNoTmp),
            (nameof(ActivityLog_KeepsLast500), ActivityLog_KeepsLast500),
            (nameof(ActivityLog_BatchesWritesOffCaller), ActivityLog_BatchesWritesOffCaller),
            (nameof(ActivityLog_WriteFailureDoesNotThrow), ActivityLog_WriteFailureDoesNotThrow),
            (nameof(ActivityLog_ConcurrentWritersLoseNothing), ActivityLog_ConcurrentWritersLoseNothing),
            (nameof(LatencyStats_MaxAndP95), LatencyStats_MaxAndP95),
            (nameof(Session_SendStreamsThenIdle), Session_SendStreamsThenIdle),
            (nameof(Session_PlanFlow), Session_PlanFlow),
            (nameof(Session_StopThenImmediateCommandsRefused), Session_StopThenImmediateCommandsRefused),
            (nameof(Session_CancelDuringStreamingKeepsNoPartialReply), Session_CancelDuringStreamingKeepsNoPartialReply),
            (nameof(Session_BuildFailureReturnsToPlanReady), Session_BuildFailureReturnsToPlanReady),
            (nameof(Session_NonStoppableBuildHasNoStop), Session_NonStoppableBuildHasNoStop),
            (nameof(Session_InvalidTransitionsThrow), Session_InvalidTransitionsThrow),
            (nameof(MachineBuild_StopDecision), MachineBuild_StopDecision),
            (nameof(MachineBuildResult_CancelledDefaultsFalse), MachineBuildResult_CancelledDefaultsFalse),
            (nameof(Relocator_MovesEveryPathUnderTheNewRoot), Relocator_MovesEveryPathUnderTheNewRoot),
            (nameof(ErrorText_Generic400ShowsServerMessage), ErrorText_Generic400ShowsServerMessage),
            (nameof(Settings_ConcurrentSavesLeaveValidFile), Settings_ConcurrentSavesLeaveValidFile),
            (nameof(ActivityLog_NonIoFailureDoesNotThrow), ActivityLog_NonIoFailureDoesNotThrow),
            (nameof(PlannerPrompt_ExampleIsAValidPlan), PlannerPrompt_ExampleIsAValidPlan),
            (nameof(PlannerPrompt_AsksForPartFeaturesNotProgramSteps), PlannerPrompt_AsksForPartFeaturesNotProgramSteps),
            (nameof(ChatPrompt_PointsToDesignButton), ChatPrompt_PointsToDesignButton),
            (nameof(Session_PlanningConversationEndsWithUserTurn), Session_PlanningConversationEndsWithUserTurn),
            (nameof(WorkPlaneIndex_MatchesInventorOriginPlanes), WorkPlaneIndex_MatchesInventorOriginPlanes),
            (nameof(WorkPlaneIndex_McpPlaneNamesMatchInventorOriginPlanes), WorkPlaneIndex_McpPlaneNamesMatchInventorOriginPlanes),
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

    private static void ModelCatalog_HidesEmbeddingModels()
    {
        var models = ModelCatalog.Filter(new[] { "qwen/qwen3.5-9b", "text-embedding-nomic-embed-text-v1.5", "gpt-oss-20b", "gpt-oss-20b" });
        Assert(models.SequenceEqual(new[] { "qwen/qwen3.5-9b", "gpt-oss-20b" }), "Embedding models and duplicates are hidden; order kept: " + string.Join(",", models));
    }

    private static void ModelCatalog_KeepsPreferredElseFirst()
    {
        var models = new[] { "qwen/qwen3.5-9b", "gpt-oss-20b" };
        Assert(ModelCatalog.ChooseSelected(models, "gpt-oss-20b") == "gpt-oss-20b", "Preferred model kept.");
        Assert(ModelCatalog.ChooseSelected(models, "gone") == "qwen/qwen3.5-9b", "Missing preferred falls back to first.");
        Assert(ModelCatalog.ChooseSelected(Array.Empty<string>(), "x") == null, "Empty list gives null.");
    }

    private static void BuildFolderNamer_AddsSuffixWhenTaken()
    {
        string root = NewTempFolder();
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "Bracket"));
            Directory.CreateDirectory(Path.Combine(root, "Bracket (2)"));
            string next = BuildFolderNamer.NextFreeFolder(root, "Bracket");
            Assert(next == Path.Combine(root, "Bracket (3)"), "Expected Bracket (3), got " + next);
            Assert(!Directory.Exists(next), "The namer must not create the folder.");
            Assert(BuildFolderNamer.NextFreeFolder(root, "Shaft") == Path.Combine(root, "Shaft"), "A free name is used as is.");
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    private static void BuildFolderNamer_SanitisesName()
    {
        string root = NewTempFolder();
        try
        {
            Assert(BuildFolderNamer.NextFreeFolder(root, "A/B:C") == Path.Combine(root, DesignPlanValidator.FileStem("A/B:C")), "Name is sanitised with FileStem.");
            Assert(BuildFolderNamer.NextFreeFolder(root, "  ") == Path.Combine(root, "Design"), "Blank name becomes Design.");
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    private static void BuildFolderNamer_MissingSaveFolderThrows()
    {
        string missing = Path.Combine(Path.GetTempPath(), "missing-" + Guid.NewGuid().ToString("N"));
        try
        {
            BuildFolderNamer.NextFreeFolder(missing, "Bracket");
        }
        catch (DirectoryNotFoundException ex)
        {
            Assert(ex.Message == "The save folder is not available: " + missing, "Unexpected message: " + ex.Message);
            return;
        }
        throw new Exception("A missing save folder must throw.");
    }

    private static void ErrorText_ConnectionRefused()
    {
        var error = AssistantErrorText.From(
            new InvalidOperationException("Could not reach X.", new HttpRequestException("refused")),
            "LM Studio",
            "http://localhost:1234/v1");
        Equal("LM Studio isn't reachable at http://localhost:1234/v1.", error.Sentence);
        Equal("Start LM Studio's local server, or check the URL in settings.", error.Hint);
    }

    private static void ErrorText_PromptTemplate400()
    {
        foreach (string body in new[] { "raise_exception('After the optional system message')", "Engine protocol predict request returned 500" })
        {
            var error = AssistantErrorText.From(new HttpRequestException("LM Studio returned HTTP 400: " + body, null, HttpStatusCode.BadRequest), "LM Studio", "u");
            Equal("The model rejected the conversation format.", error.Sentence);
            Equal("Try another model, or start a new conversation.", error.Hint);
        }
    }

    private static void ErrorText_Unauthorized()
    {
        foreach (HttpStatusCode status in new[] { HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden })
        {
            var error = AssistantErrorText.From(new HttpRequestException("denied", null, status), "OpenAI", "u");
            Equal("The API key was rejected.", error.Sentence);
            Equal("Open settings and enter a valid key.", error.Hint);
        }
    }

    private static void ErrorText_TimeoutAndCutOff()
    {
        Equal("The AI did not answer in time.", AssistantErrorText.From(new TimeoutException("slow"), "LM Studio", "u").Sentence);
        var cut = AssistantErrorText.From(new IOException("The reply was cut off before it finished."), "LM Studio", "u");
        Equal("The reply was cut off before it finished.", cut.Sentence);
        Equal("Try again.", cut.Hint);
    }

    private static void ErrorText_PlanRejected()
    {
        var error = AssistantErrorText.From(new InvalidDataException("not a plan"), "LM Studio", "u");
        Equal("The AI's plan could not be read.", error.Sentence);
        Equal("Add missing details in the chat and press Design it again.", error.Hint);
        var json = AssistantErrorText.From(new System.Text.Json.JsonException("Invalid plan at '$.TopAssembly.Constraints[0].Offset'"), "LM Studio", "u");
        Equal("The AI's plan could not be read.", json.Sentence);
    }

    private static void ErrorText_FileExists()
    {
        var error = AssistantErrorText.From(new IOException("'C:\\a.ipt' already exists. Choose an empty output folder."), "LM Studio", "u");
        Equal("A file with that name already exists; nothing was overwritten.", error.Sentence);
    }

    private static void ErrorText_Unknown()
    {
        Equal("Something went wrong: boom", AssistantErrorText.From(new Exception("boom"), "LM Studio", "u").Sentence);
    }

    private static void Fallback_OnlyLmStudioParseOrInvalid()
    {
        foreach (string provider in new[] { "lmstudio", "openai" })
        foreach (PlanFailureKind kind in Enum.GetValues<PlanFailureKind>())
        {
            bool expected = provider == "lmstudio" && (kind == PlanFailureKind.Unparseable || kind == PlanFailureKind.Invalid);
            Assert(PlanFallbackPolicy.ShouldFallBack(provider, kind) == expected, $"{provider}/{kind} should be {expected}.");
        }
    }

    private static void Settings_LoadsOldFile()
    {
        string root = NewTempFolder();
        try
        {
            string path = Path.Combine(root, "settings.json");
            File.WriteAllText(path, "{\"Endpoint\":\"http://x:1/v1\",\"Model\":\"m\"}");
            AssistantSettings settings = AssistantSettings.Load(path);
            Equal("http://x:1/v1", settings.Endpoint);
            Equal("m", settings.Model);
            Equal("lmstudio", settings.Provider);
            Assert(settings.SaveFolder == null, "SaveFolder defaults to null.");
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    private static void Settings_CorruptOrEmptyFileGivesDefaults()
    {
        string root = NewTempFolder();
        try
        {
            string path = Path.Combine(root, "settings.json");
            foreach (string content in new[] { "{not json", "", "null" })
            {
                File.WriteAllText(path, content);
                AssistantSettings settings = AssistantSettings.Load(path);
                Equal("lmstudio", settings.Provider);
                Equal("http://localhost:1234/v1", settings.Endpoint);
            }
            Equal("http://localhost:1234/v1", AssistantSettings.Load(Path.Combine(root, "missing.json")).Endpoint);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    private static void Settings_SaveRoundTripsAndLeavesNoTmp()
    {
        string root = NewTempFolder();
        try
        {
            string path = Path.Combine(root, "settings.json");
            new AssistantSettings { Provider = "openai", Endpoint = "http://e/v1", Model = "gpt", SaveFolder = "C:\\Σχέδια" }.Save(path);
            new AssistantSettings { Provider = "anthropic", Endpoint = "http://e/v1", Model = "c", SaveFolder = "C:\\Σχέδια" }.Save(path);
            AssistantSettings loaded = AssistantSettings.Load(path);
            Equal("anthropic", loaded.Provider);
            Equal("C:\\Σχέδια", loaded.SaveFolder);
            Assert(!File.Exists(path + ".tmp"), "No .tmp file is left behind.");
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    private static void ActivityLog_KeepsLast500()
    {
        using var log = new ActivityLog("unused.log", appendText: (_, _) => { });
        for (int i = 0; i < 600; i++)
            log.Write("line " + i);
        IReadOnlyList<string> snapshot = log.Snapshot();
        Assert(snapshot.Count == 500, "Expected 500 entries, got " + snapshot.Count);
        Assert(snapshot[0].EndsWith("line 100", StringComparison.Ordinal), "Oldest kept entry is line 100: " + snapshot[0]);
        Assert(snapshot[0].StartsWith("[", StringComparison.Ordinal) && snapshot[0][20] == ']', "Entry has a [yyyy-MM-dd HH:mm:ss] stamp: " + snapshot[0]);
    }

    private static void ActivityLog_BatchesWritesOffCaller()
    {
        var calls = new List<string>();
        using var log = new ActivityLog("x.log", appendText: (_, text) => { lock (calls) calls.Add(text); });
        for (int i = 0; i < 50; i++)
            log.Write("entry " + i);
        log.FlushAsync().GetAwaiter().GetResult();
        string all = string.Concat(calls);
        for (int i = 0; i < 50; i++)
            Assert(all.Contains("entry " + i + Environment.NewLine), "Missing entry " + i);
        Assert(calls.Count < 50, "Writes must be batched, got " + calls.Count + " calls.");
    }

    private static void ActivityLog_WriteFailureDoesNotThrow()
    {
        int failed = 0;
        using var log = new ActivityLog("x.log", appendText: (_, _) => throw new IOException("locked"));
        log.WriteFailed += _ => failed++;
        log.Write("a");
        log.FlushAsync().GetAwaiter().GetResult();
        log.Write("b");
        log.FlushAsync().GetAwaiter().GetResult();
        Assert(failed == 1, "WriteFailed must be raised once per distinct message, got " + failed);
    }

    private static void ActivityLog_ConcurrentWritersLoseNothing()
    {
        using var log = new ActivityLog("x.log", capacity: 1000, appendText: (_, _) => { });
        Parallel.For(0, 4, t =>
        {
            for (int i = 0; i < 100; i++)
                log.Write($"t{t} {i}");
        });
        Assert(log.Snapshot().Count == 400, "Expected 400 entries, got " + log.Snapshot().Count);
    }

    private static void LatencyStats_MaxAndP95()
    {
        var stats = new UiLatencyStats();
        for (int ms = 1; ms <= 100; ms++)
            stats.Add(TimeSpan.FromMilliseconds(ms));
        Assert(stats.Count == 100, "Count is 100.");
        Assert(stats.Max == TimeSpan.FromMilliseconds(100), "Max is 100 ms.");
        Assert(stats.P95 == TimeSpan.FromMilliseconds(95), "P95 is 95 ms, got " + stats.P95.TotalMilliseconds);
        Equal("UI lag over 100 samples: max 100 ms, p95 95 ms", stats.Describe());
        stats.Reset();
        Assert(stats.Count == 0 && stats.Max == TimeSpan.Zero, "Reset clears samples.");
    }

    private static void Session_SendStreamsThenIdle()
    {
        var session = new AssistantSession();
        Assert(session.Conversation.Count == 1 && session.Conversation[0].Role == ChatRole.System, "Starts with the system prompt.");
        Assert(!session.CanSend("  "), "Blank draft cannot be sent.");
        session.BeginSend("hi");
        Assert(session.State == AssistantState.Streaming, "Send streams.");
        Assert(!session.CanSend("x") && session.CanStop, "While streaming only Stop is available.");
        session.CompleteReply("hello");
        Assert(session.State == AssistantState.Idle, "Back to Idle.");
        var roles = session.Conversation.Select(m => m.Role).ToArray();
        Assert(roles.SequenceEqual(new[] { ChatRole.System, ChatRole.User, ChatRole.Assistant }), "Conversation is system, user, assistant.");
        Equal("hello", session.Conversation[2].Content);
    }

    private static void Session_PlanFlow()
    {
        var session = new AssistantSession();
        Assert(!session.CanPlan(""), "Nothing to plan from yet.");
        Assert(session.CanPlan("plate"), "A draft is enough to plan.");
        session.BeginPlan("plate");
        Assert(session.State == AssistantState.Planning, "Planning.");
        var plan = new object();
        session.CompletePlan(plan, "summary");
        Assert(session.State == AssistantState.PlanReady && ReferenceEquals(session.CurrentPlan, plan), "Plan ready.");
        Assert(session.CanBuild(true) && !session.CanBuild(false), "Build needs an available save folder.");
        Assert(session.CanSend("more"), "The user can keep chatting with a plan ready.");
        session.BeginBuild(true);
        Assert(session.State == AssistantState.Building && session.CanStop, "Building, stoppable.");
        session.CompleteBuild();
        Assert(session.State == AssistantState.Idle && session.CurrentPlan == null, "Build complete clears the plan.");
    }

    private static void Session_StopThenImmediateCommandsRefused()
    {
        var session = new AssistantSession();
        session.BeginSend("hi");
        session.RequestStop();
        Assert(session.IsStopping, "Stopping.");
        Assert(!session.CanSend("x") && !session.CanPlan("x") && !session.CanStop, "No command while stopping.");
        AssertThrows<InvalidOperationException>(() => session.BeginSend("again"));
        session.Cancelled();
        Assert(session.State == AssistantState.Idle && !session.IsStopping, "Idle after cancel.");
        Assert(session.CanSend("x"), "Send available again.");
    }

    private static void Session_CancelDuringStreamingKeepsNoPartialReply()
    {
        var session = new AssistantSession();
        session.BeginSend("hi");
        session.RequestStop();
        session.Cancelled();
        Assert(session.Conversation.Last().Role == ChatRole.User, "No assistant message is added on cancel.");
    }

    private static void Session_BuildFailureReturnsToPlanReady()
    {
        var session = new AssistantSession();
        session.BeginPlan("plate");
        var plan = new object();
        session.CompletePlan(plan, "summary");
        session.BeginBuild(true);
        session.Fail();
        Assert(session.State == AssistantState.PlanReady && ReferenceEquals(session.CurrentPlan, plan), "A failed build keeps the plan for retry.");
        session.BeginSend("change it");
        session.Fail();
        Assert(session.State == AssistantState.PlanReady, "A failed reply keeps the plan too.");
    }

    private static void Session_NonStoppableBuildHasNoStop()
    {
        var session = new AssistantSession();
        session.BeginPlan("plate");
        session.CompletePlan(new object(), "summary");
        session.BeginBuild(false);
        Assert(!session.CanStop && !session.BuildIsStoppable, "The simple build cannot be stopped.");
    }

    private static void Session_InvalidTransitionsThrow()
    {
        var session = new AssistantSession();
        AssertThrows<InvalidOperationException>(() => session.CompleteReply("x"));
        AssertThrows<InvalidOperationException>(() => session.BeginBuild(true));
        AssertThrows<InvalidOperationException>(() => session.CompletePlan(new object(), "s"));
    }

    private static void MachineBuild_StopDecision()
    {
        Assert(!InventorAssemblyGen.Core.Builders.MachineDesignBuilder.ShouldStopBeforeStep(CancellationToken.None), "Uncancelled build continues.");
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert(InventorAssemblyGen.Core.Builders.MachineDesignBuilder.ShouldStopBeforeStep(cts.Token), "Cancelled build stops before the next step.");
    }

    private static void MachineBuildResult_CancelledDefaultsFalse()
    {
        var result = new InventorAssemblyGen.Core.Builders.MachineBuildResult(true, "a.iam", new[] { "p.ipt" });
        Assert(!result.Cancelled, "Cancelled defaults to false.");
        Assert((result with { Cancelled = true }).Cancelled, "Cancelled can be set.");
        var progress = new InventorAssemblyGen.Core.Builders.BuildProgress(1, 3, "Base");
        Assert(progress.Step == 1 && progress.Total == 3 && progress.Name == "Base", "BuildProgress carries step, total and name.");
    }

    private static void Relocator_MovesEveryPathUnderTheNewRoot()
    {
        string from = Path.Combine(Path.GetTempPath(), "provisional-root");
        string to = Path.Combine(Path.GetTempPath(), "Saves", "Bracket (2)");
        var plan = new AssemblyPlan
        {
            Name = "Bracket",
            OutputDirectory = from,
            Parts = new List<PartDefinition>
            {
                new PartDefinition { Name = "Base", FilePath = Path.Combine(from, "Base.ipt") },
                new PartDefinition { Name = "Pin", FilePath = Path.Combine(from, "sub", "Pin.ipt") }
            },
            SubAssemblies = new List<SubAssemblyDefinition> { new SubAssemblyDefinition { Name = "S", FilePath = Path.Combine(from, "S.iam") } },
            TopAssembly = new TopAssemblyDefinition { Name = "Top", FilePath = Path.Combine(from, "Top.iam") }
        };

        AssemblyPlanRelocator.Relocate(plan, from, to);

        Equal(to, plan.OutputDirectory);
        Equal(Path.Combine(to, "Base.ipt"), plan.Parts[0].FilePath);
        Equal(Path.Combine(to, "sub", "Pin.ipt"), plan.Parts[1].FilePath);
        Equal(Path.Combine(to, "S.iam"), plan.SubAssemblies[0].FilePath);
        Equal(Path.Combine(to, "Top.iam"), plan.TopAssembly.FilePath);

        plan.Parts[0].FilePath = Path.Combine(Path.GetTempPath(), "elsewhere", "X.ipt");
        AssertThrows<ArgumentException>(() => AssemblyPlanRelocator.Relocate(plan, to, from));
    }

    private static void ErrorText_Generic400ShowsServerMessage()
    {
        var objectBody = new HttpRequestException(
            "OpenAI-compatible endpoint returned HTTP 400 (Bad Request): {\"error\":{\"message\":\"No models loaded. Please load a model.\",\"type\":\"invalid_request_error\"}}",
            null, HttpStatusCode.BadRequest);
        var error = AssistantErrorText.From(objectBody, "LM Studio", "u");
        Equal("LM Studio rejected the request: No models loaded. Please load a model.", error.Sentence);
        Equal("See Details for the full error.", error.Hint);

        var stringBody = new HttpRequestException("X returned HTTP 400 (Bad Request): {\"error\":\"Context length exceeded\"}", null, HttpStatusCode.BadRequest);
        Equal("LM Studio rejected the request: Context length exceeded.", AssistantErrorText.From(stringBody, "LM Studio", "u").Sentence);

        var noJson = new HttpRequestException("X returned HTTP 400 (Bad Request): bad", null, HttpStatusCode.BadRequest);
        Equal("LM Studio rejected the request.", AssistantErrorText.From(noJson, "LM Studio", "u").Sentence);
    }

    private static void Settings_ConcurrentSavesLeaveValidFile()
    {
        string root = NewTempFolder();
        try
        {
            string path = Path.Combine(root, "settings.json");
            var errors = new System.Collections.Concurrent.ConcurrentBag<Exception>();
            Parallel.For(0, 40, i =>
            {
                try
                {
                    new AssistantSettings { Model = "m" + i }.Save(path);
                }
                catch (Exception ex)
                {
                    errors.Add(ex);
                }
            });
            Assert(errors.IsEmpty, "Concurrent saves must not fail: " + errors.FirstOrDefault()?.Message);
            Assert(AssistantSettings.Load(path).Model?.StartsWith("m", StringComparison.Ordinal) == true, "The file holds one complete save.");
            Assert(Directory.GetFiles(root).Length == 1, "No temporary files are left: " + string.Join(", ", Directory.GetFiles(root)));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    private static void ActivityLog_NonIoFailureDoesNotThrow()
    {
        int failed = 0;
        var log = new ActivityLog("x.log", appendText: (_, _) => throw new InvalidOperationException("odd"));
        log.WriteFailed += _ => failed++;
        log.Write("a");
        log.FlushAsync().GetAwaiter().GetResult();
        log.Write("b");
        log.FlushAsync().GetAwaiter().GetResult();
        log.Dispose();
        Assert(failed == 1, "A non-IO failure is reported once and the writer keeps running, got " + failed);
    }

    private static void PlannerPrompt_ExampleIsAValidPlan()
    {
        string example = MachineDesignPlanner.ExamplePlanJson;
        Assert(MachineDesignPlanner.PlanInstructionText.Contains(example, StringComparison.Ordinal), "The prompt must contain the example plan verbatim.");
        MachineDesignPlan parsed = DesignPlanSerializer.Parse(example);
        var validation = DesignPlanValidator.Validate(parsed);
        Assert(validation.IsValid, "The example plan must validate: " + string.Join(" | ", validation.Errors));
        Assert(parsed.Parts.Count >= 2 && parsed.Parts.All(p => p.Features.Count > 0), "Every example part has features.");
        Assert(parsed.Program.Steps.Count == 0, "The example leaves Program.Steps empty.");
    }

    private static void PlannerPrompt_AsksForPartFeaturesNotProgramSteps()
    {
        string prompt = MachineDesignPlanner.PlanInstructionText;
        Assert(!prompt.Contains("Prefer filling Program.Steps", StringComparison.Ordinal), "The prompt must no longer steer models to Program.Steps.");
        Assert(prompt.Contains("Leave Program.Steps empty", StringComparison.Ordinal), "The prompt must say to leave Program.Steps empty.");
        Assert(prompt.Contains("Features", StringComparison.Ordinal), "The prompt must ask for part Features.");
    }

    private static void ChatPrompt_PointsToDesignButton()
    {
        string prompt = AssistantSession.SystemPrompt;
        Assert(prompt.Contains("Design it", StringComparison.Ordinal), "The chat prompt must name the Design it button.");
        Assert(!prompt.Contains("(Box, Cylinder, Custom)", StringComparison.Ordinal), "The chat prompt must not limit designs to boxes and cylinders.");
    }

    private static void Session_PlanningConversationEndsWithUserTurn()
    {
        var session = new AssistantSession();
        session.BeginPlan("a shaft with a flange");
        Assert(session.ConversationForPlanning().Last().Role == ChatRole.User, "A fresh request ends with the user's turn.");
        Equal("a shaft with a flange", session.ConversationForPlanning().Last().Content);
        session.CompletePlan(new object(), "Plan · Shaft");

        session.BeginPlan(null);
        IReadOnlyList<ChatMessage> again = session.ConversationForPlanning();
        Assert(again.Last().Role == ChatRole.User, "After a plan summary, planning again must still end with a user turn.");
        Assert(again.Count == session.Conversation.Count + 1, "The extra turn is for the planner only, not added to the conversation.");
        Assert(session.Conversation.Last().Role == ChatRole.Assistant, "The session conversation itself is unchanged.");
    }

    private static void WorkPlaneIndex_MatchesInventorOriginPlanes()
    {
        // Inventor's origin work planes in a part: 1 = YZ, 2 = XZ, 3 = XY (measured on Inventor 2027.1:
        // a sketch on index 1 extruded along X).
        Assert(InventorAssemblyGen.Core.Builders.PartFeatureBuilder.WorkPlaneIndex(DesignSketchPlane.XY) == 3, "XY is work plane 3.");
        Assert(InventorAssemblyGen.Core.Builders.PartFeatureBuilder.WorkPlaneIndex(DesignSketchPlane.XZ) == 2, "XZ is work plane 2.");
        Assert(InventorAssemblyGen.Core.Builders.PartFeatureBuilder.WorkPlaneIndex(DesignSketchPlane.YZ) == 1, "YZ is work plane 1.");
    }

    private static void WorkPlaneIndex_McpPlaneNamesMatchInventorOriginPlanes()
    {
        // The MCP geometry and assembly services resolve "XY"/"XZ"/"YZ" through this mapping.
        Assert(InventorAssemblyGen.Core.Builders.PartFeatureBuilder.WorkPlaneIndex("XY") == 3, "MCP XY is work plane 3.");
        Assert(InventorAssemblyGen.Core.Builders.PartFeatureBuilder.WorkPlaneIndex("XZ") == 2, "MCP XZ is work plane 2.");
        Assert(InventorAssemblyGen.Core.Builders.PartFeatureBuilder.WorkPlaneIndex("YZ") == 1, "MCP YZ is work plane 1.");
        AssertThrows<ArgumentException>(() => InventorAssemblyGen.Core.Builders.PartFeatureBuilder.WorkPlaneIndex("xy"));
        AssertThrows<ArgumentException>(() => InventorAssemblyGen.Core.Builders.PartFeatureBuilder.WorkPlaneIndex((string)null));
    }

    private static void AssertThrows<T>(Action action) where T : Exception
    {
        try
        {
            action();
        }
        catch (T)
        {
            return;
        }
        throw new Exception($"Expected {typeof(T).Name}.");
    }

    private static string NewTempFolder()
    {
        string root = Path.Combine(Path.GetTempPath(), "assistant-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        return root;
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition)
            throw new Exception(message);
    }

    private static void Equal(string expected, string actual)
    {
        if (!string.Equals(expected, actual, StringComparison.Ordinal))
            throw new Exception($"Expected '{expected}', got '{actual}'.");
    }
}

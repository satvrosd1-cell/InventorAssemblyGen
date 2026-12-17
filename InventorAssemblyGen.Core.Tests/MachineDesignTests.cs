using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using InventorAssemblyGen.Core.Builders;
using InventorAssemblyGen.Core.LLM;
using InventorAssemblyGen.Core.Models;
using InventorAssemblyGen.Core.Services;

namespace InventorAssemblyGen.Core.Tests;

internal static class MachineDesignTests
{
    public static int RunAll()
    {
        var tests = new (string Name, Action Body)[]
        {
            (nameof(Plan_RoundTripsExtrudeAndRevolveFeatures), Plan_RoundTripsExtrudeAndRevolveFeatures),
            (nameof(Plan_RejectsUnknownFeatureKind), Plan_RejectsUnknownFeatureKind),
            (nameof(Validator_RejectsMissingOrUnsupportedSchemaVersion), Validator_RejectsMissingOrUnsupportedSchemaVersion),
            (nameof(Validator_RejectsRevolveOutlineWithNegativeRadius), Validator_RejectsRevolveOutlineWithNegativeRadius),
            (nameof(Validator_RequiresFirstFeatureToCreateBody), Validator_RequiresFirstFeatureToCreateBody),
            (nameof(Validator_RejectsSheetMetalParts), Validator_RejectsSheetMetalParts),
            (nameof(Validator_RejectsOccurrenceOfUnknownPart), Validator_RejectsOccurrenceOfUnknownPart),
            (nameof(Lathe_AcceptsYAndCVariantsAsValidConcepts), Lathe_AcceptsYAndCVariantsAsValidConcepts),
            (nameof(Lathe_RequiresFourthAxisChoice), Lathe_RequiresFourthAxisChoice),
            (nameof(Lathe_ScalesSpindleNoseFromWorkDiameter), Lathe_ScalesSpindleNoseFromWorkDiameter),
            (nameof(Units_ConvertsMillimetresToInventorCentimetres), Units_ConvertsMillimetresToInventorCentimetres),
            (nameof(Planner_ReturnsValidatedPlanFromFencedReply), Planner_ReturnsValidatedPlanFromFencedReply),
            (nameof(Planner_RejectsReplyWithoutPlanJson), Planner_RejectsReplyWithoutPlanJson),
            (nameof(Planner_CorrectsUnreadableReplyOnce), Planner_CorrectsUnreadableReplyOnce),
            (nameof(Planner_CorrectsInvalidPlanOnce), Planner_CorrectsInvalidPlanOnce),
            (nameof(Planner_ValidFirstReplyAsksOnce), Planner_ValidFirstReplyAsksOnce),
            (nameof(Parameters_NumbersAreUnitlessExpressions), Parameters_NumbersAreUnitlessExpressions),
            (nameof(OpenAi_SendsBearerKeyAndReturnsMessageContent), OpenAi_SendsBearerKeyAndReturnsMessageContent),
            (nameof(OpenAi_RequiresKeyAndHttpsForRemoteEndpoints), OpenAi_RequiresKeyAndHttpsForRemoteEndpoints),
            (nameof(Anthropic_SendsVersionHeaderAndSeparatesSystemPrompt), Anthropic_SendsVersionHeaderAndSeparatesSystemPrompt),
            (nameof(Remote_ErrorDoesNotLeakApiKey), Remote_ErrorDoesNotLeakApiKey),
            (nameof(ProtectedKeyStore_RoundTripsWithoutPlaintextOnDisk), ProtectedKeyStore_RoundTripsWithoutPlaintextOnDisk),
            (nameof(EngineeringToolResponseFactory_MapsInspectionToTypedValues), EngineeringToolResponseFactory_MapsInspectionToTypedValues),
            (nameof(EngineeringToolResponseFactory_MapsCapabilityStatus), EngineeringToolResponseFactory_MapsCapabilityStatus),
            (nameof(LmStudioPlanGenerator_AllowsPrimitivePlanForSimpleRequest), LmStudioPlanGenerator_AllowsPrimitivePlanForSimpleRequest),
            (nameof(Motorcycle_ProducesGeometricallyDiverseComponents), Motorcycle_ProducesGeometricallyDiverseComponents)
        };

        int failures = 0;
        foreach ((string name, Action body) in tests)
        {
            try
            {
                body();
                Console.WriteLine($"PASS {name}");
            }
            catch (Exception ex)
            {
                failures++;
                Console.Error.WriteLine($"FAIL {name}: {ex.Message}");
            }
        }
        return failures;
    }

    private static void Plan_RoundTripsExtrudeAndRevolveFeatures()
    {
        MachineDesignPlan parsed = DesignPlanSerializer.Parse(DesignPlanSerializer.Serialize(LatheConcept(FourthAxisKind.Y)));

        PartDesign spindle = parsed.Parts.Single(p => p.Id == "spindle_nose");
        Require(spindle.Features.Single() is RevolveOperation, "The spindle nose must round-trip as a revolve feature.");
        Require(((RevolveOperation)spindle.Features.Single()).Points.Count == 8, "The spindle outline must keep all eight points.");
        Require(parsed.Parts.Single(p => p.Id == "bed").Features.Single() is ExtrudeOperation, "The bed must round-trip as an extrude feature.");
    }

    private static void Plan_RejectsUnknownFeatureKind()
    {
        const string json = """
            {"SchemaVersion":1,"Status":"Concept","Name":"Test","Units":"mm",
             "Parts":[{"Id":"p","Name":"P","Kind":"Machined","Features":[{"Kind":"UnsupportedFeature","Id":"f1"}]}],
             "Assemblies":[{"Id":"a","Name":"A"}],"Occurrences":[]}
            """;
        AssertThrowsAny(() => DesignPlanSerializer.Parse(json), typeof(JsonException), typeof(NotSupportedException));
    }

    private static void Validator_RejectsMissingOrUnsupportedSchemaVersion()
    {
        MachineDesignPlan plan = LatheConcept(FourthAxisKind.Y);
        plan.SchemaVersion = 2;
        Require(!DesignPlanValidator.Validate(plan).IsValid, "Schema version 2 must be rejected by this release.");

        plan.SchemaVersion = 0;
        Require(!DesignPlanValidator.Validate(plan).IsValid, "A missing schema version must be rejected.");
    }

    private static void Validator_RejectsRevolveOutlineWithNegativeRadius()
    {
        MachineDesignPlan plan = LatheConcept(FourthAxisKind.Y);
        var spindle = (RevolveOperation)plan.Parts.Single(p => p.Id == "spindle_nose").Features.Single();
        spindle.Points[0].X = -1;

        DesignPlanValidationResult result = DesignPlanValidator.Validate(plan);
        Require(result.Errors.Any(e => e.Contains("radius")), "A negative revolve radius must be reported.");
    }

    private static void Validator_RequiresFirstFeatureToCreateBody()
    {
        MachineDesignPlan plan = LatheConcept(FourthAxisKind.Y);
        var bedFeature = (ExtrudeOperation)plan.Parts.Single(p => p.Id == "bed").Features.Single();
        bedFeature.Operation = BodyOperation.Join;

        DesignPlanValidationResult result = DesignPlanValidator.Validate(plan);
        Require(result.Errors.Any(e => e.Contains("new body")), "A first feature that joins nothing must be reported.");
    }

    private static void Validator_RejectsSheetMetalParts()
    {
        MachineDesignPlan plan = LatheConcept(FourthAxisKind.Y);
        plan.Parts[0].Kind = DesignPartKind.SheetMetal;
        Require(!DesignPlanValidator.Validate(plan).IsValid, "Sheet-metal parts must be rejected until a sheet-metal builder exists.");
    }

    private static void Validator_RejectsOccurrenceOfUnknownPart()
    {
        MachineDesignPlan plan = LatheConcept(FourthAxisKind.Y);
        plan.Occurrences[0].PartId = "missing";

        DesignPlanValidationResult result = DesignPlanValidator.Validate(plan);
        Require(result.Errors.Any(e => e.Contains("unknown part")), "An occurrence referencing a missing part must be reported.");
    }

    private static void Lathe_AcceptsYAndCVariantsAsValidConcepts()
    {
        MachineDesignPlan yPlan = LatheConcept(FourthAxisKind.Y);
        MachineDesignPlan cPlan = LatheConcept(FourthAxisKind.C);

        DesignPlanValidationResult yResult = DesignPlanValidator.Validate(yPlan);
        DesignPlanValidationResult cResult = DesignPlanValidator.Validate(cPlan);
        Require(yResult.IsValid && cResult.IsValid, "Both lathe variants must validate.");
        Require(yPlan.Parts.Any(p => p.Id == "y_slide") && !yPlan.Parts.Any(p => p.Id == "c_axis_housing"),
            "The Y variant must add only the Y slide.");
        Require(cPlan.Parts.Any(p => p.Id == "c_axis_housing") && !cPlan.Parts.Any(p => p.Id == "y_slide"),
            "The C variant must add only the C-axis housing.");
        Require(yResult.Warnings.Any(w => w.Contains("Concept layout only")), "The concept warning must always be reported.");
    }

    private static void Lathe_RequiresFourthAxisChoice()
    {
        AssertThrowsAny(() => CncLatheConceptFactory.Create(new MachineRequirements()), typeof(ArgumentException));
    }

    private static void Lathe_ScalesSpindleNoseFromWorkDiameter()
    {
        var small = (RevolveOperation)LatheConcept(FourthAxisKind.Y, 80).Parts.Single(p => p.Id == "spindle_nose").Features.Single();
        var large = (RevolveOperation)LatheConcept(FourthAxisKind.Y, 200).Parts.Single(p => p.Id == "spindle_nose").Features.Single();
        Require(Math.Abs(small.Points.Max(p => p.X) - 60) < 1e-9, "An 80 mm work diameter should give a 60 mm nose radius.");
        Require(Math.Abs(large.Points.Max(p => p.X) - 120) < 1e-9, "A 200 mm work diameter should give a 120 mm nose radius.");
    }

    private static void Units_ConvertsMillimetresToInventorCentimetres()
    {
        Require(Math.Abs(InventorUnits.ToInventorLength(100) - 10) < 1e-12, "100 mm must convert to 10 cm for the Inventor API.");
    }

    private static void Planner_ReturnsValidatedPlanFromFencedReply()
    {
        string planJson = DesignPlanSerializer.Serialize(LatheConcept(FourthAxisKind.C));
        var provider = new FakeChatProvider("Here is the plan.\n```json\n" + planJson + "\n```\nLet me know if you need changes.");
        var planner = new MachineDesignPlanner(provider);

        MachineDesignPlanResult result = planner
            .CreatePlanAsync(new[] { new ChatMessage(ChatRole.User, "Build a four-axis lathe with a C axis.") })
            .GetAwaiter().GetResult();

        Require(result.Validation.IsValid, "A fenced plan from the provider must validate.");
        Require(result.Plan.Parts.Any(p => p.Id == "c_axis_housing"), "The parsed plan must keep the C-axis housing.");
        Require(provider.LastMessages[0].Role == ChatRole.System, "The plan instruction must be the first message.");
        Require(provider.LastMessages[0].Content.Contains("Concept"), "The plan instruction must require the Concept status.");
    }

    private static void Planner_RejectsReplyWithoutPlanJson()
    {
        var planner = new MachineDesignPlanner(new FakeChatProvider("I cannot help with that."));
        AssertThrowsAny(
            () => planner.CreatePlanAsync(new[] { new ChatMessage(ChatRole.User, "Build something") }).GetAwaiter().GetResult(),
            typeof(InvalidDataException));
    }

    private static void Planner_CorrectsUnreadableReplyOnce()
    {
        string planJson = DesignPlanSerializer.Serialize(LatheConcept(FourthAxisKind.C));
        var provider = new FakeChatProvider("{\"Name\":\"Lathe\",{\"Parts\":[]}}", planJson);

        MachineDesignPlanResult result = new MachineDesignPlanner(provider)
            .CreatePlanAsync(new[] { new ChatMessage(ChatRole.User, "Build a lathe.") }).GetAwaiter().GetResult();

        Require(result.Validation.IsValid && result.Attempts == 2, "An unreadable first reply is corrected in a second round.");
        Require(provider.Calls == 2, "The planner asks exactly twice.");
        ChatMessage repair = provider.LastMessages.Last();
        Require(repair.Role == ChatRole.User && repair.Content.Contains("invalid start of a property name"),
            "The correction request quotes the parser's problem.");
        Require(provider.LastMessages[provider.LastMessages.Count - 2].Role == ChatRole.Assistant, "The model sees its own rejected reply.");
    }

    private static void Planner_CorrectsInvalidPlanOnce()
    {
        MachineDesignPlan invalid = LatheConcept(FourthAxisKind.C);
        switch (invalid.Parts[0].Features[0])
        {
            case ExtrudeOperation extrude: extrude.Operation = BodyOperation.Cut; break;
            case RevolveOperation revolve: revolve.Operation = BodyOperation.Cut; break;
        }
        Require(!DesignPlanValidator.Validate(invalid).IsValid, "The first plan must really be invalid for this test.");
        var provider = new FakeChatProvider(DesignPlanSerializer.Serialize(invalid), DesignPlanSerializer.Serialize(LatheConcept(FourthAxisKind.C)));

        MachineDesignPlanResult result = new MachineDesignPlanner(provider)
            .CreatePlanAsync(new[] { new ChatMessage(ChatRole.User, "Build a lathe.") }).GetAwaiter().GetResult();

        Require(result.Validation.IsValid && result.Attempts == 2, "An invalid first plan is corrected in a second round.");
        Require(provider.LastMessages.Last().Content.Contains("the first feature of a part must create a new body"),
            "The correction request lists the validation problems.");
    }

    private static void Planner_ValidFirstReplyAsksOnce()
    {
        var provider = new FakeChatProvider(DesignPlanSerializer.Serialize(LatheConcept(FourthAxisKind.C)));
        MachineDesignPlanResult result = new MachineDesignPlanner(provider)
            .CreatePlanAsync(new[] { new ChatMessage(ChatRole.User, "Build a lathe.") }).GetAwaiter().GetResult();
        Require(provider.Calls == 1 && result.Attempts == 1, "A valid first plan needs no correction round.");
    }

    private static void Parameters_NumbersAreUnitlessExpressions()
    {
        // ministral-3-14b wrote "Ring_Groove_Count": 2 in 2 of 4 piston plans, which used to reject the whole plan.
        MachineDesignPlan plan = DesignPlanSerializer.Parse(
            "{\"Name\":\"P\",\"Parts\":[{\"Id\":\"p\",\"Name\":\"P\",\"Parameters\":{\"Ring_Groove_Count\":2,\"Bore\":\"80 mm\",\"Ratio\":1.5,\"Hollow\":true}}]}");
        Dictionary<string, string> parameters = plan.Parts[0].Parameters;
        Require(parameters["Ring_Groove_Count"] == "2 ul", "A bare count is a unitless expression.");
        Require(parameters["Ratio"] == "1.5 ul", "Decimals use the invariant culture.");
        Require(parameters["Bore"] == "80 mm", "Text expressions are kept.");
        Require(parameters["Hollow"] == "true", "true/false is kept as text.");
        Require(DesignPlanSerializer.Serialize(plan).Contains("\"Ring_Groove_Count\": \"2 ul\""), "Parameters serialize as text.");
        AssertThrowsAny(() => DesignPlanSerializer.Parse(
            "{\"Name\":\"P\",\"Parts\":[{\"Id\":\"p\",\"Parameters\":{\"Bad\":[1,2]}}]}"), typeof(JsonException));
    }

    private static void OpenAi_SendsBearerKeyAndReturnsMessageContent()
    {
        string authorization = null;
        string url = null;
        var handler = new FakeHandler(request =>
        {
            authorization = request.Headers.Authorization?.ToString();
            url = request.RequestUri.ToString();
            return JsonReply("{\"choices\":[{\"message\":{\"content\":\"hello\"}}]}", HttpStatusCode.OK);
        });
        using var client = new HttpClient(handler);
        var provider = new OpenAiChatProvider(client, "https://api.openai.com/v1", "gpt-test", "test-key");

        string reply = provider.CompleteAsync(new[] { new ChatMessage(ChatRole.User, "hi") }).GetAwaiter().GetResult();

        Require(reply == "hello", "The message content must be returned.");
        Require(authorization == "Bearer test-key", "The API key must be sent as a bearer token.");
        Require(url == "https://api.openai.com/v1/chat/completions", "The chat-completions endpoint must be used.");
    }

    private static void OpenAi_RequiresKeyAndHttpsForRemoteEndpoints()
    {
        using var client = new HttpClient(new FakeHandler(_ => JsonReply("{}", HttpStatusCode.OK)));
        AssertThrowsAny(() => new OpenAiChatProvider(client, "https://api.openai.com/v1", "m", ""), typeof(InvalidOperationException));
        AssertThrowsAny(() => new OpenAiChatProvider(client, "http://example.com/v1", "m", "key"), typeof(InvalidOperationException));

        var local = new OpenAiChatProvider(client, "http://localhost:1234/v1", "m", "");
        Require(!local.IsRemote, "A localhost endpoint must not be treated as remote.");
    }

    private static void Anthropic_SendsVersionHeaderAndSeparatesSystemPrompt()
    {
        string apiKey = null;
        string version = null;
        string url = null;
        string body = null;
        var handler = new FakeHandler(request =>
        {
            apiKey = request.Headers.TryGetValues("x-api-key", out IEnumerable<string> keys) ? keys.Single() : null;
            version = request.Headers.TryGetValues("anthropic-version", out IEnumerable<string> versions) ? versions.Single() : null;
            url = request.RequestUri.ToString();
            body = request.Content.ReadAsStringAsync().GetAwaiter().GetResult();
            return JsonReply("{\"content\":[{\"type\":\"text\",\"text\":\"ok\"}]}", HttpStatusCode.OK);
        });
        using var client = new HttpClient(handler);
        var provider = new AnthropicChatProvider(client, AnthropicChatProvider.DefaultBaseUrl, "claude-test", "ant-key");

        string reply = provider.CompleteAsync(new[]
        {
            new ChatMessage(ChatRole.System, "Be precise."),
            new ChatMessage(ChatRole.User, "hi")
        }).GetAwaiter().GetResult();

        Require(reply == "ok", "Text blocks must be returned.");
        Require(apiKey == "ant-key", "The x-api-key header must carry the key.");
        Require(version == "2023-06-01", "The anthropic-version header must be sent.");
        Require(url == "https://api.anthropic.com/v1/messages", "The messages endpoint must be used.");

        using JsonDocument json = JsonDocument.Parse(body);
        Require(json.RootElement.GetProperty("system").GetString() == "Be precise.", "The system prompt must be sent as the system field.");
        Require(json.RootElement.GetProperty("messages").GetArrayLength() == 1, "System text must not appear as a conversation turn.");
    }

    private static void Remote_ErrorDoesNotLeakApiKey()
    {
        using var client = new HttpClient(new FakeHandler(_ =>
            JsonReply("{\"error\":\"invalid key test-secret-123\"}", HttpStatusCode.Unauthorized)));
        var provider = new OpenAiChatProvider(client, "https://api.openai.com/v1", "m", "test-secret-123");

        try
        {
            provider.CompleteAsync(new[] { new ChatMessage(ChatRole.User, "hi") }).GetAwaiter().GetResult();
        }
        catch (HttpRequestException ex)
        {
            Require(ex.Message.Contains("401"), "The HTTP status must be reported.");
            Require(!ex.Message.Contains("test-secret-123"), "The API key must never appear in error text.");
            return;
        }

        throw new InvalidOperationException("Expected an HTTP error for a rejected key.");
    }

    private static void ProtectedKeyStore_RoundTripsWithoutPlaintextOnDisk()
    {
        string directory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        try
        {
            var store = new ProtectedKeyStore(directory);
            store.Save("openai", "sk-test-plain-123");

            Require(store.Load("openai") == "sk-test-plain-123", "The stored key must decrypt to the original value.");
            string onDisk = Encoding.UTF8.GetString(File.ReadAllBytes(Path.Combine(directory, "openai.key")));
            Require(!onDisk.Contains("sk-test-plain-123"), "The key must not be written as plain text.");

            AssertThrowsAny(() => store.Save("../escape", "x"), typeof(ArgumentException));

            store.Delete("openai");
            Require(store.Load("openai") == null, "A deleted key must no longer load.");
        }
        finally
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, true);
        }
    }

    private static void EngineeringToolResponseFactory_MapsInspectionToTypedValues()
    {
        var report = new AssemblyInspectionReport
        {
            Status = VerificationStatus.Pass,
            SourceAssemblyPath = @"C:\\tmp\\a.iam",
            SourceRevision = "R3",
            Message = "ok"
        };
        report.AssemblyMassProperties.Area = 100;
        report.AssemblyMassProperties.Volume = 250;
        report.AssemblyMassProperties.Mass = 12;
        report.Components.Add(new ComponentOccurrenceSnapshot { Name = "p1" });
        report.Constraints.Add(new ConstraintSnapshot { Name = "c1" });

        EngineeringToolResponse response = EngineeringToolResponseFactory.FromInspection(report);
        Require(response.ToolName == "inspect_assembly", "Inspection tool name must be stable.");
        Require(response.VerificationStatus == AnalysisVerificationStatus.PASS, "PASS status must map to PASS.");
        Require(response.Results.Any(v => v.Name == "assembly_mass" && v.NumericValue == 12), "Mass value must be mapped.");
        Require(response.Results.Any(v => v.Name == "component_count" && v.NumericValue == 1), "Component count must be mapped.");
    }

    private static void EngineeringToolResponseFactory_MapsCapabilityStatus()
    {
        var report = new InventorCapabilityReport
        {
            Status = CapabilityStatus.Blocked,
            SessionAvailable = false,
            Message = "No active document"
        };

        EngineeringToolResponse response = EngineeringToolResponseFactory.FromCapability(report);
        Require(response.VerificationStatus == AnalysisVerificationStatus.BLOCKED, "Blocked capability must map to BLOCKED.");
        Require(response.Results.Any(v => v.Name == "session_available" && v.TextValue == "False"), "Session availability must be included.");
    }

    internal static MachineDesignPlan LatheConcept(FourthAxisKind axis, double? workDiameter = null)
    {
        return CncLatheConceptFactory.Create(new MachineRequirements { FourthAxis = axis, MaxWorkDiameter = workDiameter });
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }

    private static void AssertThrowsAny(Action action, params Type[] expected)
    {
        try
        {
            action();
        }
        catch (Exception ex) when (expected.Any(type => type.IsInstanceOfType(ex)))
        {
            return;
        }

        throw new InvalidOperationException($"Expected one of: {string.Join(", ", expected.Select(type => type.Name))}.");
    }

    private static void LmStudioPlanGenerator_RejectsPrimitiveOnlyPlanForComplexRequest()
    {
        string planJson = """
            {"Name":"motorcycle","Parts":[
              {"Name":"frame_tube","Type":"Cylinder","Dimensions":{"Radius":12,"Length":600}},
              {"Name":"front_wheel","Type":"Cylinder","Dimensions":{"Radius":170,"Length":40}}
            ],"SubAssemblies":[],"TopAssembly":{"Name":"motorcycle","PartNames":["frame_tube","front_wheel"],"SubAssemblyNames":[],"Constraints":[]}}
            """;

        var handler = new FakeHandler(_ =>
            JsonReply("{\"choices\":[{\"message\":{\"content\":" + JsonSerializer.Serialize(planJson) + "}}]}", HttpStatusCode.OK));

        using var client = new HttpClient(handler);
        var generator = new LmStudioPlanGenerator(client, new LmStudioOptions("http://localhost:1234/v1", "local-model"));
        string outputDir = Path.Combine(Path.GetTempPath(), "InventorAssemblyGenTests", Guid.NewGuid().ToString("N"));

        AssertThrowsAny(
            () => generator.GeneratePlanAsync(
                new[] { new LmStudioMessage("user", "Design a full motorcycle with realistic components and assembly") },
                outputDir).GetAwaiter().GetResult(),
            typeof(InvalidDataException));
    }

    private static void LmStudioPlanGenerator_AllowsPrimitivePlanForSimpleRequest()
    {
        string planJson = """
            {"Name":"spacer","Parts":[
              {"Name":"spacer","Type":"Cylinder","Dimensions":{"Radius":6,"Length":20}}
            ],"SubAssemblies":[],"TopAssembly":{"Name":"spacer","PartNames":["spacer"],"SubAssemblyNames":[],"Constraints":[]}}
            """;

        var handler = new FakeHandler(_ =>
            JsonReply("{\"choices\":[{\"message\":{\"content\":" + JsonSerializer.Serialize(planJson) + "}}]}", HttpStatusCode.OK));

        using var client = new HttpClient(handler);
        var generator = new LmStudioPlanGenerator(client, new LmStudioOptions("http://localhost:1234/v1", "local-model"));
        string outputDir = Path.Combine(Path.GetTempPath(), "InventorAssemblyGenTests", Guid.NewGuid().ToString("N"));

        AssemblyPlan plan = generator.GeneratePlanAsync(
            new[] { new LmStudioMessage("user", "Create a simple cylindrical spacer") },
            outputDir).GetAwaiter().GetResult();

        Require(plan.Parts.Count == 1 && plan.Parts[0].Type == PartType.Cylinder,
            "Simple primitive request should pass and keep cylinder geometry.");
    }

    private static void Motorcycle_ProducesGeometricallyDiverseComponents()
    {
        // Test that a motorcycle plan with diverse component roles produces geometrically appropriate parts
        // rather than all becoming similar cylinders (the original bug)
        
        string planJson = """
            {"Name":"motorcycle","Parts":[
              {"Name":"frame_main_tube","Type":"Cylinder","Dimensions":{"Radius":15,"Length":800},"Offset":{"X":0,"Y":0,"Z":100}},
              {"Name":"front_fork","Type":"Cylinder","Dimensions":{"Radius":12,"Length":300},"Offset":{"X":50,"Y":0,"Z":100}},
              {"Name":"rear_swingarm","Type":"Box","Dimensions":{"Width":40,"Depth":60,"Height":200},"Offset":{"X":-50,"Y":0,"Z":0}},
              {"Name":"engine_block","Type":"Box","Dimensions":{"Width":150,"Depth":180,"Height":220},"Offset":{"X":0,"Y":0,"Z":0},
               "CadDefinition":{"Features":[{"Kind":"ProfileExtrude","Id":"eng_body","Plane":"XY","Shape":"Rectangle","OriginX":0,"OriginY":0,"Width":150,"Depth":180,"Distance":220,"Symmetric":false,"Operation":"NewBody"}]}},
              {"Name":"front_wheel_hub","Type":"Cylinder","Dimensions":{"Radius":30,"Length":40},"Offset":{"X":100,"Y":0,"Z":0}}
            ],"SubAssemblies":[],
            "TopAssembly":{"Name":"motorcycle","PartNames":["frame_main_tube","front_fork","rear_swingarm","engine_block","front_wheel_hub"],"SubAssemblyNames":[],"Constraints":[]}}
            """;

        var handler = new FakeHandler(_ =>
            JsonReply("{\"choices\":[{\"message\":{\"content\":" + JsonSerializer.Serialize(planJson) + "}}]}", HttpStatusCode.OK));

        using var client = new HttpClient(handler);
        var generator = new LmStudioPlanGenerator(client, new LmStudioOptions("http://localhost:1234/v1", "local-model"));
        string outputDir = Path.Combine(Path.GetTempPath(), "InventorAssemblyGenTests", Guid.NewGuid().ToString("N"));

        AssemblyPlan plan = generator.GeneratePlanAsync(
            new[] { new LmStudioMessage("user", "Design a complete motorcycle with frame, wheels, engine, and suspension") },
            outputDir).GetAwaiter().GetResult();

        // Verify geometric diversity: should have both Box and Cylinder types
        var partTypes = plan.Parts.Select(p => p.Type).Distinct().ToList();
        Require(partTypes.Contains(PartType.Box) && partTypes.Contains(PartType.Cylinder),
            "Motorcycle plan should produce geometrically diverse parts (both Box and Cylinder types).");

        // Verify that different components have appropriate geometry strategies
        var framePart = plan.Parts.First(p => p.Name == "frame_main_tube");
        Require(framePart.Type == PartType.Cylinder, "Frame tube should be a cylinder.");

        var swingarmPart = plan.Parts.First(p => p.Name == "rear_swingarm");
        Require(swingarmPart.Type == PartType.Box, "Swingarm should be a box (not converted to cylinder by name heuristics).");

        var enginePart = plan.Parts.First(p => p.Name == "engine_block");
        Require(enginePart.Type == PartType.Box, "Engine block should be a box.");

        // Verify that BuildCylinderProfile no longer applies name-based heuristics
        // (all cylinders should be simple, not stepped piston-like)
        foreach (var part in plan.Parts.Where(p => p.Type == PartType.Cylinder))
        {
            var profile = PartBuilder.GetCylinderProfile(part, part.Dimensions);
            Require(!profile.IsStepped, 
                $"Part '{part.Name}' should be a simple cylinder, not stepped piston-like (name-based heuristics removed).");
        }

        Console.WriteLine("Motorcycle geometric diversity test passed: parts maintain appropriate geometry types.");
    }


    private static HttpResponseMessage JsonReply(string body, HttpStatusCode status)
    {
        return new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
    }

    private sealed class FakeHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _respond;

        public FakeHandler(Func<HttpRequestMessage, HttpResponseMessage> respond)
        {
            _respond = respond;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            return Task.FromResult(_respond(request));
        }
    }

    private sealed class FakeChatProvider : IChatProvider
    {
        private readonly string[] _replies;

        /// <summary>Answers each call with the next reply; the last one repeats.</summary>
        public FakeChatProvider(params string[] replies)
        {
            _replies = replies;
        }

        public int Calls { get; private set; }

        public string DisplayName => "Fake provider";

        public bool IsRemote => false;

        public IReadOnlyList<ChatMessage> LastMessages { get; private set; } = Array.Empty<ChatMessage>();

        public Task<IReadOnlyList<string>> GetModelsAsync(CancellationToken cancellationToken = default)
        {
            return Task.FromResult<IReadOnlyList<string>>(new[] { "fake-model" });
        }

        public Task<string> CompleteAsync(IReadOnlyList<ChatMessage> messages, CancellationToken cancellationToken = default)
        {
            LastMessages = messages.ToList();
            string reply = _replies[Math.Min(Calls, _replies.Length - 1)];
            Calls++;
            return Task.FromResult(reply);
        }
    }
}

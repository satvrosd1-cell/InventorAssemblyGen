using InventorAssemblyGen.Core.Models;
using InventorAssemblyGen.Core.LLM;
using InventorAssemblyGen.Core.Builders;
using System.Net;
using System.Text;
using InventorAssemblyGen.Core.Projects;
using InventorAssemblyGen.Core.Services;
using System.Runtime.InteropServices;
using InventorAssemblyGen.AddIn;
using System.Text.Json;

namespace InventorAssemblyGen.Core.Tests;

internal static class Program
{
    private static int Main()
    {
        Run(nameof(Validate_UsesOutputDirectoryForGeneratedFiles), Validate_UsesOutputDirectoryForGeneratedFiles);
        Run(nameof(Validate_RejectsPathOutsideOutputDirectory), Validate_RejectsPathOutsideOutputDirectory);
        Run(nameof(Validate_RejectsDuplicatePartNames), Validate_RejectsDuplicatePartNames);
        Run(nameof(Validate_RejectsUnresolvedPartReferences), Validate_RejectsUnresolvedPartReferences);
        Run(nameof(Validate_RejectsNonPositiveBoxDimensions), Validate_RejectsNonPositiveBoxDimensions);
        Run(nameof(Validate_RejectsInvalidCadSchemaVersion), Validate_RejectsInvalidCadSchemaVersion);
        Run(nameof(Validate_RejectsInvalidFeatureDependency), Validate_RejectsInvalidFeatureDependency);
        Run(nameof(Validate_RejectsUnsupportedFeatureShape), Validate_RejectsUnsupportedFeatureShape);
        Run(nameof(DiagnosticsStore_PersistsRunReportsWithoutOverwrite), DiagnosticsStore_PersistsRunReportsWithoutOverwrite);
        Run(nameof(GenerationReport_ExplainsPartialGenerationFailure), GenerationReport_ExplainsPartialGenerationFailure);
        Run(nameof(LmStudio_ParsesOpenAiCompatiblePlan), LmStudio_ParsesOpenAiCompatiblePlan);
        Run(nameof(LmStudio_ParsesComponentStyleAssemblyResponse), LmStudio_ParsesComponentStyleAssemblyResponse);
        Run(nameof(LmStudio_ParsesPlanAfterLeadingJunk), LmStudio_ParsesPlanAfterLeadingJunk);
        Run(nameof(LmStudio_SendsConversationHistoryForAssistantReply), LmStudio_SendsConversationHistoryForAssistantReply);
        Run(nameof(LmStudio_BuildsPlanFromConversationHistory), LmStudio_BuildsPlanFromConversationHistory);
        Run(nameof(LmStudio_ListsLoadedModels), LmStudio_ListsLoadedModels);
        Run(nameof(LmStudio_HasNoDefaultGenerationTimeout), LmStudio_HasNoDefaultGenerationTimeout);
        Run(nameof(LmStudio_UsesResponseFormatSupportedByLocalServer), LmStudio_UsesResponseFormatSupportedByLocalServer);
        Run(nameof(LmStudio_RejectsMalformedPlanJson), LmStudio_RejectsMalformedPlanJson);
        Run(nameof(LmStudio_ExplainsVectorConstraintOffsetSchemaError), LmStudio_ExplainsVectorConstraintOffsetSchemaError);
        Run(nameof(LmStudio_NormalizesLegacyPlacementAndOccurrenceNames), LmStudio_NormalizesLegacyPlacementAndOccurrenceNames);
        Run(nameof(LmStudio_ExplainsObjectConstraintOffsetSchemaError), LmStudio_ExplainsObjectConstraintOffsetSchemaError);
        Run(nameof(LmStudio_ExplainsUnsupportedFeatureSchemaError), LmStudio_ExplainsUnsupportedFeatureSchemaError);
        Run(nameof(LmStudio_TestConnectionRejectsUnavailableModel), LmStudio_TestConnectionRejectsUnavailableModel);
        Run(nameof(LmStudio_RejectsPrimitiveOnlyPlanForComplexRequest), LmStudio_RejectsPrimitiveOnlyPlanForComplexRequest);
        Run(nameof(LmStudio_AllowsPrimitivePlanForSimpleRequest), LmStudio_AllowsPrimitivePlanForSimpleRequest);
        Run(nameof(LmStudio_AcceptsRoleDiverseComplexAssemblyWithRelationships), LmStudio_AcceptsRoleDiverseComplexAssemblyWithRelationships);
        Run(nameof(Validate_RejectsInvalidPlacementOffset), Validate_RejectsInvalidPlacementOffset);
        Run(nameof(LmStudio_RejectsComplexAssemblyMissingRelationships), LmStudio_RejectsComplexAssemblyMissingRelationships);
        Run(nameof(PartBuilder_CylinderIsPlainWhateverItsName), PartBuilder_CylinderIsPlainWhateverItsName);
        Run(nameof(CadFileSave_SavesInPlaceOnceSaved), CadFileSave_SavesInPlaceOnceSaved);
        Run(nameof(CadFileSave_NeverOverwritesOtherFiles), CadFileSave_NeverOverwritesOtherFiles);
        Run(nameof(ProjectStore_FindsInventorDocumentsOnly), ProjectStore_FindsInventorDocumentsOnly);
        Run(nameof(ProjectStore_RejectsManifestPathsOutsideProject), ProjectStore_RejectsManifestPathsOutsideProject);
        Run(nameof(RecentProjectStore_RemovesProjectWithoutDeletingItsFolder), RecentProjectStore_RemovesProjectWithoutDeletingItsFolder);
        Run(nameof(RecentDocumentStore_PersistsMostRecentlyOpenedFiles), RecentDocumentStore_PersistsMostRecentlyOpenedFiles);
        Run(nameof(PluginServer_IsVisibleToInventorComActivation), PluginServer_IsVisibleToInventorComActivation);
        failures += MachineDesignTests.RunAll();
        failures += McpTransportTests.RunAll();
        failures += PipeTests.RunAll();
        failures += ScriptTests.RunAll();
        failures += ApiDocIndexTests.RunAll();
        failures += ToolRulesTests.RunAll();
        failures += MacroTests.RunAll();
        failures += StreamingTests.RunAll();
        failures += AssistantTests.RunAll();
        failures += KnowledgeTests.RunAll();
        failures += LocalToolRouterTests.RunAll();
        failures += BridgeToolTests.RunAll();
        failures += CliChatTests.RunAll();
        failures += SheetMetalTests.RunAll();
        failures += CalcTests.RunAll();
        failures += ContentLibraryTests.RunAll();
        return failures == 0 ? 0 : 1;
    }

    private static int failures;

    private static void LmStudio_RejectsPrimitiveOnlyPlanForComplexRequest()
    {
        const string planJson = """{"Name":"motorcycle","Parts":[{"Name":"frame_tube","Type":"Cylinder"},{"Name":"wheel","Type":"Cylinder"}],"TopAssembly":{"Name":"motorcycle","PartNames":["frame_tube","wheel"]}}""";
        string responseJson = JsonSerializer.Serialize(new
        {
            choices = new[] { new { message = new { content = planJson } } }
        });

        var handler = new TestHttpMessageHandler((request, cancellationToken) =>
        {
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(responseJson, Encoding.UTF8, "application/json")
            });
        });
        using var client = new HttpClient(handler);
        var generator = new LmStudioPlanGenerator(client, new LmStudioOptions("http://localhost:1234/v1", "local-model"));

        Throws<InvalidDataException>(() => generator.GeneratePlanAsync(
            new[] { new LmStudioMessage("user", "Design a motorcycle assembly") },
            Path.Combine(Path.GetTempPath(), "lm-plan-test")).GetAwaiter().GetResult());
    }

    private static void LmStudio_AllowsPrimitivePlanForSimpleRequest()
    {
        const string planJson = """{"Name":"spacer","Parts":[{"Name":"spacer","Type":"Cylinder"}],"TopAssembly":{"Name":"spacer","PartNames":["spacer"]}}""";
        string responseJson = JsonSerializer.Serialize(new
        {
            choices = new[] { new { message = new { content = planJson } } }
        });

        var handler = new TestHttpMessageHandler((request, cancellationToken) =>
        {
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(responseJson, Encoding.UTF8, "application/json")
            });
        });
        using var client = new HttpClient(handler);
        var generator = new LmStudioPlanGenerator(client, new LmStudioOptions("http://localhost:1234/v1", "local-model"));

        AssemblyPlan plan = generator.GeneratePlanAsync(
            new[] { new LmStudioMessage("user", "Create a simple cylindrical spacer") },
            Path.Combine(Path.GetTempPath(), "lm-plan-test")).GetAwaiter().GetResult();

        Equal("Cylinder", plan.Parts[0].Type.ToString());
    }

    private static void LmStudio_AcceptsRoleDiverseComplexAssemblyWithRelationships()
    {
        const string planJson = """
            {"Name":"Gearbox","Parts":[
              {"Name":"housing","Type":"Box","Dimensions":{"Width":300,"Depth":180,"Height":140},"Offset":{"X":0,"Y":0,"Z":0}},
              {"Name":"input_shaft","Type":"Cylinder","Dimensions":{"Radius":15,"Length":220},"Offset":{"X":40,"Y":0,"Z":0}},
              {"Name":"output_shaft","Type":"Cylinder","Dimensions":{"Radius":18,"Length":260},"Offset":{"X":-40,"Y":0,"Z":0}},
              {"Name":"cover_plate","Type":"Custom","Dimensions":{"Width":280,"Depth":160,"Height":12},"Offset":{"X":0,"Y":0,"Z":70}}
            ],"TopAssembly":{"Name":"Gearbox","PartNames":["housing","input_shaft","output_shaft","cover_plate"],"SubAssemblyNames":[],"Constraints":[]}}
            """;

        string responseJson = JsonSerializer.Serialize(new
        {
            choices = new[] { new { message = new { content = planJson } } }
        });

        var handler = new TestHttpMessageHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(responseJson, Encoding.UTF8, "application/json")
        }));
        using var client = new HttpClient(handler);
        var generator = new LmStudioPlanGenerator(client, new LmStudioOptions("http://localhost:1234/v1", "local-model"));

        AssemblyPlan plan = generator.GeneratePlanAsync(
            new[] { new LmStudioMessage("user", "Design a gearbox assembly") },
            Path.Combine(Path.GetTempPath(), "lm-plan-test")).GetAwaiter().GetResult();

        Equal("Gearbox", plan.Name);
        Equal("4", plan.Parts.Count.ToString());
    }

    private static void LmStudio_RejectsComplexAssemblyMissingRelationships()
    {
        const string planJson = """
            {"Name":"Robot","Parts":[
              {"Name":"base","Type":"Box","Dimensions":{"Width":300,"Depth":300,"Height":100}},
              {"Name":"arm","Type":"Cylinder","Dimensions":{"Radius":20,"Length":400}},
              {"Name":"wrist","Type":"Cylinder","Dimensions":{"Radius":12,"Length":120}},
              {"Name":"tool","Type":"Custom","Dimensions":{"Width":40,"Depth":40,"Height":80}}
            ],"TopAssembly":{"Name":"Robot","PartNames":["base","arm","wrist","tool"],"SubAssemblyNames":[],"Constraints":[]}}
            """;

        string responseJson = JsonSerializer.Serialize(new
        {
            choices = new[] { new { message = new { content = planJson } } }
        });

        var handler = new TestHttpMessageHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(responseJson, Encoding.UTF8, "application/json")
        }));
        using var client = new HttpClient(handler);
        var generator = new LmStudioPlanGenerator(client, new LmStudioOptions("http://localhost:1234/v1", "local-model"));

        Throws<InvalidDataException>(() => generator.GeneratePlanAsync(
            new[] { new LmStudioMessage("user", "Design an industrial robot assembly") },
            Path.Combine(Path.GetTempPath(), "lm-plan-test")).GetAwaiter().GetResult());
    }

    private static void Validate_RejectsInvalidPlacementOffset()
    {
        string output = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        AssemblyPlan plan = new AssemblyPlan
        {
            Name = "InvalidPlacement",
            Parts =
            {
                new PartDefinition
                {
                    Name = "bad_part",
                    Type = PartType.Box,
                    Offset = new PositionVector { X = double.NaN, Y = 0, Z = 0 }
                }
            },
            TopAssembly = new TopAssemblyDefinition
            {
                Name = "InvalidPlacement",
                PartNames = { "bad_part" }
            }
        };

        Throws<ArgumentException>(() => AssemblyPlanValidator.Validate(plan, output));
    }

    private static void PartBuilder_CylinderIsPlainWhateverItsName()
    {
        // The plan gives one radius; a "Pin" or "Piston" used to be silently built as a stepped head and shaft.
        foreach (string name in new[] { "Pin", "Piston", "drive_shaft", "Post" })
        {
            var profile = PartBuilder.GetCylinderProfile(
                new PartDefinition { Name = name, DisplayName = name, Type = PartType.Cylinder },
                new PartDimensions { Radius = 10, Length = 50 });

            Assert(!profile.IsStepped, $"'{name}' must be a plain cylinder.");
            Assert(profile.HeadRadius == 10 && profile.HeadLength == 50 && profile.ShaftLength == 0,
                $"'{name}' must keep the planned radius 10 and length 50.");
        }
    }

    private static void CadFileSave_SavesInPlaceOnceSaved()
    {
        // Inventor 2027.1 rejects SaveAs to a document's own path with E_INVALIDARG (seen saving the top assembly).
        string path = Path.Combine(Path.GetTempPath(), "iag", "Top.iam");
        Assert(CadFileSave.Decide(path, path, targetExists: true) == CadSaveAction.Save, "A document already at the path saves in place.");
        Assert(CadFileSave.Decide(path.ToUpperInvariant(), path, targetExists: true) == CadSaveAction.Save, "Paths compare case-insensitively.");
        Assert(CadFileSave.Decide(Path.Combine(Path.GetTempPath(), "iag", ".", "Top.iam"), path, targetExists: true) == CadSaveAction.Save,
            "Paths compare after normalising.");
    }

    private static void CadFileSave_NeverOverwritesOtherFiles()
    {
        string path = Path.Combine(Path.GetTempPath(), "iag", "Plate.ipt");
        Assert(CadFileSave.Decide("", path, targetExists: false) == CadSaveAction.SaveAs, "A new document goes to a free path.");
        Assert(CadFileSave.Decide(null, path, targetExists: true) == CadSaveAction.Refuse, "An existing file is never overwritten.");
        Assert(CadFileSave.Decide(Path.Combine(Path.GetTempPath(), "iag", "Other.ipt"), path, targetExists: true) == CadSaveAction.Refuse,
            "A document saved elsewhere never overwrites an existing file.");
    }

    private static void Validate_UsesOutputDirectoryForGeneratedFiles()
    {
        var output = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var plan = CreateValidPlan(output);
        plan.Parts[0].FilePath = null;
        plan.TopAssembly.FilePath = null;

        var result = AssemblyPlanValidator.Validate(plan, output);

        Equal(Path.Combine(output, "Base_Plate.ipt"), result.Parts[0].FilePath);
        Equal(Path.Combine(output, "Bracket_Assembly.iam"), result.TopAssembly.FilePath);
    }

    private static void Validate_RejectsPathOutsideOutputDirectory()
    {
        var output = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var plan = CreateValidPlan(output);
        plan.Parts[0].FilePath = Path.Combine(Path.GetTempPath(), "outside.ipt");
        Throws<ArgumentException>(() => AssemblyPlanValidator.Validate(plan, output));
    }

    private static void Validate_RejectsDuplicatePartNames()
    {
        var output = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var plan = CreateValidPlan(output);
        plan.Parts.Add(new PartDefinition { Name = "base plate", Type = PartType.Box });
        Throws<ArgumentException>(() => AssemblyPlanValidator.Validate(plan, output));
    }

    private static void Validate_RejectsUnresolvedPartReferences()
    {
        var output = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var plan = CreateValidPlan(output);
        plan.TopAssembly.PartNames.Add("MissingPart");
        Throws<ArgumentException>(() => AssemblyPlanValidator.Validate(plan, output));
    }

    private static void Validate_RejectsNonPositiveBoxDimensions()
    {
        var output = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var plan = CreateValidPlan(output);
        plan.Parts[0].Dimensions.Width = 0;
        Throws<ArgumentException>(() => AssemblyPlanValidator.Validate(plan, output));
    }

    private static void Validate_RejectsInvalidCadSchemaVersion()
    {
        string output = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var plan = CreateValidPlan(output);
        plan.CadSchemaVersion = 999;
        Throws<ArgumentException>(() => AssemblyPlanValidator.Validate(plan, output));
    }

    private static void Validate_RejectsInvalidFeatureDependency()
    {
        string output = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var plan = CreateValidPlan(output);
        plan.Parts[0].CadDefinition.Features.Add(new CadProfileExtrudeOperation
        {
            Id = "f2",
            DependsOn = new List<string> { "missing" },
            Plane = CadSketchPlane.XY,
            Shape = CadProfileShape.Rectangle,
            OriginX = 0,
            OriginY = 0,
            Width = 20,
            Depth = 20,
            Distance = 10
        });

        Throws<ArgumentException>(() => AssemblyPlanValidator.Validate(plan, output));
    }

    private static void Validate_RejectsUnsupportedFeatureShape()
    {
        string output = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var plan = CreateValidPlan(output);
        plan.Parts[0].CadDefinition.Features.Add(new FakeUnsupportedFeature { Id = "unsupported" });

        Throws<NotSupportedException>(() => AssemblyPlanValidator.Validate(plan, output));
    }

    private static void DiagnosticsStore_PersistsRunReportsWithoutOverwrite()
    {
        string output = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(output);
        try
        {
            var store = new GenerationRunDiagnosticsStore();
            var report = new GenerationRunDiagnostics
            {
                StartedAtUtc = DateTimeOffset.UtcNow,
                EndedAtUtc = DateTimeOffset.UtcNow,
                RequestText = "test",
                OutputDirectory = output,
                Status = GenerationRunStatus.Succeeded,
                Message = "ok"
            };

            string first = store.Save(output, report);
            string second = store.Save(output, report);

            Assert(File.Exists(first), "First diagnostics file should exist.");
            Assert(File.Exists(second), "Second diagnostics file should exist.");
            Assert(!string.Equals(first, second, StringComparison.OrdinalIgnoreCase), "Diagnostics runs should not overwrite previous files.");
        }
        finally
        {
            Directory.Delete(output, true);
        }
    }

    private static void GenerationReport_ExplainsPartialGenerationFailure()
    {
        var report = new GenerationReport();
        report.AddFailed("Constraint", "wheel", "Could not resolve geometry.");

        Equal("Assembly created with issues. Review the activity log and diagnostics.", report.CompletionMessage);

        var successfulReport = new GenerationReport();
        successfulReport.AddCompleted("Assembly", "machine", "Generation completed.");
        Equal("Assembly created successfully.", successfulReport.CompletionMessage);
    }

    private static void LmStudio_ParsesOpenAiCompatiblePlan()
    {
        const string planJson = """
            {"Name":"SimpleAssembly","Parts":[{"Name":"Base","Type":"Box"}],"TopAssembly":{"Name":"SimpleAssembly","PartNames":["Base"]}}
            """;
        string responseJson = System.Text.Json.JsonSerializer.Serialize(new
        {
            choices = new[] { new { message = new { content = planJson } } }
        });
        var handler = new TestHttpMessageHandler((request, _) =>
        {
            Equal("http://localhost:1234/v1/chat/completions", request.RequestUri.ToString());
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(responseJson, Encoding.UTF8, "application/json")
            });
        });
        using var client = new HttpClient(handler);
        var generator = new LmStudioPlanGenerator(client, new LmStudioOptions("http://localhost:1234/v1", "local-model"));

        var plan = generator.GeneratePlanAsync("Create one box", Path.Combine(Path.GetTempPath(), "lm-plan-test"))
            .GetAwaiter().GetResult();

        Equal("SimpleAssembly", plan.Name);
        Equal("Box", plan.Parts[0].Type.ToString());
    }

    private static void LmStudio_ParsesComponentStyleAssemblyResponse()
    {
        const string planJson = """
            {
              "AssemblyName": "BasePost_Assembly",
              "UnitSystem": "mm",
              "Components": [
                {
                  "Id": "comp_01",
                  "Name": "Base_Plate",
                  "Type": "Box",
                  "Dimensions": { "Length": 200, "Width": 150, "Height": 10 },
                  "Origin": [0, 0, 0]
                },
                {
                  "Id": "comp_02",
                  "Name": "Cylindrical_Post",
                  "Type": "Cylinder",
                  "Dimensions": { "Diameter": 30, "Height": 100 },
                  "OriginOffset": [0, 0, 10]
                }
              ],
              "Constraints": [
                { "Type": "Coincident", "Description": "Bottom of Post on Top of Plate" },
                { "Type": "Concentric", "Description": "Post Axis aligned with Plate Center" }
              ]
            }
            """;
        string responseJson = System.Text.Json.JsonSerializer.Serialize(new
        {
            choices = new[] { new { message = new { content = planJson } } }
        });
        var handler = new TestHttpMessageHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(responseJson, Encoding.UTF8, "application/json")
        }));
        using var client = new HttpClient(handler);
        var trace = new TraceWriter();
        var warnings = new List<string>();
        trace.OnWrite += warnings.Add;
        var generator = new LmStudioPlanGenerator(client, new LmStudioOptions("http://localhost:1234/v1", "local-model"), trace);

        AssemblyPlan plan = generator.GeneratePlanAsync("Create a base plate with a centered post", Path.Combine(Path.GetTempPath(), "lm-plan-test"))
            .GetAwaiter().GetResult();

        Equal("BasePost_Assembly", plan.Name);
        Equal("2", plan.Parts.Count.ToString());
        Equal("200", plan.Parts[0].Dimensions.Width.ToString());
        Equal("150", plan.Parts[0].Dimensions.Depth.ToString());
        Equal("15", plan.Parts[1].Dimensions.Radius.ToString());
        Equal("100", plan.Parts[1].Dimensions.Length.ToString());
        Equal("2", plan.TopAssembly.PartNames.Count.ToString());
        if (!warnings.Any(message => message.Contains("includes constraints", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("Constraint handling limitations should be surfaced in trace warnings.");
    }

    private static void LmStudio_UsesResponseFormatSupportedByLocalServer()
    {
        const string planJson = """{"Name":"SimpleAssembly","Parts":[{"Name":"Base","Type":"Box"}],"TopAssembly":{"Name":"SimpleAssembly","PartNames":["Base"]}}""";
        string responseJson = System.Text.Json.JsonSerializer.Serialize(new
        {
            choices = new[] { new { message = new { content = planJson } } }
        });
        var handler = new TestHttpMessageHandler(async (request, cancellationToken) =>
        {
            using JsonDocument body = await JsonDocument.ParseAsync(
                await request.Content.ReadAsStreamAsync(cancellationToken), cancellationToken: cancellationToken);
            Equal("text", body.RootElement.GetProperty("response_format").GetProperty("type").GetString());
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(responseJson, Encoding.UTF8, "application/json")
            };
        });
        using var client = new HttpClient(handler);
        var generator = new LmStudioPlanGenerator(client, new LmStudioOptions("http://localhost:1234/v1", "local-model"));

        var plan = generator.GeneratePlanAsync("Create one box", Path.Combine(Path.GetTempPath(), "lm-plan-test"))
            .GetAwaiter().GetResult();

        Equal("SimpleAssembly", plan.Name);
    }

    private static void LmStudio_ParsesPlanAfterLeadingJunk()
    {
        const string planJson = """}{"Name":"SimpleAssembly","Parts":[{"Name":"Base","Type":"Box"}],"TopAssembly":{"Name":"SimpleAssembly","PartNames":["Base"]}}""";
        string responseJson = System.Text.Json.JsonSerializer.Serialize(new
        {
            choices = new[] { new { message = new { content = planJson } } }
        });
        var handler = new TestHttpMessageHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(responseJson, Encoding.UTF8, "application/json")
        }));
        using var client = new HttpClient(handler);
        var generator = new LmStudioPlanGenerator(client, new LmStudioOptions("http://localhost:1234/v1", "local-model"));

        AssemblyPlan plan = generator.GeneratePlanAsync("Create one box", Path.Combine(Path.GetTempPath(), "lm-plan-test"))
            .GetAwaiter().GetResult();

        Equal("SimpleAssembly", plan.Name);
    }

    private static void LmStudio_SendsConversationHistoryForAssistantReply()
    {
        string responseJson = System.Text.Json.JsonSerializer.Serialize(new
        {
            choices = new[] { new { message = new { content = "What diameter should the post have?" } } }
        });
        var handler = new TestHttpMessageHandler(async (request, cancellationToken) =>
        {
            using JsonDocument body = await JsonDocument.ParseAsync(
                await request.Content.ReadAsStreamAsync(cancellationToken), cancellationToken: cancellationToken);
            JsonElement messages = body.RootElement.GetProperty("messages");
            Equal("3", messages.GetArrayLength().ToString());
            Equal("assistant", messages[1].GetProperty("role").GetString());
            Equal("The base is 100 mm wide.", messages[1].GetProperty("content").GetString());
            Equal("user", messages[2].GetProperty("role").GetString());
            Equal("Add a centered post.", messages[2].GetProperty("content").GetString());
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(responseJson, Encoding.UTF8, "application/json")
            };
        });
        using var client = new HttpClient(handler);
        var generator = new LmStudioPlanGenerator(client, new LmStudioOptions("http://localhost:1234/v1", "local-model"));
        LmStudioMessage[] conversation =
        {
            new("system", "Ask for missing details."),
            new("assistant", "The base is 100 mm wide."),
            new("user", "Add a centered post.")
        };

        string reply = generator.GetAssistantResponseAsync(conversation).GetAwaiter().GetResult();

        Equal("What diameter should the post have?", reply);
    }

    private static void LmStudio_BuildsPlanFromConversationHistory()
    {
        const string planJson = """{"Name":"Piston","Parts":[{"Name":"Rod","Type":"Cylinder"}],"TopAssembly":{"Name":"Piston","PartNames":["Rod"]}}""";
        string responseJson = System.Text.Json.JsonSerializer.Serialize(new
        {
            choices = new[] { new { message = new { content = planJson } } }
        });
        var handler = new TestHttpMessageHandler(async (request, cancellationToken) =>
        {
            using JsonDocument body = await JsonDocument.ParseAsync(
                await request.Content.ReadAsStreamAsync(cancellationToken), cancellationToken: cancellationToken);
            JsonElement messages = body.RootElement.GetProperty("messages");
            Equal("4", messages.GetArrayLength().ToString());
            Equal("system", messages[0].GetProperty("role").GetString());
            if (!messages[0].GetProperty("content").GetString().Contains("confirmed requirements"))
                throw new InvalidOperationException("Plan request did not use the final plan-generation instruction.");
            if (!messages[0].GetProperty("content").GetString().Contains("Do not return alternate properties"))
                throw new InvalidOperationException("Plan request did not prohibit the unsupported component-style schema.");
            Equal("assistant", messages[2].GetProperty("role").GetString());
            Equal("Use a 20 mm rod.", messages[2].GetProperty("content").GetString());
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(responseJson, Encoding.UTF8, "application/json")
            };
        });
        using var client = new HttpClient(handler);
        var generator = new LmStudioPlanGenerator(client, new LmStudioOptions("http://localhost:1234/v1", "local-model"));
        LmStudioMessage[] conversation =
        {
            new("system", "Ask clarifying questions."),
            new("user", "Create a piston."),
            new("assistant", "Use a 20 mm rod."),
            new("user", "Use a 50 mm stroke.")
        };

        AssemblyPlan plan = generator.GeneratePlanAsync(
            conversation,
            Path.Combine(Path.GetTempPath(), "lm-plan-test")).GetAwaiter().GetResult();

        Equal("Piston", plan.Name);
        Equal("Cylinder", plan.Parts[0].Type.ToString());
    }

    private static void LmStudio_ListsLoadedModels()
    {
        var handler = new TestHttpMessageHandler((request, _) =>
        {
            Equal("http://localhost:1234/v1/models", request.RequestUri.ToString());
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    "{\"data\":[{\"id\":\"model-a\"},{\"id\":\"model-b\"}]}",
                    Encoding.UTF8,
                    "application/json")
            });
        });
        using var client = new HttpClient(handler);
        var generator = new LmStudioPlanGenerator(client, new LmStudioOptions("http://localhost:1234/v1", "model-a"));

        IReadOnlyList<string> models = generator.GetAvailableModelsAsync().GetAwaiter().GetResult();

        Equal("model-a,model-b", string.Join(",", models));
    }

    private static void LmStudio_HasNoDefaultGenerationTimeout()
    {
        var options = new LmStudioOptions("http://localhost:1234/v1", "model-a");
        if (options.Timeout != Timeout.InfiniteTimeSpan)
            throw new InvalidOperationException($"Expected generation to have no time limit, got {options.Timeout}.");
    }

    private static void LmStudio_RejectsMalformedPlanJson()
    {
        var responseJson = "{\"choices\":[{\"message\":{\"content\":\"not json\"}}]}";
        var handler = new TestHttpMessageHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(responseJson, Encoding.UTF8, "application/json")
        }));
        using var client = new HttpClient(handler);
        var generator = new LmStudioPlanGenerator(client, new LmStudioOptions("http://localhost:1234/v1", "local-model"));

        Throws<System.Text.Json.JsonException>(() =>
            generator.GeneratePlanAsync("Create one box", Path.Combine(Path.GetTempPath(), "lm-plan-test"))
                .GetAwaiter().GetResult());
    }

    private static void LmStudio_ExplainsVectorConstraintOffsetSchemaError()
    {
        const string planJson = """{"Name":"PistonAssembly","Parts":[{"Name":"PistonRod","Type":"Cylinder","Dimensions":{"Radius":40,"Length":300}}],"TopAssembly":{"Name":"PistonAssembly","PartNames":["PistonRod"],"Constraints":[{"Type":"Insert","From":"PistonRod","To":"PistonAssembly","Offset":[0,0,-150]}]}}""";
        string responseJson = JsonSerializer.Serialize(new
        {
            choices = new[] { new { message = new { content = planJson } } }
        });
        var handler = new TestHttpMessageHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(responseJson, Encoding.UTF8, "application/json")
        }));
        using var client = new HttpClient(handler);
        var generator = new LmStudioPlanGenerator(client, new LmStudioOptions("http://localhost:1234/v1", "local-model"));

        JsonException exception = null;
        try
        {
            generator.GeneratePlanAsync("Design a piston assembly", Path.Combine(Path.GetTempPath(), "lm-plan-test"))
                .GetAwaiter().GetResult();
        }
        catch (JsonException ex)
        {
            exception = ex;
        }

        Assert(exception != null, "A vector constraint offset should be rejected with a plan-format error.");
        Assert(exception.Message.Contains("$.TopAssembly.Constraints[0].Offset", StringComparison.Ordinal),
            "The error should identify the invalid constraint offset field.");
        Assert(exception.Message.Contains("single distance", StringComparison.OrdinalIgnoreCase),
            "The error should explain that a constraint offset is a scalar distance.");
        Assert(exception.Message.Contains("part Offset", StringComparison.Ordinal),
            "The error should direct XYZ vectors to the part placement field.");
    }

    private static void LmStudio_NormalizesLegacyPlacementAndOccurrenceNames()
    {
        const string planJson = """{"Name":"TwoBlocks","Parts":[{"Name":"block_a","Type":"Box","Offset":[1,2,3]},{"Name":"block_b","Type":"Box"}],"TopAssembly":{"Name":"TwoBlocks","PartNames":["block_a","block_b"],"Constraints":[{"Type":"Mate","From":"block_a","To":"block_b","Offset":2}]}}""";
        string responseJson = JsonSerializer.Serialize(new
        {
            choices = new[] { new { message = new { content = planJson } } }
        });
        var handler = new TestHttpMessageHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(responseJson, Encoding.UTF8, "application/json")
        }));
        using var client = new HttpClient(handler);
        var generator = new LmStudioPlanGenerator(client, new LmStudioOptions("http://localhost:1234/v1", "local-model"));

        AssemblyPlan plan = generator.GeneratePlanAsync("Create two blocks", Path.Combine(Path.GetTempPath(), "lm-plan-test"))
            .GetAwaiter().GetResult();

        Equal("1", plan.Parts[0].Offset.X.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Equal("2", plan.Parts[0].Offset.Y.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Equal("3", plan.Parts[0].Offset.Z.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Equal("block_a", plan.TopAssembly.Constraints[0].Occurrence1);
        Equal("block_b", plan.TopAssembly.Constraints[0].Occurrence2);
    }

    private static void LmStudio_ExplainsObjectConstraintOffsetSchemaError()
    {
        const string planJson = """{"Name":"PistonAssembly","Parts":[{"Name":"head","Type":"Cylinder"},{"Name":"rod","Type":"Cylinder"}],"TopAssembly":{"Name":"PistonAssembly","PartNames":["head","rod"],"Constraints":[{"Occurrence1":"head","Occurrence2":"rod","Type":"Mate","Offset":{"X":0,"Y":0,"Z":-50}}]}}""";
        JsonException exception = GeneratePlanJsonException(planJson, "Design a piston assembly");

        Assert(exception.Message.Contains("$.TopAssembly.Constraints[0].Offset", StringComparison.Ordinal),
            "The error should identify the object-valued constraint offset.");
        Assert(exception.Message.Contains("single distance", StringComparison.OrdinalIgnoreCase),
            "The error should explain the expected scalar constraint offset.");
    }

    private static void LmStudio_ExplainsUnsupportedFeatureSchemaError()
    {
        const string planJson = """{"Name":"PistonAssembly","Parts":[{"Name":"PistonHead","Type":"Custom","Dimensions":{"Diameter":500,"Thickness":100},"Features":[{"Type":"Groove","Name":"CompressionRingGroove1","Depth":5,"Width":10}]}],"TopAssembly":{"Name":"PistonAssembly","PartNames":["PistonHead"]}}""";
        JsonException exception = GeneratePlanJsonException(planJson, "Design a piston assembly");

        Assert(exception.Message.Contains("$.Parts[0].Features[0]", StringComparison.Ordinal),
            "The error should identify the unsupported feature object.");
        Assert(exception.Message.Contains("Groove", StringComparison.OrdinalIgnoreCase),
            "The error should name the unsupported feature kind.");
        Assert(exception.Message.Contains("Kind", StringComparison.Ordinal),
            "The error should explain the required polymorphic discriminator.");
        Assert(exception.Message.Contains("ProfileCut", StringComparison.Ordinal),
            "The error should list a supported feature operation.");
    }

    private static JsonException GeneratePlanJsonException(string planJson, string description)
    {
        string responseJson = JsonSerializer.Serialize(new
        {
            choices = new[] { new { message = new { content = planJson } } }
        });
        var handler = new TestHttpMessageHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(responseJson, Encoding.UTF8, "application/json")
        }));
        using var client = new HttpClient(handler);
        var generator = new LmStudioPlanGenerator(client, new LmStudioOptions("http://localhost:1234/v1", "local-model"));

        try
        {
            generator.GeneratePlanAsync(description, Path.Combine(Path.GetTempPath(), "lm-plan-test"))
                .GetAwaiter().GetResult();
        }
        catch (JsonException ex)
        {
            return ex;
        }

        throw new InvalidOperationException("Expected the plan to fail with a JSON schema error.");
    }

    private static void LmStudio_TestConnectionRejectsUnavailableModel()
    {
        var handler = new TestHttpMessageHandler((request, _) =>
        {
            Equal("http://localhost:1234/v1/models", request.RequestUri.ToString());
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{\"data\":[{\"id\":\"loaded-model\"}]}", Encoding.UTF8, "application/json")
            });
        });
        using var client = new HttpClient(handler);
        var generator = new LmStudioPlanGenerator(client, new LmStudioOptions("http://localhost:1234/v1", "missing-model"));

        Throws<InvalidOperationException>(() => generator.TestConnectionAsync().GetAwaiter().GetResult());
        new LmStudioPlanGenerator(client, new LmStudioOptions("http://localhost:1234/v1", "loaded-model"))
            .TestConnectionAsync().GetAwaiter().GetResult();
    }

    private static void ProjectStore_FindsInventorDocumentsOnly()
    {
        string root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            File.WriteAllText(Path.Combine(root, "assembly.iam"), "");
            File.WriteAllText(Path.Combine(root, "part.ipt"), "");
            File.WriteAllText(Path.Combine(root, "notes.txt"), "");

            var documents = new InventorProjectStore().DiscoverDocuments(root);

            Equal("2", documents.Count.ToString());
            if (documents.Any(path => !path.EndsWith(".iam", StringComparison.OrdinalIgnoreCase) &&
                                      !path.EndsWith(".ipt", StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException("Discovery returned a non-Inventor document.");
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    private static void ProjectStore_RejectsManifestPathsOutsideProject()
    {
        string root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var manifest = new InventorProjectManifest
            {
                DisplayName = "Unsafe",
                Files = { "..\\outside.iam" }
            };
            Throws<ArgumentException>(() => new InventorProjectStore().Save(root, manifest));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    private static void RecentProjectStore_RemovesProjectWithoutDeletingItsFolder()
    {
        string root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        string project = Path.Combine(root, "project");
        Directory.CreateDirectory(project);
        try
        {
            var store = new RecentProjectStore(Path.Combine(root, "recents.json"));
            store.AddOrUpdate(project);

            store.Remove(project);

            Equal("0", store.Load().ProjectPaths.Count.ToString());
            if (!Directory.Exists(project))
                throw new InvalidOperationException("Removing a recent project must not delete its folder.");
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    private static void RecentDocumentStore_PersistsMostRecentlyOpenedFiles()
    {
        string root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        string firstFile = Path.Combine(root, "first.ipt");
        string secondFile = Path.Combine(root, "second.iam");
        File.WriteAllText(firstFile, "");
        File.WriteAllText(secondFile, "");
        try
        {
            string index = Path.Combine(root, "recent-documents.json");
            var store = new RecentDocumentStore(index);
            store.AddOrUpdate(firstFile);
            store.AddOrUpdate(secondFile);
            store.AddOrUpdate(firstFile);

            IReadOnlyList<string> recents = new RecentDocumentStore(index).Load();

            Equal($"{Path.GetFullPath(firstFile)},{Path.GetFullPath(secondFile)}", string.Join(",", recents));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    private static void PluginServer_IsVisibleToInventorComActivation()
    {
        if (!Marshal.IsTypeVisibleFromCom(typeof(PluginServer)))
            throw new InvalidOperationException("Inventor add-in server is hidden from COM activation.");
    }

    private static AssemblyPlan CreateValidPlan(string output)
    {
        return new AssemblyPlan
        {
            Name = "Bracket Assembly",
            OutputDirectory = output,
            Parts =
            {
                new PartDefinition { Name = "Base Plate", Type = PartType.Box }
            },
            TopAssembly = new TopAssemblyDefinition
            {
                Name = "Bracket Assembly",
                PartNames = { "Base Plate" }
            }
        };
    }

    private static void Run(string name, Action test)
    {
        try
        {
            test();
            Console.WriteLine($"PASS {name}");
        }
        catch (Exception ex)
        {
            failures++;
            Console.Error.WriteLine($"FAIL {name}: {ex.Message}");
        }
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }

    private static void Equal(string expected, string actual)
    {
        if (!StringComparer.OrdinalIgnoreCase.Equals(expected, actual))
            throw new InvalidOperationException($"Expected '{expected}', got '{actual}'.");
    }

    private static void Throws<TException>(Action action) where TException : Exception
    {
        try
        {
            action();
        }
        catch (TException)
        {
            return;
        }

        throw new InvalidOperationException($"Expected {typeof(TException).Name}.");
    }

    private sealed class FakeUnsupportedFeature : CadFeatureOperation { }

    private sealed class TestHttpMessageHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _responseFactory;

        public TestHttpMessageHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responseFactory)
        {
            _responseFactory = responseFactory;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            return _responseFactory(request, cancellationToken);
        }
    }
}

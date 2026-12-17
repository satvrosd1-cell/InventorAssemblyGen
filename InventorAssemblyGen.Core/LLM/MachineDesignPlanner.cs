using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using InventorAssemblyGen.Core.Models;

namespace InventorAssemblyGen.Core.LLM
{
    /// <summary>The plan, its validation, and how many replies it took (2 when the first had to be corrected).</summary>
    public sealed record MachineDesignPlanResult(MachineDesignPlan Plan, DesignPlanValidationResult Validation, int Attempts = 1);

    /// <summary>Asks a chat provider for a machine design plan and parses and validates the reply.</summary>
    public sealed class MachineDesignPlanner
    {
        /// <summary>A complete, valid plan shown to the model; generated from <see cref="ExamplePlan"/> so it always matches the schema.</summary>
        internal static readonly string ExamplePlanJson = JsonNode.Parse(DesignPlanSerializer.Serialize(ExamplePlan())).ToJsonString();

        private static readonly string PlanInstruction = BuildPlanInstruction();

        internal static string PlanInstructionText => PlanInstruction;

        private static string BuildPlanInstruction()
        {
            return """
            You are an engineering design assistant for Autodesk Inventor. Turn the confirmed requirements in this conversation into a machine concept plan.
            Return exactly one JSON object with no markdown and no commentary. Use millimetres, SchemaVersion 1, and Status "Concept".
            Put each part's geometry in that part's "Features" array; every part needs at least one feature, and the first must use "Operation":"NewBody".
            Leave Program.Steps empty: {"CapabilityProfile":"2027.1","Steps":[]}.
            Give every occurrence a Translation in millimetres so the parts sit where they belong in the assembly.
            Complete example for "a 200 x 100 x 10 mm base plate with a 20 mm diameter, 50 mm tall post centred on top" (a rectangle's OriginX/OriginY is its corner; a circle's is its centre):
            """ + "\n" + ExamplePlanJson + "\n" + """
            Feature kinds (use only these):
            Extrude: {"Kind":"Extrude","Id":"feature_id","Profile":{"Plane":"XY","Shape":"Rectangle","OriginX":0,"OriginY":0,"Width":100,"Depth":50,"Diameter":0},"Distance":10,"Symmetric":false,"Operation":"NewBody"}. For Shape "Circle", set Diameter and ignore Width and Depth.
            Revolve: {"Kind":"Revolve","Id":"feature_id","Plane":"XZ","Points":[{"X":0,"Y":0},{"X":20,"Y":0},{"X":20,"Y":30},{"X":0,"Y":30}],"Operation":"NewBody"}. The points form a closed outline. X is the radius and must not be negative. Y is the position along the revolve axis, which is the sketch's vertical axis.
            Plane is XY, XZ, or YZ. Operation is NewBody, Join, or Cut. The first feature of every part must use NewBody.
            A groove, hole, pocket or slot is a Cut feature of the part it is cut into, listed after that part's NewBody feature; it is never a part of its own.
            Every value in "Parameters" is a text expression with units, such as "2 ul" for a count or "80 mm" for a length.
            Do not propose sheet-metal parts, purchased parts, constraints, file paths, or Inventor API code. Put purchased modules, safety-critical choices, and open engineering questions in UnresolvedDecisions, and state every assumption explicitly.
            Record force/load assumptions and sizing rationale in each part's "Parameters" object as name/expression pairs with units, e.g. {"Rider_Mass":"100 kg","Plate_Thickness":"10 mm"}, so they are kept in the CAD file.
            For load-bearing designs (e.g., a bicycle for rider mass), include at least the load mass, an estimated peak load factor, and the key sizing values tied to part dimensions.
            """;
        }

        private static MachineDesignPlan ExamplePlan()
        {
            return new MachineDesignPlan
            {
                SchemaVersion = 1,
                Status = "Concept",
                Name = "Plate_With_Post",
                Units = "mm",
                Requirements = new MachineRequirements { IntendedUse = "Example fixture" },
                Assumptions = new List<string> { "Steel parts", "Post centred on the plate" },
                Parts = new List<PartDesign>
                {
                    new PartDesign
                    {
                        Id = "base_plate", Name = "Base_Plate", Kind = DesignPartKind.Machined, Material = "Steel",
                        Features = new List<ModelingOperation>
                        {
                            new ExtrudeOperation
                            {
                                Id = "plate_body",
                                Profile = new ProfileDefinition { Plane = DesignSketchPlane.XY, Shape = DesignProfileShape.Rectangle, OriginX = -100, OriginY = -50, Width = 200, Depth = 100 },
                                Distance = 10,
                                Operation = BodyOperation.NewBody
                            }
                        }
                    },
                    new PartDesign
                    {
                        Id = "post", Name = "Post", Kind = DesignPartKind.Machined, Material = "Steel",
                        Features = new List<ModelingOperation>
                        {
                            new ExtrudeOperation
                            {
                                Id = "post_body",
                                Profile = new ProfileDefinition { Plane = DesignSketchPlane.XY, Shape = DesignProfileShape.Circle, Diameter = 20 },
                                Distance = 50,
                                Operation = BodyOperation.NewBody
                            }
                        }
                    }
                },
                Assemblies = new List<AssemblyDesign> { new AssemblyDesign { Id = "main", Name = "Plate_With_Post" } },
                Occurrences = new List<OccurrenceDesign>
                {
                    new OccurrenceDesign { Id = "plate_1", Name = "Base_Plate:1", PartId = "base_plate", Translation = new PlacementMm() },
                    new OccurrenceDesign { Id = "post_1", Name = "Post:1", PartId = "post", Translation = new PlacementMm { Z = 10 } }
                }
            };
        }

        private readonly IChatProvider _provider;

        public MachineDesignPlanner(IChatProvider provider)
        {
            _provider = provider ?? throw new ArgumentNullException(nameof(provider));
        }

        public Task<MachineDesignPlanResult> CreatePlanAsync(
            IReadOnlyList<ChatMessage> conversation,
            CancellationToken cancellationToken = default)
        {
            return CreatePlanAsync(conversation, null, cancellationToken);
        }

        /// <summary>
        /// Plans from the conversation. When the provider streams, each piece of the reply is passed to
        /// <paramref name="onDelta"/>; otherwise the whole reply arrives as one delta.
        /// </summary>
        public async Task<MachineDesignPlanResult> CreatePlanAsync(
            IReadOnlyList<ChatMessage> conversation,
            Action<ChatStreamDelta> onDelta,
            CancellationToken cancellationToken)
        {
            ChatWire.ValidateMessages(conversation);

            string researchContext = await WebResearchContextBuilder.BuildAsync(conversation, cancellationToken).ConfigureAwait(false);

            string systemPrompt = string.IsNullOrWhiteSpace(researchContext)
                ? PlanInstruction
                : PlanInstruction + "\n\n" + researchContext;

            var messages = new List<ChatMessage> { new ChatMessage(ChatRole.System, systemPrompt) };
            messages.AddRange(conversation.Where(m => m.Role != ChatRole.System));

            string reply = await AskAsync(messages, onDelta, cancellationToken).ConfigureAwait(false);
            MachineDesignPlan plan = TryParse(reply, out string problem);
            DesignPlanValidationResult validation = plan == null ? null : DesignPlanValidator.Validate(plan);
            if (validation?.IsValid == true)
                return new MachineDesignPlanResult(plan, validation);

            // Local models often get the plan nearly right; one round with the exact problems usually fixes it
            // (measured: ministral-3-14b gave 1 usable plan in 4 without this).
            problem ??= string.Join(Environment.NewLine, validation.Errors);
            messages.Add(new ChatMessage(ChatRole.Assistant, reply));
            messages.Add(new ChatMessage(ChatRole.User, RepairRequest(problem)));
            reply = await AskAsync(messages, onDelta, cancellationToken).ConfigureAwait(false);
            plan = TryParse(reply, out problem);
            if (plan == null)
            {
                string preview = reply?.Length > 400 ? reply.Substring(0, 400) : reply;
                throw new InvalidDataException($"The AI reply was not a valid machine design plan: {problem}. Reply preview: {preview}");
            }

            return new MachineDesignPlanResult(plan, DesignPlanValidator.Validate(plan), Attempts: 2);
        }

        internal static string RepairRequest(string problem)
        {
            return "That plan cannot be used:" + Environment.NewLine + problem + Environment.NewLine +
                   "Reply with the corrected complete JSON plan only, following the same rules and example.";
        }

        private async Task<string> AskAsync(IReadOnlyList<ChatMessage> messages, Action<ChatStreamDelta> onDelta, CancellationToken cancellationToken)
        {
            if (onDelta != null && _provider is IStreamingChatProvider streaming)
                return await streaming.StreamAsync(messages, onDelta, cancellationToken).ConfigureAwait(false);

            string reply = await _provider.CompleteAsync(messages, cancellationToken).ConfigureAwait(false);
            onDelta?.Invoke(new ChatStreamDelta(reply, string.Empty));
            return reply;
        }

        /// <summary>The parsed plan, or null with <paramref name="problem"/> saying why the reply is not one.</summary>
        private static MachineDesignPlan TryParse(string reply, out string problem)
        {
            try
            {
                problem = null;
                return DesignPlanSerializer.Parse(LmStudioPlanGenerator.ExtractJsonObject(reply));
            }
            catch (Exception ex) when (ex is JsonException || ex is NotSupportedException)
            {
                problem = ex.Message;
                return null;
            }
        }
    }
}

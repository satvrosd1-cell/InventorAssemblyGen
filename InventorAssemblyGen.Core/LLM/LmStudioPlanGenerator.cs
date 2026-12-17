using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using InventorAssemblyGen.Core.Models;
using InventorAssemblyGen.Core.Services;

namespace InventorAssemblyGen.Core.LLM
{
    public sealed class LmStudioPlanGenerator
    {
        private readonly HttpClient _client;
        private readonly LmStudioOptions _options;
        private readonly TraceWriter _trace;

        public PlanGenerationDiagnostics LastPlanDiagnostics { get; private set; } = new PlanGenerationDiagnostics();

        private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            Converters =
            {
                new JsonStringEnumConverter(),
                new TolerantDoubleConverter(),
                new TolerantNullableDoubleConverter()
            }
        };

        public LmStudioPlanGenerator(HttpClient client, LmStudioOptions options, TraceWriter trace = null)
        {
            _client = client ?? throw new ArgumentNullException(nameof(client));
            _options = options ?? throw new ArgumentNullException(nameof(options));
            _trace = trace ?? new TraceWriter();

            if (_options.Timeout != Timeout.InfiniteTimeSpan && _options.Timeout <= TimeSpan.Zero)
                throw new ArgumentOutOfRangeException(nameof(options), "LM Studio timeout must be positive.");
        }

        public async Task<AssemblyPlan> GeneratePlanAsync(
            string description,
            string outputDirectory,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(description))
                throw new ArgumentException("An assembly description is required.", nameof(description));
            return await GeneratePlanAsync(
                new[] { new LmStudioMessage("user", description) },
                outputDirectory,
                cancellationToken).ConfigureAwait(false);
        }

        public async Task<AssemblyPlan> GeneratePlanAsync(
            IReadOnlyList<LmStudioMessage> conversation,
            string outputDirectory,
            CancellationToken cancellationToken = default)
        {
            if (conversation == null || conversation.Count == 0 ||
                !conversation.Any(message => message?.Role == "user"))
                throw new ArgumentException("Conversation must contain at least one user request.", nameof(conversation));
            if (string.IsNullOrWhiteSpace(outputDirectory))
                throw new ArgumentException("An output directory is required.", nameof(outputDirectory));

            LastPlanDiagnostics = new PlanGenerationDiagnostics
            {
                Provider = "LM Studio",
                Model = _options.Model
            };

            var planMessages = conversation.ToList();
            const string planInstruction =
                "Create an Autodesk Inventor assembly plan using the user's confirmed requirements in this conversation. " +
                "Return exactly one JSON object, without markdown or commentary, using exactly these property names and shape: " +
                "{\"Name\":\"AssemblyName\",\"Parts\":[{\"Name\":\"PartName\",\"Type\":\"Box\",\"Dimensions\":{\"Width\":100,\"Depth\":100,\"Height\":10}}]," +
                "\"SubAssemblies\":[],\"TopAssembly\":{\"Name\":\"AssemblyName\",\"PartNames\":[\"PartName\"],\"SubAssemblyNames\":[],\"Constraints\":[]}}. " +
                "Supported part types are Box, Cylinder, and Custom. Choose part types by component role and expected geometry; do not bias toward one object family. " +
                "Box dimensions are Width, Depth, Height in millimetres; cylinder dimensions are Radius and Length in millimetres. Use only these exact dimension names. " +
                "Use Box or Cylinder for primitive parts. Use Custom only with supported feature operations in Features; unknown dimension names are ignored. " +
                "A part placement offset is an object on the part: Offset:{\"X\":0,\"Y\":0,\"Z\":0}, in millimetres. Never use OriginOffset. " +
                "Constraint objects must use Occurrence1, Occurrence2, Type, Distance, Offset, and Angle. Constraint Distance and Offset are single numeric distances in millimetres; Angle is a single numeric value in degrees. " +
                "Never use an XYZ array for a constraint Offset; put XYZ placement on the part's Offset object. Supported constraint types are Mate, Align, Angle, and Coincident. Do not use Insert or Tangent constraints. " +
                "Feature objects must use the Kind discriminator, never Type. The only supported kinds are ProfileExtrude and ProfileCut. " +
                "A feature uses Id, Plane (XY, XZ, or YZ), Shape (Rectangle or Circle), OriginX, OriginY, Width, Depth, Diameter, Distance, and Symmetric as applicable. " +
                "Example cut: {\"Kind\":\"ProfileCut\",\"Id\":\"hole\",\"Plane\":\"XY\",\"Shape\":\"Circle\",\"Diameter\":10,\"Distance\":20}. " +
                "Do not emit Groove, Hole, Fillet, Thread, or other unsupported operations. Approximate unsupported details with the part's supported primitive geometry instead. " +
                "Do not return alternate properties that replace this schema (such as AssemblyName or Components). " +
                "Use unique part names and valid references. If critical requirements are missing, ask for clarification instead of inventing details. " +
                "Do not include file paths; the application assigns them.";
            int systemIndex = planMessages.FindIndex(message => message?.Role == "system");
            if (systemIndex >= 0)
                planMessages[systemIndex] = new LmStudioMessage("system", planInstruction);
            else
                planMessages.Insert(0, new LmStudioMessage("system", planInstruction));

            string planText = await GetAssistantResponseAsync(planMessages, cancellationToken).ConfigureAwait(false);
            LastPlanDiagnostics.RawModelResponse = planText;

            string json = ExtractJsonObject(planText);
            LastPlanDiagnostics.ExtractedPlanJson = json;

            AssemblyPlan plan;
            using (JsonDocument document = JsonDocument.Parse(json))
            {
                JsonElement root = document.RootElement;
                if (root.ValueKind == JsonValueKind.Object &&
                    (root.TryGetProperty("Components", out _) || root.TryGetProperty("AssemblyName", out _)))
                {
                    plan = ParseComponentStylePlan(root);
                }
                else
                {
                    plan = ParseDirectAssemblyPlan(root);
                }
            }

            try
            {
                AssemblyPlan validatedPlan = AssemblyPlanValidator.Validate(plan, outputDirectory);
                EnsurePlanQualityForRequest(validatedPlan, conversation);
                LastPlanDiagnostics.ValidationPassed = true;
                return validatedPlan;
            }
            catch (Exception ex)
            {
                LastPlanDiagnostics.ValidationPassed = false;
                LastPlanDiagnostics.ValidationErrors.Add(ex.Message);
                throw;
            }
        }

        private static AssemblyPlan ParseDirectAssemblyPlan(JsonElement root)
        {
            JsonObject plan = JsonNode.Parse(root.GetRawText())?.AsObject()
                ?? throw new JsonException("LM Studio returned an empty assembly plan object.");

            NormalizePartPlacementOffsets(plan);
            NormalizeConstraintOccurrenceNames(plan);
            RejectVectorConstraintOffsets(plan);
            ValidateFeatureDiscriminators(plan);

            return plan.Deserialize<AssemblyPlan>(JsonOptions)
                ?? throw new JsonException("LM Studio returned an empty assembly plan object.");
        }

        private static void NormalizePartPlacementOffsets(JsonObject plan)
        {
            if (TryGetObjectProperty(plan, "Parts", out JsonNode partsNode) && partsNode is JsonArray parts)
            {
                for (int index = 0; index < parts.Count; index++)
                {
                    if (parts[index] is not JsonObject part)
                        continue;

                    JsonNode offsetNode = GetProperty(part, "Offset");
                    string offsetName = "Offset";
                    if (offsetNode == null)
                    {
                        offsetNode = GetProperty(part, "OriginOffset");
                        offsetName = "OriginOffset";
                    }

                    if (offsetNode is not JsonArray vector)
                        continue;
                    if (vector.Count != 3 || vector.Any(value => value == null || value.GetValueKind() != JsonValueKind.Number))
                    {
                        throw new JsonException(
                            $"Part '{GetProperty(part, "Name")?.ToString() ?? index.ToString()}' has an invalid {offsetName}; use three numeric XYZ values.");
                    }

                    part["Offset"] = new JsonObject
                    {
                        ["X"] = vector[0]?.DeepClone(),
                        ["Y"] = vector[1]?.DeepClone(),
                        ["Z"] = vector[2]?.DeepClone()
                    };
                    if (offsetName == "OriginOffset")
                        RemoveProperty(part, "OriginOffset");
                }
            }
        }

        private static void NormalizeConstraintOccurrenceNames(JsonObject plan)
        {
            NormalizeConstraints(GetProperty(GetProperty(plan, "TopAssembly") as JsonObject ?? new JsonObject(), "Constraints"));

            if (GetProperty(plan, "SubAssemblies") is JsonArray subAssemblies)
            {
                foreach (JsonNode item in subAssemblies)
                {
                    if (item is JsonObject subAssembly)
                        NormalizeConstraints(GetProperty(subAssembly, "Constraints"));
                }
            }
        }

        private static void NormalizeConstraints(JsonNode constraintsNode)
        {
            if (constraintsNode is not JsonArray constraints)
                return;

            foreach (JsonNode item in constraints)
            {
                if (item is not JsonObject constraint)
                    continue;

                CopyAlias(constraint, "Occurrence1", "From", "Component1");
                CopyAlias(constraint, "Occurrence2", "To", "Component2");
            }
        }

        private static void RejectVectorConstraintOffsets(JsonObject plan)
        {
            CheckConstraintOffsets(GetProperty(GetProperty(plan, "TopAssembly") as JsonObject ?? new JsonObject(), "Constraints"),
                "$.TopAssembly.Constraints");

            if (GetProperty(plan, "SubAssemblies") is JsonArray subAssemblies)
            {
                for (int index = 0; index < subAssemblies.Count; index++)
                {
                    if (subAssemblies[index] is JsonObject subAssembly)
                        CheckConstraintOffsets(GetProperty(subAssembly, "Constraints"), $"$.SubAssemblies[{index}].Constraints");
                }
            }
        }

        private static void CheckConstraintOffsets(JsonNode constraintsNode, string path)
        {
            if (constraintsNode is not JsonArray constraints)
                return;

            for (int index = 0; index < constraints.Count; index++)
            {
                if (constraints[index] is JsonObject constraint && GetProperty(constraint, "Offset") is JsonNode offset &&
                    (offset is JsonArray || offset is JsonObject))
                {
                    string propertyPath = $"{path}[{index}].Offset";
                    throw new JsonException(
                        $"Invalid plan at '{propertyPath}': a constraint Offset must be a single distance in millimetres. Put an XYZ vector in the part Offset field as {{ X, Y, Z }}.",
                        propertyPath,
                        null,
                        null);
                }
            }
        }

        private static void ValidateFeatureDiscriminators(JsonObject plan)
        {
            if (GetProperty(plan, "Parts") is not JsonArray parts)
                return;

            for (int partIndex = 0; partIndex < parts.Count; partIndex++)
            {
                if (parts[partIndex] is not JsonObject part)
                    continue;

                string featurePath = $"$.Parts[{partIndex}].Features";
                JsonNode featureNode = GetProperty(part, "Features");
                if (featureNode == null && GetProperty(part, "CadDefinition") is JsonObject cadDefinition)
                {
                    featureNode = GetProperty(cadDefinition, "Features");
                    featurePath = $"$.Parts[{partIndex}].CadDefinition.Features";
                }
                if (featureNode == null)
                    continue;
                if (featureNode is not JsonArray features)
                    throw new JsonException($"Invalid plan at '{featurePath}': Features must be an array of ProfileExtrude or ProfileCut operations.");

                for (int featureIndex = 0; featureIndex < features.Count; featureIndex++)
                {
                    if (features[featureIndex] is not JsonObject feature)
                        throw new JsonException($"Invalid plan at '{featurePath}[{featureIndex}]': feature operations must be JSON objects.");

                    JsonNode kindNode = GetProperty(feature, "Kind");
                    string kind = kindNode?.ToString();
                    if (string.IsNullOrWhiteSpace(kind))
                    {
                        string suppliedType = GetProperty(feature, "Type")?.ToString();
                        if (string.Equals(suppliedType, "ProfileExtrude", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(suppliedType, "ProfileCut", StringComparison.OrdinalIgnoreCase))
                        {
                            kind = suppliedType;
                            feature["Kind"] = suppliedType;
                            RemoveProperty(feature, "Type");
                        }
                        else
                        {
                            string label = string.IsNullOrWhiteSpace(suppliedType) ? "(missing kind)" : suppliedType;
                            throw UnsupportedFeatureException(featurePath, featureIndex, label);
                        }
                    }

                    if (!string.Equals(kind, "ProfileExtrude", StringComparison.OrdinalIgnoreCase) &&
                        !string.Equals(kind, "ProfileCut", StringComparison.OrdinalIgnoreCase))
                    {
                        throw UnsupportedFeatureException(featurePath, featureIndex, kind);
                    }
                }
            }
        }

        private static JsonException UnsupportedFeatureException(string path, int index, string kind)
        {
            return new JsonException(
                $"Invalid plan at '{path}[{index}]': feature '{kind}' is unsupported. Features require the Kind discriminator and support only ProfileExtrude or ProfileCut with a Plane, Shape, and Distance.");
        }

        private static void CopyAlias(JsonObject source, string targetName, params string[] aliases)
        {
            if (GetProperty(source, targetName) != null)
                return;

            foreach (string alias in aliases)
            {
                JsonNode value = GetProperty(source, alias);
                if (value != null)
                {
                    source[targetName] = value.DeepClone();
                    return;
                }
            }
        }

        private static bool TryGetObjectProperty(JsonObject source, string name, out JsonNode value)
        {
            value = GetProperty(source, name);
            return value != null;
        }

        private static JsonNode GetProperty(JsonObject source, string name)
        {
            if (source == null)
                return null;
            foreach (KeyValuePair<string, JsonNode> property in source)
            {
                if (string.Equals(property.Key, name, StringComparison.OrdinalIgnoreCase))
                    return property.Value;
            }
            return null;
        }

        private static void RemoveProperty(JsonObject source, string name)
        {
            string actualName = source.Select(pair => pair.Key)
                .FirstOrDefault(key => string.Equals(key, name, StringComparison.OrdinalIgnoreCase));
            if (actualName != null)
                source.Remove(actualName);
        }

        private AssemblyPlan ParseComponentStylePlan(JsonElement root)
        {
            ComponentStyleAssembly response = JsonSerializer.Deserialize<ComponentStyleAssembly>(
                root.GetRawText(),
                JsonOptions);
            if (response == null || string.IsNullOrWhiteSpace(response.AssemblyName))
                throw new JsonException("Component-style plan must provide a non-empty AssemblyName.");
            if (response.Components == null || response.Components.Count == 0)
                throw new JsonException("Component-style plan must contain at least one component.");
            if (!string.IsNullOrWhiteSpace(response.UnitSystem) &&
                !string.Equals(response.UnitSystem, "mm", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(response.UnitSystem, "millimeter", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(response.UnitSystem, "millimeters", StringComparison.OrdinalIgnoreCase))
                throw new JsonException($"Component-style plan uses unsupported units '{response.UnitSystem}'; use millimetres.");

            var plan = new AssemblyPlan
            {
                Name = response.AssemblyName,
                DisplayName = response.AssemblyName
            };

            foreach (ComponentStylePart component in response.Components)
            {
                if (component == null || string.IsNullOrWhiteSpace(component.Name))
                    throw new JsonException("Every component in a component-style plan must have a name.");
                if (!Enum.TryParse(component.Type, true, out PartType partType) ||
                    !Enum.IsDefined(typeof(PartType), partType))
                    throw new JsonException($"Component '{component.Name}' has unsupported type '{component.Type}'.");

                ComponentStyleDimensions dimensions = component.Dimensions ?? new ComponentStyleDimensions();
                var part = new PartDefinition
                {
                    Name = component.Name,
                    DisplayName = component.Name,
                    Type = partType
                };
                if (partType == PartType.Box)
                {
                    part.Dimensions.Width = dimensions.Length.HasValue && dimensions.Width.HasValue
                        ? dimensions.Length.Value
                        : dimensions.Width ?? dimensions.Length ?? part.Dimensions.Width;
                    part.Dimensions.Depth = dimensions.Depth ??
                        (dimensions.Length.HasValue && dimensions.Width.HasValue
                            ? dimensions.Width.Value
                            : dimensions.Length ?? part.Dimensions.Depth);
                    part.Dimensions.Height = dimensions.Height ?? part.Dimensions.Height;
                }
                else if (partType == PartType.Cylinder)
                {
                    part.Dimensions.Radius = dimensions.Radius ??
                        (dimensions.Diameter.HasValue ? dimensions.Diameter.Value / 2 : part.Dimensions.Radius);
                    part.Dimensions.Length = dimensions.Length ?? dimensions.Height ?? part.Dimensions.Length;
                }

                double[] offset = component.OriginOffset ?? component.Origin;
                if (offset != null && offset.Length >= 3)
                {
                    part.Offset = new PositionVector
                    {
                        X = offset[0],
                        Y = offset[1],
                        Z = offset[2]
                    };
                }

                plan.Parts.Add(part);
            }

            plan.TopAssembly = new TopAssemblyDefinition
            {
                Name = response.AssemblyName,
                DisplayName = response.AssemblyName,
                PartNames = plan.Parts.Select(part => part.Name).ToList()
            };

            bool hasConstraints = response.Constraints?.Count > 0;
            if (hasConstraints)
            {
                _trace.Write(
                    "Component-style plan includes constraints, but the current assembly generator may not realize all constraint intent. " +
                    "Review generated assembly relationships before sign-off.");
            }
            return plan;
        }

        private static void EnsurePlanQualityForRequest(AssemblyPlan plan, IReadOnlyList<LmStudioMessage> conversation)
        {
            string request = conversation.LastOrDefault(message => message?.Role == "user")?.Content ?? string.Empty;
            if (!IsComplexRequest(request))
                return;

            int partCount = plan?.Parts?.Count ?? 0;
            bool hasEnoughParts = partCount >= 4;
            int meaningfulRoleCount = plan?.Parts?.Count(part => IsMeaningfulRoleName(part?.Name)) ?? 0;
            bool hasRoleDiversity = meaningfulRoleCount >= Math.Min(3, Math.Max(1, partCount));
            bool hasRelationships = HasRelationshipData(plan);
            bool appearsGenericPrimitivePack = LooksLikeGenericPrimitivePack(plan);
            bool lacksGeometricDiversity = LacksGeometricDiversityForComplexRequest(plan, request);

            var issues = new List<string>();
            if (!hasEnoughParts)
                issues.Add("insufficient component decomposition");
            if (!hasRoleDiversity)
                issues.Add("component roles are too generic");
            if (!hasRelationships)
                issues.Add("missing spatial relationships (offsets or constraints)");
            if (appearsGenericPrimitivePack)
                issues.Add("repeated generic primitive component pattern");
            if (lacksGeometricDiversity)
                issues.Add("insufficient geometric diversity - complex objects require varied part types and explicit feature definitions");

            if (issues.Count == 0)
                return;

            throw new InvalidDataException(
                "Generated plan is too low fidelity for this complex request: " + string.Join("; ", issues) + ". " +
                "Refine component roles, add assembly relationships, specify diverse geometry strategies, and regenerate.");
        }

        private static bool LacksGeometricDiversityForComplexRequest(AssemblyPlan plan, string request)
        {
            if (plan?.Parts == null || plan.Parts.Count < 4)
                return false;

            // Check for geometric diversity: complex objects should have varied part types
            var typeCounts = plan.Parts
                .GroupBy(part => part.Type)
                .Select(group => new { Type = group.Key, Count = group.Count() })
                .ToList();

            int distinctTypes = typeCounts.Count;
            
            // If all parts are the same type (e.g., all cylinders), that's suspicious for complex objects
            if (distinctTypes == 1)
            {
                System.Diagnostics.Trace.WriteLine($"Quality check: All {plan.Parts.Count} parts use identical type '{typeCounts[0].Type}' - insufficient geometric diversity for complex request");
                return true;
            }

            // Check if dominant type ratio is too high (>80%)
            var dominant = typeCounts.OrderByDescending(t => t.Count).FirstOrDefault();
            if (dominant != null && dominant.Count / (double)plan.Parts.Count > 0.80)
            {
                System.Diagnostics.Trace.WriteLine($"Quality check: Dominant type '{dominant.Type}' used for {dominant.Count}/{plan.Parts.Count} parts ({dominant.Count / (double)plan.Parts.Count * 100:F0}%) - insufficient geometric diversity");
                return true;
            }

            // Check if critical functional components have explicit feature definitions
            string lowerRequest = request.ToLowerInvariant();
            
            foreach (var part in plan.Parts)
            {
                string partNameLower = (part?.Name ?? "").ToLowerInvariant();
                
                // Check for common functional component types that should have explicit geometry
                if (partNameLower.Contains("engine") || partNameLower.Contains("motor") || 
                    partNameLower.Contains("gearbox") || partNameLower.Contains("transmission") ||
                    partNameLower.Contains("pump") || partNameLower.Contains("compressor"))
                {
                    // Functional components should have explicit feature definitions, not just primitives
                    if (part?.CadDefinition?.Features == null || part.CadDefinition.Features.Count == 0)
                    {
                        System.Diagnostics.Trace.WriteLine($"Quality check: Functional component '{part.Name}' lacks explicit feature definitions - using basic primitive type '{part.Type}'");
                        return true;
                    }
                }
            }

            return false;
        }


        private static bool IsComplexRequest(string request)
        {
            if (string.IsNullOrWhiteSpace(request))
                return false;

            string value = request.ToLowerInvariant();
            string[] complexKeywords =
            {
                "assembly", "multi-part", "multipart", "machine", "mechanism", "vehicle", "robot",
                "gearbox", "engine", "crane", "hoist", "bicycle", "motorcycle", "gantry", "industrial"
            };

            return complexKeywords.Any(value.Contains);
        }

        private static bool HasRelationshipData(AssemblyPlan plan)
        {
            if (plan == null)
                return false;

            bool hasOffsets = plan.Parts?.Any(part =>
                part?.Offset != null &&
                (Math.Abs(part.Offset.X) > 1e-9 || Math.Abs(part.Offset.Y) > 1e-9 || Math.Abs(part.Offset.Z) > 1e-9)) == true;

            bool hasTopConstraints = plan.TopAssembly?.Constraints?.Count > 0;
            bool hasSubassemblyConstraints = plan.SubAssemblies?.Any(sub => sub?.Constraints?.Count > 0) == true;
            return hasOffsets || hasTopConstraints || hasSubassemblyConstraints;
        }

        private static bool IsMeaningfulRoleName(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
                return false;

            string value = name.Trim().ToLowerInvariant();
            if (value.Length < 3)
                return false;

            string[] genericTokens = { "part", "component", "item", "piece", "body", "solid", "object", "shape" };
            foreach (string token in genericTokens)
            {
                if (value == token)
                    return false;
                if (value.StartsWith(token, StringComparison.Ordinal) && value.Length <= token.Length + 2)
                    return false;
            }

            return true;
        }

        private static bool LooksLikeGenericPrimitivePack(AssemblyPlan plan)
        {
            if (plan?.Parts == null || plan.Parts.Count < 4)
                return false;

            int genericNameCount = plan.Parts.Count(part => !IsMeaningfulRoleName(part?.Name));
            double genericRatio = genericNameCount / (double)plan.Parts.Count;

            var typeCounts = plan.Parts
                .GroupBy(part => part.Type)
                .Select(group => group.Count())
                .DefaultIfEmpty(0);
            int dominantTypeCount = typeCounts.Max();
            double dominantTypeRatio = dominantTypeCount / (double)plan.Parts.Count;

            return genericRatio >= 0.5 && dominantTypeRatio >= 0.75;
        }

        private sealed class ComponentStyleAssembly
        {
            public ComponentStyleAssembly() { }
            public string AssemblyName { get; set; }
            public string UnitSystem { get; set; }
            public List<ComponentStylePart> Components { get; set; }
            public List<JsonElement> Constraints { get; set; }
        }

        private sealed class ComponentStylePart
        {
            public ComponentStylePart() { }
            public string Name { get; set; }
            public string Type { get; set; }
            public ComponentStyleDimensions Dimensions { get; set; }
            public double[] Origin { get; set; }
            public double[] OriginOffset { get; set; }
        }

        private sealed class ComponentStyleDimensions
        {
            public ComponentStyleDimensions() { }
            public double? Length { get; set; }
            public double? Width { get; set; }
            public double? Depth { get; set; }
            public double? Height { get; set; }
            public double? Radius { get; set; }
            public double? Diameter { get; set; }
        }

        public async Task<string> GetAssistantResponseAsync(
            IReadOnlyList<LmStudioMessage> messages,
            CancellationToken cancellationToken = default)
        {
            if (messages == null || messages.Count == 0)
                throw new ArgumentException("At least one LM Studio conversation message is required.", nameof(messages));
            ValidateOptions();

            // Normalize message roles to strictly alternate user and assistant (after system)
            var normalized = new List<LmStudioMessage>();
            string lastRole = null;
            foreach (var message in messages)
            {
                if (message == null || string.IsNullOrWhiteSpace(message.Content))
                    continue;
                if (message.Role == "system")
                {
                    normalized.Add(message);
                    continue;
                }
                if (lastRole == message.Role)
                {
                    if (message.Role == "user")
                    {
                        normalized.Add(new LmStudioMessage("assistant", "Understood. Please provide the next details."));
                    }
                    else
                    {
                        normalized.Add(new LmStudioMessage("user", "Please proceed."));
                    }
                }
                normalized.Add(message);
                lastRole = message.Role;
            }

            object[] requestMessages = normalized.Select(message =>
            {
                if (message.Role != "system" && message.Role != "user" && message.Role != "assistant")
                {
                    throw new ArgumentException(
                        "LM Studio messages must have a supported role and non-empty content.",
                        nameof(messages));
                }
                return (object)new { role = message.Role, content = message.Content };
            }).ToArray();

            string requestJson = JsonSerializer.Serialize(new
            {
                model = _options.Model,
                messages = requestMessages,
                response_format = new { type = "text" }
            });
            using var request = new HttpRequestMessage(HttpMethod.Post, CreateEndpoint("chat/completions"))
            {
                Content = new StringContent(requestJson, Encoding.UTF8, "application/json")
            };

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            if (_options.Timeout != Timeout.InfiniteTimeSpan)
                timeout.CancelAfter(_options.Timeout);
            HttpResponseMessage response;
            try
            {
                response = await _client.SendAsync(request, timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new TimeoutException($"LM Studio did not respond within {_options.Timeout.TotalSeconds:0} seconds.");
            }
            catch (HttpRequestException ex)
            {
                throw new InvalidOperationException(
                    $"Could not connect to LM Studio at '{_options.BaseUrl}'. Start its local server and verify the endpoint.",
                    ex);
            }

            using (response)
            {
                string responseBody = await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode)
                {
                    throw new HttpRequestException(
                        $"LM Studio returned HTTP {(int)response.StatusCode} ({response.ReasonPhrase}): {responseBody}",
                        null,
                        response.StatusCode);
                }

                using JsonDocument envelope = JsonDocument.Parse(responseBody);
                if (!envelope.RootElement.TryGetProperty("choices", out JsonElement choices) ||
                    choices.ValueKind != JsonValueKind.Array || choices.GetArrayLength() == 0 ||
                    !choices[0].TryGetProperty("message", out JsonElement message) ||
                    !message.TryGetProperty("content", out JsonElement content) ||
                    content.ValueKind != JsonValueKind.String)
                {
                    throw new JsonException("LM Studio response did not contain choices[0].message.content.");
                }

                string assistantResponse = content.GetString();
                _trace.Write($"LM Studio response: {assistantResponse}");
                return assistantResponse;
            }
        }

        public async Task TestConnectionAsync(CancellationToken cancellationToken = default)
        {
            ValidateOptions();
            IReadOnlyList<string> availableModels = await GetAvailableModelsAsync(cancellationToken).ConfigureAwait(false);
            if (!availableModels.Any(modelId => string.Equals(modelId, _options.Model, StringComparison.Ordinal)))
            {
                string available = availableModels.Count == 0 ? "(none)" : string.Join(", ", availableModels);
                throw new InvalidOperationException(
                    $"LM Studio is reachable, but the selected model '{_options.Model}' is not loaded. " +
                    $"Available models: {available}.");
            }
        }

        public async Task<IReadOnlyList<string>> GetAvailableModelsAsync(CancellationToken cancellationToken = default)
        {
            ValidateEndpoint();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            if (_options.Timeout != Timeout.InfiniteTimeSpan)
                timeout.CancelAfter(_options.Timeout);

            try
            {
                using var response = await _client.GetAsync(CreateEndpoint("models"), timeout.Token).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode)
                {
                    string errorBody = await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
                    throw new HttpRequestException(
                        $"LM Studio connection test returned HTTP {(int)response.StatusCode}: {errorBody}",
                        null,
                        response.StatusCode);
                }

                string body = await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
                using JsonDocument document = JsonDocument.Parse(body);
                if (!document.RootElement.TryGetProperty("data", out JsonElement models) ||
                    models.ValueKind != JsonValueKind.Array)
                {
                    throw new JsonException("LM Studio model list did not contain a data array.");
                }

                var availableModels = new System.Collections.Generic.List<string>();
                foreach (JsonElement model in models.EnumerateArray())
                {
                    if (model.TryGetProperty("id", out JsonElement id) &&
                        id.ValueKind == JsonValueKind.String &&
                        !string.IsNullOrWhiteSpace(id.GetString()))
                        availableModels.Add(id.GetString());
                }

                return availableModels;
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new TimeoutException($"LM Studio did not respond within {_options.Timeout.TotalSeconds:0} seconds.");
            }
            catch (HttpRequestException ex) when (ex.StatusCode == null)
            {
                throw new InvalidOperationException(
                    $"Could not connect to LM Studio at '{_options.BaseUrl}'. Start its local server and verify the endpoint.",
                    ex);
            }
        }

        private void ValidateOptions()
        {
            ValidateEndpoint();
            if (string.IsNullOrWhiteSpace(_options.Model))
                throw new ArgumentException("Select an LM Studio model before generating.", nameof(_options));
        }

        private void ValidateEndpoint()
        {
            if (!Uri.TryCreate(_options.BaseUrl, UriKind.Absolute, out Uri baseUri) ||
                (baseUri.Scheme != Uri.UriSchemeHttp && baseUri.Scheme != Uri.UriSchemeHttps))
            {
                throw new ArgumentException("LM Studio endpoint must be an absolute HTTP or HTTPS URL.", nameof(_options));
            }
        }

        private Uri CreateEndpoint(string path)
        {
            return new Uri(_options.BaseUrl.TrimEnd('/') + "/" + path, UriKind.Absolute);
        }

        internal static string ExtractJsonObject(string response)
        {
            if (string.IsNullOrWhiteSpace(response))
                throw new JsonException("LM Studio returned an empty plan response.");

            for (int start = 0; start < response.Length; start++)
            {
                if (response[start] != '{')
                    continue;

                int depth = 0;
                bool inString = false;
                bool escaped = false;
                for (int index = start; index < response.Length; index++)
                {
                    char current = response[index];
                    if (inString)
                    {
                        if (escaped)
                            escaped = false;
                        else if (current == '\\')
                            escaped = true;
                        else if (current == '"')
                            inString = false;
                        continue;
                    }

                    if (current == '"')
                        inString = true;
                    else if (current == '{')
                        depth++;
                    else if (current == '}' && --depth == 0)
                        return response.Substring(start, index - start + 1);
                }
            }

            throw new JsonException("LM Studio response did not contain a complete JSON object.");
        }
    }
}

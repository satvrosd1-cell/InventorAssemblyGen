using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace InventorAssemblyGen.Core.Models
{
    public static class DesignPlanSerializer
    {
        private static readonly JsonSerializerOptions ReadOptions = new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            AllowOutOfOrderMetadataProperties = true,
            Converters =
            {
                new JsonStringEnumConverter(),
                new TolerantInventorCommandConverter(),
                new TolerantDoubleConverter(),
                new TolerantNullableDoubleConverter()
            }
        };

        private static readonly JsonSerializerOptions WriteOptions = new JsonSerializerOptions(ReadOptions)
        {
            WriteIndented = true
        };

        public static MachineDesignPlan Parse(string json)
        {
            MachineDesignPlan plan = JsonSerializer.Deserialize<MachineDesignPlan>(json, ReadOptions);
            return plan ?? throw new JsonException("The design plan JSON is empty.");
        }

        public static string Serialize(MachineDesignPlan plan)
        {
            return JsonSerializer.Serialize(plan, WriteOptions);
        }
    }

    /// <summary>
    /// Deserializes and serializes <see cref="InventorCommand"/> polymorphic steps cleanly.
    /// </summary>
    public sealed class TolerantInventorCommandConverter : JsonConverter<InventorCommand>
    {
        public override InventorCommand Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            using JsonDocument doc = JsonDocument.ParseValue(ref reader);
            JsonElement root = doc.RootElement;

            string kind = null;
            if (root.TryGetProperty("Kind", out JsonElement kindEl) ||
                root.TryGetProperty("kind", out kindEl))
            {
                kind = kindEl.GetString();
            }

            string rawJson = root.GetRawText();
            JsonSerializerOptions innerOptions = BuildInnerOptions(options);

            switch (kind)
            {
                case "Feature":
                    return JsonSerializer.Deserialize<FeatureInventorCommand>(rawJson, innerOptions);
                case "Placement":
                    return JsonSerializer.Deserialize<PlacementInventorCommand>(rawJson, innerOptions);
                case "Constraint":
                    return JsonSerializer.Deserialize<ConstraintInventorCommand>(rawJson, innerOptions);
                case "Parameter":
                    return JsonSerializer.Deserialize<ParameterInventorCommand>(rawJson, innerOptions);
                default:
                    return JsonSerializer.Deserialize<GenericInventorCommand>(rawJson, innerOptions);
            }
        }

        public override void Write(Utf8JsonWriter writer, InventorCommand value, JsonSerializerOptions options)
        {
            writer.WriteStartObject();
            JsonSerializerOptions innerOptions = BuildInnerOptions(options);

            // Write common properties
            writer.WriteString("Id", value.Id);
            writer.WriteString("OperationId", value.OperationId);

            writer.WritePropertyName("DependsOn");
            JsonSerializer.Serialize(writer, value.DependsOn, innerOptions);

            if (value is FeatureInventorCommand f)
            {
                writer.WriteString("Kind", "Feature");
                writer.WriteString("PartId", f.PartId);
                writer.WritePropertyName("Feature");
                JsonSerializer.Serialize(writer, f.Feature, innerOptions);
            }
            else if (value is PlacementInventorCommand p)
            {
                writer.WriteString("Kind", "Placement");
                writer.WriteString("AssemblyId", p.AssemblyId);
                writer.WriteString("OccurrenceId", p.OccurrenceId);
                writer.WriteString("PartId", p.PartId);
                writer.WritePropertyName("Translation");
                JsonSerializer.Serialize(writer, p.Translation, innerOptions);
            }
            else if (value is ConstraintInventorCommand c)
            {
                writer.WriteString("Kind", "Constraint");
                writer.WriteString("AssemblyId", c.AssemblyId);
                writer.WriteString("Occurrence1", c.Occurrence1);
                writer.WriteString("Occurrence2", c.Occurrence2);
                writer.WriteString("Reference1", c.Reference1);
                writer.WriteString("Reference2", c.Reference2);
                writer.WriteNumber("Distance", c.Distance);
                writer.WriteNumber("Offset", c.Offset);
            }
            else if (value is ParameterInventorCommand par)
            {
                writer.WriteString("Kind", "Parameter");
                writer.WriteString("PartId", par.PartId);
                writer.WriteString("Name", par.Name);
                writer.WriteString("Expression", par.Expression);
            }
            else if (value is GenericInventorCommand g)
            {
                writer.WriteString("Kind", "Operation");
                if (g.Args != null)
                {
                    foreach (var kvp in g.Args)
                    {
                        writer.WritePropertyName(kvp.Key);
                        kvp.Value.WriteTo(writer);
                    }
                }
            }
            else
            {
                writer.WriteString("Kind", "Operation");
            }

            writer.WriteEndObject();
        }

        private static JsonSerializerOptions BuildInnerOptions(JsonSerializerOptions outer)
        {
            var inner = new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = outer.PropertyNameCaseInsensitive,
                AllowOutOfOrderMetadataProperties = outer.AllowOutOfOrderMetadataProperties,
            };
            foreach (JsonConverter c in outer.Converters)
            {
                if (c is TolerantInventorCommandConverter)
                    continue;
                inner.Converters.Add(c);
            }
            return inner;
        }
    }
}

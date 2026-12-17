using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace InventorAssemblyGen.Core.Models
{
    /// <summary>
    /// Reads a part's Parameters (name to Inventor expression). Local models often write a count as a bare number
    /// ("Ring_Groove_Count": 2), which used to reject the whole plan; a bare number is a unitless value ("2 ul") and
    /// true/false is kept as text. Objects and arrays are still an error.
    /// </summary>
    public sealed class ParameterMapConverter : JsonConverter<Dictionary<string, string>>
    {
        public override Dictionary<string, string> Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType == JsonTokenType.Null)
                return new Dictionary<string, string>();
            if (reader.TokenType != JsonTokenType.StartObject)
                throw new JsonException("Parameters must be an object of name/expression pairs.");

            var parameters = new Dictionary<string, string>();
            while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
            {
                string name = reader.GetString();
                reader.Read();
                parameters[name] = reader.TokenType switch
                {
                    JsonTokenType.String => reader.GetString(),
                    JsonTokenType.Number => reader.GetDouble().ToString(CultureInfo.InvariantCulture) + " ul",
                    JsonTokenType.True => "true",
                    JsonTokenType.False => "false",
                    JsonTokenType.Null => string.Empty,
                    _ => throw new JsonException($"Parameter '{name}' must be a text expression such as \"10 mm\" or a number.")
                };
            }

            return parameters;
        }

        public override void Write(Utf8JsonWriter writer, Dictionary<string, string> value, JsonSerializerOptions options)
        {
            writer.WriteStartObject();
            foreach (KeyValuePair<string, string> parameter in value)
                writer.WriteString(parameter.Key, parameter.Value);
            writer.WriteEndObject();
        }
    }
}

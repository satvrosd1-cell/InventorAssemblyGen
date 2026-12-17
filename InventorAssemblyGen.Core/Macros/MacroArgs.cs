using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using InventorAssemblyGen.Core.Mcp;

namespace InventorAssemblyGen.Core.Macros
{
    /// <summary>Macro parameter-definition checks and run-argument normalisation (spec 5.1 save rules, 5.2). Culture-invariant.</summary>
    public static class MacroArgs
    {
        private static readonly Regex ParamNameRegex = new Regex(@"^[A-Za-z_][A-Za-z0-9_]{0,31}\z", RegexOptions.CultureInvariant);

        /// <summary>Returns null when the definitions are valid, otherwise an error message.</summary>
        public static string ValidateParameters(IReadOnlyList<MacroParameter> parameters)
        {
            if (parameters == null) return null;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (MacroParameter p in parameters)
            {
                if (p == null) return "Parameter list contains a null entry.";
                if (p.Name == null || !ParamNameRegex.IsMatch(p.Name))
                    return $"Invalid parameter name '{p.Name}'. Use letters, digits and '_' (max 32 chars, not starting with a digit).";
                if (!seen.Add(p.Name)) return $"Duplicate parameter name '{p.Name}'.";
                if (!IsKnownType(p.Type))
                    return $"Parameter '{p.Name}' has invalid type '{p.Type}'. Use string, number, integer or boolean.";
                if (p.Default != null)
                {
                    string error = TryNormalizeString(p.Type, p.Default, out _);
                    if (error != null) return $"Default of parameter '{p.Name}' is invalid: {error}";
                }
            }
            return null;
        }

        /// <summary>
        /// Validates <paramref name="args"/> against the parameters, applies defaults and returns every value as a normalised string.
        /// Throws <see cref="MacroStoreException"/> (invalid_args) listing all problems at once.
        /// </summary>
        public static Dictionary<string, string> Normalize(IReadOnlyList<MacroParameter> parameters, JsonElement args)
        {
            parameters ??= new List<MacroParameter>();
            if (args.ValueKind != JsonValueKind.Undefined && args.ValueKind != JsonValueKind.Null && args.ValueKind != JsonValueKind.Object)
                throw new MacroStoreException(PipeErrorCodes.InvalidArgs, "args must be a JSON object.");

            var supplied = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
            var unknown = new List<string>();
            if (args.ValueKind == JsonValueKind.Object)
            {
                foreach (JsonProperty prop in args.EnumerateObject())
                {
                    if (parameters.Any(p => p.Name == prop.Name)) supplied[prop.Name] = prop.Value;
                    else if (!unknown.Contains(prop.Name)) unknown.Add(prop.Name);
                }
            }

            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            var missing = new List<string>();
            var invalid = new List<string>();
            foreach (MacroParameter p in parameters)
            {
                string error;
                string value;
                if (supplied.TryGetValue(p.Name, out JsonElement element))
                {
                    error = TryNormalizeJson(p.Type, element, out value);
                }
                else if (p.Default != null)
                {
                    error = TryNormalizeString(p.Type, p.Default, out value);
                    if (error != null) error = "default " + error;
                }
                else
                {
                    missing.Add(p.Name);
                    continue;
                }
                if (error != null) invalid.Add($"{p.Name}: {error}");
                else result[p.Name] = value;
            }

            var parts = new List<string>();
            if (unknown.Count > 0) parts.Add("Unknown args: " + string.Join(", ", unknown) + ".");
            if (missing.Count > 0) parts.Add("Missing args: " + string.Join(", ", missing) + ".");
            if (invalid.Count > 0) parts.Add("Invalid args: " + string.Join("; ", invalid) + ".");
            if (parts.Count > 0)
                throw new MacroStoreException(PipeErrorCodes.InvalidArgs, string.Join(" ", parts));
            return result;
        }

        private static bool IsKnownType(string type) =>
            type == "string" || type == "number" || type == "integer" || type == "boolean";

        private static string TryNormalizeJson(string type, JsonElement e, out string value)
        {
            value = null;
            switch (type)
            {
                case "string":
                    if (e.ValueKind != JsonValueKind.String) return "expected a JSON string";
                    value = e.GetString();
                    return null;
                case "number":
                    if (e.ValueKind == JsonValueKind.Number)
                    {
                        if (!e.TryGetDouble(out double d) || !double.IsFinite(d)) return "expected a finite number";
                        value = FormatDouble(d);
                        return null;
                    }
                    if (e.ValueKind == JsonValueKind.String) return TryNormalizeString(type, e.GetString(), out value);
                    return "expected a number";
                case "integer":
                    if (e.ValueKind == JsonValueKind.Number)
                    {
                        if (!e.TryGetInt64(out long l)) return "expected an integer";
                        value = l.ToString(CultureInfo.InvariantCulture);
                        return null;
                    }
                    if (e.ValueKind == JsonValueKind.String) return TryNormalizeString(type, e.GetString(), out value);
                    return "expected an integer";
                case "boolean":
                    if (e.ValueKind == JsonValueKind.True) { value = "true"; return null; }
                    if (e.ValueKind == JsonValueKind.False) { value = "false"; return null; }
                    if (e.ValueKind == JsonValueKind.String) return TryNormalizeString(type, e.GetString(), out value);
                    return "expected true or false";
                default:
                    return $"unknown type '{type}'";
            }
        }

        private static string TryNormalizeString(string type, string s, out string value)
        {
            value = null;
            switch (type)
            {
                case "string":
                    value = s ?? string.Empty;
                    return null;
                case "number":
                    if (s == null || !double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double d) || !double.IsFinite(d))
                        return $"'{s}' is not a finite number (use '.' as decimal separator)";
                    value = FormatDouble(d);
                    return null;
                case "integer":
                    if (s == null || !long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out long l))
                        return $"'{s}' is not an integer";
                    value = l.ToString(CultureInfo.InvariantCulture);
                    return null;
                case "boolean":
                    if (s == "true" || s == "false") { value = s; return null; }
                    return $"'{s}' is not 'true' or 'false'";
                default:
                    return $"unknown type '{type}'";
            }
        }

        private static string FormatDouble(double d) => d.ToString("R", CultureInfo.InvariantCulture);
    }
}

// Engineering calculators served by the connector itself (inventor_calculate; no Inventor needed). They stand in
// for the Design Accelerator calculators and Tolerance Analysis, which have no public API: ISO 286 limits and fits,
// press fit (Lame), cone joint, clamping hubs, brakes, tolerance stack-up, beams, columns and plates.
// Units: mm, N, MPa (N/mm^2), N*m for torque, um for fit deviations. Every result lists its formulas and warnings.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace InventorAssemblyGen.Core.Calc
{
    public sealed class CalcException : Exception
    {
        public CalcException(string message) : base(message) { }
    }

    public static partial class EngineeringCalc
    {
        public static readonly string[] Calculators =
        {
            "iso286_fit", "press_fit", "cone_joint", "hub", "brake", "tolerance_stack", "beam", "column", "plate"
        };

        /// <summary>Runs one calculator; throws <see cref="CalcException"/> for bad inputs.</summary>
        public static JsonObject Run(string calculator, JsonElement inputs)
        {
            if (inputs.ValueKind != JsonValueKind.Object)
                throw new CalcException("'inputs' must be an object.");
            var c = new Ctx(inputs);
            JsonObject result = calculator switch
            {
                "iso286_fit" => Iso286Fit(c),
                "press_fit" => PressFit(c),
                "cone_joint" => ConeJoint(c),
                "hub" => Hub(c),
                "brake" => Brake(c),
                "tolerance_stack" => ToleranceStack(c),
                "beam" => Beam(c),
                "column" => Column(c),
                "plate" => Plate(c),
                _ => throw new CalcException("Unknown calculator '" + calculator + "'. Use one of: " + string.Join(", ", Calculators) + ".")
            };
            var unknown = c.Unused();
            if (unknown.Count > 0)
                c.Warnings.Add("Ignored inputs: " + string.Join(", ", unknown) + ".");
            var output = new JsonObject { ["calculator"] = calculator };
            foreach (var kv in result.ToList())
            {
                result.Remove(kv.Key);
                output[kv.Key] = kv.Value;
            }
            output["formulas"] = new JsonArray(c.Formulas.Select(f => (JsonNode)f).ToArray());
            output["warnings"] = new JsonArray(c.Warnings.Select(w => (JsonNode)w).ToArray());
            return output;
        }

        /// <summary>Input reader that remembers which keys were used, plus the formula and warning lists.</summary>
        private sealed class Ctx
        {
            private readonly JsonElement _in;
            private readonly HashSet<string> _used = new HashSet<string>(StringComparer.Ordinal);
            public readonly List<string> Formulas = new List<string>();
            public readonly List<string> Warnings = new List<string>();

            public Ctx(JsonElement inputs) { _in = inputs; }

            public bool Has(string key) => _in.TryGetProperty(key, out JsonElement v) && v.ValueKind != JsonValueKind.Null;

            public double Num(string key, double? def = null, double min = double.NegativeInfinity, double max = double.PositiveInfinity)
            {
                _used.Add(key);
                if (!_in.TryGetProperty(key, out JsonElement v) || v.ValueKind == JsonValueKind.Null)
                {
                    if (def.HasValue) return def.Value;
                    throw new CalcException("'" + key + "' is required.");
                }
                if (v.ValueKind != JsonValueKind.Number)
                    throw new CalcException("'" + key + "' must be a number.");
                double d = v.GetDouble();
                if (double.IsNaN(d) || d < min || d > max)
                    throw new CalcException("'" + key + "' must be " + R(min) + " to " + R(max) + " (got " + R(d) + ").");
                return d;
            }

            public string Str(string key, string def = null)
            {
                _used.Add(key);
                if (!_in.TryGetProperty(key, out JsonElement v) || v.ValueKind == JsonValueKind.Null)
                {
                    if (def != null) return def;
                    throw new CalcException("'" + key + "' is required.");
                }
                if (v.ValueKind != JsonValueKind.String)
                    throw new CalcException("'" + key + "' must be a string.");
                return v.GetString();
            }

            public JsonElement Arr(string key)
            {
                _used.Add(key);
                if (!_in.TryGetProperty(key, out JsonElement v) || v.ValueKind != JsonValueKind.Array)
                    throw new CalcException("'" + key + "' must be an array.");
                return v;
            }

            public List<string> Unused() =>
                _in.EnumerateObject().Select(p => p.Name).Where(n => !_used.Contains(n)).ToList();
        }

        private static double R(double v) => Math.Round(v, 4);
    }
}

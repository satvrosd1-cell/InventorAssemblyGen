using System;
using System.Collections.Generic;
using System.Text.Json;
using InventorAssemblyGen.Core.Models;

namespace InventorAssemblyGen.Core.LLM
{
    /// <summary>
    /// Parses natural language assembly descriptions into structured AssemblyPlans.
    /// Uses pattern matching and heuristics to interpret user intent.
    /// For production use, this can be extended with an LLM API call.
    /// </summary>
    public class AssemblyPlanParser
    {
        private readonly TraceWriter _trace;

        public AssemblyPlanParser(TraceWriter trace = null)
        {
            _trace = trace;
        }

        /// <summary>
        /// Parses a natural language description into an AssemblyPlan.
        /// </summary>
        public AssemblyPlan Parse(string description, string outputDirectory = null)
        {
            WriteTrace($"Parsing assembly description: {description}");

            var plan = new AssemblyPlan
            {
                Name = SanitizeName(description),
                DisplayName = description,
                OutputDirectory = outputDirectory ?? System.IO.Directory.GetCurrentDirectory()
            };

            // Parse the description to extract parts, subassemblies, and constraints
            ParseParts(plan, description);
            ParseSubAssemblies(plan, description);
            ParseConstraints(plan, description);
            BuildTopAssembly(plan);

            WriteTrace($"Parsed assembly plan: {plan.Parts.Count} parts, {plan.SubAssemblies.Count} subassemblies");
            return plan;
        }

        /// <summary>
        /// Parses a structured JSON description into an AssemblyPlan.
        /// </summary>
        public AssemblyPlan ParseJson(string json, string outputDirectory = null)
        {
            WriteTrace("Parsing JSON assembly description");

            var options = new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true,
                Converters =
                {
                    new System.Text.Json.Serialization.JsonStringEnumConverter(),
                    new TolerantDoubleConverter(),
                    new TolerantNullableDoubleConverter()
                }
            };

            var plan = JsonSerializer.Deserialize<AssemblyPlan>(json, options);

            if (plan == null)
            {
                throw new ArgumentException("Failed to parse JSON assembly description");
            }

            plan.OutputDirectory = outputDirectory ?? plan.OutputDirectory ?? System.IO.Directory.GetCurrentDirectory();

            // Ensure all parts have file paths
            foreach (var part in plan.Parts)
            {
                if (string.IsNullOrEmpty(part.FilePath))
                {
                    part.FilePath = System.IO.Path.Combine(
                        plan.OutputDirectory,
                        SanitizeFilename(part.Name) + ".ipt");
                }
            }

            // Ensure all subassemblies have file paths
            foreach (var subAsm in plan.SubAssemblies)
            {
                if (string.IsNullOrEmpty(subAsm.FilePath))
                {
                    subAsm.FilePath = System.IO.Path.Combine(
                        plan.OutputDirectory,
                        SanitizeFilename(subAsm.Name) + ".iam");
                }
            }

            // Set top assembly path
            if (plan.TopAssembly != null)
            {
                if (string.IsNullOrEmpty(plan.TopAssembly.FilePath))
                {
                    plan.TopAssembly.FilePath = System.IO.Path.Combine(
                        plan.OutputDirectory,
                        SanitizeFilename(plan.Name) + ".iam");
                }
            }

            return plan;
        }

        private void ParseParts(AssemblyPlan plan, string description)
        {
            // Detect common part patterns in the description
            string lowerDesc = description.ToLower();

            // Detect box parts: "box", "plate", "block", "bracket"
            string[] boxKeywords = { "box", "plate", "block", "bracket", "base", "mount", "mounting" };
            foreach (var kw in boxKeywords)
            {
                if (lowerDesc.Contains(kw))
                {
                    var part = new PartDefinition
                    {
                        Name = SanitizeName(kw),
                        DisplayName = System.IO.Path.GetFileNameWithoutExtension(kw),
                        Type = PartType.Box,
                        FilePath = System.IO.Path.Combine(plan.OutputDirectory, SanitizeFilename(kw) + ".ipt")
                    };

                    // Try to extract dimensions from description
                    ExtractDimensions(part.Dimensions, description);
                    plan.Parts.Add(part);
                }
            }

            // Detect cylinder parts: "cylinder", "rod", "shaft", "pin", "bolt", "hole", "tube"
            string[] cylinderKeywords = { "cylinder", "rod", "shaft", "pin", "bolt", "tube", "pipe", "axle" };
            foreach (var kw in cylinderKeywords)
            {
                if (lowerDesc.Contains(kw))
                {
                    var part = new PartDefinition
                    {
                        Name = SanitizeName(kw),
                        DisplayName = System.IO.Path.GetFileNameWithoutExtension(kw),
                        Type = PartType.Cylinder,
                        FilePath = System.IO.Path.Combine(plan.OutputDirectory, SanitizeFilename(kw) + ".ipt")
                    };

                    // Try to extract dimensions
                    ExtractCylinderDimensions(part.Dimensions, description);
                    plan.Parts.Add(part);
                }
            }

            // If no parts detected, create a default part
            if (plan.Parts.Count == 0)
            {
                var defaultPart = new PartDefinition
                {
                    Name = "Part",
                    DisplayName = "Part",
                    Type = PartType.Box,
                    FilePath = System.IO.Path.Combine(plan.OutputDirectory, "Part.ipt"),
                    Dimensions = new PartDimensions { Width = 100, Depth = 100, Height = 50 }
                };
                plan.Parts.Add(defaultPart);
            }
        }

        private void ParseSubAssemblies(AssemblyPlan plan, string description)
        {
            string lowerDesc = description.ToLower();

            // Detect subassembly patterns: "with", "containing", "consisting of", "group", "module", "unit"
            string[] subAsmKeywords = { "subassembly", "module", "unit", "group", "assembly", "mechanism" };
            foreach (var kw in subAsmKeywords)
            {
                if (lowerDesc.Contains(kw))
                {
                    var subAsm = new SubAssemblyDefinition
                    {
                        Name = SanitizeName(kw),
                        DisplayName = System.IO.Path.GetFileNameWithoutExtension(kw),
                        FilePath = System.IO.Path.Combine(plan.OutputDirectory, SanitizeFilename(kw) + ".iam"),
                        PartNames = new List<string>()
                    };

                    // Add all detected parts to this subassembly
                    foreach (var part in plan.Parts)
                    {
                        subAsm.PartNames.Add(part.Name);
                    }

                    plan.SubAssemblies.Add(subAsm);
                }
            }
        }

        private void ParseConstraints(AssemblyPlan plan, string description)
        {
            string lowerDesc = description.ToLower();

            // Detect mate constraints: "mate", "touching", "flush", "aligned"
            if (lowerDesc.Contains("mate"))
            {
                plan.TopAssembly.Constraints.Add(new ConstraintDefinition
                {
                    Type = ConstraintType.Mate,
                    Distance = 0.0
                });
            }

            // Detect align constraints: "align", "aligned", "parallel"
            if (lowerDesc.Contains("align") || lowerDesc.Contains("parallel"))
            {
                plan.TopAssembly.Constraints.Add(new ConstraintDefinition
                {
                    Type = ConstraintType.Align,
                    Distance = 0.0
                });
            }

            // Detect insert/flush constraints: "insert", "flush", "center"
            if (lowerDesc.Contains("insert") || lowerDesc.Contains("flush") || lowerDesc.Contains("center"))
            {
                plan.TopAssembly.Constraints.Add(new ConstraintDefinition
                {
                    Type = ConstraintType.Insert
                });
            }
        }

        private void BuildTopAssembly(AssemblyPlan plan)
        {
            plan.TopAssembly.Name = SanitizeName(plan.Name);
            plan.TopAssembly.DisplayName = plan.DisplayName;
            plan.TopAssembly.FilePath = System.IO.Path.Combine(plan.OutputDirectory, SanitizeFilename(plan.Name) + ".iam");

            // Add parts directly to top assembly
            foreach (var part in plan.Parts)
            {
                plan.TopAssembly.PartNames.Add(part.Name);
            }

            // Add subassemblies to top assembly
            foreach (var subAsm in plan.SubAssemblies)
            {
                plan.TopAssembly.SubAssemblyNames.Add(subAsm.Name);
            }
        }

        private void ExtractDimensions(PartDimensions dims, string description)
        {
            // Try to extract numbers that look like dimensions
            var numbers = ExtractNumbers(description);
            if (numbers.Count >= 3)
            {
                dims.Width = numbers[0];
                dims.Depth = numbers[1];
                dims.Height = numbers[2];
            }
        }

        private void ExtractCylinderDimensions(PartDimensions dims, string description)
        {
            var numbers = ExtractNumbers(description);
            if (numbers.Count >= 2)
            {
                dims.Radius = numbers[0];
                dims.Length = numbers[1];
            }
        }

        private List<double> ExtractNumbers(string text)
        {
            var numbers = new List<double>();
            var current = "";
            bool inNumber = false;

            foreach (char c in text)
            {
                if (char.IsDigit(c) || c == '.' || c == ',')
                {
                    current += c;
                    inNumber = true;
                }
                else
                {
                    if (inNumber && !string.IsNullOrEmpty(current))
                    {
                        if (double.TryParse(current.Replace(',', '.'), out double num))
                        {
                            numbers.Add(num);
                        }
                    }
                    current = "";
                    inNumber = false;
                }
            }

            if (inNumber && !string.IsNullOrEmpty(current))
            {
                if (double.TryParse(current.Replace(',', '.'), out double num))
                {
                    numbers.Add(num);
                }
            }

            return numbers;
        }

        private static string SanitizeName(string name)
        {
            if (string.IsNullOrEmpty(name))
                return "Part";

            return System.IO.Path.GetFileNameWithoutExtension(name).Replace(" ", "_");
        }

        private static string SanitizeFilename(string name)
        {
            char[] invalidChars = System.IO.Path.GetInvalidFileNameChars();
            foreach (char c in invalidChars)
            {
                name = name.Replace(c, '_');
            }
            return name.Replace(" ", "_");
        }

        private void WriteTrace(string message)
        {
            _trace?.Write(message);
        }
    }
}

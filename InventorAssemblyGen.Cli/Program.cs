using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using InventorAssemblyGen.Core;
using InventorAssemblyGen.Core.LLM;
using InventorAssemblyGen.Core.Models;

namespace InventorAssemblyGen.Cli
{
    class Program
    {
        [System.STAThread]
        static void Main(string[] args)
        {
            MainAsync(args).Wait();
        }

        static async Task MainAsync(string[] args)
        {
            // stdout carries only protocol messages in MCP mode, so skip the banner.
            if (args.Length > 0 && string.Equals(args[0], "mcp-server", StringComparison.OrdinalIgnoreCase))
            {
                RunMcpServer();
                return;
            }

            Console.WriteLine("========================================");
            Console.WriteLine("  Inventor Assembly Generator");
            Console.WriteLine("  Based on VSIX Inventor Automation API Template");
            Console.WriteLine("========================================");
            Console.WriteLine();

            if (args.Length == 0)
            {
                PrintUsage();
                return;
            }

            string command = args[0].ToLower();

            switch (command)
            {
                case "generate":
                    await RunGenerate(args);
                    break;

                case "generate-json":
                    await RunGenerateJson(args);
                    break;

                case "demo":
                    await RunDemo(args);
                    break;

                case "help":
                case "--help":
                case "-h":
                    PrintUsage();
                    break;

                default:
                    Console.WriteLine($"Unknown command: {command}");
                    PrintUsage();
                    break;
            }
        }

        static async Task RunGenerate(string[] args)
        {
            if (args.Length < 2)
            {
                Console.WriteLine("Usage: InventorAssemblyGen.Cli generate \"<description>\" [--output <directory>]");
                return;
            }

            string description = args[1];
            string outputDir = null;

            // Parse optional --output flag
            for (int i = 2; i < args.Length; i++)
            {
                if (args[i] == "--output" && i + 1 < args.Length)
                {
                    outputDir = args[i + 1];
                }
            }

            Console.WriteLine($"Generating assembly from description: \"{description}\"");
            if (!string.IsNullOrEmpty(outputDir))
            {
                Console.WriteLine($"Output directory: {outputDir}");
            }
            Console.WriteLine();

            try
            {
                using var generator = new AssemblyGenerator();

                // Show trace output
                var traceWriter = new TraceWriter();
                traceWriter.OnWrite += msg => Console.WriteLine($"  [TRACE] {msg}");

                AssemblyPlan plan = generator.GenerateFromDescription(description, outputDir);

                Console.WriteLine();
                Console.WriteLine("=== Assembly Plan ===");
                Console.WriteLine($"  Name: {plan.Name}");
                Console.WriteLine($"  Parts: {plan.Parts.Count}");
                Console.WriteLine($"  Subassemblies: {plan.SubAssemblies.Count}");
                Console.WriteLine($"  Top assembly: {plan.TopAssembly.FilePath}");
                Console.WriteLine();

                foreach (var part in plan.Parts)
                {
                    Console.WriteLine($"  Part: {part.Name} ({part.Type}) -> {part.FilePath}");
                }

                foreach (var subAsm in plan.SubAssemblies)
                {
                    Console.WriteLine($"  SubAssembly: {subAsm.Name} -> {subAsm.FilePath}");
                    foreach (var partName in subAsm.PartNames)
                    {
                        Console.WriteLine($"    - Part: {partName}");
                    }
                }

                Console.WriteLine();
                Console.WriteLine("Generation complete! Open the assembly in Inventor.");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"ERROR: {ex.Message}");
                Console.WriteLine($"Details: {ex.StackTrace}");
                Environment.ExitCode = 1;
            }
        }

        static async Task RunGenerateJson(string[] args)
        {
            if (args.Length < 2)
            {
                Console.WriteLine("Usage: InventorAssemblyGen.Cli generate-json <json-file> [--output <directory>]");
                return;
            }

            string jsonFile = args[1];
            string outputDir = null;

            for (int i = 2; i < args.Length; i++)
            {
                if (args[i] == "--output" && i + 1 < args.Length)
                {
                    outputDir = args[i + 1];
                }
            }

            if (!File.Exists(jsonFile))
            {
                Console.WriteLine($"JSON file not found: {jsonFile}");
                return;
            }

            string json = File.ReadAllText(jsonFile);

            Console.WriteLine($"Generating assembly from JSON file: {jsonFile}");
            Console.WriteLine();

            try
            {
                using var generator = new AssemblyGenerator();
                AssemblyPlan plan = generator.GenerateFromJson(json, outputDir);

                Console.WriteLine();
                Console.WriteLine("=== Assembly Plan ===");
                Console.WriteLine($"  Name: {plan.Name}");
                Console.WriteLine($"  Parts: {plan.Parts.Count}");
                Console.WriteLine($"  Subassemblies: {plan.SubAssemblies.Count}");
                Console.WriteLine($"  Top assembly: {plan.TopAssembly.FilePath}");
                Console.WriteLine();
                Console.WriteLine("Generation complete!");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"ERROR: {ex.Message}");
                Environment.ExitCode = 1;
            }
        }

        static async Task RunDemo(string[] args)
        {
            Console.WriteLine("Running demo: Creating a simple bracket assembly...");
            Console.WriteLine();

            string outputDir = Path.Combine(Path.GetTempPath(), "InventorAssemblyGen_Demo");
            Directory.CreateDirectory(outputDir);

            // Demo JSON describing a bracket assembly
            string demoJson = System.Text.Json.JsonSerializer.Serialize(new
            {
                Name = "BracketAssembly",
                DisplayName = "Bracket Assembly",
                OutputDirectory = outputDir,
                Parts = new object[]
                {
                    new
                    {
                        Name = "BasePlate",
                        DisplayName = "Base Plate",
                        Type = "Box",
                        FilePath = Path.Combine(outputDir, "BasePlate.ipt"),
                        Dimensions = new { Width = 200, Depth = 100, Height = 10 }
                    },
                    new
                    {
                        Name = "VerticalSupport",
                        DisplayName = "Vertical Support",
                        Type = "Box",
                        FilePath = Path.Combine(outputDir, "VerticalSupport.ipt"),
                        Dimensions = new { Width = 50, Depth = 100, Height = 150 }
                    },
                    new
                    {
                        Name = "MountingBolt",
                        DisplayName = "Mounting Bolt",
                        Type = "Cylinder",
                        FilePath = Path.Combine(outputDir, "MountingBolt.ipt"),
                        Dimensions = new { Radius = 5, Length = 30 }
                    }
                },
                SubAssemblies = new object[0],
                TopAssembly = new
                {
                    Name = "BracketAssembly",
                    FilePath = Path.Combine(outputDir, "BracketAssembly.iam")
                }
            }, new System.Text.Json.JsonSerializerOptions
            {
                WriteIndented = true,
                DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
            });

            try
            {
                using var generator = new AssemblyGenerator();

                // Show trace output
                var traceWriter = new TraceWriter();
                traceWriter.OnWrite += msg => Console.WriteLine($"  [TRACE] {msg}");

                AssemblyPlan plan = generator.GenerateFromJson(demoJson);

                Console.WriteLine();
                Console.WriteLine("=== Demo Assembly Plan ===");
                Console.WriteLine($"  Name: {plan.Name}");
                Console.WriteLine($"  Parts: {plan.Parts.Count}");
                foreach (var part in plan.Parts)
                {
                    Console.WriteLine($"    - {part.Name} ({part.Type}): {part.Dimensions.Width}x{part.Dimensions.Depth}x{part.Dimensions.Height}");
                }
                Console.WriteLine($"  Output: {plan.TopAssembly.FilePath}");
                Console.WriteLine();
                Console.WriteLine("Demo complete! Check the output directory.");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"ERROR: {ex.Message}");
                Console.WriteLine($"Details: {ex.StackTrace}");
            }
        }

        static void RunMcpServer()
        {
            var utf8 = new System.Text.UTF8Encoding(false);
            using var input = new StreamReader(Console.OpenStandardInput(), utf8);
            using var output = new StreamWriter(Console.OpenStandardOutput(), utf8) { AutoFlush = true };
            using var server = new McpServer(new InventorAssemblyGen.Core.Mcp.AddInPipeClient());
            server.Run(input, output, CancellationToken.None);
        }

        static void PrintUsage()
        {
            Console.WriteLine();
            Console.WriteLine("Inventor Assembly Generator");
            Console.WriteLine("Based on VSIX Inventor Automation API Template");
            Console.WriteLine();
            Console.WriteLine("Usage:");
            Console.WriteLine("  InventorAssemblyGen.Cli generate \"<description>\" [--output <dir>]");
            Console.WriteLine("      Generate an assembly from a natural language description.");
            Console.WriteLine();
            Console.WriteLine("  InventorAssemblyGen.Cli generate-json <file.json> [--output <dir>]");
            Console.WriteLine("      Generate an assembly from a JSON description file.");
            Console.WriteLine();
            Console.WriteLine("  InventorAssemblyGen.Cli demo");
            Console.WriteLine("      Run a demo: creates a simple bracket assembly.");
            Console.WriteLine();
            Console.WriteLine("  InventorAssemblyGen.Cli mcp-server");
            Console.WriteLine("      Run MCP server over stdio (forwards to the Inventor add-in).");
            Console.WriteLine();
            Console.WriteLine("  InventorAssemblyGen.Cli help");
            Console.WriteLine("      Show this help message.");
            Console.WriteLine();
            Console.WriteLine("Examples:");
            Console.WriteLine("  InventorAssemblyGen.Cli generate \"a bracket with a base plate and mounting bolt\"");
            Console.WriteLine("  InventorAssemblyGen.Cli generate-json assembly.json --output C:\\output");
            Console.WriteLine("  InventorAssemblyGen.Cli demo");
            Console.WriteLine();
        }
    }
}

using System;
using System.Diagnostics;
using System.IO;
using Inventor;
using InventorAssemblyGen.Core.Builders;
using InventorAssemblyGen.Core.LLM;
using InventorAssemblyGen.Core.Models;
using InventorAssemblyGen.Core.Services;

namespace InventorAssemblyGen.Core
{
    /// <summary>
    /// Main orchestrator that generates complete Inventor assemblies from descriptions.
    /// Uses the VSIX Inventor Automation API template pattern for connecting to Inventor.
    /// </summary>
    public class AssemblyGenerator : IDisposable
    {
        private readonly InventorConnector _connector;
        private readonly PartBuilder _partBuilder;
        private readonly AssemblyBuilder _assemblyBuilder;
        private readonly AssemblyPlanParser _parser;
        private readonly TraceWriter _trace;
        private bool _disposed;

        public AssemblyGenerator(TraceWriter trace = null)
        {
            _trace = trace ?? new TraceWriter();
            _connector = new InventorConnector();
            _partBuilder = new PartBuilder(_connector.Application, _trace);
            _assemblyBuilder = new AssemblyBuilder(_connector.Application, _trace);
            _parser = new AssemblyPlanParser(_trace);
        }

        public AssemblyGenerator(Application inventorApplication, TraceWriter trace = null)
        {
            if (inventorApplication == null)
                throw new ArgumentNullException(nameof(inventorApplication));

            _trace = trace ?? new TraceWriter();
            _connector = null;
            _partBuilder = new PartBuilder(inventorApplication, _trace);
            _assemblyBuilder = new AssemblyBuilder(inventorApplication, _trace);
            _parser = new AssemblyPlanParser(_trace);
        }

        /// <summary>
        /// Generates a complete assembly from a natural language description.
        /// </summary>
        public AssemblyPlan GenerateFromDescription(string description, string outputDirectory = null)
        {
            WriteTrace("=== AssemblyGenerator: Starting assembly generation ===");
            WriteTrace($"Description: {description}");
            WriteTrace($"Output directory: {outputDirectory ?? "current directory"}");

            // Parse the description into an assembly plan
            AssemblyPlan plan = _parser.Parse(description, outputDirectory);

            // Ensure output directory exists
            if (!string.IsNullOrEmpty(plan.OutputDirectory))
            {
                Directory.CreateDirectory(plan.OutputDirectory);
            }

            // Generate parts first
            GenerateParts(plan);

            // Generate subassemblies
            GenerateSubAssemblies(plan);

            // Generate top-level assembly
            GenerateTopAssembly(plan);

            WriteTrace("=== AssemblyGenerator: Generation complete ===");
            return plan;
        }

        /// <summary>
        /// Generates a complete assembly from a JSON description.
        /// </summary>
        public AssemblyPlan GenerateFromJson(string json, string outputDirectory = null)
        {
            WriteTrace("=== AssemblyGenerator: Starting assembly generation from JSON ===");

            AssemblyPlan plan = _parser.ParseJson(json, outputDirectory);

            if (!string.IsNullOrEmpty(plan.OutputDirectory))
            {
                Directory.CreateDirectory(plan.OutputDirectory);
            }

            GenerateParts(plan);
            GenerateSubAssemblies(plan);
            GenerateTopAssembly(plan);

            WriteTrace("=== AssemblyGenerator: Generation complete ===");
            return plan;
        }

        public AssemblyPlan GenerateFromPlan(AssemblyPlan plan, string outputDirectory)
        {
            WriteTrace("=== AssemblyGenerator: Starting assembly generation from validated plan ===");

            AssemblyPlan validatedPlan = AssemblyPlanValidator.Validate(plan, outputDirectory);
            Directory.CreateDirectory(validatedPlan.OutputDirectory);
            GenerateParts(validatedPlan);
            GenerateSubAssemblies(validatedPlan);
            GenerateTopAssembly(validatedPlan);

            WriteTrace("=== AssemblyGenerator: Generation complete ===");
            return validatedPlan;
        }

        public AssemblyPlan GenerateFromPlan(AssemblyPlan plan, string outputDirectory, GenerationReport report)
        {
            WriteTrace("=== AssemblyGenerator: Starting assembly generation from validated plan ===");

            try
            {
                AssemblyPlan validatedPlan = AssemblyPlanValidator.Validate(plan, outputDirectory);
                report?.AddCompleted("Plan", validatedPlan.Name ?? "assembly", "Plan validated.");
                Directory.CreateDirectory(validatedPlan.OutputDirectory);

                GenerateParts(validatedPlan, report);
                GenerateSubAssemblies(validatedPlan, report);
                GenerateTopAssembly(validatedPlan, report);

                report?.AddCompleted("Assembly", validatedPlan.Name ?? "assembly", "Generation completed.");
                WriteTrace("=== AssemblyGenerator: Generation complete ===");
                return validatedPlan;
            }
            catch (Exception ex)
            {
                report?.AddFailed("Assembly", plan?.Name ?? "assembly", ex.Message);
                throw;
            }
        }

        /// <summary>
        /// Generates all parts defined in the assembly plan.
        /// </summary>
        private void GenerateParts(AssemblyPlan plan)
        {
            GenerateParts(plan, null);
        }

        private void GenerateParts(AssemblyPlan plan, GenerationReport report)
        {
            WriteTrace($"--- Generating {plan.Parts.Count} parts ---");

            foreach (var partDef in plan.Parts)
            {
                WriteTrace($"Generating part: {partDef.DisplayName}");

                // Ensure the part's directory exists
                string partDir = System.IO.Path.GetDirectoryName(partDef.FilePath);
                if (!string.IsNullOrEmpty(partDir))
                {
                    Directory.CreateDirectory(partDir);
                }

                try
                {
                    // Create the part document
                    PartDocument partDoc = _partBuilder.CreatePart(partDef);

                    // Save and close the part
                    partDoc.Save();
                    partDoc.Close();

                    report?.AddCompleted("Part", partDef.Name ?? partDef.DisplayName, $"Saved: {partDef.FilePath}");
                    WriteTrace($"Part saved: {partDef.FilePath}");
                }
                catch (Exception ex)
                {
                    report?.AddFailed("Part", partDef.Name ?? partDef.DisplayName, ex.Message);
                    throw;
                }
            }
        }

        /// <summary>
        /// Generates all subassemblies defined in the assembly plan.
        /// </summary>
        private void GenerateSubAssemblies(AssemblyPlan plan)
        {
            GenerateSubAssemblies(plan, null);
        }

        private void GenerateSubAssemblies(AssemblyPlan plan, GenerationReport report)
        {
            WriteTrace($"--- Generating {plan.SubAssemblies.Count} subassemblies ---");

            foreach (var subAsmDef in plan.SubAssemblies)
            {
                WriteTrace($"Generating subassembly: {subAsmDef.DisplayName}");

                // Ensure the subassembly directory exists
                string subAsmDir = System.IO.Path.GetDirectoryName(subAsmDef.FilePath);
                if (!string.IsNullOrEmpty(subAsmDir))
                {
                    Directory.CreateDirectory(subAsmDir);
                }

                try
                {
                    // Create the subassembly document
                    AssemblyDocument subAsmDoc = _assemblyBuilder.CreateSubAssembly(subAsmDef);

                    // Place parts into the subassembly
                    bool isFirst = true;
                    foreach (var partName in subAsmDef.PartNames)
                    {
                        var partDef = plan.Parts.Find(p => p.Name == partName);
                        if (partDef != null)
                        {
                            _assemblyBuilder.PlacePart(subAsmDoc, partDef, isFirst);
                            isFirst = false;
                        }
                    }

                    // Apply constraints within the subassembly
                    foreach (var constraint in subAsmDef.Constraints)
                    {
                        if (!_assemblyBuilder.AddConstraint(subAsmDoc, constraint, out string constraintFailure))
                        {
                            report?.AddFailed("Constraint", constraint.Occurrence1 ?? "unnamed", constraintFailure);
                            WriteTrace($"  Constraint skipped: {constraintFailure}");
                        }
                    }

                    // Update and save
                    _assemblyBuilder.UpdateAssembly(subAsmDoc, subAsmDef.FilePath);
                    subAsmDoc.Close();

                    report?.AddCompleted("SubAssembly", subAsmDef.Name ?? subAsmDef.DisplayName, $"Saved: {subAsmDef.FilePath}");
                    WriteTrace($"Subassembly saved: {subAsmDef.FilePath}");
                }
                catch (Exception ex)
                {
                    report?.AddFailed("SubAssembly", subAsmDef.Name ?? subAsmDef.DisplayName, ex.Message);
                    throw;
                }
            }
        }

        /// <summary>
        /// Generates the top-level assembly.
        /// </summary>
        private void GenerateTopAssembly(AssemblyPlan plan)
        {
            GenerateTopAssembly(plan, null);
        }

        private void GenerateTopAssembly(AssemblyPlan plan, GenerationReport report)
        {
            WriteTrace("--- Generating top-level assembly ---");

            // Ensure the top assembly directory exists
            string topAsmDir = System.IO.Path.GetDirectoryName(plan.TopAssembly.FilePath);
            if (!string.IsNullOrEmpty(topAsmDir))
            {
                Directory.CreateDirectory(topAsmDir);
            }

            try
            {
                // Create the top-level assembly document
                AssemblyDocument topAsmDoc = _assemblyBuilder.CreateAssembly(plan.TopAssembly);

                // Place parts into the top assembly
                bool isFirst = true;
                foreach (var partName in plan.TopAssembly.PartNames)
                {
                    var partDef = plan.Parts.Find(p => p.Name == partName);
                    if (partDef != null)
                    {
                        _assemblyBuilder.PlacePart(topAsmDoc, partDef, isFirst);
                        isFirst = false;
                    }
                }

                // Place subassemblies into the top assembly
                foreach (var subAsmName in plan.TopAssembly.SubAssemblyNames)
                {
                    var subAsmDef = plan.SubAssemblies.Find(s => s.Name == subAsmName);
                    if (subAsmDef != null)
                    {
                        _assemblyBuilder.PlaceSubAssembly(topAsmDoc, subAsmDef, isFirst: isFirst);
                        isFirst = false;
                    }
                }

                // Apply constraints in the top assembly
                foreach (var constraint in plan.TopAssembly.Constraints)
                {
                    if (!_assemblyBuilder.AddConstraint(topAsmDoc, constraint, out string constraintFailure))
                    {
                        report?.AddFailed("Constraint", constraint.Occurrence1 ?? "unnamed", constraintFailure);
                        WriteTrace($"  Constraint skipped: {constraintFailure}");
                    }
                }

                // Update and save
                _assemblyBuilder.UpdateAssembly(topAsmDoc, plan.TopAssembly.FilePath);
                topAsmDoc.Close();

                report?.AddCompleted("TopAssembly", plan.TopAssembly.Name ?? plan.TopAssembly.DisplayName, $"Saved: {plan.TopAssembly.FilePath}");
                WriteTrace($"Top assembly saved: {plan.TopAssembly.FilePath}");
            }
            catch (Exception ex)
            {
                report?.AddFailed("TopAssembly", plan.TopAssembly?.Name ?? plan.Name ?? "assembly", ex.Message);
                throw;
            }
        }

        private void WriteTrace(string message)
        {
            _trace?.Write(message);
            System.Diagnostics.Trace.WriteLine(message);
        }

        public void Dispose()
        {
            if (!_disposed)
            {
                _connector?.Dispose();
                _disposed = true;
            }
        }
    }

    /// <summary>
    /// Simple trace writer for capturing output.
    /// </summary>
    public class TraceWriter
    {
        public event Action<string> OnWrite;

        public void Write(string message)
        {
            OnWrite?.Invoke(message);
        }
    }
}

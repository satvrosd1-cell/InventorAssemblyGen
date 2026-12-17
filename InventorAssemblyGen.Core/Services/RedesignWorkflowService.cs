using System;
using System.Collections.Generic;
using IO = System.IO;
using Inventor;
using InventorAssemblyGen.Core.Models;

namespace InventorAssemblyGen.Core.Services
{
    /// <summary>Applies controlled parameter redesign on a copied assembly and reruns selected analyses.</summary>
    public sealed class RedesignWorkflowService
    {
        private readonly Application _app;

        public RedesignWorkflowService(Application app)
        {
            _app = app ?? throw new ArgumentNullException(nameof(app));
        }

        public RedesignWorkflowResult Execute(RedesignWorkflowRequest request)
        {
            if (request == null)
                throw new ArgumentNullException(nameof(request));
            if (string.IsNullOrWhiteSpace(request.SourceAssemblyPath) || !IO.File.Exists(request.SourceAssemblyPath))
                throw new IO.FileNotFoundException("Source assembly was not found.", request.SourceAssemblyPath);
            if (string.IsNullOrWhiteSpace(request.WorkingDirectory))
                throw new ArgumentException("A working directory is required.", nameof(request.WorkingDirectory));

            var result = new RedesignWorkflowResult();

            string copyFolder = CreateWorkingCopy(request.SourceAssemblyPath, request.WorkingDirectory);
            string copyAssemblyPath = IO.Path.Combine(copyFolder, IO.Path.GetFileName(request.SourceAssemblyPath));
            result.WorkingCopyAssemblyPath = copyAssemblyPath;

            var assembly = (AssemblyDocument)_app.Documents.Open(copyAssemblyPath, false);
            try
            {
                ApplyParameterChanges(assembly, request.ParameterChanges, result.Warnings);
                assembly.Update2(true);
                assembly.Save2();

                if (request.RunInspectionAfterRegenerate)
                {
                    var inspection = new AssemblyInspector(_app).InspectAssembly(assembly);
                    result.Responses.Add(EngineeringToolResponseFactory.FromInspection(inspection));
                }

                if (request.RunStressAfterRegenerate)
                {
                    EngineeringAnalysisResult stress = new StressAnalysisAdapter(_app).RunLinearStaticOnActiveDocument();
                    result.Responses.Add(EngineeringToolResponseFactory.FromAnalysis(stress));
                }
            }
            finally
            {
                assembly.Close(true);
            }

            return result;
        }

        private static string CreateWorkingCopy(string sourceAssemblyPath, string workingDirectory)
        {
            string sourceFolder = IO.Path.GetDirectoryName(sourceAssemblyPath) ?? string.Empty;
            string stamp = DateTime.UtcNow.ToString("yyyyMMdd_HHmmss");
            string destinationFolder = IO.Path.Combine(workingDirectory, "redesign_" + stamp);
            IO.Directory.CreateDirectory(destinationFolder);

            foreach (string file in IO.Directory.GetFiles(sourceFolder, "*.iam"))
                IO.File.Copy(file, IO.Path.Combine(destinationFolder, IO.Path.GetFileName(file)), overwrite: false);
            foreach (string file in IO.Directory.GetFiles(sourceFolder, "*.ipt"))
                IO.File.Copy(file, IO.Path.Combine(destinationFolder, IO.Path.GetFileName(file)), overwrite: false);

            return destinationFolder;
        }

        private static void ApplyParameterChanges(AssemblyDocument assembly, IReadOnlyList<ParameterChangeRequest> changes, List<string> warnings)
        {
            if (changes == null || changes.Count == 0)
                return;

            // Apply at top assembly level when parameter exists.
            foreach (ParameterChangeRequest change in changes)
            {
                if (string.IsNullOrWhiteSpace(change?.Name) || string.IsNullOrWhiteSpace(change.Expression))
                    continue;

                TrySetUserParameter(assembly.ComponentDefinition.Parameters.UserParameters, change.Name, change.Expression, warnings, "assembly");
            }

            // Apply to all part occurrences where the parameter is present.
            foreach (ComponentOccurrence occurrence in assembly.ComponentDefinition.Occurrences)
            {
                if (occurrence.DefinitionDocumentType != DocumentTypeEnum.kPartDocumentObject)
                    continue;

                PartDocument partDoc = null;
                try
                {
                    partDoc = (PartDocument)occurrence.Definition.Document;
                    UserParameters parameters = partDoc.ComponentDefinition.Parameters.UserParameters;
                    foreach (ParameterChangeRequest change in changes)
                    {
                        if (string.IsNullOrWhiteSpace(change?.Name) || string.IsNullOrWhiteSpace(change.Expression))
                            continue;

                        TrySetUserParameter(parameters, change.Name, change.Expression, warnings, occurrence.Name);
                    }
                    partDoc.Update2(true);
                    partDoc.Save2();
                }
                catch (Exception ex)
                {
                    warnings.Add($"Could not apply parameters to occurrence '{occurrence.Name}': {ex.Message}");
                }
            }
        }

        private static void TrySetUserParameter(UserParameters parameters, string name, string expression, List<string> warnings, string scope)
        {
            try
            {
                UserParameter parameter;
                try
                {
                    parameter = parameters[name];
                    parameter.Expression = expression;
                }
                catch
                {
                    parameter = parameters.AddByExpression(name, expression, null);
                }
            }
            catch (Exception ex)
            {
                warnings.Add($"Parameter '{name}' could not be set in {scope}: {ex.Message}");
            }
        }
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Inventor;
using InventorAssemblyGen.Core.Mcp;
using InventorAssemblyGen.Core.Models;
using InventorAssemblyGen.Core.Services;
using IOFile = System.IO.File;

namespace InventorAssemblyGen.AddIn.Mcp
{
    /// <summary>
    /// The 17 pre-connector MCP tools, moved from the old Cli <c>McpServer.HandleToolCall</c> with unchanged
    /// behaviour; they now run in-process against the add-in's <see cref="Inventor.Application"/>.
    /// </summary>
    internal sealed class LegacyTools : IDisposable
    {
        private static readonly HashSet<string> Names = new HashSet<string>(StringComparer.Ordinal)
        {
            "detect_inventor_capabilities", "inspect_assembly", "get_mass_properties", "check_interference",
            "run_supported_stress_analysis", "redesign_and_reanalyze", "inventor_get_status",
            "inventor_open_document", "inventor_close_document", "inventor_save_document",
            "inventor_list_recent_documents", "cad_create_sketch", "cad_add_extrusion", "cad_add_revolve",
            "cad_add_hole", "assembly_create_component", "assembly_place_component"
        };

        private readonly Inventor.Application _application;
        private readonly EngineeringAgentService _agent;
        private readonly McpServerSessionService _sessionService;
        private readonly McpGeometryService _geometryService;
        private readonly McpAssemblyService _assemblyService;

        public LegacyTools(Inventor.Application application)
        {
            _application = application;
            _agent = new EngineeringAgentService(application);
            _sessionService = new McpServerSessionService(application);
            _geometryService = new McpGeometryService(application);
            _assemblyService = new McpAssemblyService(application);
        }

        public static bool Handles(string name) => name != null && Names.Contains(name);

        public McpToolResult Handle(string name, JsonElement args)
        {
            switch (name)
            {
                case "detect_inventor_capabilities":
                    return McpToolResult.Json(_agent.DetectInventorCapabilities());
                case "inspect_assembly":
                    return McpToolResult.Json(_agent.InspectAssembly());
                case "get_mass_properties":
                    return McpToolResult.Json(FilterInspection(name, _agent.InspectAssembly(),
                        "assembly_area", "assembly_volume", "assembly_mass"));
                case "check_interference":
                    return McpToolResult.Json(FilterInspection(name, _agent.InspectAssembly(),
                        "interference_count"));
                case "run_supported_stress_analysis":
                    return McpToolResult.Json(_agent.RunSupportedStressAnalysis());
                case "redesign_and_reanalyze":
                    return McpToolResult.Json(_agent.RedesignAndReanalyze(ParseRedesignRequest(args)));

                // Session & Document Tools
                case "inventor_get_status":
                    return McpToolResult.Json(_sessionService.GetStatus());
                case "inventor_open_document":
                    return McpToolResult.Json(_sessionService.OpenDocument(ParseOpenDocumentRequest(args).Path));
                case "inventor_close_document":
                    _sessionService.CloseDocument();
                    return McpToolResult.Json(new { success = true, message = "Document closed." });
                case "inventor_save_document":
                    return new InventorExecuteTools(_application).Save();
                case "inventor_list_recent_documents":
                    return McpToolResult.Json(_sessionService.ListRecentDocuments());

                // Geometry Tools
                case "cad_create_sketch":
                {
                    string workPlaneName = args.TryGetProperty("workPlaneName", out JsonElement w) ? w.GetString() : null;
                    string sketchName = args.TryGetProperty("sketchName", out JsonElement s) ? s.GetString() : null;
                    PlanarSketch sketch = _geometryService.CreateSketch(workPlaneName, sketchName);
                    return McpToolResult.Json(new { success = true, sketchName = sketch.Name });
                }
                case "cad_add_extrusion":
                {
                    AddExtrusionRequest request = ParseAddExtrusionRequest(args);
                    PartDocument part = RequireActivePart();
                    PlanarSketch sketch = FindSketch(part, request.SketchPath);
                    ExtrudeFeature feature = _geometryService.AddExtrusion(part, sketch, request.Distance, request.Symmetric);
                    return McpToolResult.Json(new { success = true, featureName = feature.Name });
                }
                case "cad_add_revolve":
                {
                    AddRevolveRequest request = ParseAddRevolveRequest(args);
                    PartDocument part = RequireActivePart();
                    PlanarSketch sketch = FindSketch(part, request.SketchPath);
                    RevolveFeature feature = _geometryService.AddRevolve(part, sketch, request.AxisLength);
                    return McpToolResult.Json(new { success = true, featureName = feature.Name });
                }
                case "cad_add_hole":
                {
                    AddHoleRequest request = ParseAddHoleRequest(args);
                    PartDocument part = RequireActivePart();
                    PlanarSketch sketch = FindSketch(part, request.SketchPath);
                    ExtrudeFeature feature = _geometryService.AddHole(part, sketch, request.Diameter, request.Depth);
                    return McpToolResult.Json(new { success = true, featureName = feature.Name });
                }

                // Assembly Tools
                case "assembly_create_component":
                {
                    CreateComponentRequest request = ParseCreateComponentRequest(args);
                    PartDocument part = _assemblyService.CreateComponent(
                        request.PartName,
                        request.WorkPlaneName,
                        ParsePartType(request.PartType));
                    return McpToolResult.Json(new { success = true, componentName = part.DisplayName });
                }
                case "assembly_place_component":
                {
                    PlaceComponentRequest request = ParsePlaceComponentRequest(args);
                    PartDocument part = OpenPartDocument(request.PartPath);
                    // The service works in millimetres; it converts to Inventor centimetres.
                    var position = new PositionVector
                    {
                        X = request.Position.X,
                        Y = request.Position.Y,
                        Z = request.Position.Z
                    };
                    _assemblyService.PlaceComponent(part, request.WorkPlaneName, position);
                    return McpToolResult.Json(new { success = true, message = "Component placed." });
                }
                default:
                    throw new InvalidOperationException($"Unsupported tool '{name}'.");
            }
        }

        /// <summary>Keeps the shared inspection fields but narrows the results to the requested values.</summary>
        private static EngineeringToolResponse FilterInspection(
            string toolName,
            EngineeringToolResponse inspection,
            params string[] keep)
        {
            var filtered = new EngineeringToolResponse
            {
                ToolName = toolName,
                VerificationStatus = inspection.VerificationStatus,
                SourceAssemblyPath = inspection.SourceAssemblyPath,
                SourceRevision = inspection.SourceRevision,
                TimestampUtc = inspection.TimestampUtc,
                Warnings = inspection.Warnings,
                Provenance = inspection.Provenance,
                Summary = inspection.Summary,
                Results = new List<AnalysisValue>()
            };

            foreach (AnalysisValue value in inspection.Results)
            {
                if (Array.IndexOf(keep, value.Name) >= 0)
                    filtered.Results.Add(value);
            }

            return filtered;
        }

        private PartDocument RequireActivePart()
        {
            var part = _application.ActiveDocument as PartDocument;
            if (part == null)
                throw new InvalidOperationException("Active document must be a part for this tool.");
            return part;
        }

        /// <summary>
        /// Resolves a sketch by name inside the given part. The Inventor automation surface does
        /// not expose a global sketch lookup, so the active part's sketch collection is the scope.
        /// </summary>
        private static PlanarSketch FindSketch(PartDocument part, string sketchName)
        {
            PlanarSketches sketches = part.ComponentDefinition.Sketches;
            if (sketches == null)
                throw new InvalidOperationException("The active part has no sketch collection.");

            if (!string.IsNullOrWhiteSpace(sketchName))
            {
                for (int index = 1; index <= sketches.Count; index++)
                {
                    PlanarSketch candidate = sketches[index];
                    if (candidate != null && string.Equals(candidate.Name, sketchName, StringComparison.OrdinalIgnoreCase))
                        return candidate;
                }

                throw new InvalidOperationException($"No sketch named '{sketchName}' exists in the active part.");
            }

            if (sketches.Count == 0)
                throw new InvalidOperationException("The active part contains no sketches.");

            return sketches[1];
        }

        private PartDocument OpenPartDocument(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
                throw new InvalidOperationException("A part path is required.");

            if (!IOFile.Exists(path))
                throw new FileNotFoundException($"Part file not found: {path}", path);

            Document document = _application.Documents.Open(path, false);
            if (document is PartDocument part)
                return part;

            throw new InvalidOperationException($"'{path}' is not a part document.");
        }

        private static OpenDocumentRequest ParseOpenDocumentRequest(JsonElement args)
        {
            return new OpenDocumentRequest
            {
                Path = args.TryGetProperty("path", out JsonElement p) ? p.GetString() : null
            };
        }

        private static AddExtrusionRequest ParseAddExtrusionRequest(JsonElement args)
        {
            return new AddExtrusionRequest
            {
                SketchPath = args.TryGetProperty("sketchPath", out JsonElement p) ? p.GetString() : null,
                Distance = args.TryGetProperty("distance", out JsonElement d) ? d.GetDouble() : 0,
                Symmetric = args.TryGetProperty("symmetric", out JsonElement s) ? s.GetBoolean() : false
            };
        }

        private static AddRevolveRequest ParseAddRevolveRequest(JsonElement args)
        {
            return new AddRevolveRequest
            {
                SketchPath = args.TryGetProperty("sketchPath", out JsonElement p) ? p.GetString() : null,
                AxisLength = args.TryGetProperty("axisLength", out JsonElement a) ? a.GetDouble() : 0
            };
        }

        private static AddHoleRequest ParseAddHoleRequest(JsonElement args)
        {
            return new AddHoleRequest
            {
                SketchPath = args.TryGetProperty("sketchPath", out JsonElement p) ? p.GetString() : null,
                Diameter = args.TryGetProperty("diameter", out JsonElement d) ? d.GetDouble() : 0,
                Depth = args.TryGetProperty("depth", out JsonElement de) ? de.GetDouble() : 0
            };
        }

        private static CreateComponentRequest ParseCreateComponentRequest(JsonElement args)
        {
            return new CreateComponentRequest
            {
                PartName = args.TryGetProperty("partName", out JsonElement p) ? p.GetString() : null,
                WorkPlaneName = args.TryGetProperty("workPlaneName", out JsonElement w) ? w.GetString() : null,
                PartType = args.TryGetProperty("partType", out JsonElement pt) ? pt.GetString() : "Cylinder"
            };
        }

        private static PlaceComponentRequest ParsePlaceComponentRequest(JsonElement args)
        {
            double x = 0, y = 0, z = 0;
            if (args.TryGetProperty("position", out JsonElement pos) && pos.ValueKind == JsonValueKind.Object)
            {
                x = pos.TryGetProperty("x", out JsonElement px) ? px.GetDouble() : 0;
                y = pos.TryGetProperty("y", out JsonElement py) ? py.GetDouble() : 0;
                z = pos.TryGetProperty("z", out JsonElement pz) ? pz.GetDouble() : 0;
            }

            return new PlaceComponentRequest
            {
                PartPath = args.TryGetProperty("partPath", out JsonElement p) ? p.GetString() : null,
                WorkPlaneName = args.TryGetProperty("workPlaneName", out JsonElement w) ? w.GetString() : null,
                Position = new PlaceComponentRequest.Coordinates { X = x, Y = y, Z = z }
            };
        }

        private static PartType ParsePartType(string type)
        {
            switch (type)
            {
                case "Box": return PartType.Box;
                case "Cylinder": return PartType.Cylinder;
                default:
                    throw new InvalidOperationException(
                        $"Unsupported part type '{type}'. Use 'Box' or 'Cylinder'.");
            }
        }

        private static RedesignWorkflowRequest ParseRedesignRequest(JsonElement args)
        {
            var request = new RedesignWorkflowRequest
            {
                SourceAssemblyPath = args.TryGetProperty("sourceAssemblyPath", out JsonElement sap) ? sap.GetString() : null,
                WorkingDirectory = args.TryGetProperty("workingDirectory", out JsonElement wd) ? wd.GetString() : null,
                RunInspectionAfterRegenerate = !args.TryGetProperty("runInspectionAfterRegenerate", out JsonElement ri) || ri.GetBoolean(),
                RunStressAfterRegenerate = !args.TryGetProperty("runStressAfterRegenerate", out JsonElement rs) || rs.GetBoolean()
            };

            if (args.TryGetProperty("parameterChanges", out JsonElement changes) && changes.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement change in changes.EnumerateArray())
                {
                    request.ParameterChanges.Add(new ParameterChangeRequest
                    {
                        Name = change.TryGetProperty("name", out JsonElement n) ? n.GetString() : null,
                        Expression = change.TryGetProperty("expression", out JsonElement e) ? e.GetString() : null
                    });
                }
            }

            return request;
        }

        public void Dispose()
        {
            _sessionService?.Dispose();
            _geometryService?.Dispose();
            _assemblyService?.Dispose();
        }
    }

    // Request classes for the legacy MCP tools
    internal sealed class OpenDocumentRequest
    {
        public string Path { get; set; }
    }

    internal sealed class AddExtrusionRequest
    {
        public string SketchPath { get; set; }
        public double Distance { get; set; }
        public bool Symmetric { get; set; }
    }

    internal sealed class AddRevolveRequest
    {
        public string SketchPath { get; set; }
        public double AxisLength { get; set; }
    }

    internal sealed class AddHoleRequest
    {
        public string SketchPath { get; set; }
        public double Diameter { get; set; }
        public double Depth { get; set; }
    }

    internal sealed class CreateComponentRequest
    {
        public string PartName { get; set; }
        public string WorkPlaneName { get; set; }
        public string PartType { get; set; }
    }

    internal sealed class PlaceComponentRequest
    {
        public string PartPath { get; set; }
        public string WorkPlaneName { get; set; }
        public Coordinates Position { get; set; }

        public class Coordinates
        {
            public double X { get; set; }
            public double Y { get; set; }
            public double Z { get; set; }
        }
    }
}

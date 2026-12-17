// Ported from InventorAssemblyGen.Mcp2\ReviewTools.cs. Tool names, descriptions and schemas live in
// InventorAssemblyGen.Contracts (BridgeToolCatalog.Definitions.cs). inventor_status is not ported:
// the bridge "hello" reports the add-in and Inventor version instead.
#nullable enable
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Inv = Inventor;
using static InventorAssemblyGen.AddIn.Bridge.InvHelp;

namespace InventorAssemblyGen.AddIn.Bridge
{
    /// <summary>
    /// Read-only tools. None of them changes a document. Everything that can be large is paged or capped,
    /// because assemblies may hold thousands of occurrences. Lengths are cm, masses kg (Inventor database units).
    /// Every handler runs on Inventor's main thread (MainThreadDispatcher).
    /// </summary>
    internal static class ReadTools
    {
        public static IReadOnlyDictionary<string, Func<Inv.Application, JsonObject, JsonNode>> Handlers { get; } =
            new Dictionary<string, Func<Inv.Application, JsonObject, JsonNode>>(StringComparer.Ordinal)
            {
                ["list_open_documents"] = ListOpenDocuments,
                ["get_document_info"] = GetDocumentInfo,
                ["list_occurrences"] = ListOccurrences,
                ["get_occurrence_tree"] = GetOccurrenceTree,
                ["find_occurrences_by_name"] = FindOccurrencesByName,
                ["list_parameters"] = ListParameters,
                ["list_features"] = ListFeatures,
                ["get_mass_properties"] = GetMassProperties,
                ["find_interferences"] = FindInterferences,
            };

        private static JsonNode ListOpenDocuments(Inv.Application app, JsonObject a)
        {
            string scope = Args.Str(a, "scope") ?? "visible";
            (int offset, int limit) = Args.Page(a);

            IEnumerable source;
            int total;
            switch (scope)
            {
                case "visible":
                    Inv.DocumentsEnumerator visible = app.Documents.VisibleDocuments;
                    source = visible;
                    total = visible.Count;
                    break;
                case "all":
                    source = app.Documents;
                    total = app.Documents.Count;
                    break;
                default:
                    throw new ToolException("'scope' must be 'visible' or 'all'.");
            }

            var items = new JsonArray();
            int index = 0;
            foreach (Inv._Document d in source)
            {
                if (index >= offset + limit)
                    break;
                if (index >= offset)
                    items.Add(DocSummary(d));
                index++;
            }

            JsonObject result = PageResult("documents", items, offset, total);
            result["activeDocument"] = Safe(() => app.ActiveDocument?.FullFileName, (string?)null);
            return result;
        }

        private static JsonNode GetDocumentInfo(Inv.Application app, JsonObject a)
        {
            // 'documentName' is the argument of the first bridge build; kept as an alias.
            Inv._Document d = ResolveDocument(app, Args.Str(a, "document") ?? Args.Str(a, "documentName"));
            JsonObject info = DocSummary(d);

            info["partNumber"] = Safe(() => d.PropertySets["Design Tracking Properties"]["Part Number"].Value?.ToString(), (string?)null);
            info["description"] = Safe(() => d.PropertySets["Design Tracking Properties"]["Description"].Value?.ToString(), (string?)null);
            info["revision"] = Safe(() => d.PropertySets["Inventor Summary Information"]["Revision Number"].Value?.ToString(), (string?)null);
            info["directReferencedDocuments"] = Safe(() => (int?)d.ReferencedDocuments.Count, null);

            if (IsAssembly(d))
            {
                Inv.AssemblyComponentDefinition def = ((Inv.AssemblyDocument)d).ComponentDefinition;
                info["topLevelOccurrences"] = Safe(() => (int?)def.Occurrences.Count, null);
                info["constraints"] = Safe(() => (int?)def.Constraints.Count, null);
                info["parameters"] = Safe(() => (int?)def.Parameters.Count, null);
                // Model states exist from Inventor 2022; read late-bound.
                info["activeModelState"] = Safe(() => (string?)((dynamic)def).ModelStates.ActiveModelState.Name, null);
            }
            else if (IsPart(d))
            {
                Inv.PartComponentDefinition def = ((Inv.PartDocument)d).ComponentDefinition;
                info["features"] = Safe(() => (int?)def.Features.Count, null);
                info["parameters"] = Safe(() => (int?)def.Parameters.Count, null);
                info["material"] = Safe(() => (string?)((dynamic)d).ActiveMaterial.DisplayName, null);
                info["activeModelState"] = Safe(() => (string?)((dynamic)def).ModelStates.ActiveModelState.Name, null);
            }

            return info;
        }

        private static JsonNode ListOccurrences(Inv.Application app, JsonObject a)
        {
            Inv.AssemblyDocument asm = RequireAssembly(ResolveDocument(app, Args.Str(a, "document")));
            OccLevel level = Level(asm, Args.Str(a, "parent"));
            bool withTransform = Args.Bool(a, "include_transform", true);
            (int offset, int limit) = Args.Page(a);

            var items = new JsonArray();
            for (int i = offset + 1; i <= level.Count && items.Count < limit; i++)
            {
                Inv.ComponentOccurrence o = level.Item(i);
                JsonObject item = OccurrenceBrief(o, level.Prefix + o.Name);
                if (withTransform)
                    item["transform"] = Transform(o);
                items.Add(item);
            }

            JsonObject result = PageResult("occurrences", items, offset, level.Count);
            result["units"] = "cm";
            return result;
        }

        private static JsonNode GetOccurrenceTree(Inv.Application app, JsonObject a)
        {
            Inv.AssemblyDocument asm = RequireAssembly(ResolveDocument(app, Args.Str(a, "document")));
            OccLevel root = Level(asm, Args.Str(a, "parent"));
            int maxDepth = Args.Int(a, "max_depth", 2, 1, 10);
            int budget = Args.Int(a, "max_nodes", 200, 1, 2000);
            bool truncated = false;
            var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

            JsonArray Build(OccLevel level, int depth)
            {
                var nodes = new JsonArray();
                for (int i = 1; i <= level.Count; i++)
                {
                    if (budget <= 0)
                    {
                        truncated = true;
                        break;
                    }
                    budget--;

                    Inv.ComponentOccurrence o = level.Item(i);
                    string path = level.Prefix + o.Name;
                    JsonObject node = OccurrenceBrief(o, path);
                    string def = node["definitionFile"]?.GetValue<string>() ?? "(unknown)";
                    counts[def] = counts.GetValueOrDefault(def) + 1;

                    int children = node["childCount"]?.GetValue<int>() ?? 0;
                    bool suppressed = node["suppressed"]?.GetValue<bool>() ?? false;
                    if (children > 0 && !suppressed && depth < maxDepth)
                        node["children"] = Build(Children(o, path), depth + 1);
                    nodes.Add(node);
                }
                return nodes;
            }

            JsonArray tree = Build(root, 1);
            var definitionCounts = new JsonArray();
            foreach (var pair in counts.OrderByDescending(p => p.Value).Take(100))
                definitionCounts.Add(new JsonObject { ["definitionFile"] = pair.Key, ["countInListedNodes"] = pair.Value });

            return new JsonObject
            {
                ["truncated"] = truncated,
                ["note"] = "Nodes with childCount > 0 and no 'children' were not expanded (depth limit or suppressed).",
                ["tree"] = tree,
                ["definitionCounts"] = definitionCounts
            };
        }

        private static JsonNode FindOccurrencesByName(Inv.Application app, JsonObject a)
        {
            Inv.AssemblyDocument asm = RequireAssembly(ResolveDocument(app, Args.Str(a, "document")));
            Regex pattern = Args.Pattern(a, "pattern") ?? throw new ToolException("'pattern' is required.");
            int maxDepth = Args.Int(a, "max_depth", 20, 1, 20);
            int maxScan = Args.Int(a, "max_scan", 5000, 1, 50000);
            int limit = Args.Int(a, "limit", 50, 1, Args.MaxPage);

            var matches = new JsonArray();
            var queue = new Queue<(OccLevel Level, int Depth)>();
            queue.Enqueue((TopLevel(asm), 1));
            int scanned = 0;
            bool stoppedEarly = false;

            while (queue.Count > 0 && !stoppedEarly)
            {
                (OccLevel level, int depth) = queue.Dequeue();
                for (int i = 1; i <= level.Count; i++)
                {
                    if (scanned >= maxScan || matches.Count >= limit)
                    {
                        stoppedEarly = true;
                        break;
                    }
                    scanned++;

                    Inv.ComponentOccurrence o = level.Item(i);
                    string name = Safe(() => o.Name, string.Empty);
                    string path = level.Prefix + name;
                    bool suppressed = Safe(() => o.Suppressed, false);

                    if (pattern.IsMatch(name))
                        matches.Add(OccurrenceBrief(o, path));

                    if (!suppressed && depth < maxDepth && Safe(() => o.SubOccurrences.Count, 0) > 0)
                        queue.Enqueue((Children(o, path), depth + 1));
                }
            }

            return new JsonObject
            {
                ["matches"] = matches,
                ["scanned"] = scanned,
                ["complete"] = !stoppedEarly && queue.Count == 0,
                ["note"] = stoppedEarly ? "Stopped at 'limit' or 'max_scan'; raise them or narrow the pattern for more." : null
            };
        }

        private static JsonNode ListParameters(Inv.Application app, JsonObject a)
        {
            Inv._Document d = ResolveDocument(app, Args.Str(a, "document"));
            Inv.Parameters parameters = GetParameters(d);
            string kind = (Args.Str(a, "kind") ?? "all").ToLowerInvariant();
            string? typeToken = kind switch
            {
                "all" => null,
                "user" => "User",
                "model" => "Model",
                "reference" => "Reference",
                _ => throw new ToolException("'kind' must be all, user, model, or reference.")
            };
            Regex? pattern = Args.Pattern(a, "pattern");
            (int offset, int limit) = Args.Page(a);

            var items = new JsonArray();
            int matched = 0;
            int count = parameters.Count;
            for (int i = 1; i <= count; i++)
            {
                Inv.Parameter p = parameters[i];
                string name = Safe(() => p.Name, string.Empty);
                // Type is ObjectTypeEnum, e.g. kUserParameterObject / kModelParameterObject / kReferenceParameterObject.
                string type = Safe(() => p.Type.ToString(), string.Empty);
                if (typeToken is not null && !type.Contains(typeToken, StringComparison.Ordinal))
                    continue;
                if (pattern is not null && !pattern.IsMatch(name))
                    continue;

                if (matched >= offset && items.Count < limit)
                {
                    items.Add(new JsonObject
                    {
                        ["name"] = name,
                        ["expression"] = Safe(() => p.Expression, (string?)null),
                        ["value"] = Num(() => (double)p.Value),
                        ["units"] = Safe(() => (string?)((dynamic)p).Units, (string?)null),
                        ["type"] = type,
                        ["comment"] = Safe(() => p.Comment, (string?)null)
                    });
                }
                matched++;
            }

            JsonObject result = PageResult("parameters", items, offset, matched);
            result["valueUnits"] = "Inventor database units (length cm, angle rad, mass kg); 'expression' is in document units.";
            return result;
        }

        private static JsonNode ListFeatures(Inv.Application app, JsonObject a)
        {
            Inv._Document d = ResolveDocument(app, Args.Str(a, "document"));
            IEnumerable features = IsPart(d)
                ? ((Inv.PartDocument)d).ComponentDefinition.Features
                : IsAssembly(d)
                    ? ((Inv.AssemblyDocument)d).ComponentDefinition.Features
                    : throw new ToolException($"Features are available for parts and assemblies only, not {d.DocumentType}.");
            (int offset, int limit) = Args.Page(a);

            var items = new JsonArray();
            int index = 0;
            foreach (object f in features)
            {
                if (index >= offset && items.Count < limit)
                {
                    var feature = f as Inv.PartFeature;
                    items.Add(new JsonObject
                    {
                        ["name"] = feature is not null ? Safe(() => feature.Name, (string?)null) : Safe(() => (string?)((dynamic)f).Name, null),
                        ["type"] = feature is not null ? Safe(() => feature.Type.ToString(), (string?)null) : null,
                        ["suppressed"] = feature is not null ? Safe(() => (bool?)feature.Suppressed, null) : null,
                        ["health"] = feature is not null ? Safe(() => feature.HealthStatus.ToString(), (string?)null) : null
                    });
                }
                index++;
            }

            return PageResult("features", items, offset, index);
        }

        private static JsonNode GetMassProperties(Inv.Application app, JsonObject a)
        {
            Inv._Document d = ResolveDocument(app, Args.Str(a, "document"));
            string? occurrence = Args.Str(a, "occurrence");

            Inv.MassProperties mp;
            if (occurrence is not null)
                mp = FindOccurrence(RequireAssembly(d), occurrence).MassProperties;
            else if (IsAssembly(d))
                mp = ((Inv.AssemblyDocument)d).ComponentDefinition.MassProperties;
            else if (IsPart(d))
                mp = ((Inv.PartDocument)d).ComponentDefinition.MassProperties;
            else
                throw new ToolException($"Mass properties are available for parts and assemblies only, not {d.DocumentType}.");

            Inv.Point? center = Safe(() => (Inv.Point?)mp.CenterOfMass, null);
            return new JsonObject
            {
                ["document"] = Safe(() => d.FullFileName, (string?)null),
                ["occurrence"] = occurrence,
                ["massKg"] = Num(() => mp.Mass),
                ["volumeCm3"] = Num(() => mp.Volume),
                ["areaCm2"] = Num(() => mp.Area),
                ["centerOfMassCm"] = center is null ? null : new JsonArray(Num(center.X), Num(center.Y), Num(center.Z))
            };
        }

        private static JsonNode FindInterferences(Inv.Application app, JsonObject a)
        {
            Inv.AssemblyDocument asm = RequireAssembly(ResolveDocument(app, Args.Str(a, "document")));
            int max = Args.RequiredInt(a, "max_occurrences", 2, 100);
            List<string> paths = Args.StrList(a, "occurrences");

            var chosen = new List<(string Path, Inv.ComponentOccurrence Occ)>();
            if (paths.Count > 0)
            {
                if (paths.Count > max)
                    throw new ToolException($"{paths.Count} occurrences given but max_occurrences is {max}. Raise the limit or pass fewer.");
                foreach (string p in paths)
                    chosen.Add((NormalizePath(p), FindOccurrence(asm, p)));
            }
            else
            {
                OccLevel top = TopLevel(asm);
                for (int i = 1; i <= top.Count && chosen.Count < max; i++)
                {
                    Inv.ComponentOccurrence o = top.Item(i);
                    chosen.Add((o.Name, o));
                }
            }

            var skipped = new JsonArray();
            Inv.ObjectCollection set = app.TransientObjects.CreateObjectCollection();
            foreach ((string path, Inv.ComponentOccurrence occ) in chosen)
            {
                if (Safe(() => occ.Suppressed, false))
                    skipped.Add(path + " (suppressed)");
                else
                    set.Add(occ);
            }
            if (set.Count < 2)
                throw new ToolException("At least two unsuppressed occurrences are needed for interference analysis.");

            // Late-bound: AnalyzeInterference(Set1, [Set2]) returns InterferenceResults.
            dynamic definition = asm.ComponentDefinition;
            dynamic results = definition.AnalyzeInterference(set);

            const int MaxResults = 200;
            var found = new JsonArray();
            int total = Safe(() => (int)results.Count, 0);
            foreach (dynamic r in (IEnumerable)results)
            {
                if (found.Count >= MaxResults)
                    break;
                found.Add(new JsonObject
                {
                    ["occurrenceOne"] = Safe(() => (string?)r.OccurrenceOne.Name, null),
                    ["occurrenceTwo"] = Safe(() => (string?)r.OccurrenceTwo.Name, null),
                    ["volumeCm3"] = Num(() => (double)r.Volume),
                    ["centroidCm"] = Safe<JsonNode?>(() => new JsonArray(Num((double)r.Centroid.X), Num((double)r.Centroid.Y), Num((double)r.Centroid.Z)), null)
                });
            }

            return new JsonObject
            {
                ["analysedOccurrences"] = set.Count,
                ["skipped"] = skipped,
                ["interferenceCount"] = total,
                ["interferences"] = found,
                ["truncated"] = total > found.Count,
                ["partialAssembly"] = paths.Count == 0 && TopLevel(asm).Count > max
            };
        }
    }
}

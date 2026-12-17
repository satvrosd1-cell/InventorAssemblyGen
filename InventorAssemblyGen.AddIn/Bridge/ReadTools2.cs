// Extra read tools: list_sketches, list_work_planes, get_sketch_geometry, get_iproperties,
// list_constraints. Read-only; run on Inventor's main thread.
#nullable enable
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Inv = Inventor;
using static InventorAssemblyGen.AddIn.Bridge.InvHelp;

namespace InventorAssemblyGen.AddIn.Bridge
{
    internal static partial class ReadTools2
    {
        public static IReadOnlyDictionary<string, Func<Inv.Application, JsonObject, JsonNode>> Handlers { get; } =
            new Dictionary<string, Func<Inv.Application, JsonObject, JsonNode>>(StringComparer.Ordinal)
            {
                ["list_sketches"] = ListSketches,
                ["list_work_planes"] = ListWorkFeatures,
                ["get_sketch_geometry"] = GetSketchGeometry,
                ["get_iproperties"] = GetIProperties,
                ["list_constraints"] = ListConstraints,
                ["list_library_generators"] = ListLibraryGenerators,
                ["list_content_center"] = ListContentCenter,
                ["weld_report"] = WeldReport,
            };

        private static JsonNode ListLibraryGenerators(Inv.Application app, JsonObject a)
        {
            var items = new JsonArray();
            foreach (string[] g in InventorAssemblyGen.Core.Mcp.Bridge.GeneralTools.LibraryAddIns)
            {
                object? addIn = Safe(() => (object?)app.ApplicationAddIns.get_ItemById(g[1]), null);
                dynamic? d = addIn;
                items.Add(new JsonObject
                {
                    ["generator"] = g[0],
                    ["clientId"] = g[1],
                    ["installed"] = addIn is not null,
                    ["activated"] = addIn is null ? null : Safe(() => (bool?)d!.Activated, null),
                    ["displayName"] = addIn is null ? null : Safe(() => (string?)d!.DisplayName, null),
                    ["bridgeTools"] = g[2]
                });
            }
            return new JsonObject
            {
                ["generators"] = items,
                ["note"] = "Licence state is not reported by the API: an installed add-in that is not activated may be unlicensed or load-on-demand. The bridge never activates add-ins."
            };
        }

        private static JsonNode ListContentCenter(Inv.Application app, JsonObject a)
        {
            List<string> path = Args.StrList(a, "category_path");
            string? familyName = Args.Str(a, "family");
            Inv.ContentTreeViewNode node = ContentCenterLookup.Node(app, path);
            if (familyName is null)
            {
                var categories = new JsonArray();
                foreach (Inv.ContentTreeViewNode child in node.ChildNodes)
                    categories.Add(Safe(() => child.DisplayName, "?"));
                var families = new JsonArray();
                foreach (Inv.ContentFamily f in node.Families)
                    families.Add(new JsonObject { ["family"] = Safe(() => f.DisplayName, "?"), ["standard"] = Safe(() => f.Standard, (string?)null), ["rows"] = Safe(() => (int?)f.TableRows.Count, null) });
                return new JsonObject { ["category"] = Safe(() => node.FullTreeViewPath, (string?)null), ["subCategories"] = categories, ["families"] = families };
            }

            Inv.ContentFamily family = ContentCenterLookup.Family(node, familyName);
            var filter = new List<(string, string)>();
            if (a["filter"] is JsonObject f2)
            {
                foreach (KeyValuePair<string, JsonNode?> p in f2)
                    filter.Add((p.Key, p.Value is JsonValue v && v.TryGetValue(out string? s) ? s : p.Value?.ToJsonString() ?? string.Empty));
            }
            (int offset, int limit) = Args.Page(a);
            List<(int Index, Inv.ContentTableRow Row)> rows = ContentCenterLookup.Match(family, filter);
            var items = new JsonArray();
            foreach ((int index, Inv.ContentTableRow row) in rows.Skip(offset).Take(limit))
                items.Add(ContentCenterLookup.RowJson(family, row, index));
            var columns = new JsonArray();
            foreach (Inv.ContentTableColumn c in family.TableColumns)
                columns.Add(new JsonObject { ["heading"] = Safe(() => c.DisplayHeading, (string?)null), ["internalName"] = Safe(() => c.InternalName, (string?)null), ["custom"] = Safe(() => (bool?)c.IsCustom, null) });
            JsonObject page = PageResult("rows", items, offset, rows.Count);
            page["family"] = familyName;
            page["columns"] = columns;
            return page;
        }

        private static dynamic Definition(Inv._Document d) =>
            IsPart(d) ? ((Inv.PartDocument)d).ComponentDefinition
            : IsAssembly(d) ? ((Inv.AssemblyDocument)d).ComponentDefinition
            : throw new ToolException($"This works on parts and assemblies, not {d.DocumentType}.");

        private static JsonNode ListSketches(Inv.Application app, JsonObject a)
        {
            Inv._Document d = ResolveDocument(app, Args.Str(a, "document"));
            dynamic cd = Definition(d);
            var items = new JsonArray();
            foreach (object o in (IEnumerable)cd.Sketches)
            {
                dynamic s = o;
                items.Add(new JsonObject
                {
                    ["name"] = Safe(() => (string?)s.Name, null),
                    ["plane"] = Safe(() => (string?)s.PlanarEntity.Name, null),
                    ["lines"] = Safe(() => (int?)s.SketchLines.Count, null),
                    ["circles"] = Safe(() => (int?)s.SketchCircles.Count, null),
                    ["arcs"] = Safe(() => (int?)s.SketchArcs.Count, null),
                    ["points"] = Safe(() => (int?)s.SketchPoints.Count, null),
                    ["geometricConstraints"] = Safe(() => (int?)s.GeometricConstraints.Count, null),
                    ["dimensions"] = Safe(() => (int?)s.DimensionConstraints.Count, null),
                    ["consumed"] = Safe(() => (bool?)s.Consumed, null),
                    ["shared"] = Safe(() => (bool?)s.Shared, null)
                });
            }
            return new JsonObject { ["document"] = Safe(() => d.FullFileName, (string?)null), ["sketches"] = items };
        }

        private static JsonNode ListWorkFeatures(Inv.Application app, JsonObject a)
        {
            Inv._Document d = ResolveDocument(app, Args.Str(a, "document"));
            dynamic cd = Definition(d);
            JsonArray List(object collection)
            {
                var items = new JsonArray();
                int i = 0;
                foreach (object o in (IEnumerable)collection)
                {
                    dynamic w = o;
                    i++;
                    items.Add(new JsonObject
                    {
                        ["index"] = i,
                        ["name"] = Safe(() => (string?)w.Name, null),
                        ["visible"] = Safe(() => (bool?)w.Visible, null),
                        ["origin"] = Safe(() => (bool?)w.IsCoordinateSystemElement, null),
                        ["construction"] = Safe(() => (bool?)w.Construction, null)
                    });
                }
                return items;
            }
            return new JsonObject
            {
                ["document"] = Safe(() => d.FullFileName, (string?)null),
                ["workPlanes"] = List(cd.WorkPlanes),
                ["workAxes"] = List(cd.WorkAxes),
                ["workPoints"] = List(cd.WorkPoints)
            };
        }

        private static JsonNode GetSketchGeometry(Inv.Application app, JsonObject a)
        {
            Inv._Document d = ResolveDocument(app, Args.Str(a, "document"));
            if (!IsPart(d))
                throw new ToolException("get_sketch_geometry works on part sketches.");
            string name = Args.RequiredStr(a, "sketch");
            Inv.PlanarSketch sk;
            try
            {
                sk = ((Inv.PartDocument)d).ComponentDefinition.Sketches[name];
            }
            catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException || ex is ArgumentException)
            {
                throw new ToolException($"No sketch named '{name}'. Use list_sketches.");
            }
            (int offset, int limit) = Args.Page(a);
            var items = new JsonArray();
            int index = 0;
            void Add(JsonObject item)
            {
                if (index >= offset && items.Count < limit)
                    items.Add(item);
                index++;
            }
            JsonArray Pt(dynamic p) => new JsonArray(Num(() => (double)p.X), Num(() => (double)p.Y));

            int n = 0;
            foreach (Inv.SketchLine l in sk.SketchLines)
            {
                n++;
                Add(new JsonObject { ["ref"] = $"line:{n}", ["start"] = Safe(() => Pt(l.Geometry.StartPoint), (JsonArray?)null), ["end"] = Safe(() => Pt(l.Geometry.EndPoint), (JsonArray?)null), ["construction"] = Safe(() => (bool?)l.Construction, null) });
            }
            n = 0;
            foreach (Inv.SketchCircle c in sk.SketchCircles)
            {
                n++;
                Add(new JsonObject { ["ref"] = $"circle:{n}", ["center"] = Safe(() => Pt(c.Geometry.Center), (JsonArray?)null), ["radius"] = Num(() => c.Geometry.Radius) });
            }
            n = 0;
            foreach (Inv.SketchArc c in sk.SketchArcs)
            {
                n++;
                Add(new JsonObject { ["ref"] = $"arc:{n}", ["center"] = Safe(() => Pt(c.Geometry.Center), (JsonArray?)null), ["radius"] = Num(() => c.Geometry.Radius), ["start"] = Safe(() => Pt(c.StartSketchPoint.Geometry), (JsonArray?)null), ["end"] = Safe(() => Pt(c.EndSketchPoint.Geometry), (JsonArray?)null) });
            }
            n = 0;
            foreach (Inv.SketchPoint p in sk.SketchPoints)
            {
                n++;
                Add(new JsonObject { ["ref"] = $"point:{n}", ["at"] = Safe(() => Pt(p.Geometry), (JsonArray?)null), ["holeCenter"] = Safe(() => (bool?)p.HoleCenter, null) });
            }
            foreach (object o in sk.GeometricConstraints)
                Add(new JsonObject { ["constraint"] = Safe(() => (string?)((dynamic)o).Name, null), ["type"] = Safe(() => (string?)((dynamic)o).Type.ToString(), null) });
            foreach (object o in sk.DimensionConstraints)
                Add(new JsonObject { ["dimension"] = Safe(() => (string?)((dynamic)o).Parameter.Name, null), ["expression"] = Safe(() => (string?)((dynamic)o).Parameter.Expression, null), ["driven"] = Safe(() => (bool?)((dynamic)o).Driven, null) });

            JsonObject page = PageResult("items", items, offset, index);
            page["sketch"] = name;
            return page;
        }

        private static JsonNode GetIProperties(Inv.Application app, JsonObject a)
        {
            Inv._Document d = ResolveDocument(app, Args.Str(a, "document"));
            Inv.PropertySets sets = d.PropertySets;
            string? Get(string set, string prop) => Safe(() => Convert.ToString(sets[set][prop].Value, System.Globalization.CultureInfo.InvariantCulture), (string?)null);
            var custom = new JsonObject();
            foreach (Inv.Property p in sets["Inventor User Defined Properties"])
                custom[Safe(() => p.Name, "?")] = Safe(() => Convert.ToString(p.Value, System.Globalization.CultureInfo.InvariantCulture), (string?)null);
            return new JsonObject
            {
                ["document"] = Safe(() => d.FullFileName, (string?)null),
                ["partNumber"] = Get("Design Tracking Properties", "Part Number"),
                ["description"] = Get("Design Tracking Properties", "Description"),
                ["revision"] = Get("Inventor Summary Information", "Revision Number"),
                ["title"] = Get("Inventor Summary Information", "Title"),
                ["author"] = Get("Inventor Summary Information", "Author"),
                ["material"] = Get("Design Tracking Properties", "Material"),
                ["custom"] = custom
            };
        }

        private static JsonNode ListConstraints(Inv.Application app, JsonObject a)
        {
            Inv._Document d = ResolveDocument(app, Args.Str(a, "document"));
            string? sketch = Args.Str(a, "sketch");
            if (sketch is not null)
                return GetSketchGeometry(app, a);
            Inv.AssemblyDocument asm = RequireAssembly(d);
            (int offset, int limit) = Args.Page(a);
            var items = new JsonArray();
            int index = 0;
            foreach (Inv.AssemblyConstraint c in asm.ComponentDefinition.Constraints)
            {
                if (index >= offset && items.Count < limit)
                {
                    items.Add(new JsonObject
                    {
                        ["name"] = Safe(() => c.Name, (string?)null),
                        ["type"] = Safe(() => c.Type.ToString(), (string?)null),
                        ["health"] = Safe(() => c.HealthStatus.ToString(), (string?)null),
                        ["suppressed"] = Safe(() => (bool?)c.Suppressed, null),
                        ["occurrenceOne"] = Safe(() => c.OccurrenceOne?.Name, (string?)null),
                        ["occurrenceTwo"] = Safe(() => c.OccurrenceTwo?.Name, (string?)null)
                    });
                }
                index++;
            }
            return PageResult("constraints", items, offset, index);
        }
    }
}

// The Inventor API calls of the general modelling tools (engine: CreateTools.cs, planning:
// OpPlanners.cs). Runs on Inventor's main thread only. Arguments arrive validated and normalised.
// Calls whose interop parameter types are generic Inventor base interfaces (SketchEntity,
// ComponentDefinition, PartFeature) are made late-bound (IDispatch), so no QueryInterface for a
// base interface is needed. Placement matrices are written cell by cell (Matrix.Cell), never with
// SetTranslation, which resets the rotation in this API version.
#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using InventorAssemblyGen.Core.Mcp.Bridge;
using Inv = Inventor;
using static InventorAssemblyGen.AddIn.Bridge.InvHelp;

namespace InventorAssemblyGen.AddIn.Bridge
{
    internal sealed partial class InventorModelBackend : IModelBackend
    {
        private const double MatrixTolerance = 1e-6;
        private const string StepTranslator = "{90AF7F40-0C01-11D5-8E83-0010B541CD80}";
        private const string PdfTranslator = "{0AC6FD96-2F4D-42CE-8BE0-8AEA580399E4}";
        private const string DwgTranslator = "{C24E3AC2-122E-11D5-8E91-0010B541CD80}";

        /// <summary>Sketch entity ids given in add_sketch_entities, this session: "doc|sketch|id" -> entity or list of lines.</summary>
        private static readonly Dictionary<string, (string Kind, object Entity)> SketchIds = new Dictionary<string, (string, object)>(StringComparer.OrdinalIgnoreCase);

        private readonly Inv.Application _app;

        public InventorModelBackend(Inv.Application app)
        {
            _app = app ?? throw new ArgumentNullException(nameof(app));
        }

        // ================================================================== documents

        public object? FindLoaded(string fullPath)
        {
            foreach (Inv._Document d in _app.Documents)
            {
                if (string.Equals(Safe(() => d.FullFileName, string.Empty), fullPath, StringComparison.OrdinalIgnoreCase))
                    return d;
            }
            return null;
        }

        public string KindOf(object document)
        {
            var d = (Inv._Document)document;
            return d.DocumentType switch
            {
                Inv.DocumentTypeEnum.kPartDocumentObject => "part",
                Inv.DocumentTypeEnum.kAssemblyDocumentObject => "assembly",
                Inv.DocumentTypeEnum.kDrawingDocumentObject => "drawing",
                _ => d.DocumentType.ToString()
            };
        }

        public ICollection<string> Names(object document, string category)
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var d = (Inv._Document)document;
            if (category.StartsWith("sketchids:", StringComparison.Ordinal))
            {
                string prefix = Safe(() => d.FullFileName, string.Empty) + "|" + category.Substring("sketchids:".Length) + "|";
                foreach (KeyValuePair<string, (string Kind, object Entity)> e in SketchIds.Where(e => e.Key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
                    names.Add(e.Key.Substring(prefix.Length) + "=" + e.Value.Kind);
                return names;
            }
            if (category == "subtype")
            {
                if (IsSheetMetal(d))
                    names.Add(CreateTools.SheetMetalTag);
                if (IsWeldment(d))
                    names.Add(CreateTools.WeldmentTag);
                return names;
            }

            dynamic? cd = KindOf(d) switch
            {
                "part" => ((Inv.PartDocument)d).ComponentDefinition,
                "assembly" => ((Inv.AssemblyDocument)d).ComponentDefinition,
                _ => null
            };
            if (cd is null)
                return names;
            IEnumerable<object> items = category switch
            {
                "feature" => Enumerate(cd.Features),
                "sketch" => Enumerate(cd.Sketches),
                "workplane" => Enumerate(cd.WorkPlanes),
                "workaxis" => Enumerate(cd.WorkAxes),
                "occurrence" => KindOf(d) == "assembly" ? Enumerate(cd.Occurrences) : Enumerable.Empty<object>(),
                "parameter" => Enumerate(cd.Parameters),
                _ => Enumerable.Empty<object>()
            };
            foreach (object item in items)
            {
                string? n = Safe(() => (string?)((dynamic)item).Name, null);
                if (n is not null)
                    names.Add(n);
            }
            return names;
        }

        private static IEnumerable<object> Enumerate(object collection)
        {
            foreach (object o in (System.Collections.IEnumerable)collection)
                yield return o;
        }

        public bool IsDirty(object document) => Safe(() => ((Inv._Document)document).Dirty, false);

        public IDisposable Silent()
        {
            bool previous = Safe(() => _app.SilentOperation, false);
            _app.SilentOperation = true;
            return new Restore(() => _app.SilentOperation = previous);
        }

        public object CreateDocument(bool assembly, bool visible) =>
            _app.Documents.Add(assembly ? Inv.DocumentTypeEnum.kAssemblyDocumentObject : Inv.DocumentTypeEnum.kPartDocumentObject, "", visible);

        public object Open(string path, bool visible) => _app.Documents.Open(path, visible);

        public void SaveAs(object document, string path, bool copy) => ((Inv._Document)document).SaveAs(path, copy);

        public void Save(object document) => ((Inv._Document)document).Save2(false);

        public void Close(object document) => ((Inv._Document)document).Close(true);

        // ================================================================== transactions

        public object StartGlobalTransaction(object anchor, string name) =>
            _app.TransactionManager.StartGlobalTransaction((Inv._Document)anchor, name);

        public int TransactionId(object transaction) => ((Inv.Transaction)transaction).Id;

        public void EndTransaction(object transaction) => ((Inv.Transaction)transaction).End();

        public void AbortTransaction(object transaction) => ((Inv.Transaction)transaction).Abort();

        /// <summary>Highest id in Inventor's committed (undoable) list: ids grow with each transaction.</summary>
        public int? LastCommittedTransactionId()
        {
            Inv.TransactionsEnumerator committed = _app.TransactionManager.CommittedTransactions;
            int? max = null;
            for (int i = 1; i <= committed.Count; i++)
            {
                int id = committed[i].Id;
                if (max is null || id > max)
                    max = id;
            }
            return max;
        }

        public void UndoLast() => _app.TransactionManager.UndoTransaction();

        // ================================================================== modelling

        public JsonObject Model(string op, object document, JsonObject x, object? related)
        {
            try
            {
                return op switch
                {
                    "create_sketch" => CreateSketch(Part(document), x),
                    "add_sketch_entities" => AddEntities(Part(document), x),
                    "add_sketch_constraints" => AddConstraints(Part(document), x),
                    "add_sketch_dimensions" => AddDimensions(Part(document), x),
                    "extrude" => Extrude(Part(document), x),
                    "revolve" => Revolve(Part(document), x),
                    "hole" => Hole(Part(document), x),
                    "fillet" or "chamfer" => EdgeFeature(op, Part(document), x),
                    "create_work_plane" => WorkPlane(Part(document), x),
                    "sheet_metal_convert" => SheetConvert(document, x),
                    "sheet_metal_face" => SheetFace(document, x),
                    "sheet_metal_contour_flange" => SheetContourFlange(document, x),
                    "sheet_metal_flange" => SheetFlange(document, x),
                    "sheet_metal_cut" => SheetCut(document, x),
                    "sheet_metal_corner_round" => SheetCornerRound(document, x),
                    "sheet_metal_flat_pattern" => SheetFlatPattern(document, x),
                    "create_drawing" => CreateDrawing(document, x),
                    "fastener_insert" => FastenerInsert(document, x),
                    "circular_edge_info" => CircularEdgeInfo(document, x),
                    "weldment_convert" => WeldmentConvert(document, x),
                    "weld_fillet_native" => WeldFilletNative(document, x),
                    "weld_symbol_add" => WeldSymbolAdd(document, x),
                    "frame_cut" => FrameCut(document, x),
                    "piping_connections" => PipingConnections(x),
                    "keyway_cut" => KeywayCut(document, x),
                    "shaft_part" => ShaftPart(x),
                    "spring_part" => SpringPart(x),
                    "spur_gear_part" => SpurGearPart(x),
                    "spline_cut" => SplineCut(document, x),
                    "outline_part" => OutlinePart(x),
                    "revolve_part" => RevolvePart(x),
                    "groove_cut" => GrooveCut(document, x),
                    "loft_gap_part" => LoftGapPart(x),
                    "worm_part" => WormPart(x),
                    "cylinder_cam_part" => CylinderCamPart(x),
                    "set_user_parameters" => UserParameters(document, x),
                    "set_iproperties" => IProperties(document, x),
                    "add_occurrence" => Place(document, x, related),
                    "content_center_member" => ContentCenterMember(x),
                    _ => throw new ToolException($"Unknown modelling operation '{op}'.", BridgeErrorCodes.InternalError)
                };
            }
            catch (COMException ex)
            {
                throw new ToolException($"Inventor rejected {op}: {ex.Message}", BridgeErrorCodes.InventorError);
            }
        }

        private static Inv.PartComponentDefinition Part(object document) => ((Inv.PartDocument)document).ComponentDefinition;

        private Inv.Point2d P(JsonNode? xy) => _app.TransientGeometry.CreatePoint2d((double)xy![0]!, (double)xy[1]!);

        private static Inv.PlanarSketch Sketch(Inv.PartComponentDefinition cd, JsonObject x) =>
            cd.Sketches[(string)x["sketch"]!];

        private static object Plane(Inv.PartComponentDefinition cd, string plane) => plane switch
        {
            "YZ" => cd.WorkPlanes[1],
            "XZ" => cd.WorkPlanes[2],
            "XY" => cd.WorkPlanes[3],
            _ => cd.WorkPlanes[plane]
        };

        private object Axis(Inv.PartComponentDefinition cd, JsonObject x, string axis) => axis switch
        {
            "X" => cd.WorkAxes[1],
            "Y" => cd.WorkAxes[2],
            "Z" => cd.WorkAxes[3],
            _ when axis.StartsWith("sketch:", StringComparison.Ordinal) => Ref(Sketch(cd, x), x, axis.Substring(7)),
            _ => cd.WorkAxes[axis]
        };

        private JsonObject CreateSketch(Inv.PartComponentDefinition cd, JsonObject x)
        {
            Inv.PlanarSketch sk = cd.Sketches.Add(Plane(cd, (string)x["plane"]!), false);
            sk.Name = (string)x["name"]!;
            string prefix = (string)x["_doc"]! + "|" + sk.Name + "|";
            foreach (string stale in SketchIds.Keys.Where(k => k.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).ToList())
                SketchIds.Remove(stale);
            return new JsonObject { ["sketch"] = sk.Name, ["plane"] = (string)x["plane"]! };
        }

        private JsonObject AddEntities(Inv.PartComponentDefinition cd, JsonObject x)
        {
            Inv.PlanarSketch sk = Sketch(cd, x);
            string prefix = (string)x["_doc"]! + "|" + sk.Name + "|";
            int added = 0;
            foreach (JsonNode? node in (JsonArray)x["entities"]!)
            {
                var e = (JsonObject)node!;
                string type = (string)e["type"]!;
                object entity;
                var parts = new List<object>();
                switch (type)
                {
                    case "line":
                        entity = sk.SketchLines.AddByTwoPoints(P(e["start"]), P(e["end"]));
                        parts.Add(entity);
                        break;
                    case "circle":
                        entity = sk.SketchCircles.AddByCenterRadius(P(e["center"]), (double)e["radius"]!);
                        parts.Add(entity);
                        break;
                    case "arc":
                        entity = e["mid"] is not null
                            ? sk.SketchArcs.AddByThreePoints(P(e["start"]), P(e["mid"]), P(e["end"]))
                            : sk.SketchArcs.AddByCenterStartEndPoint(P(e["center"]), P(e["start"]), P(e["end"]), (bool)e["ccw"]!);
                        parts.Add(entity);
                        break;
                    case "rectangle":
                        Inv.SketchEntitiesEnumerator lines = sk.SketchLines.AddAsTwoPointRectangle(P(e["corner1"]), P(e["corner2"]));
                        foreach (object l in lines)
                            parts.Add(l);
                        entity = parts;
                        break;
                    case "polyline":
                        var pts = (JsonArray)e["points"]!;
                        Inv.SketchLine first = sk.SketchLines.AddByTwoPoints(P(pts[0]), P(pts[1]));
                        Inv.SketchLine last = first;
                        parts.Add(first);
                        for (int i = 2; i < pts.Count; i++)
                        {
                            last = sk.SketchLines.AddByTwoPoints(last.EndSketchPoint, P(pts[i]));
                            parts.Add(last);
                        }
                        if ((bool)e["closed"]!)
                            parts.Add(sk.SketchLines.AddByTwoPoints(last.EndSketchPoint, first.StartSketchPoint));
                        entity = parts;
                        break;
                    default: // point
                        entity = sk.SketchPoints.Add(P(e["at"]), (bool)e["hole_center"]!);
                        parts.Add(entity);
                        break;
                }
                if ((bool)e["construction"]!)
                {
                    foreach (object p in parts)
                        ((dynamic)p).Construction = true;
                }
                string? id = (string?)e["id"];
                if (id is not null)
                    SketchIds[prefix + id] = (type, entity);
                added += parts.Count;
            }
            return new JsonObject { ["sketch"] = sk.Name, ["entitiesAdded"] = added };
        }

        /// <summary>Resolves a sketch reference (validated by OpPlanners) to an Inventor sketch entity.</summary>
        private object Ref(Inv.PlanarSketch sk, JsonObject x, string reference)
        {
            string[] parts = reference.Split('.');
            object entity;
            string? point = null;
            int colon = parts[0].IndexOf(':');
            if (colon > 0)
            {
                string kind = parts[0].Substring(0, colon);
                int n = int.Parse(parts[0].Substring(colon + 1), CultureInfo.InvariantCulture);
                entity = kind switch
                {
                    "line" => sk.SketchLines[n],
                    "circle" => sk.SketchCircles[n],
                    "arc" => sk.SketchArcs[n],
                    _ => sk.SketchPoints[n]
                };
                point = parts.Length > 1 ? parts[1] : null;
            }
            else
            {
                string key = (string)x["_doc"]! + "|" + sk.Name + "|" + parts[0];
                if (!SketchIds.TryGetValue(key, out (string Kind, object Entity) known))
                    throw new ToolException($"Sketch '{sk.Name}' has no entity id '{parts[0]}' in this session.");
                entity = known.Entity;
                int next = 1;
                if (entity is List<object> list)
                {
                    int seg = int.Parse(parts[1], CultureInfo.InvariantCulture);
                    if (seg > list.Count)
                        throw new ToolException($"'{parts[0]}' has {list.Count} segments, not {seg}.");
                    entity = list[seg - 1];
                    next = 2;
                }
                point = parts.Length > next ? parts[next] : null;
            }
            if (point is null)
                return entity;
            dynamic d = entity;
            return point switch
            {
                "start" => d.StartSketchPoint,
                "end" => d.EndSketchPoint,
                "center" => d.CenterSketchPoint,
                _ => throw new ToolException($"'{reference}': unknown point '{point}'.")
            };
        }

        private JsonObject AddConstraints(Inv.PartComponentDefinition cd, JsonObject x)
        {
            Inv.PlanarSketch sk = Sketch(cd, x);
            dynamic gc = sk.GeometricConstraints;
            int i = 0;
            foreach (JsonNode? node in (JsonArray)x["constraints"]!)
            {
                var c = (JsonObject)node!;
                string type = (string)c["type"]!;
                object a = Ref(sk, x, (string)c["a"]!);
                object? b = c["b"] is null ? null : Ref(sk, x, (string)c["b"]!);
                try
                {
                    switch (type)
                    {
                        case "horizontal": gc.AddHorizontal(a); break;
                        case "vertical": gc.AddVertical(a); break;
                        case "fixed": gc.AddGround(a); break;
                        case "coincident": gc.AddCoincident(a, b); break;
                        case "parallel": gc.AddParallel(a, b); break;
                        case "perpendicular": gc.AddPerpendicular(a, b); break;
                        case "tangent": gc.AddTangent(a, b); break;
                        case "equal":
                            if (a is Inv.SketchLine && b is Inv.SketchLine)
                                gc.AddEqualLength(a, b);
                            else
                                gc.AddEqualRadius(a, b);
                            break;
                    }
                }
                catch (Exception ex) when (ex is COMException || ex is ArgumentException || ex is Microsoft.CSharp.RuntimeBinder.RuntimeBinderException)
                {
                    throw new ToolException($"constraints[{i}] ({type} {c["a"]}{(b is null ? "" : " " + c["b"])}) was rejected by Inventor: {ex.Message}", BridgeErrorCodes.InventorError);
                }
                i++;
            }
            return new JsonObject { ["sketch"] = sk.Name, ["constraintsAdded"] = i };
        }

        private JsonObject AddDimensions(Inv.PartComponentDefinition cd, JsonObject x)
        {
            Inv.PlanarSketch sk = Sketch(cd, x);
            dynamic dc = sk.DimensionConstraints;
            int i = 0;
            var values = new JsonArray();
            foreach (JsonNode? node in (JsonArray)x["dimensions"]!)
            {
                var d = (JsonObject)node!;
                string type = (string)d["type"]!;
                object a = Ref(sk, x, (string)d["a"]!);
                object? b = d["b"] is null ? null : Ref(sk, x, (string)d["b"]!);
                bool driven = (bool)d["driven"]!;
                Inv.Point2d text = d["text_at"] is not null ? P(d["text_at"]) : DefaultTextPoint(a, b);
                dynamic dim;
                try
                {
                    dim = type switch
                    {
                        "distance" => dc.AddTwoPointDistance(a, b, (string)d["orientation"]! switch
                        {
                            "horizontal" => Inv.DimensionOrientationEnum.kHorizontalDim,
                            "vertical" => Inv.DimensionOrientationEnum.kVerticalDim,
                            _ => Inv.DimensionOrientationEnum.kAlignedDim
                        }, text, driven),
                        "radius" => dc.AddRadius(a, text, driven),
                        "diameter" => dc.AddDiameter(a, text, driven),
                        _ => dc.AddTwoLineAngle(a, b, text, driven)
                    };
                    string? value = (string?)d["value"];
                    if (value is not null && !driven)
                        dim.Parameter.Expression = value;
                }
                catch (Exception ex) when (ex is COMException || ex is ArgumentException || ex is Microsoft.CSharp.RuntimeBinder.RuntimeBinderException)
                {
                    throw new ToolException($"dimensions[{i}] ({type} {d["a"]}{(b is null ? "" : " " + d["b"])}) was rejected by Inventor (over-constrained or invalid): {ex.Message}", BridgeErrorCodes.InventorError);
                }
                values.Add(Safe(() => (string?)dim.Parameter.Expression, null));
                i++;
            }
            sk.Solve();
            return new JsonObject { ["sketch"] = sk.Name, ["dimensionsAdded"] = i, ["expressions"] = values };
        }

        private Inv.Point2d DefaultTextPoint(object a, object? b)
        {
            double[] pa = Where(a), pb = b is null ? pa : Where(b);
            return _app.TransientGeometry.CreatePoint2d((pa[0] + pb[0]) / 2 + 0.5, (pa[1] + pb[1]) / 2 + 0.5);
        }

        private static double[] Where(object entity)
        {
            dynamic e = entity;
            dynamic? g = Safe<object?>(() => (object?)e.Geometry, null);
            if (g is null)
                return new[] { 0.0, 0.0 };
            object? p = Safe<object?>(() => (object?)g.Center, null) ?? Safe<object?>(() => (object?)g.MidPoint, null) ?? Safe<object?>(() => (object?)g.StartPoint, null);
            dynamic q = p ?? g;
            return new[] { Safe(() => (double)q.X, 0.0), Safe(() => (double)q.Y, 0.0) };
        }

        // ================================================================== features

        private static Inv.PartFeatureExtentDirectionEnum Dir(string direction) => direction switch
        {
            "negative" => Inv.PartFeatureExtentDirectionEnum.kNegativeExtentDirection,
            "symmetric" => Inv.PartFeatureExtentDirectionEnum.kSymmetricExtentDirection,
            _ => Inv.PartFeatureExtentDirectionEnum.kPositiveExtentDirection
        };

        private static Inv.PartFeatureOperationEnum Op(string operation) => operation switch
        {
            "join" => Inv.PartFeatureOperationEnum.kJoinOperation,
            "cut" => Inv.PartFeatureOperationEnum.kCutOperation,
            "intersect" => Inv.PartFeatureOperationEnum.kIntersectOperation,
            _ => Inv.PartFeatureOperationEnum.kNewBodyOperation
        };

        private static string Deg(double degrees) => degrees.ToString("R", CultureInfo.InvariantCulture) + " deg";

        private JsonObject Extrude(Inv.PartComponentDefinition cd, JsonObject x)
        {
            Inv.PlanarSketch sk = Sketch(cd, x);
            Inv.Profile profile = sk.Profiles.AddForSolid();
            object feature = cd.Features.ExtrudeFeatures.AddByDistanceExtent(profile, (double)x["distance_cm"]!,
                Dir((string)x["direction"]!), Op((string)x["operation"]!), Deg((double)x["taper_deg"]!));
            return Finish(cd, feature, x);
        }

        private JsonObject Revolve(Inv.PartComponentDefinition cd, JsonObject x)
        {
            Inv.PlanarSketch sk = Sketch(cd, x);
            Inv.Profile profile = sk.Profiles.AddForSolid();
            object axis = Axis(cd, x, (string)x["axis"]!);
            double angle = (double)x["angle_deg"]!;
            object feature = angle >= 360
                ? cd.Features.RevolveFeatures.AddFull(profile, axis, Op((string)x["operation"]!))
                : cd.Features.RevolveFeatures.AddByAngle(profile, axis, Deg(angle), Dir((string)x["direction"]!), Op((string)x["operation"]!));
            return Finish(cd, feature, x);
        }

        private JsonObject Hole(Inv.PartComponentDefinition cd, JsonObject x)
        {
            Inv.PlanarSketch sk = Sketch(cd, x);
            Inv.ObjectCollection centers = _app.TransientObjects.CreateObjectCollection();
            var refs = (JsonArray)x["centers"]!;
            if (refs.Count == 0)
            {
                foreach (Inv.SketchPoint p in sk.SketchPoints)
                {
                    if (p.HoleCenter)
                        centers.Add(p);
                }
            }
            else
            {
                foreach (JsonNode? r in refs)
                    centers.Add(Ref(sk, x, (string)r!));
            }
            if (centers.Count == 0)
                throw new ToolException($"Sketch '{sk.Name}' has no hole-center points; add points with hole_center=true or pass 'centers'.");
            object placement = cd.Features.HoleFeatures.CreateSketchPlacementDefinition(centers);
            double diameter = (double)x["diameter_cm"]!;
            object feature = (bool)x["through_all"]!
                ? cd.Features.HoleFeatures.AddDrilledByThroughAllExtent(placement, diameter, Dir((string)x["direction"]!))
                : cd.Features.HoleFeatures.AddDrilledByDistanceExtent(placement, diameter, (double)x["depth_cm"]!, Dir((string)x["direction"]!));
            JsonObject r2 = Finish(cd, feature, x);
            r2["holes"] = centers.Count;
            return r2;
        }

        private JsonObject EdgeFeature(string op, Inv.PartComponentDefinition cd, JsonObject x)
        {
            Inv.EdgeCollection edges = EdgeSelection.Select(_app, cd, (JsonObject)x["edges"]!, null);
            int max = (int)x["max_edges"]!;
            if (edges.Count == 0)
                throw new ToolException($"No edge matches {x["edges"]!.ToJsonString()}.");
            if (edges.Count > max)
                throw new ToolException($"{edges.Count} edges match {x["edges"]!.ToJsonString()}, more than max_edges={max}.");
            double size = (double)x["size_cm"]!;
            object feature = op == "fillet"
                ? cd.Features.FilletFeatures.AddSimple(edges, size)
                : cd.Features.ChamferFeatures.AddUsingDistance(edges, size);
            JsonObject r = Finish(cd, feature, x);
            r["edges"] = edges.Count;
            return r;
        }

        private JsonObject WorkPlane(Inv.PartComponentDefinition cd, JsonObject x)
        {
            Inv.WorkPlane wp;
            switch ((string)x["mode"]!)
            {
                case "offset":
                    wp = cd.WorkPlanes.AddByPlaneAndOffset(Plane(cd, (string)x["plane"]!), (double)x["offset_cm"]!, false);
                    break;
                case "angle":
                    wp = cd.WorkPlanes.AddByLinePlaneAndAngle(Axis(cd, x, (string)x["axis"]!), Plane(cd, (string)x["plane"]!), Deg((double)x["angle_deg"]!), false);
                    break;
                default:
                    var p = (JsonArray)x["points_cm"]!;
                    var points = new object[3];
                    for (int i = 0; i < 3; i++)
                    {
                        dynamic wpt = ((dynamic)cd.WorkPoints).AddFixed(_app.TransientGeometry.CreatePoint((double)p[3 * i]!, (double)p[3 * i + 1]!, (double)p[3 * i + 2]!), false);
                        wpt.Visible = false;
                        points[i] = wpt;
                    }
                    wp = cd.WorkPlanes.AddByThreePoints(points[0], points[1], points[2], false);
                    break;
            }
            wp.Name = (string)x["name"]!;
            wp.Visible = (bool)x["visible"]!;
            return new JsonObject { ["workPlane"] = wp.Name };
        }

        /// <summary>Health as the enum name. Late-bound reads return the enum as a boxed int (11778 = kUpToDateHealth).</summary>
        internal static string? HealthName(object? raw) => raw switch
        {
            null => null,
            int i => ((Inv.HealthStatusEnum)i).ToString(),
            _ => raw.ToString()
        };

        /// <summary>Names the feature (late-bound, works for every feature type) and checks its health.</summary>
        private static JsonObject Finish(Inv.PartComponentDefinition cd, object feature, JsonObject x)
        {
            dynamic f = feature;
            string? name = (string?)x["name"];
            if (name is not null)
            {
                try
                {
                    f.Name = name;
                }
                catch (Exception ex) when (ex is COMException || ex is ArgumentException || ex is Microsoft.CSharp.RuntimeBinder.RuntimeBinderException)
                {
                    throw new ToolException($"Inventor refused the feature name '{name}': {ex.Message}", BridgeErrorCodes.InventorError);
                }
            }
            string? health = Safe(() => HealthName((object?)f.HealthStatus), (string?)null);
            if (health is not null && health != "kUpToDateHealth")
                throw new ToolException($"Feature '{Safe(() => (string?)f.Name, name)}' was created but its health is {health}.", BridgeErrorCodes.InventorError);
            return new JsonObject
            {
                ["feature"] = Safe(() => (string?)f.Name, name),
                ["bodies"] = Safe(() => (int?)cd.SurfaceBodies.Count, null),
                ["health"] = health
            };
        }

        // ================================================================== parameters, iProperties

        private static JsonObject UserParameters(object document, JsonObject x)
        {
            Inv.Parameters parameters = GetParameters((Inv._Document)document);
            Inv.UserParameters user = parameters.UserParameters;
            int created = 0, updated = 0;
            foreach (JsonNode? node in (JsonArray)x["parameters"]!)
            {
                var p = (JsonObject)node!;
                string name = (string)p["name"]!, expression = (string)p["expression"]!;
                Inv.UserParameter? existing = Safe(() => (Inv.UserParameter?)user[name], null);
                try
                {
                    if (existing is not null)
                    {
                        existing.Expression = expression;
                        updated++;
                    }
                    else
                    {
                        if (Safe(() => parameters[name] is not null, false))
                            throw new ToolException($"'{name}' is a model or reference parameter; use set_parameter to change it.");
                        existing = user.AddByExpression(name, expression, (string)p["units"]!);
                        created++;
                    }
                    string? comment = (string?)p["comment"];
                    if (comment is not null)
                        existing.Comment = comment;
                }
                catch (Exception ex) when (ex is COMException || ex is ArgumentException)
                {
                    throw new ToolException($"Inventor rejected parameter '{name}' = '{expression}': {ex.Message}", BridgeErrorCodes.InventorError);
                }
            }
            ((Inv._Document)document).Update();
            return new JsonObject { ["created"] = created, ["updated"] = updated };
        }

        private static JsonObject IProperties(object document, JsonObject x)
        {
            Inv.PropertySets sets = ((Inv._Document)document).PropertySets;
            void Set(string set, string prop, string value) => sets[set][prop].Value = value;
            if (x["part_number"] is not null) Set("Design Tracking Properties", "Part Number", (string)x["part_number"]!);
            if (x["description"] is not null) Set("Design Tracking Properties", "Description", (string)x["description"]!);
            if (x["revision"] is not null) Set("Inventor Summary Information", "Revision Number", (string)x["revision"]!);
            int custom = 0;
            if (x["custom"] is JsonObject c)
            {
                Inv.PropertySet user = sets["Inventor User Defined Properties"];
                foreach (KeyValuePair<string, JsonNode?> p in c)
                {
                    Inv.Property? existing = Safe(() => (Inv.Property?)user[p.Key], null);
                    if (existing is not null)
                        existing.Value = (string)p.Value!;
                    else
                        user.Add((string)p.Value!, p.Key);
                    custom++;
                }
            }
            return new JsonObject { ["set"] = x.Count - 1 - (x["custom"] is null ? 0 : 1) + custom };
        }

        // ================================================================== assemblies

        private JsonObject Place(object assembly, JsonObject x, object? definitionDocument)
        {
            var asm = (Inv.AssemblyDocument)assembly;
            var frame = ((JsonArray)x["frame"]!).Select(n => (double)n!).ToArray();
            string name = (string)x["name"]!;
            Inv.Matrix m = _app.TransientGeometry.CreateMatrix(); // identity
            for (int r = 0; r < 3; r++)
            {
                for (int c = 0; c < 4; c++)
                    m.set_Cell(r + 1, c + 1, frame[r * 4 + c]);
            }

            Inv.ComponentOccurrences occurrences = asm.ComponentDefinition.Occurrences;
            Inv.ComponentOccurrence occ;
            if (definitionDocument is not null)
            {
                var defDoc = (Inv._Document)definitionDocument;
                object definition = defDoc.DocumentType == Inv.DocumentTypeEnum.kAssemblyDocumentObject
                    ? ((Inv.AssemblyDocument)defDoc).ComponentDefinition
                    : ((Inv.PartDocument)defDoc).ComponentDefinition;
                occ = (Inv.ComponentOccurrence)((dynamic)occurrences).AddByComponentDefinition(definition, m);
            }
            else
            {
                occ = occurrences.Add((string)x["definition_file"]!, m);
            }

            try
            {
                occ.Name = name;
            }
            catch (Exception ex) when (ex is COMException || ex is ArgumentException)
            {
                throw new ToolException($"Inventor refused the occurrence name '{name}': {ex.Message}", BridgeErrorCodes.InventorError);
            }
            if ((bool)x["grounded"]!)
                occ.Grounded = true;

            Inv.Matrix placed = occ.Transformation;
            double deviation = 0;
            for (int r = 0; r < 3; r++)
            {
                for (int c = 0; c < 4; c++)
                    deviation = Math.Max(deviation, Math.Abs(placed.get_Cell(r + 1, c + 1) - frame[r * 4 + c]));
            }
            if (deviation > MatrixTolerance)
                throw new ToolException($"Occurrence '{name}' was placed with a transform that differs from the requested one by {deviation:G3}.", BridgeErrorCodes.InventorError);

            return new JsonObject
            {
                ["occurrence"] = Safe(() => occ.Name, name),
                ["translationCm"] = new JsonArray(Num(placed.get_Cell(1, 4)), Num(placed.get_Cell(2, 4)), Num(placed.get_Cell(3, 4))),
                ["maxMatrixDeviation"] = deviation,
                ["grounded"] = Safe(() => (bool?)occ.Grounded, null)
            };
        }

        // ================================================================== Content Center

        public string ResolveContentCenterRow(string[] categoryPath, string family, IReadOnlyList<(string Column, string Value)> row)
        {
            Inv.ContentFamily f = ContentCenterLookup.Family(ContentCenterLookup.Node(_app, categoryPath), family);
            List<(int Index, Inv.ContentTableRow Row)> rows = ContentCenterLookup.Match(f, row);
            if (rows.Count != 1)
                throw new ToolException($"'row' matches {rows.Count} rows of '{family}'; it must match exactly one (see list_content_center).");
            string? designation = Safe(() => (string?)((dynamic)rows[0].Row)[f.DesignationColumn].Value, null);
            return $"row {rows[0].Index}" + (string.IsNullOrEmpty(designation) ? string.Empty : $": {designation}");
        }

        /// <summary>Creates the member as a custom part at x.file (so the write stays in the allowlisted folder).</summary>
        private JsonObject ContentCenterMember(JsonObject x)
        {
            string[] path = ((JsonArray)x["category_path"]!).Select(n => (string)n!).ToArray();
            string familyName = (string)x["family"]!;
            var row = ((JsonObject)x["row"]!).Select(p => (p.Key, (string)p.Value!)).ToList();
            string file = (string)x["file"]!;
            Inv.ContentFamily family = ContentCenterLookup.Family(ContentCenterLookup.Node(_app, path), familyName);
            List<(int Index, Inv.ContentTableRow Row)> rows = ContentCenterLookup.Match(family, row);
            if (rows.Count != 1)
                throw new ToolException($"'row' matches {rows.Count} rows of '{familyName}' now; it must match exactly one.");

            // Custom columns (e.g. B_L, the cut length of a Structural Shapes member) in the column's own units.
            object custom = Type.Missing;
            if (x["custom"] is JsonObject customValues && customValues.Count > 0)
            {
                Inv.NameValueMap map = _app.TransientObjects.CreateNameValueMap();
                foreach (KeyValuePair<string, JsonNode?> p in customValues)
                    map.Add(p.Key, (double)p.Value!);
                custom = map;
            }
            // CreateMember fails (E_FAIL) when the target file exists. The caller (WriteFile) has already
            // backed up a replaced file, so the old copy can go, unless Inventor still has it loaded.
            if (System.IO.File.Exists(file))
            {
                foreach (Inv._Document open in _app.Documents)
                    if (string.Equals(open.FullFileName, file, StringComparison.OrdinalIgnoreCase))
                        throw new ToolException($"'{file}' is still loaded in Inventor; close the documents that use it before replacing it.", BridgeErrorCodes.InventorError);
                System.IO.File.Delete(file);
            }
            string created = family.CreateMember(rows[0].Row, out Inv.MemberManagerErrorsEnum reason, out string message,
                Inv.ContentMemberRefreshEnum.kUseDefaultRefreshSetting, true, file, custom, Type.Missing);
            if (reason != Inv.MemberManagerErrorsEnum.kMemberManagerNoError)
                throw new ToolException($"Content Center could not create the member: {reason} {message}", BridgeErrorCodes.InventorError);
            if (!string.Equals(System.IO.Path.GetFullPath(created), file, StringComparison.OrdinalIgnoreCase))
                throw new ToolException($"Content Center wrote '{created}' instead of '{file}'; refusing to use a file outside the allowlisted folder.", BridgeErrorCodes.PathNotAllowed);
            return new JsonObject { ["file"] = created, ["row"] = rows[0].Index };
        }

        // ================================================================== existing tools, export

        public JsonObject ExistingTool(string tool, JsonObject arguments, IReadOnlyDictionary<string, object> batchDocuments)
        {
            InvHelp.BatchDocuments = batchDocuments;
            try
            {
                WritePlan plan = WriteTools.Planners[tool](_app, (JsonObject)arguments.DeepClone());
                Inv._Document? doc = plan.Document;
                string? blocked = doc is null ? null : Safety.WhyNotWritable(doc);
                if (blocked is not null)
                    throw new ToolException($"Refused: {blocked}.", BridgeErrorCodes.DocumentReadOnly);
                return plan.Apply();
            }
            finally
            {
                InvHelp.BatchDocuments = null;
            }
        }

        public void Export(string format, object document, string path)
        {
            switch (format)
            {
                case "ipt":
                case "iam":
                    ((Inv._Document)document).SaveAs(path, true);
                    return;
                case "step":
                    Translate(StepTranslator, document, path, options => options.set_Value("ApplicationProtocolType", 3));
                    return;
                case "pdf":
                    Translate(PdfTranslator, document, path, options => options.set_Value("Sheet_Range", Inv.PrintRangeEnum.kPrintAllSheets));
                    return;
                case "dwg":
                    Translate(DwgTranslator, document, path, null);
                    return;
                case "dxf":
                    ExportFlatPatternDxf(document, path);
                    return;
                default:
                    throw new ToolException($"Unknown export format '{format}'.", BridgeErrorCodes.InternalError);
            }
        }

        private void Translate(string translatorId, object document, string path, Action<Inv.NameValueMap>? configure)
        {
            object addIn = _app.ApplicationAddIns.get_ItemById(translatorId)
                ?? throw new ToolException($"Inventor translator {translatorId} is not available.", BridgeErrorCodes.InventorError);
            dynamic translator = addIn;
            if (!(bool)translator.Activated)
                translator.Activate();
            Inv.TranslationContext context = _app.TransientObjects.CreateTranslationContext();
            context.Type = Inv.IOMechanismEnum.kFileBrowseIOMechanism;
            Inv.NameValueMap options = _app.TransientObjects.CreateNameValueMap();
            // HasSaveCopyAsOptions is a COM property with arguments: the C# binder of 'dynamic' cannot call it
            // (it looks for a get_ method), so read it through IDispatch.
            object has = addIn.GetType().InvokeMember("HasSaveCopyAsOptions", System.Reflection.BindingFlags.GetProperty,
                null, addIn, new object[] { document, context, options })!;
            if ((bool)has)
                configure?.Invoke(options);
            Inv.DataMedium medium = _app.TransientObjects.CreateDataMedium();
            medium.FileName = path;
            translator.SaveCopyAs(document, context, options, medium);
            if (!System.IO.File.Exists(path))
                throw new ToolException($"The translator reported success but '{path}' was not written.", BridgeErrorCodes.InventorError);
        }

        private sealed class Restore : IDisposable
        {
            private Action? _undo;
            public Restore(Action undo) { _undo = undo; }

            public void Dispose()
            {
                Action? undo = _undo;
                _undo = null;
                try { undo?.Invoke(); } catch (COMException) { }
            }
        }
    }

    /// <summary>Read-only Content Center navigation shared by place_content_center_part and list_content_center.</summary>
    internal static class ContentCenterLookup
    {
        public static Inv.ContentTreeViewNode Node(Inv.Application app, IReadOnlyList<string> path)
        {
            Inv.ContentTreeViewNode node;
            try
            {
                node = app.ContentCenter.TreeViewTopNode;
            }
            catch (COMException ex)
            {
                throw new ToolException("Content Center is not available in this session (libraries not configured in the active project, or the add-in is not loaded): " + ex.Message, BridgeErrorCodes.InventorError);
            }
            for (int i = 0; i < path.Count; i++)
            {
                Inv.ContentTreeViewNode? next = null;
                var names = new List<string>();
                foreach (Inv.ContentTreeViewNode child in node.ChildNodes)
                {
                    string n = Safe(() => child.DisplayName, "?");
                    names.Add(n);
                    if (string.Equals(n, path[i], StringComparison.OrdinalIgnoreCase))
                        next = child;
                }
                node = next ?? throw new ToolException(
                    $"Content Center category '{path[i]}' not found under '{(i == 0 ? "(top)" : path[i - 1])}'. Available: {string.Join(", ", names.Take(40))}.");
            }
            return node;
        }

        public static Inv.ContentFamily Family(Inv.ContentTreeViewNode node, string family)
        {
            var names = new List<string>();
            foreach (Inv.ContentFamily f in node.Families)
            {
                string n = Safe(() => f.DisplayName, "?");
                names.Add(n);
                if (string.Equals(n, family, StringComparison.OrdinalIgnoreCase))
                    return f;
            }
            throw new ToolException($"Content Center family '{family}' not found in '{Safe(() => node.DisplayName, "?")}'. Families: {string.Join(", ", names.Take(40))}.");
        }

        /// <summary>1-based column index by display heading or internal name.</summary>
        public static Dictionary<string, int> Columns(Inv.ContentFamily family)
        {
            var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            int i = 0;
            foreach (Inv.ContentTableColumn c in family.TableColumns)
            {
                i++;
                string? heading = Safe(() => c.DisplayHeading, (string?)null);
                string? internalName = Safe(() => c.InternalName, (string?)null);
                if (heading is not null) map.TryAdd(heading, i);
                if (internalName is not null) map.TryAdd(internalName, i);
            }
            return map;
        }

        public static List<(int Index, Inv.ContentTableRow Row)> Match(Inv.ContentFamily family, IReadOnlyList<(string Column, string Value)> filter)
        {
            Dictionary<string, int> columns = Columns(family);
            var wanted = new List<(int Column, string Value)>();
            foreach ((string column, string value) in filter)
            {
                if (!columns.TryGetValue(column, out int index))
                    throw new ToolException($"Family '{Safe(() => family.DisplayName, "?")}' has no column '{column}'. Columns: {string.Join(", ", columns.Keys.Take(60))}.");
                wanted.Add((index, value.Trim()));
            }
            var rows = new List<(int, Inv.ContentTableRow)>();
            int r = 0;
            foreach (Inv.ContentTableRow row in family.TableRows)
            {
                r++;
                bool ok = true;
                foreach ((int column, string value) in wanted)
                {
                    string cell = Safe(() => row[column].Value, string.Empty) ?? string.Empty;
                    if (!string.Equals(cell.Trim(), value, StringComparison.OrdinalIgnoreCase))
                    {
                        ok = false;
                        break;
                    }
                }
                if (ok)
                    rows.Add((r, row));
            }
            return rows;
        }

        public static JsonObject RowJson(Inv.ContentFamily family, Inv.ContentTableRow row, int index)
        {
            var cells = new JsonObject();
            int i = 0;
            foreach (Inv.ContentTableColumn c in family.TableColumns)
            {
                i++;
                int col = i;
                string heading = Safe(() => c.DisplayHeading, "col" + col) ?? "col" + col;
                if (!cells.ContainsKey(heading))
                    cells[heading] = Safe(() => row[col].Value, (string?)null);
            }
            return new JsonObject { ["row"] = index, ["cells"] = cells };
        }
    }

    /// <summary>Edge selectors of fillet/chamfer and circular edges of add_constraint.</summary>
    internal static class EdgeSelection
    {
        private const double Tolerance = 1e-6;

        /// <summary>
        /// Edges of a part chosen by {box_cm}, {feature, faces} or {named_face}. With
        /// <paramref name="circularOnly"/> = true only circular edges are returned.
        /// </summary>
        public static Inv.EdgeCollection Select(Inv.Application app, Inv.PartComponentDefinition cd, JsonObject selector, bool? circularOnly)
        {
            Inv.EdgeCollection result = app.TransientObjects.CreateEdgeCollection();
            var seen = new HashSet<int>();
            void Take(Inv.Edge e)
            {
                if (circularOnly == true && Safe(() => e.GeometryType != Inv.CurveTypeEnum.kCircleCurve, true))
                    return;
                int key = Safe(() => (int)((dynamic)e).TransientKey, -1);
                if (key == -1 || seen.Add(key))
                    result.Add(e);
            }

            if (selector["box_cm"] is JsonArray b)
            {
                double[] box = b.Select(n => (double)n!).ToArray();
                foreach (Inv.SurfaceBody body in cd.SurfaceBodies)
                {
                    foreach (Inv.Edge e in body.Edges)
                    {
                        if (InBox(e, box))
                            Take(e);
                    }
                }
            }
            else if (selector["feature"] is not null)
            {
                dynamic feature = cd.Features[(string)selector["feature"]!];
                string faces = (string)selector["faces"]!;
                object collection = faces switch
                {
                    "start" => feature.StartFaces,
                    "end" => feature.EndFaces,
                    "side" => feature.SideFaces,
                    _ => feature.Faces
                };
                foreach (Inv.Face f in (System.Collections.IEnumerable)collection)
                {
                    foreach (Inv.Edge e in f.Edges)
                        Take(e);
                }
            }
            else
            {
                string name = (string)selector["named_face"]!;
                Inv.ObjectCollection found = ((Inv.PartDocument)cd.Document).AttributeManager.FindObjects("iLogicEntityNameSet", "iLogicEntityName", name);
                foreach (object o in found)
                {
                    if (o is Inv.Face f)
                    {
                        foreach (Inv.Edge e in f.Edges)
                            Take(e);
                    }
                }
            }
            return result;
        }

        /// <summary>Start, middle and end of the edge all inside the box (cm).</summary>
        public static bool InBox(Inv.Edge edge, double[] box)
        {
            Inv.CurveEvaluator ev = edge.Evaluator;
            ev.GetParamExtents(out double t0, out double t1);
            double[] ts = { t0, (t0 + t1) / 2, t1 };
            double[] pts = new double[9];
            ev.GetPointAtParam(ref ts, ref pts);
            for (int i = 0; i < 3; i++)
            {
                for (int k = 0; k < 3; k++)
                {
                    double v = pts[3 * i + k];
                    if (v < box[k] - Tolerance || v > box[k + 3] + Tolerance)
                        return false;
                }
            }
            return true;
        }
    }
}

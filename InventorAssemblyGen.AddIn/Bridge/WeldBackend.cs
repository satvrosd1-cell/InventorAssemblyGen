// Inventor calls of convert_to_weldment and add_fillet_weld (planning: WeldPlanners.cs). add_fillet_weld
// finds the joint between a member and the parts it sits on (face set 1: the other part's faces it
// touches; face set 2: the member's side faces at those edges) and hands them to Inventor's own Fillet
// Weld command (WeldCommandDriver.cs), so the bead is a real weld in the weldment's Welds group. Main thread only.
#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;
using InventorAssemblyGen.Core.Mcp.Bridge;
using Inv = Inventor;
using static InventorAssemblyGen.AddIn.Bridge.InvHelp;

namespace InventorAssemblyGen.AddIn.Bridge
{
    internal sealed partial class InventorModelBackend
    {
        /// <summary>AssemblyDocument.SubType of a weldment.</summary>
        internal const string WeldmentSubType = "{28EC8354-9024-440F-A8A2-0E0E55D635B0}";

        /// <summary>Attribute set on a weld part made by older versions of add_fillet_weld (still read by weld_report).</summary>
        internal const string WeldAttributeSet = "InventorAssemblyGen.Weld";

        /// <summary>How far into a face the contact probe point sits (cm).</summary>
        private const double ContactProbeCm = 0.02;

        internal static bool IsWeldment(object document) =>
            document is Inv.AssemblyDocument asm &&
            string.Equals(Safe(() => asm.SubType, string.Empty), WeldmentSubType, StringComparison.OrdinalIgnoreCase);

        private JsonObject WeldmentConvert(object document, JsonObject x)
        {
            var asm = (Inv.AssemblyDocument)document;
            bool converted = false;
            if (!IsWeldment(asm))
            {
                asm.SubType = WeldmentSubType;
                converted = true;
            }
            var cd = (Inv.WeldmentComponentDefinition)asm.ComponentDefinition;
            Inv.Asset material = MaterialAsset((Inv._Document)asm, (string)x["weld_material"]!);
            cd.WeldBeadMaterial = material;
            return new JsonObject
            {
                ["weldment"] = true,
                ["converted"] = converted,
                ["weldBeadMaterial"] = Safe(() => (string?)material.DisplayName, null)
            };
        }

        /// <summary>A material by display name: the document's own copy, else copied in from the active library.</summary>
        private Inv.Asset MaterialAsset(Inv._Document target, string name)
        {
            dynamic d = target;
            foreach (Inv.Asset m in (System.Collections.IEnumerable)d.MaterialAssets)
            {
                if (string.Equals(Safe(() => m.DisplayName, string.Empty), name, StringComparison.OrdinalIgnoreCase))
                    return m;
            }
            Inv.AssetLibrary library = _app.ActiveMaterialLibrary;
            foreach (Inv.Asset m in library.MaterialAssets)
            {
                if (string.Equals(Safe(() => m.DisplayName, string.Empty), name, StringComparison.OrdinalIgnoreCase))
                    return m.CopyTo(target, false);
            }
            throw new ToolException($"No material '{name}' in '{Safe(() => library.DisplayName, "the active material library")}'.");
        }

        /// <summary>One weld: one side face of the member (set 1) and the faces of one other part it meets there (set 2).</summary>
        private sealed class Joint
        {
            public Joint(string other, string sideKey, object side)
            {
                Other = other;
                SideKey = sideKey;
                SetOne.Add(side);
            }
            public string Other { get; }
            public string SideKey { get; }
            public readonly List<object> SetOne = new List<object>();
            public readonly List<object> SetTwo = new List<object>();
            public readonly HashSet<string> KeysTwo = new HashSet<string>(StringComparer.Ordinal);
            public readonly List<string> Edges = new List<string>();
            public double LengthCm;
        }

        private JsonObject WeldFilletNative(object document, JsonObject x)
        {
            var asm = (Inv.AssemblyDocument)document;
            if (!IsWeldment(asm))
                throw new ToolException($"'{Safe(() => asm.DisplayName, "the assembly")}' is not a weldment. Call convert_to_weldment first.");
            var cd = (Inv.WeldmentComponentDefinition)asm.ComponentDefinition;
            string member = (string)x["occurrence"]!;
            Inv.ComponentOccurrence occ = FindTopLevelOccurrence(asm, member);
            if (occ.DefinitionDocumentType != Inv.DocumentTypeEnum.kPartDocumentObject)
                throw new ToolException($"'{member}' is an assembly; weld one of its parts from a part occurrence.");
            var pd = (Inv.PartComponentDefinition)occ.Definition;
            double legMm = (double)x["leg_mm"]!;
            int max = (int)x["max_edges"]!;
            string? name = (string?)x["name"];
            double gapCm = ((double?)x["gap_mm"] ?? 0.1) / 10;
            double lengthMm = (double?)x["intermittent_length_mm"] ?? 0;
            double pitchMm = (double?)x["intermittent_pitch_mm"] ?? 0;
            bool staggered = (bool?)x["staggered"] ?? false;
            double startMm = (double?)x["start_offset_mm"] ?? 0;
            double endMm = (double?)x["end_offset_mm"] ?? 0;
            bool symbol = (bool?)x["welding_symbol"] ?? false;
            string? material = (string?)x["weld_material"];
            double[]? box = x["box_cm"] is JsonArray b ? b.Select(n => (double)n!).ToArray() : null;
            if (name is not null && (WeldNames(cd).Contains(name) || FilletWeldJob.IsQueuedName(name)))
                throw new ToolException($"The weldment already has a weld named '{name}'.");

            var warnings = new JsonArray();
            if (material is not null && !((bool?)x["faces_only"] ?? false))
                cd.WeldBeadMaterial = MaterialAsset((Inv._Document)asm, material);
            string beadMaterial = Safe(() => (string?)cd.WeldBeadMaterial.DisplayName, null) ?? "?";
            string memberMaterial = Safe(() => (string?)((Inv.PartDocument)pd.Document).ActiveMaterial.DisplayName, null) ?? "?";
            if (IsAluminium(beadMaterial) != IsAluminium(memberMaterial))
                warnings.Add($"The weld bead material is '{beadMaterial}' but '{member}' is '{memberMaterial}'. Pass weld_material (e.g. 'Steel, Mild, Welded') to change it.");

            // The edges to look at: those in the box, else every edge of the member.
            var edges = new List<Inv.Edge>();
            if (box is not null)
            {
                Inv.EdgeCollection found = EdgeSelection.Select(_app, pd, new JsonObject { ["box_cm"] = new JsonArray(box.Select(v => (JsonNode?)JsonValue.Create(v)).ToArray()) }, null);
                foreach (Inv.Edge e in found)
                    edges.Add(e);
                if (edges.Count == 0)
                    throw new ToolException($"No edge of '{member}' lies in the box [{string.Join(", ", box)}] (cm, part coordinates).");
            }
            else
            {
                foreach (Inv.SurfaceBody body in pd.SurfaceBodies)
                {
                    foreach (Inv.Edge e in body.Edges)
                        edges.Add(e);
                }
            }

            // One weld per member side face and other part: a double fillet on a plate becomes two welds.
            var joints = new Dictionary<string, Joint>(StringComparer.OrdinalIgnoreCase);
            var skipped = new JsonArray();
            int index = 0, used = 0;
            foreach (Inv.Edge e in edges)
            {
                index++;
                if (used >= max)
                {
                    if (box is not null)
                        skipped.Add($"edge {index}: more than max_edges={max}");
                    continue;
                }
                string? why = JointFaces(asm, occ, member, e, gapCm, legMm / 10, out Inv.Face? side, out Inv.FaceProxy? touched, out string? other);
                if (why is not null)
                {
                    // Without a box most edges of a member are nowhere near a joint: only list skipped edges the user picked.
                    // A side flush with the other part's end is a real joint the user expects: always say why it was left out.
                    if (box is not null || why.Contains("flush", StringComparison.Ordinal))
                        skipped.Add($"edge {index}: {why}");
                    continue;
                }
                used++;
                string sideKey = FaceKey(member, side!);
                string key = sideKey + "|" + other;
                if (!joints.TryGetValue(key, out Joint? joint))
                {
                    occ.CreateGeometryProxy(side!, out object sideProxy);
                    joints[key] = joint = new Joint(other!, sideKey, sideProxy);
                }
                joint.Edges.Add($"edge {index}");
                joint.LengthCm += Safe(() =>
                {
                    e.Evaluator.GetParamExtents(out double a0, out double a1);
                    e.Evaluator.GetLengthAtParam(a0, a1, out double len);
                    return len;
                }, 0.0);
                if (joint.KeysTwo.Add(FaceKey(other!, touched!.NativeObject)))
                    joint.SetTwo.Add(touched);
            }
            // Plate ends (a notch or the end of a thin member) give joints only a few mm long: skip them unless asked.
            bool includeEnds = (bool?)x["include_ends"] ?? false;
            if (!includeEnds)
            {
                foreach (KeyValuePair<string, Joint> pair in joints.ToList())
                {
                    if (pair.Value.LengthCm * 10 < 3 * legMm)
                    {
                        skipped.Add($"{string.Join(", ", pair.Value.Edges)}: a joint only {pair.Value.LengthCm * 10:0.#} mm long (a plate end); pass include_ends=true to weld it");
                        joints.Remove(pair.Key);
                    }
                }
            }
            if (joints.Count == 0)
            {
                string reasons = skipped.Count > 0 ? ": " + string.Join("; ", skipped.Select(n => (string)n!)) : string.Empty;
                throw new ToolException($"Found no joint where '{member}' meets another part (gap up to {gapCm * 10:0.##} mm){reasons}. " +
                    "A fillet weld needs an edge between a side face of the member and a face that rests on the other part.");
            }

            var welds = new JsonArray();
            var jobs = new List<FilletWeldJob.Weld>();
            var sideIndex = new Dictionary<string, int>(StringComparer.Ordinal);
            int count = 0;
            foreach (Joint joint in joints.Values)
            {
                count++;
                string? weldName = name is null ? null : joints.Count == 1 ? name : $"{name}-{count}";
                if (!sideIndex.ContainsKey(joint.SideKey))
                    sideIndex[joint.SideKey] = sideIndex.Count;
                // Staggered (ISO 2553 'Z'): every second side starts half a pitch later.
                double start = startMm + (staggered && pitchMm > 0 && sideIndex[joint.SideKey] % 2 == 1 ? pitchMm / 2 : 0);
                string label = $"{member} side {sideIndex[joint.SideKey] + 1} on {joint.Other}";
                jobs.Add(new FilletWeldJob.Weld(joint.SetOne, joint.SetTwo, legMm, weldName, label, lengthMm, pitchMm, start, endMm, symbol));
                var w = new JsonObject
                {
                    ["weld"] = label,
                    ["name"] = weldName,
                    ["between"] = new JsonArray(member, joint.Other),
                    ["faceSetOne"] = joint.SetOne.Count,
                    ["faceSetTwo"] = joint.SetTwo.Count,
                    ["edges"] = new JsonArray(joint.Edges.Select(s => (JsonNode?)JsonValue.Create(s)).ToArray()),
                    ["leg_mm"] = Math.Round(legMm, 3),
                    ["throat_mm"] = Math.Round(legMm * Math.Sqrt(0.5), 3),
                    ["setOneFaces"] = FaceInfos(joint.SetOne),
                    ["setTwoFaces"] = FaceInfos(joint.SetTwo)
                };
                if (lengthMm > 0)
                    w["intermittent"] = $"{F3(lengthMm)} mm every {F3(pitchMm)} mm, start offset {F3(start)} mm";
                welds.Add(w);
            }
            bool facesOnly = (bool?)x["faces_only"] ?? false;
            if (!facesOnly)
                new FilletWeldJob(_app, cd, jobs).Start();
            return new JsonObject
            {
                ["submitted"] = !facesOnly,
                ["facesOnly"] = facesOnly,
                ["welds"] = welds,
                ["skipped"] = skipped,
                ["weldBeadMaterial"] = beadMaterial,
                ["warnings"] = warnings,
                ["grounded"] = false,
                ["filesWritten"] = new JsonArray(),
                ["next"] = "Inventor's Fillet Weld command finishes the weld(s) a moment after this call returns (one weld after another). " +
                    "Call weld_report to confirm: it lists the new weld beads and, under lastAddFilletWeld, each weld made or the error text Inventor gave.",
                ["undo"] = "Undo in Inventor (Ctrl+Z) or delete the weld from the Welds group."
            };
        }

        /// <summary>
        /// What each face of a face set is, in weldment coordinates: owner occurrence, surface type, a point on it,
        /// the outward normal there, the plane (for planar faces: normal and offset) and the area. For checking joints.
        /// </summary>
        private static JsonArray FaceInfos(IEnumerable<object> faces)
        {
            var list = new JsonArray();
            foreach (object o in faces)
            {
                var info = new JsonObject();
                if (o is Inv.FaceProxy proxy)
                {
                    info["owner"] = Safe(() => (string?)proxy.ContainingOccurrence.Name, null);
                    info["path"] = Safe(() => string.Join("/", proxy.ContainingOccurrence.OccurrencePath.Cast<Inv.ComponentOccurrence>().Select(c => c.Name)), null);
                    info["type"] = Safe(() => (string?)proxy.SurfaceType.ToString(), null);
                    double[]? p = Safe(() => (double[]?)Point(proxy.PointOnFace), null);
                    if (p is not null)
                    {
                        info["point_cm"] = R3(p);
                        double[]? n = Safe(() =>
                        {
                            double[] pts = (double[])p.Clone();
                            double[] normal = new double[3];
                            proxy.Evaluator.GetNormalAtPoint(ref pts, ref normal);
                            return Unit(normal);
                        }, null);
                        if (n is not null)
                        {
                            info["normal"] = R3(n);
                            if (Safe(() => proxy.SurfaceType == Inv.SurfaceTypeEnum.kPlaneSurface, false))
                                info["plane_offset_cm"] = Math.Round(Dot(n, p), 4);
                        }
                    }
                    info["area_cm2"] = Safe(() => (double?)Math.Round(proxy.Evaluator.Area, 3), null);
                    info["body"] = Safe(() => (string?)proxy.Parent.Name, null);
                }
                else
                {
                    info["type"] = o?.GetType().Name;
                }
                list.Add(info);
            }
            return list;
        }

        private static JsonArray R3(double[] v) =>
            new JsonArray(v.Select(d => (JsonNode?)JsonValue.Create(Math.Round(d, 4))).ToArray());

        private static bool IsAluminium(string material) =>
            material.IndexOf("alumin", StringComparison.OrdinalIgnoreCase) >= 0;

        private static string F3(double v) => v.ToString("0.###", CultureInfo.InvariantCulture);

        // Model welding symbols on existing beads (add_welding_symbol). Proven sequence: CreateDefinitions(leader
        // points, annotation plane) -> Add() -> fields -> ModelWeldingSymbols.Add; Spacing and StaggerType only
        // stick when set on the symbol's own definition after Add. Pitch, Gap and Leg1 E_FAIL for fillet symbols.
        private const int WeldSymbolFillet = 124162;
        private static readonly Dictionary<string, int> StaggerValues = new Dictionary<string, int>
        {
            ["none"] = 124673, ["mirror"] = 124674, ["ansi"] = 124675, ["iso"] = 124676
        };
        private static readonly Dictionary<string, int> IdLineValues = new Dictionary<string, int>
        {
            ["none"] = 122881, ["above"] = 122882, ["below"] = 122883
        };

        private JsonObject WeldSymbolAdd(object document, JsonObject x)
        {
            var asm = (Inv.AssemblyDocument)document;
            if (!IsWeldment(asm))
                throw new ToolException($"'{Safe(() => asm.DisplayName, "the assembly")}' is not a weldment.");
            var cd = (Inv.WeldmentComponentDefinition)asm.ComponentDefinition;
            var beads = new Dictionary<string, Inv.WeldBead>(StringComparer.OrdinalIgnoreCase);
            foreach (Inv.WeldBead bead in cd.Welds.WeldBeads)
            {
                string? n = Safe(() => (string?)bead.Name, null);
                if (n is not null && !beads.ContainsKey(n))
                    beads[n] = bead;
            }
            var wanted = ((JsonArray)x["symbols"]!).Select(s => ((JsonArray)s!).Select(v => (string)v!).ToArray()).ToList();
            var missing = wanted.SelectMany(s => s).Where(n => !beads.ContainsKey(n)).Distinct().ToList();
            if (missing.Count > 0)
                throw new ToolException("No weld bead named " + string.Join(", ", missing.Select(m => $"'{m}'")) +
                    ". Beads in this weldment: " + string.Join(", ", beads.Keys.Take(60)) + (beads.Count > 60 ? ", ..." : string.Empty) + ".");

            dynamic ma = cd.ModelAnnotations;
            dynamic ws = ma.ModelWeldingSymbols;
            Inv.TransientGeometry tg = _app.TransientGeometry;
            var made = new JsonArray();
            var failed = new JsonArray();
            foreach (string[] pair in wanted)
            {
                string label = string.Join("|", pair);
                try
                {
                    Inv.WeldBead first = beads[pair[0]];
                    (object planeEntity, Inv.Face face, Inv.Point p, Inv.UnitVector normal, string planeKind) = SymbolPlane(cd, first);
                    dynamic plane = ma.CreateAnnotationPlaneDefinitionUsingPlane(planeEntity);
                    Inv.Vector u = InPlaneUp(tg, normal);
                    Inv.Vector w = tg.CreateVector(normal.Y * u.Z - normal.Z * u.Y, normal.Z * u.X - normal.X * u.Z, normal.X * u.Y - normal.Y * u.X);
                    // Text outside the member face (a symbol drawn inside the face is hidden by the part): from the
                    // face's centre out through the bead point, then 8 cm further.
                    double ox = u.X + w.X, oy = u.Y + w.Y, oz = u.Z + w.Z;
                    Inv.Box? range = Safe(() => (Inv.Box?)face.Evaluator.RangeBox, null);
                    if (range is not null)
                    {
                        double cx = p.X - (range.MinPoint.X + range.MaxPoint.X) / 2, cy = p.Y - (range.MinPoint.Y + range.MaxPoint.Y) / 2, cz = p.Z - (range.MinPoint.Z + range.MaxPoint.Z) / 2;
                        double dn = cx * normal.X + cy * normal.Y + cz * normal.Z;
                        cx -= dn * normal.X; cy -= dn * normal.Y; cz -= dn * normal.Z;
                        double len = Math.Sqrt(cx * cx + cy * cy + cz * cz);
                        if (len > 0.5)
                        {
                            ox = cx / len; oy = cy / len; oz = cz / len;
                        }
                    }
                    Inv.ObjectCollection leader = _app.TransientObjects.CreateObjectCollection();
                    leader.Add(tg.CreatePoint(p.X + 8 * ox, p.Y + 8 * oy, p.Z + 8 * oz));
                    leader.Add(cd.CreateGeometryIntent(face, p));
                    dynamic defs = ws.CreateDefinitions(leader, plane);
                    dynamic d = defs.Add();
                    FillSide(d.WeldSymbolOne, x);
                    if (pair.Length == 2)
                        FillSide(d.WeldSymbolTwo, x);
                    d.IdentificationLinePlacement = IdLineValues[(string)x["identification_line"]!];
                    string tail = (string)x["tail_note"]!;
                    if (tail.Length > 0)
                        d.TailNote = tail;
                    var notes = new JsonArray();
                    if (!planeKind.StartsWith("member face", StringComparison.Ordinal))
                        notes.Add("No planar member face found next to the bead: the symbol may sit away from the part; drag it in Inventor.");
                    if ((bool)x["all_around"]!)
                        Try(() => d.AllAroundSymbol = true, "all_around", notes);
                    if ((bool)x["field_weld"]!)
                        Try(() => d.FieldWeldingSymbol = true, "field_weld", notes);
                    dynamic sym = ws.Add(defs);
                    dynamic r = sym.Definitions[1];
                    string spacing = (string)x["spacing"]!;
                    if (spacing.Length > 0)
                    {
                        Try(() => r.WeldSymbolOne.Spacing = spacing, "spacing", notes);
                        if (pair.Length == 2)
                            Try(() => r.WeldSymbolTwo.Spacing = spacing, "spacing (other side)", notes);
                    }
                    string stagger = (string)x["stagger"]!;
                    if (pair.Length == 2 && stagger != "none")
                        Try(() => r.StaggerType = StaggerValues[stagger], "stagger", notes);
                    else if (pair.Length == 1 && stagger != "none")
                        notes.Add("stagger needs two beads ('A|B'); left out.");
                    var entry = new JsonObject { ["beads"] = label, ["symbol"] = Safe(() => (string?)sym.Name, null), ["plane"] = planeKind };
                    if (notes.Count > 0)
                        entry["notes"] = notes;
                    made.Add(entry);
                }
                catch (Exception ex) when (ex is not ToolException)
                {
                    failed.Add(new JsonObject { ["beads"] = label, ["error"] = ex.Message });
                }
            }
            var result = new JsonObject { ["symbols"] = made, ["symbolCount"] = Safe(() => (int)ws.Count, -1) };
            if (failed.Count > 0)
                result["failed"] = failed;
            return result;
        }

        private static void FillSide(dynamic side, JsonObject x)
        {
            side.WeldSymbolType = WeldSymbolFillet;
            side.Prefix = (string)x["prefix"]!;
            side.SizeOrStrength = (string)x["size"]!;
            string number = (string)x["number"]!;
            if (number.Length > 0)
                side.Number = number;
            string length = (string)x["length"]!;
            if (length.Length > 0)
                side.Length = length;
        }

        private static void Try(Action set, string what, JsonArray notes)
        {
            try { set(); }
            catch (Exception ex) { notes.Add($"{what} not set: {ex.Message}"); }
        }

        /// <summary>
        /// The plane the symbol is drawn in: a planar face that touches the bead and contains its run (the
        /// member's side face), else the bead's own flat face, else the first origin plane. Also the bead face
        /// and point the leader arrow points at.
        /// </summary>
        private static (object Plane, Inv.Face Face, Inv.Point Point, Inv.UnitVector Normal, string Kind) SymbolPlane(Inv.WeldmentComponentDefinition cd, Inv.WeldBead bead)
        {
            Inv.Face? target = null;
            Inv.Face? flat = null;
            foreach (Inv.Face f in bead.BeadFaces)
            {
                target ??= f;
                if (flat is null && Safe(() => f.SurfaceType, Inv.SurfaceTypeEnum.kUnknownSurface) == Inv.SurfaceTypeEnum.kPlaneSurface)
                    flat = f;
            }
            if (target is null)
                throw new InvalidOperationException("The bead has no faces (it may have failed to compute).");
            Inv.Point p = target.PointOnFace;
            // Prefer a planar face of the parts that the bead meets: the member face whose plane holds the bead point
            // and which is not the bead's own face. Late-bound because FaceSetOne/Two are not on every interop version.
            foreach (string setName in new[] { "FaceSetOne", "FaceSetTwo" })
            {
                object? set = Safe(() => (object?)bead.GetType().InvokeMember(setName, System.Reflection.BindingFlags.GetProperty, null, bead, null), null);
                if (set is not System.Collections.IEnumerable faces)
                    continue;
                foreach (object o in faces)
                {
                    if (o is not Inv.Face f || Safe(() => f.SurfaceType, Inv.SurfaceTypeEnum.kUnknownSurface) != Inv.SurfaceTypeEnum.kPlaneSurface)
                        continue;
                    // The face sets hold the parts' own faces (part coordinates): use the assembly proxy whose
                    // plane passes through the bead.
                    foreach (Inv.Face candidate in AssemblyFaces(cd, f))
                    {
                        var pl = (Inv.Plane)candidate.Geometry;
                        if (Math.Abs(pl.DistanceTo(p)) >= 1.0)
                            continue;
                        // The leader must end on part geometry: an intent on a bead face places the symbol far off
                        // (bead faces live in another space). Point at the bead's toe on the member face instead.
                        Inv.UnitVector nn = pl.Normal;
                        double dist = (p.X - pl.RootPoint.X) * nn.X + (p.Y - pl.RootPoint.Y) * nn.Y + (p.Z - pl.RootPoint.Z) * nn.Z;
                        Inv.Point onFace = cd.Application is Inv.Application app
                            ? app.TransientGeometry.CreatePoint(p.X - dist * nn.X, p.Y - dist * nn.Y, p.Z - dist * nn.Z) : p;
                        return (candidate, candidate, onFace, nn, "member face (" + setName + ")");
                    }
                }
            }
            if (flat is not null)
                return (flat, target, p, ((Inv.Plane)flat.Geometry).Normal, "bead face");
            Inv.WorkPlane wp = cd.WorkPlanes[1];
            return (wp, target, p, wp.Plane.Normal, "origin plane");
        }

        /// <summary>The face itself when it is already in assembly space, else its proxy in every occurrence of its part.</summary>
        private static IEnumerable<Inv.Face> AssemblyFaces(Inv.WeldmentComponentDefinition cd, Inv.Face face)
        {
            if (face is Inv.FaceProxy)
            {
                yield return face;
                yield break;
            }
            string? owner = Safe(() => (string?)((dynamic)face.SurfaceBody.ComponentDefinition).Document.FullFileName, null);
            if (owner is null)
                yield break;
            foreach (Inv.ComponentOccurrence occ in cd.Occurrences.AllLeafOccurrences)
            {
                if (!string.Equals(Safe(() => (string?)((dynamic)occ.Definition).Document.FullFileName, null), owner, StringComparison.OrdinalIgnoreCase))
                    continue;
                Inv.Face? proxy = Safe(() =>
                {
                    occ.CreateGeometryProxy(face, out object result);
                    return result as Inv.Face;
                }, null);
                if (proxy is not null)
                    yield return proxy;
            }
        }

        /// <summary>A unit direction in the plane: world Z (or Y) projected onto it.</summary>
        private static Inv.Vector InPlaneUp(Inv.TransientGeometry tg, Inv.UnitVector n)
        {
            foreach (double[] axis in new[] { new[] { 0.0, 0, 1 }, new[] { 0.0, 1, 0 }, new[] { 1.0, 0, 0 } })
            {
                double dot = axis[0] * n.X + axis[1] * n.Y + axis[2] * n.Z;
                double x = axis[0] - dot * n.X, y = axis[1] - dot * n.Y, z = axis[2] - dot * n.Z;
                double len = Math.Sqrt(x * x + y * y + z * z);
                if (len > 0.3)
                    return tg.CreateVector(x / len, y / len, z / len);
            }
            return tg.CreateVector(0, 0, 1);
        }

        private static HashSet<string> WeldNames(Inv.WeldmentComponentDefinition cd)
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (Inv.WeldBead bead in cd.Welds.WeldBeads)
            {
                string? s = Safe(() => (string?)bead.Name, null);
                if (s is not null)
                    names.Add(s);
            }
            return names;
        }

        private static string FaceKey(string owner, Inv.Face face) =>
            owner + "#" + Safe(() => face.TransientKey, 0).ToString(CultureInfo.InvariantCulture);

        /// <summary>
        /// For one edge of the member: its side face and the face of another part that its other face rests
        /// on, or why the edge is not at a joint.
        /// </summary>
        private string? JointFaces(Inv.AssemblyDocument asm, Inv.ComponentOccurrence occ, string member, Inv.Edge e, double gapCm, double legCm,
            out Inv.Face? side, out Inv.FaceProxy? touched, out string? other)
        {
            side = null;
            touched = null;
            other = null;
            Inv.Faces faces = e.Faces;
            if (faces.Count != 2)
                return "not between two faces";

            Inv.CurveEvaluator ev = e.Evaluator;
            ev.GetParamExtents(out double t0, out double t1);
            double[] tm = { (t0 + t1) / 2 };
            double[] pm = new double[3];
            ev.GetPointAtParam(ref tm, ref pm);

            Inv.Face f1 = faces[1], f2 = faces[2];
            double[] n1 = FaceNormal(f1, pm), n2 = FaceNormal(f2, pm);
            if (Math.Abs(Dot(n1, n2)) > 0.5)
                return "its two faces meet at less than 60 or more than 120 degrees (not a fillet weld joint)";
            Inv.FaceProxy? on1 = Touched(asm, occ, member, pm, Inward(n1, n2), n1, gapCm, out string? o1);
            Inv.FaceProxy? on2 = Touched(asm, occ, member, pm, Inward(n2, n1), n2, gapCm, out string? o2);
            if ((on1 is null) == (on2 is null))
                return on1 is not null ? "both of its faces touch another part (a corner)" : "neither of its faces touches another part";
            if (on1 is not null)
            {
                side = f2;
                touched = on1;
                other = o1;
            }
            else
            {
                side = f1;
                touched = on2;
                other = o2;
            }
            // The fillet's leg lies on the other part's face, beyond the member's side face. When that side face is
            // flush with the end of the other part (a diaphragm at the very end of a beam), there is no face there
            // and Inventor fails with "Weld No Spine".
            double[] nSide = on1 is not null ? n2 : n1;
            if (!HasRoomForLeg(asm, occ, pm, nSide, legCm, gapCm, other!))
            {
                string why = $"its side face is flush with the end of '{other}': there is no face of '{other}' beyond it for the weld leg " +
                    "(Inventor: 'Weld No Spine'). Use a corner or flare weld there, or set the member back from the end";
                side = null;
                touched = null;
                other = null;
                return why;
            }
            return null;
        }

        /// <summary>Is there a face of the other part at half a leg beyond the member's side face, next to the edge?</summary>
        private bool HasRoomForLeg(Inv.AssemblyDocument asm, Inv.ComponentOccurrence occ, double[] edgePoint, double[] sideNormal, double legCm,
            double gapCm, string other)
        {
            Inv.Matrix m = occ.Transformation;
            Inv.Point p = _app.TransientGeometry.CreatePoint(edgePoint[0], edgePoint[1], edgePoint[2]);
            p.TransformBy(m);
            double[] n = Unit(new[]
            {
                m.get_Cell(1, 1) * sideNormal[0] + m.get_Cell(1, 2) * sideNormal[1] + m.get_Cell(1, 3) * sideNormal[2],
                m.get_Cell(2, 1) * sideNormal[0] + m.get_Cell(2, 2) * sideNormal[1] + m.get_Cell(2, 3) * sideNormal[2],
                m.get_Cell(3, 1) * sideNormal[0] + m.get_Cell(3, 2) * sideNormal[1] + m.get_Cell(3, 3) * sideNormal[2]
            });
            double d = Math.Max(0.05, legCm / 2);
            Inv.Point q = _app.TransientGeometry.CreatePoint(p.X + n[0] * d, p.Y + n[1] * d, p.Z + n[2] * d);
            // The edge point is on the member's face that rests on the other part, so with a fit-up gap the other
            // face is up to the gap away: look a little wider than that.
            Inv.SelectionFilterEnum[] filter = { Inv.SelectionFilterEnum.kPartFaceFilter };
            Inv.ObjectsEnumerator found = asm.ComponentDefinition.FindUsingPoint(q, ref filter, Math.Max(0.002, gapCm + 0.002), true);
            // Any face of the other part counts: its wall may be split into several faces (cuts, marks).
            foreach (object o in found)
            {
                if (o is not Inv.FaceProxy proxy)
                    continue;
                string owner = Safe(() => ((Inv.ComponentOccurrence)proxy.ContainingOccurrence.OccurrencePath[1]).Name, string.Empty);
                // FindUsingPoint also returns a face a few mm past its boundary (seen on 2_01_W.iam: the beam's bottom
                // wall 2 mm past the beam end), so the point must also lie inside the face's range box.
                if (string.Equals(owner, other, StringComparison.OrdinalIgnoreCase) && Safe(() =>
                {
                    Inv.Box r = proxy.Evaluator.RangeBox;
                    const double tol = 0.005;
                    return q.X >= r.MinPoint.X - tol && q.X <= r.MaxPoint.X + tol &&
                           q.Y >= r.MinPoint.Y - tol && q.Y <= r.MaxPoint.Y + tol &&
                           q.Z >= r.MinPoint.Z - tol && q.Z <= r.MaxPoint.Z + tol;
                }, true))
                    return true;
            }
            return false;
        }

        /// <summary>
        /// The face of another part (not a weld bead) that faces the member's face, within gapCm of a point just
        /// inside that face next to the edge; null when there is none.
        /// </summary>
        private Inv.FaceProxy? Touched(Inv.AssemblyDocument asm, Inv.ComponentOccurrence occ, string member, double[] edgePoint, double[] inward, double[] memberNormal, double gapCm, out string? owner)
        {
            owner = null;
            double[] p = Add(edgePoint, Scale(inward, ContactProbeCm));
            Inv.Point probe = _app.TransientGeometry.CreatePoint(p[0], p[1], p[2]);
            probe.TransformBy(occ.Transformation);
            Inv.Matrix m = occ.Transformation;
            double[] nAsm =
            {
                m.get_Cell(1, 1) * memberNormal[0] + m.get_Cell(1, 2) * memberNormal[1] + m.get_Cell(1, 3) * memberNormal[2],
                m.get_Cell(2, 1) * memberNormal[0] + m.get_Cell(2, 2) * memberNormal[1] + m.get_Cell(2, 3) * memberNormal[2],
                m.get_Cell(3, 1) * memberNormal[0] + m.get_Cell(3, 2) * memberNormal[1] + m.get_Cell(3, 3) * memberNormal[2]
            };
            double[] q = { probe.X, probe.Y, probe.Z };
            Inv.SelectionFilterEnum[] filter = { Inv.SelectionFilterEnum.kPartFaceFilter };
            Inv.ObjectsEnumerator found = asm.ComponentDefinition.FindUsingPoint(probe, ref filter, Math.Max(0.001, gapCm + 0.001), true);
            foreach (object o in found)
            {
                if (o is not Inv.FaceProxy proxy)
                    continue;
                Inv.ComponentOccurrence? top = Safe(() => (Inv.ComponentOccurrence?)proxy.ContainingOccurrence.OccurrencePath[1], null);
                string name = top is null ? string.Empty : Safe(() => top.Name, string.Empty);
                if (name.Length == 0 || string.Equals(name, member, StringComparison.OrdinalIgnoreCase))
                    continue;
                // Weld beads live in a hidden occurrence of the weldment itself ("_Weldbead:1"): never weld onto a weld.
                if (name.StartsWith("_Weldbead", StringComparison.OrdinalIgnoreCase) ||
                    ReferenceEquals(Safe(() => (object?)top!.Definition.Document, null), asm))
                    continue;
                double[] nOther = Safe(() =>
                {
                    double[] pts = (double[])q.Clone();
                    double[] normal = new double[3];
                    proxy.Evaluator.GetNormalAtPoint(ref pts, ref normal);
                    return Unit(normal);
                }, new double[] { 0, 0, 0 });
                // Faces in contact (or across a fit-up gap) face each other; anything else is not this joint.
                if (Dot(nOther, nAsm) < -0.9)
                {
                    owner = name;
                    return proxy;
                }
            }
            return null;
        }

        private static double[] FaceNormal(Inv.Face face, double[] point)
        {
            double[] pts = (double[])point.Clone();
            double[] normal = new double[3];
            face.Evaluator.GetNormalAtPoint(ref pts, ref normal);
            return Unit(normal);
        }

        /// <summary>Unit direction from the edge into face 'n', away from the other face 'other'.</summary>
        private static double[] Inward(double[] n, double[] other) => Unit(Sub(Neg(other), Scale(n, Dot(Neg(other), n))));

        private Inv.Point Pt(double[] p) => _app.TransientGeometry.CreatePoint(p[0], p[1], p[2]);

        private Inv.UnitVector Uv(double[] v) => _app.TransientGeometry.CreateUnitVector(v[0], v[1], v[2]);

        private static double[] Point(Inv.Point p) => new[] { p.X, p.Y, p.Z };

        private static double[] Add(double[] a, double[] b) => new[] { a[0] + b[0], a[1] + b[1], a[2] + b[2] };

        private static double[] Sub(double[] a, double[] b) => new[] { a[0] - b[0], a[1] - b[1], a[2] - b[2] };

        private static double[] Scale(double[] a, double k) => new[] { a[0] * k, a[1] * k, a[2] * k };

        private static double[] Neg(double[] a) => Scale(a, -1);

        private static double Dot(double[] a, double[] b) => a[0] * b[0] + a[1] * b[1] + a[2] * b[2];

        private static double[] Cross(double[] a, double[] b) =>
            new[] { a[1] * b[2] - a[2] * b[1], a[2] * b[0] - a[0] * b[2], a[0] * b[1] - a[1] * b[0] };

        private static double Norm(double[] a) => Math.Sqrt(Dot(a, a));

        private static double[] Unit(double[] a)
        {
            double n = Norm(a);
            return n < 1e-12 ? new double[] { 0, 0, 0 } : Scale(a, 1 / n);
        }
    }
}

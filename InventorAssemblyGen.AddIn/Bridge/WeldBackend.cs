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

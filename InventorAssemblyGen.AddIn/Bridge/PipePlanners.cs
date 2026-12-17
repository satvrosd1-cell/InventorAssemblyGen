// Planning of add_pipe_run (catalog: BridgeToolCatalog.General.cs; Inventor calls: PipeBackend.cs).
// Tube & Pipe routes have no public API, so a run is plain parts: Content Center pipes cut to length
// (custom column PL, mm) between the points, and an elbow at every corner. Each fitting is placed by
// its own connection data (PipingConnections): the elbow's two outward axes are turned onto the run's
// directions and the point where those axes cross lands on the corner; pipes run from fitting to fitting,
// pushed into sockets up to the engagement stop when the fitting has one. Parts go to
// '<assembly folder>\Pipe\<run name>\'; occurrences are grounded.
#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using InventorAssemblyGen.Core.Mcp.Bridge;

namespace InventorAssemblyGen.AddIn.Bridge
{
    internal static partial class CreateTools
    {
        private const int MaxRunPoints = 40;

        private static PlannedOp PlanAddPipeRun(PlanState s, JsonObject a)
        {
            string asmPath = CreatePolicy.Writable(Args.RequiredStr(a, "assembly"), "assembly", AsmExt);
            DocPlan asm = Known(s, asmPath, "assembly");
            if (asm.Kind != "assembly")
                throw new ToolException($"'{asmPath}' is a {asm.Kind}, not an assembly.");
            string name = Name(a, "name", required: true)!;

            if (a["points_cm"] is not JsonArray rawPoints || rawPoints.Count < 2 || rawPoints.Count > MaxRunPoints)
                throw new ToolException($"'points_cm' must list 2 to {MaxRunPoints} points [x, y, z] along the pipe centreline.");
            List<double[]> pts = rawPoints.Select((p, i) => Numbers(p, 3, $"points_cm[{i}]")).ToList();
            var dirs = new List<double[]>();
            for (int i = 1; i < pts.Count; i++)
            {
                double[] d = Sub3(pts[i], pts[i - 1]);
                double len = Math.Sqrt(Dot3(d, d));
                if (len < 0.5)
                    throw new ToolException($"points_cm[{i - 1}] and points_cm[{i}] are less than 5 mm apart.");
                dirs.Add(d.Select(v => v / len).ToArray());
            }
            // Tees sit on points where the run goes straight on; 'branch' is the direction of the side outlet.
            var teeBranch = new Dictionary<int, double[]>();
            if (a["tees"] is JsonNode teesNode)
            {
                if (teesNode is not JsonArray teeList)
                    throw new ToolException("'tees' must be an array of {\"at\": point index, \"branch\": [x, y, z]}.");
                foreach (JsonNode? t in teeList)
                {
                    if (t is not JsonObject to)
                        throw new ToolException("Each entry of 'tees' must be {\"at\": point index, \"branch\": [x, y, z]}.");
                    int at = (int)Number(to, "at", required: true);
                    if (at < 1 || at > pts.Count - 2)
                        throw new ToolException($"tees: 'at' must be an inner point index, 1 to {pts.Count - 2}.");
                    double[] br = Numbers(to["branch"], 3, "tees[].branch");
                    double brLen = Math.Sqrt(Dot3(br, br));
                    if (brLen < 1e-6)
                        throw new ToolException("tees: 'branch' must be a direction, not [0, 0, 0].");
                    teeBranch[at] = br.Select(v => v / brLen).ToArray();
                }
            }
            var bends = new List<double>();   // per inner point; 0 at a tee
            for (int i = 1; i < dirs.Count; i++)
            {
                double bend = Math.Acos(Math.Clamp(Dot3(dirs[i - 1], dirs[i]), -1, 1)) * 180 / Math.PI;
                if (teeBranch.TryGetValue(i, out double[]? branch))
                {
                    if (bend > 1)
                        throw new ToolException($"The run turns at points_cm[{i}], but a tee needs it to go straight on there.");
                    if (Math.Abs(Dot3(branch, dirs[i])) > 0.999)
                        throw new ToolException($"tees: the branch at points_cm[{i}] runs along the pipe; give it a side direction.");
                    bends.Add(0);
                    continue;
                }
                if (bend < 1)
                    throw new ToolException($"The run goes straight on at points_cm[{i}]; leave that point out (an elbow needs a corner) or put a tee there.");
                if (bend > 179)
                    throw new ToolException($"The run turns back on itself at points_cm[{i}].");
                bends.Add(bend);
            }
            int elbowCount = bends.Count(b => b > 0);

            (string[] Path, string Family, List<(string Column, string Value)> Row) Part(string key, string defaultCategory, string example)
            {
                if (a[key] is not JsonObject p)
                    throw new ToolException($"'{key}' is required: {{\"family\": ..., \"row\": {{column: value}}}}, e.g. {example} (see list_content_center under Tube & Pipe).");
                string category = Args.Str(p, "category") ?? defaultCategory;
                string[] path = category.Contains('/')
                    ? category.Split('/').Select(c => c.Trim()).ToArray()
                    : defaultCategory == "Pipes" || defaultCategory == "Tubes" || defaultCategory == "Hoses"
                        ? new[] { "Tube & Pipe", "Conduits", category }
                        : new[] { "Tube & Pipe", "Fittings", category };
                string family = Args.RequiredStr(p, "family");
                if (p["row"] is not JsonObject rowArg)
                    throw new ToolException($"'{key}.row' is required: {{column: value}} picking one size.");
                return (path, family, RowArg(rowArg).Select(r => (r.Column, LocalDecimals(r.Value))).ToList());
            }

            var pipe = Part("pipe", "Pipes", "{\"family\": \"DIN EN 10220 ...\", \"row\": {\"ND\": \"25\"}}");
            (string[] Path, string Family, List<(string Column, string Value)> Row)? elbow =
                elbowCount > 0 ? Part("elbow", "Elbows", "{\"family\": \"DIN 2605 90 Deg Elbow Type 3\", \"row\": {\"ND\": \"25\"}}") : null;
            (string[] Path, string Family, List<(string Column, string Value)> Row)? tee =
                teeBranch.Count > 0 ? Part("tee", "Tees", "{\"family\": \"DIN 2615-1 Tee Type A\", \"row\": {\"ND\": \"25\"}}") : null;
            bool overwrite = Args.Bool(a, "overwrite", false);

            // Optional fittings at the two ends of the run (flange, cap, coupling...): 'connection' (1 or 2)
            // picks which of the fitting's connections faces the pipe (default 1).
            var ends = new List<(string Key, int Index, (string[] Path, string Family, List<(string Column, string Value)> Row) Part, int Connection, string File, string Occ, string Member)>();
            foreach ((string key, int index) in new[] { ("start_fitting", 0), ("end_fitting", 1) })
            {
                if (a[key] is null)
                    continue;
                var part = Part(key, "Flanges", "{\"family\": \"DIN 2633 ...\", \"row\": {\"ND\": \"25\"}}");
                int connection = ((JsonObject)a[key]!)["connection"] is null ? 1 : (int)Number((JsonObject)a[key]!, "connection", required: true);
                if (connection is < 1 or > 2)
                    throw new ToolException($"'{key}.connection' must be 1 or 2 (which connection of the fitting faces the pipe).");
                ends.Add((key, index, part, connection - 1, "", $"{name}-F{index + 1}", s.Backend.ResolveContentCenterRow(part.Path, part.Family, part.Row)));
            }

            string folder = Path.Combine(Path.GetDirectoryName(asmPath)!, "Pipe", SafeFileName(name));
            HashSet<string> names = asm.Names("occurrence");
            string pipeMember = s.Backend.ResolveContentCenterRow(pipe.Path, pipe.Family, pipe.Row);
            string? elbowMember = elbow is { } e0 ? s.Backend.ResolveContentCenterRow(e0.Path, e0.Family, e0.Row) : null;

            var pipeFiles = new List<string>();
            for (int i = 0; i < dirs.Count; i++)
            {
                string occ = $"{name}-P{i + 1}";
                if (names.Contains(occ))
                    throw new ToolException($"'{Path.GetFileName(asmPath)}' already has an occurrence named '{occ}'.");
                string file = CreatePolicy.Writable(Path.Combine(folder, SafeFileName(occ) + ".ipt"), "file", PartExt);
                CheckOutput(s, file, overwrite);
                s.FileTargets.Add(file);
                pipeFiles.Add(file);
                names.Add(occ);
            }
            string? elbowFile = null;
            if (elbow is not null)
            {
                elbowFile = CreatePolicy.Writable(Path.Combine(folder, SafeFileName(name + "-elbow") + ".ipt"), "file", PartExt);
                CheckOutput(s, elbowFile, overwrite);
                s.FileTargets.Add(elbowFile);
            }
            string? teeFile = null;
            string? teeMember = tee is { } t0 ? s.Backend.ResolveContentCenterRow(t0.Path, t0.Family, t0.Row) : null;
            if (tee is not null)
            {
                teeFile = CreatePolicy.Writable(Path.Combine(folder, SafeFileName(name + "-tee") + ".ipt"), "file", PartExt);
                CheckOutput(s, teeFile, overwrite);
                s.FileTargets.Add(teeFile);
            }
            for (int i = 0; i < bends.Count; i++)
            {
                string occ = bends[i] > 0 ? $"{name}-E{i + 1}" : $"{name}-T{i + 1}";
                if (names.Contains(occ))
                    throw new ToolException($"'{Path.GetFileName(asmPath)}' already has an occurrence named '{occ}'.");
                names.Add(occ);
            }
            for (int i = 0; i < ends.Count; i++)
            {
                var end = ends[i];
                if (names.Contains(end.Occ))
                    throw new ToolException($"'{Path.GetFileName(asmPath)}' already has an occurrence named '{end.Occ}'.");
                string file = CreatePolicy.Writable(Path.Combine(folder, SafeFileName(end.Occ) + ".ipt"), "file", PartExt);
                CheckOutput(s, file, overwrite);
                s.FileTargets.Add(file);
                names.Add(end.Occ);
                ends[i] = end with { File = file };
            }
            asm.Modified = true;

            double total = 0;
            for (int i = 1; i < pts.Count; i++)
                total += Math.Sqrt(Dot3(Sub3(pts[i], pts[i - 1]), Sub3(pts[i], pts[i - 1])));

            return new PlannedOp
            {
                Summary = $"pipe run '{name}': {dirs.Count} pipe(s) {pipe.Family} [{pipeMember}]" +
                          (elbow is { } e1 ? $", {elbowCount} elbow(s) {e1.Family} [{elbowMember}]" : "") +
                          (tee is { } t1 ? $", {teeBranch.Count} tee(s) {t1.Family} [{teeMember}]" : "") +
                          string.Concat(ends.Select(e => $", {(e.Index == 0 ? "start" : "end")} fitting {e.Part.Family} [{e.Member}]")) +
                          $", {F(total * 10)} mm of centreline, new parts in {folder} in {Path.GetFileName(asmPath)}",
                Preview = new JsonObject
                {
                    ["pipe"] = pipeMember, ["elbow"] = elbowMember, ["bends_deg"] = Arr(bends.Select(b => Math.Round(b, 2)).ToArray()),
                    ["folder"] = folder, ["centreline_mm"] = Math.Round(total * 10, 2)
                },
                Apply = rt =>
                {
                    object doc = rt.Doc(asmPath);
                    rt.EnsureTransaction(doc);
                    Directory.CreateDirectory(folder);
                    var result = new JsonObject();
                    var placed = new JsonArray();

                    // Where each pipe starts and ends: the run's ends, or the fittings' connections.
                    var segStart = new double[dirs.Count][];
                    var segEnd = new double[dirs.Count][];
                    segStart[0] = pts[0];
                    segEnd[dirs.Count - 1] = pts[^1];
                    if (elbow is { } el)
                    {
                        rt.WriteFile(elbowFile!, overwrite, () => rt.B.Model("content_center_member", doc, MemberArgs(asmPath, el.Path, el.Family, el.Row, elbowFile!), null));
                        Fitting f = Fitting.From(rt.B.Model("piping_connections", doc, new JsonObject { ["_doc"] = asmPath, ["file"] = elbowFile }, null), 2, el.Family);
                        double fittingBend = 180 - Math.Acos(Math.Clamp(Dot3(f.Dir[0], f.Dir[1]), -1, 1)) * 180 / Math.PI;
                        for (int i = 0; i < bends.Count; i++)
                        {
                            if (bends[i] == 0)
                                continue;   // a tee
                            if (Math.Abs(fittingBend - bends[i]) > 1)
                                throw new ToolException($"The run bends {F(bends[i])}° at points_cm[{i + 1}], but '{el.Family}' turns {F(fittingBend)}°. Use an elbow family with that angle, or move the point.");
                            double[] frame = PipeMath.ElbowFrame(f, Neg3(dirs[i]), dirs[i + 1], pts[i + 1]);
                            placed.Add(rt.B.Model("add_occurrence", doc, Place(asmPath, elbowFile!, $"{name}-E{i + 1}", frame), null));
                            segEnd[i] = PipeMath.Apply(frame, f.PipeEnd(0));
                            segStart[i + 1] = PipeMath.Apply(frame, f.PipeEnd(1));
                        }
                    }

                    var branches = new JsonArray();
                    if (tee is { } te)
                    {
                        rt.WriteFile(teeFile!, overwrite, () => rt.B.Model("content_center_member", doc, MemberArgs(asmPath, te.Path, te.Family, te.Row, teeFile!), null));
                        Fitting f = Fitting.From(rt.B.Model("piping_connections", doc, new JsonObject { ["_doc"] = asmPath, ["file"] = teeFile }, null), 3, te.Family);
                        (int back, int ahead, int side) = PipeMath.TeeConnections(f, te.Family);
                        foreach ((int at, double[] branch) in teeBranch.OrderBy(p => p.Key))
                        {
                            int i = at - 1;
                            double[] sideDir = Unit3(Sub3(branch, dirs[i].Select(v => v * Dot3(branch, dirs[i])).ToArray()));
                            double sideAngle = Math.Acos(Math.Clamp(Dot3(f.Dir[side], f.Dir[ahead]), -1, 1)) * 180 / Math.PI;
                            double wanted = Math.Acos(Math.Clamp(Dot3(branch, dirs[i]), -1, 1)) * 180 / Math.PI;
                            if (Math.Abs(sideAngle - wanted) > 1)
                                throw new ToolException($"The branch at points_cm[{at}] leaves at {F(wanted)}° to the run, but '{te.Family}' branches at {F(sideAngle)}°.");
                            double[] frame = PipeMath.TeeFrame(f, back, side, Neg3(dirs[i]), sideDir, pts[at]);
                            placed.Add(rt.B.Model("add_occurrence", doc, Place(asmPath, teeFile!, $"{name}-T{at}", frame), null));
                            segEnd[i] = PipeMath.Apply(frame, f.PipeEnd(back));
                            segStart[i + 1] = PipeMath.Apply(frame, f.PipeEnd(ahead));
                            double[] outlet = PipeMath.Apply(frame, f.Point[side]);
                            branches.Add(new JsonObject
                            {
                                ["tee"] = $"{name}-T{at}",
                                ["outlet_cm"] = Arr(outlet.Select(v => Math.Round(v, 4)).ToArray()),
                                ["direction"] = Arr(PipeMath.Apply3(frame, f.Dir[side]).Select(v => Math.Round(v, 6)).ToArray()),
                                ["note"] = "Continue the branch with another add_pipe_run whose first point is outlet_cm and whose second point lies along direction."
                            });
                        }
                    }

                    foreach (var end in ends)
                    {
                        // The fitting's pipe-side connection sits on the run's end point, facing along the pipe.
                        double[] at = end.Index == 0 ? pts[0] : pts[^1];
                        double[] toPipe = end.Index == 0 ? dirs[0] : Neg3(dirs[^1]);
                        rt.WriteFile(end.File, overwrite, () => rt.B.Model("content_center_member", doc, MemberArgs(asmPath, end.Part.Path, end.Part.Family, end.Part.Row, end.File), null));
                        Fitting f = Fitting.From(rt.B.Model("piping_connections", doc, new JsonObject { ["_doc"] = asmPath, ["file"] = end.File }, null), 0, end.Part.Family);
                        if (end.Connection >= f.Point.Length)
                            throw new ToolException($"'{end.Part.Family}' has only {f.Point.Length} connection; use {end.Key}.connection 1.");
                        double[] frame = PipeMath.EndFrame(f, end.Connection, toPipe, at);
                        placed.Add(rt.B.Model("add_occurrence", doc, Place(asmPath, end.File, end.Occ, frame), null));
                        double[] pipeEnd = PipeMath.Apply(frame, f.PipeEnd(end.Connection));
                        if (end.Index == 0)
                            segStart[0] = pipeEnd;
                        else
                            segEnd[dirs.Count - 1] = pipeEnd;
                    }

                    var lengths = new JsonArray();
                    for (int i = 0; i < dirs.Count; i++)
                    {
                        double[] span = Sub3(segEnd[i], segStart[i]);
                        double len = Math.Sqrt(Dot3(span, span));
                        if (len < 0.1 || Dot3(span, dirs[i]) <= 0)
                            throw new ToolException($"The pipe between points_cm[{i}] and points_cm[{i + 1}] has no room left between the elbows; move the points further apart.");
                        double lengthMm = Math.Round(len * 10, 3);
                        JsonObject create = MemberArgs(asmPath, pipe.Path, pipe.Family, pipe.Row, pipeFiles[i]);
                        create["custom"] = new JsonObject { ["PL"] = lengthMm };
                        rt.WriteFile(pipeFiles[i], overwrite, () => rt.B.Model("content_center_member", doc, create, null));
                        Fitting p = Fitting.From(rt.B.Model("piping_connections", doc, new JsonObject { ["_doc"] = asmPath, ["file"] = pipeFiles[i] }, null), 2, pipe.Family);
                        double[] frame = PipeMath.PipeFrame(p, segStart[i], segEnd[i]);
                        placed.Add(rt.B.Model("add_occurrence", doc, Place(asmPath, pipeFiles[i], $"{name}-P{i + 1}", frame), null));
                        lengths.Add(lengthMm);
                    }
                    result["pipe_lengths_mm"] = lengths;
                    result["placed"] = placed;
                    if (branches.Count > 0)
                        result["branches"] = branches;
                    result["folder"] = folder;
                    return result;
                }
            };
        }

        private static JsonObject Place(string asmPath, string file, string name, double[] frame) => new()
        {
            ["_doc"] = asmPath, ["definition_file"] = file, ["name"] = name, ["frame"] = Arr(frame), ["grounded"] = true
        };

        private static double[] Neg3(double[] v) => new[] { -v[0], -v[1], -v[2] };

        private static double[] Unit3(double[] v)
        {
            double n = Math.Sqrt(Dot3(v, v));
            return new[] { v[0] / n, v[1] / n, v[2] / n };
        }

        /// <summary>A fitting's connections in its part coordinates (cm), ordered by name.</summary>
        internal sealed class Fitting
        {
            public double[][] Point = Array.Empty<double[]>();
            public double[][] Dir = Array.Empty<double[]>();
            public double[]?[] Engage = Array.Empty<double[]?>();

            /// <summary>Where a pipe end sits at connection i: the engagement stop, or the connection point.</summary>
            public double[] PipeEnd(int i) => Engage[i] ?? Point[i];

            public static Fitting From(JsonObject connections, int needed, string family)
            {
                var list = (JsonArray)connections["connections"]!;
                if (needed > 0 ? list.Count != needed : list.Count is < 1 or > 2)
                    throw new ToolException($"'{family}' has {list.Count} pipe connection(s); this needs a part with {(needed > 0 ? needed.ToString() : "1 or 2")}.");
                static double[] V(JsonNode? n) => ((JsonArray)n!).Select(v => (double)v!).ToArray();
                return new Fitting
                {
                    Point = list.Select(c => V(c!["point"])).ToArray(),
                    Dir = list.Select(c => V(c!["dir"])).ToArray(),
                    Engage = list.Select(c => c!["engage"] is null ? null : V(c["engage"])).ToArray()
                };
            }
        }
    }

    /// <summary>Placement maths for pipe runs (3x4 row-major frames in cm, as add_occurrence takes them).</summary>
    internal static class PipeMath
    {
        /// <summary>Puts an elbow so connection 0 faces 'back' (toward the previous point), connection 1 faces 'ahead', and its axes cross at 'corner'.</summary>
        internal static double[] ElbowFrame(CreateTools.Fitting f, double[] back, double[] ahead, double[] corner)
        {
            double[,] r = Rotation(f.Dir[0], f.Dir[1], back, ahead);
            double[] vertex = Crossing(f.Point[0], f.Dir[0], f.Point[1], f.Dir[1]);
            return Frame(r, Sub(corner, Mul(r, vertex)));
        }

        /// <summary>A tee's run connections (the two facing opposite ways) and its side outlet.</summary>
        internal static (int Back, int Ahead, int Side) TeeConnections(CreateTools.Fitting f, string family)
        {
            (int, int) best = (0, 1);
            double bestDot = 2;
            for (int i = 0; i < 3; i++)
                for (int j = i + 1; j < 3; j++)
                {
                    double d = Dot(f.Dir[i], f.Dir[j]);
                    if (d < bestDot)
                    {
                        bestDot = d;
                        best = (i, j);
                    }
                }
            if (bestDot > -0.99)
                throw new ToolException($"'{family}' has no two connections facing opposite ways, so it isn't a tee for a straight run.");
            return (best.Item1, best.Item2, 3 - best.Item1 - best.Item2);
        }

        /// <summary>Puts a tee so connection 'back' faces backTarget, the outlet 'side' turns toward sideTarget, and its axes cross at 'corner'.</summary>
        internal static double[] TeeFrame(CreateTools.Fitting f, int back, int side, double[] backTarget, double[] sideTarget, double[] corner)
        {
            double[,] r = Rotation(f.Dir[back], f.Dir[side], backTarget, sideTarget);
            double[] vertex = Crossing(f.Point[back], f.Dir[back], f.Point[side], f.Dir[side]);
            return Frame(r, Sub(corner, Mul(r, vertex)));
        }

        /// <summary>A direction turned by the frame's rotation (no translation).</summary>
        internal static double[] Apply3(double[] frame, double[] d) => new[]
        {
            frame[0] * d[0] + frame[1] * d[1] + frame[2] * d[2],
            frame[4] * d[0] + frame[5] * d[1] + frame[6] * d[2],
            frame[8] * d[0] + frame[9] * d[1] + frame[10] * d[2]
        };

        /// <summary>Puts an end fitting so connection c faces 'outward' (toward the pipe) with its connection point at 'at'.</summary>
        internal static double[] EndFrame(CreateTools.Fitting f, int c, double[] outward, double[] at)
        {
            double[] partRef = Perpendicular(f.Dir[c], new double[] { 1, 0, 0 }, new double[] { 0, 1, 0 });
            double[] worldRef = Perpendicular(outward, new double[] { 0, 0, 1 }, new double[] { 0, 1, 0 });
            double[,] r = Rotation(f.Dir[c], partRef, outward, worldRef);
            return Frame(r, Sub(at, Mul(r, f.Point[c])));
        }

        /// <summary>Puts a straight pipe so its connection pointing back sits at 'start' and the other points to 'end'.</summary>
        internal static double[] PipeFrame(CreateTools.Fitting p, double[] start, double[] end)
        {
            double[] u = Unit(Sub(end, start));
            int a = Dot(p.Dir[0], Sub(p.Point[1], p.Point[0])) < 0 ? 0 : 1;   // connection 'a' faces away from the other end
            int b = 1 - a;
            double[] axis = Unit(Sub(p.Point[b], p.Point[a]));
            double[] partRef = Perpendicular(axis, new double[] { 1, 0, 0 }, new double[] { 0, 1, 0 });
            double[] worldRef = Perpendicular(u, new double[] { 0, 0, 1 }, new double[] { 0, 1, 0 });
            double[,] r = Rotation(axis, partRef, u, worldRef);
            return Frame(r, Sub(start, Mul(r, p.PipeEnd(a))));
        }

        /// <summary>Rotation taking unit a1 to t1 and the plane (a1, a2) onto (t1, t2).</summary>
        internal static double[,] Rotation(double[] a1, double[] a2, double[] t1, double[] t2)
        {
            double[][] src = Basis(a1, a2), dst = Basis(t1, t2);
            var r = new double[3, 3];
            for (int i = 0; i < 3; i++)
                for (int j = 0; j < 3; j++)
                    r[i, j] = dst[0][i] * src[0][j] + dst[1][i] * src[1][j] + dst[2][i] * src[2][j];
            return r;
        }

        /// <summary>The point midway between two lines where they come closest (the lines must not be parallel).</summary>
        internal static double[] Crossing(double[] p1, double[] d1, double[] p2, double[] d2)
        {
            double[] w = Sub(p1, p2);
            double b = Dot(d1, d2), den = 1 - b * b;
            if (den < 1e-9)
                return Scale(Add(p1, p2), 0.5);
            double s = (b * Dot(d2, w) - Dot(d1, w)) / den;
            double t = (Dot(d2, w) - b * Dot(d1, w)) / den;
            return Scale(Add(Add(p1, Scale(d1, s)), Add(p2, Scale(d2, t))), 0.5);
        }

        internal static double[] Apply(double[] frame, double[] p) => new[]
        {
            frame[0] * p[0] + frame[1] * p[1] + frame[2] * p[2] + frame[3],
            frame[4] * p[0] + frame[5] * p[1] + frame[6] * p[2] + frame[7],
            frame[8] * p[0] + frame[9] * p[1] + frame[10] * p[2] + frame[11]
        };

        private static double[][] Basis(double[] a, double[] b)
        {
            double[] e1 = Unit(a);
            double[] e2 = Unit(Sub(b, Scale(e1, Dot(b, e1))));
            return new[] { e1, e2, Cross(e1, e2) };
        }

        private static double[] Perpendicular(double[] axis, double[] preferred, double[] fallback)
        {
            double[] seed = Math.Abs(Dot(axis, preferred)) > 0.999 ? fallback : preferred;
            return Unit(Sub(seed, Scale(axis, Dot(seed, axis))));
        }

        private static double[] Frame(double[,] r, double[] t)
        {
            var f = new double[12];
            for (int i = 0; i < 3; i++)
            {
                f[i * 4] = r[i, 0];
                f[i * 4 + 1] = r[i, 1];
                f[i * 4 + 2] = r[i, 2];
                f[i * 4 + 3] = t[i];
            }
            return f;
        }

        private static double[] Mul(double[,] r, double[] v) => new[]
        {
            r[0, 0] * v[0] + r[0, 1] * v[1] + r[0, 2] * v[2],
            r[1, 0] * v[0] + r[1, 1] * v[1] + r[1, 2] * v[2],
            r[2, 0] * v[0] + r[2, 1] * v[1] + r[2, 2] * v[2]
        };

        private static double[] Add(double[] a, double[] b) => new[] { a[0] + b[0], a[1] + b[1], a[2] + b[2] };
        private static double[] Sub(double[] a, double[] b) => new[] { a[0] - b[0], a[1] - b[1], a[2] - b[2] };
        private static double[] Scale(double[] a, double k) => new[] { a[0] * k, a[1] * k, a[2] * k };
        private static double Dot(double[] a, double[] b) => a[0] * b[0] + a[1] * b[1] + a[2] * b[2];
        private static double[] Cross(double[] a, double[] b) => new[] { a[1] * b[2] - a[2] * b[1], a[2] * b[0] - a[0] * b[2], a[0] * b[1] - a[1] * b[0] };
        private static double[] Unit(double[] a) { double n = Math.Sqrt(Dot(a, a)); return new[] { a[0] / n, a[1] / n, a[2] / n }; }
    }
}

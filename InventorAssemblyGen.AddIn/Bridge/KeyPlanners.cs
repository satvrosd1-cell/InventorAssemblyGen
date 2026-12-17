// Planning of add_parallel_key (catalog: BridgeToolCatalog.General.cs; Inventor calls: KeyBackend.cs).
// A DIN 6885-1 parallel key: the keyway is cut into the shaft (form A rounded ends, form B square) and,
// when a hub is given, through the hub bore; then the Content Center key (Shaft Parts > Keys > Keys -
// Machine) is placed grounded in the shaft keyway. Content Center keys have their origin on the shaft
// surface at the key's start, length along +X, width across Y and height along Z (-t1 .. h - t1).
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
        /// <summary>DIN 6885-1: shaft diameter over..up to (mm) -> key b x h, shaft depth t1, hub depth t2 (mm).</summary>
        internal static readonly (double Over, double UpTo, double B, double H, double T1, double T2)[] Din6885 =
        {
            (6, 8, 2, 2, 1.2, 1.0), (8, 10, 3, 3, 1.8, 1.4), (10, 12, 4, 4, 2.5, 1.8), (12, 17, 5, 5, 3.0, 2.3),
            (17, 22, 6, 6, 3.5, 2.8), (22, 30, 8, 7, 4.0, 3.3), (30, 38, 10, 8, 5.0, 3.3), (38, 44, 12, 8, 5.0, 3.3),
            (44, 50, 14, 9, 5.5, 3.8), (50, 58, 16, 10, 6.0, 4.3), (58, 65, 18, 11, 7.0, 4.4), (65, 75, 20, 12, 7.5, 4.9),
            (75, 85, 22, 14, 9.0, 5.4), (85, 95, 25, 14, 9.0, 5.4), (95, 110, 28, 16, 10.0, 6.4), (110, 130, 32, 18, 11.0, 7.4),
            (130, 150, 36, 20, 12.0, 8.4), (150, 170, 40, 22, 13.0, 9.4)
        };

        private static PlannedOp PlanAddParallelKey(PlanState s, JsonObject a)
        {
            string asmPath = CreatePolicy.Writable(Args.RequiredStr(a, "assembly"), "assembly", AsmExt);
            DocPlan asm = Known(s, asmPath, "assembly");
            if (asm.Kind != "assembly")
                throw new ToolException($"'{asmPath}' is a {asm.Kind}, not an assembly.");
            string name = Name(a, "name", required: true)!;
            HashSet<string> names = asm.Names("occurrence");
            if (names.Contains(name))
                throw new ToolException($"'{Path.GetFileName(asmPath)}' already has an occurrence named '{name}'.");
            string shaft = Args.RequiredStr(a, "shaft_occurrence");
            string? hub = Args.Str(a, "hub_occurrence");
            foreach (string n in hub is null ? new[] { shaft } : new[] { shaft, hub })
                if (!names.Contains(n))
                    throw new ToolException($"'{Path.GetFileName(asmPath)}' has no occurrence named '{n}'.");

            double d = Number(a, "shaft_diameter_mm", required: true);
            var size = Din6885.FirstOrDefault(r => d > r.Over && d <= r.UpTo);
            if (size.B == 0)
                throw new ToolException($"DIN 6885-1 covers shaft diameters over 6 up to 170 mm (got {F(d)}).");
            double lengthMm = Number(a, "length_mm", required: true);
            if (lengthMm < size.B || lengthMm > 400)
                throw new ToolException($"length_mm must be from {F(size.B)} (the key width) to 400.");
            double[] axisPoint = Numbers(a["axis_point_cm"], 3, "axis_point_cm");
            double[] axisDir = Numbers(a["axis_dir"], 3, "axis_dir");
            double an = Math.Sqrt(Dot3(axisDir, axisDir));
            if (an < 1e-9)
                throw new ToolException("'axis_dir' must be a direction, not [0, 0, 0].");
            axisDir = axisDir.Select(v => v / an).ToArray();
            double[] toward = a["toward"] is null ? DefaultToward(axisDir) : Numbers(a["toward"], 3, "toward");
            double[] side = Sub3(toward, axisDir.Select(v => v * Dot3(toward, axisDir)).ToArray());
            double sn = Math.Sqrt(Dot3(side, side));
            if (sn < 1e-6)
                throw new ToolException("'toward' runs along the shaft; give a direction across it (the side the key sits on).");
            side = side.Select(v => v / sn).ToArray();
            double startCm = Number(a, "start_cm", required: true);

            string form = (Args.Str(a, "form") ?? "A").ToUpperInvariant();
            if (form is not ("A" or "B"))
                throw new ToolException("'form' must be 'A' (rounded ends) or 'B' (square ends).");
            string family = Args.Str(a, "family") ?? $"DIN 6885-1 {form}";
            string[] path = { "Shaft Parts", "Keys", "Keys - Machine", form == "A" ? "Rounded" : "Rectangular" };
            var row = new List<(string Column, string Value)> { ("PB", F(size.B)), ("PH", F(size.H)), ("NLG", F(lengthMm)) };
            string member = s.Backend.ResolveContentCenterRow(path, family, row);
            string file = CreatePolicy.Writable(Path.Combine(Path.GetDirectoryName(asmPath)!, "Keys",
                SafeFileName($"{family} {F(size.B)}x{F(size.H)}x{F(lengthMm)}") + ".ipt"), "file", PartExt);
            bool reuse = File.Exists(file) || s.FileTargets.Contains(file);
            if (!reuse)
                s.FileTargets.Add(file);
            names.Add(name);
            asm.Modified = true;

            double r = d / 20, b = size.B / 10, t1 = size.T1 / 10, t2 = size.T2 / 10, len = lengthMm / 10;
            JsonObject Cut(string occ, string kind, double depth) => new()
            {
                ["_doc"] = asmPath, ["occurrence"] = occ, ["kind"] = kind,
                ["axis_point"] = Arr(axisPoint), ["axis_dir"] = Arr(axisDir), ["toward"] = Arr(side),
                ["radius_cm"] = r, ["width_cm"] = b, ["depth_cm"] = depth,
                ["start_cm"] = startCm, ["length_cm"] = len, ["square"] = form == "B",
                ["feature_name"] = $"Keyway {name}"
            };
            // Key frame: X along the shaft, Z out through the key side, origin on the shaft surface at the start.
            double[] origin = Enumerable.Range(0, 3).Select(i => axisPoint[i] + axisDir[i] * startCm + side[i] * r).ToArray();
            double[] y = { side[1] * axisDir[2] - side[2] * axisDir[1], side[2] * axisDir[0] - side[0] * axisDir[2], side[0] * axisDir[1] - side[1] * axisDir[0] };
            var frame = new double[12];
            for (int i = 0; i < 3; i++)
            {
                frame[i * 4] = axisDir[i];
                frame[i * 4 + 1] = y[i];
                frame[i * 4 + 2] = side[i];
                frame[i * 4 + 3] = origin[i];
            }

            string summary = $"parallel key '{name}': {family} {F(size.B)} x {F(size.H)} x {F(lengthMm)} [{member}] for a {F(d)} mm shaft; keyway {F(size.T1)} mm deep in '{shaft}'" +
                             (hub is null ? "" : $" and {F(size.T2)} mm deep through '{hub}'") + $" in {Path.GetFileName(asmPath)}";
            return new PlannedOp
            {
                Summary = summary,
                Preview = new JsonObject
                {
                    ["key"] = $"{F(size.B)} x {F(size.H)} x {F(lengthMm)}", ["t1_mm"] = size.T1, ["t2_mm"] = size.T2,
                    ["member"] = member, ["file"] = file, ["frame"] = Arr(frame)
                },
                Apply = rt =>
                {
                    object doc = rt.Doc(asmPath);
                    rt.EnsureTransaction(doc);
                    var result = new JsonObject();
                    result["shaft_keyway"] = rt.B.Model("keyway_cut", doc, Cut(shaft, "shaft", t1), null);
                    if (hub is not null)
                        result["hub_keyway"] = rt.B.Model("keyway_cut", doc, Cut(hub, "hub", t2), null);
                    if (!reuse)
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                        rt.WriteFile(file, false, () => rt.B.Model("content_center_member", doc, MemberArgs(asmPath, path, family, row, file), null));
                    }
                    result["placed"] = rt.B.Model("add_occurrence", doc, new JsonObject
                    {
                        ["_doc"] = asmPath, ["definition_file"] = file, ["name"] = name, ["frame"] = Arr(frame), ["grounded"] = true
                    }, null);
                    result["key"] = $"{family} {F(size.B)} x {F(size.H)} x {F(lengthMm)}";
                    result["saveNext"] = "Save the shaft and hub parts with save_document, then the assembly.";
                    return result;
                }
            };
        }

        /// <summary>A side direction for the key when none is given: world +Z, or +Y for a vertical shaft.</summary>
        private static double[] DefaultToward(double[] axis) =>
            Math.Abs(axis[2]) > 0.9 ? new double[] { 0, 1, 0 } : new double[] { 0, 0, 1 };
    }
}

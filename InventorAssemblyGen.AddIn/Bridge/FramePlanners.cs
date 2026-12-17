// Planning of add_frame_member and frame_end_cut (catalog: BridgeToolCatalog.General.cs; Inventor calls:
// FrameBackend.cs). Frame Generator has no public API, so a member is a Content Center Structural Shapes
// custom member (B_L = cut length) in '<assembly folder>\Frame\<name>.ipt'. Those parts have the profile
// centred on the origin in XY and run along +Z, so the member is placed with Z from start to end. Profile
// "up" (part Y) follows world Z, or world Y for a vertical member, then turns by rotation_deg.
#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using InventorAssemblyGen.Core.Mcp.Bridge;

namespace InventorAssemblyGen.AddIn.Bridge
{
    internal static partial class CreateTools
    {
        internal static readonly string[] FrameCategories =
        {
            "Angles", "Channels", "I-Beams", "Other", "Round Bars", "Round Tubes",
            "Square/Rectangular Tubes", "Square/Rectangular/Hex Bars", "Tees", "Zees"
        };

        private const double MaxMemberCm = 2000;

        private static PlannedOp PlanAddFrameMember(PlanState s, JsonObject a)
        {
            string asmPath = CreatePolicy.Writable(Args.RequiredStr(a, "assembly"), "assembly", AsmExt);
            DocPlan asm = Known(s, asmPath, "assembly");
            if (asm.Kind != "assembly")
                throw new ToolException($"'{asmPath}' is a {asm.Kind}, not an assembly.");
            string category = Args.RequiredStr(a, "category");
            string? canonical = FrameCategories.FirstOrDefault(c => c.Equals(category, StringComparison.OrdinalIgnoreCase));
            if (canonical is null)
                throw new ToolException($"'category' must be one of {string.Join(", ", FrameCategories)} (Structural Shapes).");
            string[] path = { "Structural Shapes", canonical };
            string family = Args.RequiredStr(a, "family");
            if (a["row"] is not JsonObject rowArg)
                throw new ToolException("'row' is required: {column: value} picking one size, e.g. {\"Designation\": \"40 x 20 x 2\"} (see list_content_center).");
            List<(string Column, string Value)> row = RowArg(rowArg).Select(r => (r.Column, LocalDecimals(r.Value))).ToList();

            double[] start = Numbers(a["start_cm"], 3, "start_cm");
            double[] end = Numbers(a["end_cm"], 3, "end_cm");
            double span = Math.Sqrt(Dot3(Sub3(end, start), Sub3(end, start)));
            if (span < 0.1 || span > MaxMemberCm)
                throw new ToolException($"start_cm to end_cm must be from 0.1 to {F(MaxMemberCm)} cm apart (got {F(span)}).");
            double rotation = a["rotation_deg"] is null ? 0 : Number(a, "rotation_deg", required: true);
            double extStart = a["extend_start_mm"] is null ? 0 : Number(a, "extend_start_mm", required: true) / 10;
            double extEnd = a["extend_end_mm"] is null ? 0 : Number(a, "extend_end_mm", required: true) / 10;
            if (extStart < 0 || extEnd < 0 || extStart > 50 || extEnd > 50)
                throw new ToolException("extend_start_mm and extend_end_mm must be from 0 to 500.");
            bool overwrite = Args.Bool(a, "overwrite", false);

            string name = Name(a, "name", required: true)!;
            HashSet<string> names = asm.Names("occurrence");
            if (names.Contains(name))
                throw new ToolException($"'{Path.GetFileName(asmPath)}' already has an occurrence named '{name}'.");
            string file = CreatePolicy.Writable(Args.Str(a, "file") ?? Path.Combine(Path.GetDirectoryName(asmPath)!, "Frame", SafeFileName(name) + ".ipt"), "file", PartExt);
            string member = s.Backend.ResolveContentCenterRow(path, family, row);
            CheckOutput(s, file, overwrite);
            s.FileTargets.Add(file);
            names.Add(name);
            asm.Modified = true;

            double[] axis = Sub3(end, start).Select(v => v / span).ToArray();
            double[] origin = Sub3(start, axis.Select(v => v * extStart).ToArray());
            double[] frame = MemberFrame(start, end, rotation);
            for (int r = 0; r < 3; r++)
                frame[r * 4 + 3] = origin[r];
            double lengthMm = Math.Round((span + extStart + extEnd) * 10, 3);

            JsonObject create = MemberArgs(asmPath, path, family, row, file);
            create["custom"] = new JsonObject { ["B_L"] = lengthMm };
            var place = new JsonObject
            {
                ["_doc"] = asmPath, ["definition_file"] = file, ["name"] = name,
                ["frame"] = Arr(frame), ["grounded"] = true
            };
            return new PlannedOp
            {
                Summary = $"frame member '{name}': {family} [{member}], {F(lengthMm)} mm from [{string.Join(", ", start.Select(F))}] to [{string.Join(", ", end.Select(F))}] cm (new part {file}) in {Path.GetFileName(asmPath)}",
                Preview = new JsonObject { ["member"] = member, ["file"] = file, ["length_mm"] = lengthMm, ["frame"] = Arr(frame) },
                Apply = rt =>
                {
                    object doc = rt.Doc(asmPath);
                    rt.EnsureTransaction(doc);
                    Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                    var result = new JsonObject();
                    rt.WriteFile(file, overwrite, () => result["created"] = rt.B.Model("content_center_member", doc, create, null));
                    result["placed"] = rt.B.Model("add_occurrence", doc, place, null);
                    result["member"] = member;
                    result["length_mm"] = lengthMm;
                    result["file"] = file;
                    return result;
                }
            };
        }

        private static PlannedOp PlanFrameEndCut(PlanState s, JsonObject a)
        {
            string asmPath = CreatePolicy.Writable(Args.RequiredStr(a, "assembly"), "assembly", AsmExt);
            DocPlan asm = Known(s, asmPath, "assembly");
            if (asm.Kind != "assembly")
                throw new ToolException($"'{asmPath}' is a {asm.Kind}, not an assembly.");
            string mode = (Args.Str(a, "mode") ?? "mitre").ToLowerInvariant() switch
            {
                "mitre" or "miter" => "mitre",
                "trim" => "trim",
                _ => throw new ToolException("'mode' must be 'mitre' or 'trim'.")
            };
            HashSet<string> names = asm.Names("occurrence");
            string member = Args.RequiredStr(a, "occurrence"), other = Args.RequiredStr(a, "other_occurrence");
            foreach (string n in new[] { member, other })
                if (!names.Contains(n))
                    throw new ToolException($"'{Path.GetFileName(asmPath)}' has no occurrence named '{n}'.");
            if (member.Equals(other, StringComparison.OrdinalIgnoreCase))
                throw new ToolException("'occurrence' and 'other_occurrence' must be different members.");
            asm.Modified = true;
            var exec = new JsonObject { ["_doc"] = asmPath, ["occurrence"] = member, ["other_occurrence"] = other, ["mode"] = mode };
            return ModelOp(asmPath, "frame_cut", exec,
                (mode == "mitre" ? $"mitre '{member}' and '{other}' at their joint" : $"trim '{member}' flush against '{other}'") + $" in {Path.GetFileName(asmPath)}");
        }

        /// <summary>"2.5" as this PC's Content Center shows it ("2,5" with a decimal comma).</summary>
        private static string LocalDecimals(string value)
        {
            string sep = CultureInfo.CurrentCulture.NumberFormat.NumberDecimalSeparator;
            return sep == "." ? value : Regex.Replace(value, @"(?<=\d)\.(?=\d)", sep);
        }

        /// <summary>Placement (3x4, row-major, cm) whose Z axis runs from start to end.</summary>
        internal static double[] MemberFrame(double[] start, double[] end, double rotationDeg)
        {
            double[] z = Sub3(end, start);
            double len = Math.Sqrt(Dot3(z, z));
            z = z.Select(v => v / len).ToArray();
            double[] reference = Math.Abs(z[2]) > 0.999 ? new double[] { 0, 1, 0 } : new double[] { 0, 0, 1 };
            double[] y = Sub3(reference, z.Select(v => v * Dot3(reference, z)).ToArray());
            double ny = Math.Sqrt(Dot3(y, y));
            y = y.Select(v => v / ny).ToArray();
            double[] x = { y[1] * z[2] - y[2] * z[1], y[2] * z[0] - y[0] * z[2], y[0] * z[1] - y[1] * z[0] };
            double c = Math.Cos(rotationDeg * Math.PI / 180), s = Math.Sin(rotationDeg * Math.PI / 180);
            double[] xr = { c * x[0] + s * y[0], c * x[1] + s * y[1], c * x[2] + s * y[2] };
            double[] yr = { -s * x[0] + c * y[0], -s * x[1] + c * y[1], -s * x[2] + c * y[2] };
            var frame = new double[12];
            for (int r = 0; r < 3; r++)
            {
                frame[r * 4] = xr[r];
                frame[r * 4 + 1] = yr[r];
                frame[r * 4 + 2] = z[r];
                frame[r * 4 + 3] = start[r];
            }
            return frame;
        }

        private static double[] Sub3(double[] a, double[] b) => new[] { a[0] - b[0], a[1] - b[1], a[2] - b[2] };

        private static double Dot3(double[] a, double[] b) => a[0] * b[0] + a[1] * b[1] + a[2] * b[2];
    }
}

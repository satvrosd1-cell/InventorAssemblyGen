// Planning and calculation of create_spring (catalog: BridgeToolCatalog.General.cs; Inventor calls:
// SpringBackend.cs). Stands in for the Design Accelerator spring generators, which have no public API:
// the spring is a plain part (axis along part Z from 0) and the result carries the spring numbers with
// their formulas (EN 13906-1/-3 for coil springs, Almen-Laszlo for Belleville washers).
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
        private static PlannedOp PlanCreateSpring(PlanState s, JsonObject a)
        {
            string kind = (Args.Str(a, "kind") ?? "compression").ToLowerInvariant();
            if (kind is not ("compression" or "extension" or "torsion" or "belleville"))
                throw new ToolException("'kind' must be 'compression', 'extension', 'torsion' or 'belleville'.");
            string name = Name(a, "name", required: true)!;
            double g = a["shear_modulus_mpa"] is null ? 81500 : Number(a, "shear_modulus_mpa", required: true);
            double e = a["elastic_modulus_mpa"] is null ? 206000 : Number(a, "elastic_modulus_mpa", required: true);
            var exec = new JsonObject { ["kind"] = kind, ["material"] = Args.Str(a, "material") };
            var calc = new JsonObject();
            var formulas = new JsonArray();
            string desc;

            if (kind == "belleville")
            {
                double de = Number(a, "outer_d_mm", required: true), di = Number(a, "inner_d_mm", required: true);
                double t = Number(a, "thickness_mm", required: true), l0 = Number(a, "free_height_mm", required: true);
                if (di <= 0 || de <= di || t <= 0 || t >= (de - di) / 2 || l0 <= t || l0 > t + (de - di) / 2)
                    throw new ToolException("Belleville: need 0 < inner_d_mm < outer_d_mm, 0 < thickness_mm < (De - Di)/2 and thickness_mm < free_height_mm.");
                double h0 = l0 - t, delta = de / di, mu = 0.3;
                double k1 = 1 / Math.PI * Math.Pow((delta - 1) / delta, 2) / ((delta + 1) / (delta - 1) - 2 / Math.Log(delta));
                double F(double sd) => 4 * e / (1 - mu * mu) * Math.Pow(t, 4) / (k1 * de * de) * (sd / t) * ((h0 / t - sd / t) * (h0 / t - sd / (2 * t)) + 1);
                calc["h0_mm"] = R4(h0);
                calc["h0_over_t"] = R4(h0 / t);
                calc["K1"] = R4(k1);
                calc["force_n"] = new JsonObject
                {
                    ["s_0.25h0"] = R4(F(0.25 * h0)), ["s_0.5h0"] = R4(F(0.5 * h0)), ["s_0.75h0"] = R4(F(0.75 * h0)), ["s_h0_flat"] = R4(F(h0))
                };
                formulas.Add("F(s) = 4E/(1-mu^2) * t^4/(K1*De^2) * s/t * [(h0/t - s/t)(h0/t - s/(2t)) + 1], mu = 0.3");
                formulas.Add("K1 = 1/pi * ((delta-1)/delta)^2 / ((delta+1)/(delta-1) - 2/ln(delta)), delta = De/Di");
                exec["outer_d_cm"] = de / 10; exec["inner_d_cm"] = di / 10; exec["t_cm"] = t / 10; exec["h0_cm"] = h0 / 10;
                desc = $"Disc spring {F(de)} x {F(di)} x {F(t)}, l0 {F(l0)}";
            }
            else
            {
                double d = Number(a, "wire_d_mm", required: true), dm = Number(a, "mean_d_mm", required: true);
                double n = Number(a, "active_coils", required: true);
                if (d < 0.1 || d > 60 || dm <= d)
                    throw new ToolException("'wire_d_mm' must be 0.1..60 and 'mean_d_mm' larger than it.");
                double c = dm / d;
                if (c < 3 || c > 25)
                    throw new ToolException($"Spring index D/d = {F(c)} is outside 3..25; pick another wire or mean diameter.");
                if (n < 1 || n > 200)
                    throw new ToolException("'active_coils' must be 1..200.");
                bool left = Args.Bool(a, "left_hand", false);
                exec["d_cm"] = d / 10; exec["mean_d_cm"] = dm / 10; exec["left_hand"] = left;
                calc["spring_index"] = R4(c);
                calc["outer_d_mm"] = R4(dm + d);
                calc["inner_d_mm"] = R4(dm - d);

                if (kind == "torsion")
                {
                    double leg = a["leg_length_mm"] is null ? dm : Number(a, "leg_length_mm", required: true);
                    if (leg <= 0 || leg > 2000)
                        throw new ToolException("'leg_length_mm' must be 0..2000.");
                    double rate = e * Math.Pow(d, 4) / (3667 * dm * n);
                    double q = (c + 0.07) / (c - 0.75);
                    calc["rate_nmm_per_deg"] = R4(rate);
                    calc["stress_factor_q"] = R4(q);
                    formulas.Add("R = E d^4 / (3667 D n)  [N mm per degree]");
                    formulas.Add("sigma = q * 32 M / (pi d^3), q = (w + 0.07)/(w - 0.75), w = D/d");
                    if (a["working_torque_nmm"] is not null)
                    {
                        double m = Number(a, "working_torque_nmm", required: true);
                        calc["working_angle_deg"] = R4(m / rate);
                        calc["working_stress_mpa"] = R4(q * 32 * m / (Math.PI * Math.Pow(d, 3)));
                    }
                    exec["coils"] = n; exec["pitch_cm"] = 1.02 * d / 10; exec["z0_cm"] = d / 20; exec["leg_cm"] = leg / 10;
                    desc = $"Torsion spring d{F(d)} D{F(dm)} n{F(n)}, legs {F(leg)}";
                }
                else
                {
                    double rate = g * Math.Pow(d, 4) / (8 * Math.Pow(dm, 3) * n);
                    double kb = (c + 0.5) / (c - 0.75);
                    double Tau(double f) => kb * 8 * f * dm / (Math.PI * Math.Pow(d, 3));
                    calc["rate_n_per_mm"] = R4(rate);
                    calc["stress_factor_k"] = R4(kb);
                    formulas.Add("R = G d^4 / (8 D^3 n)");
                    formulas.Add("tau_k = k * 8 F D / (pi d^3), k = (w + 0.5)/(w - 0.75), w = D/d (Bergstraesser)");
                    if (kind == "compression")
                    {
                        double l0 = Number(a, "free_length_mm", required: true);
                        string ends = (Args.Str(a, "ends") ?? "closed_ground").ToLowerInvariant();
                        if (ends is not ("closed_ground" or "closed" or "open"))
                            throw new ToolException("'ends' must be 'closed_ground', 'closed' or 'open'.");
                        double nt = ends == "open" ? n : n + 2;
                        double ls = ends switch { "closed_ground" => nt * d, "closed" => (nt + 1.5) * d, _ => (n + 1) * d };
                        if (l0 <= ls * 1.05)
                            throw new ToolException($"free_length_mm {F(l0)} is too short: the solid length is {F(R4(ls))} mm with {F(nt)} total coils.");
                        double sn = l0 - ls;
                        calc["total_coils"] = nt;
                        calc["solid_length_mm"] = R4(ls);
                        calc["travel_to_solid_mm"] = R4(sn);
                        calc["force_at_solid_n"] = R4(rate * sn);
                        calc["stress_at_solid_mpa"] = R4(Tau(rate * sn));
                        calc["pitch_mm"] = R4((l0 - (ends == "closed_ground" ? 2 : 3) * d) / n);
                        formulas.Add(ends == "closed_ground" ? "Ls = nt d" : ends == "closed" ? "Ls = (nt + 1.5) d" : "Ls = (n + 1) d");
                        bool ground = ends == "closed_ground";
                        exec["coils"] = nt; exec["flat_ends"] = ends != "open"; exec["ground"] = ground;
                        exec["z0_cm"] = ground ? 0 : d / 20; exec["height_cm"] = (ground ? l0 : l0 - d) / 10; exec["free_length_cm"] = l0 / 10;
                        desc = $"Compression spring d{F(d)} D{F(dm)} L0 {F(l0)} n{F(n)}";
                    }
                    else
                    {
                        exec["coils"] = n; exec["pitch_cm"] = 1.02 * d / 10; exec["z0_cm"] = d / 20;
                        calc["body_length_mm"] = R4((1.02 * n + 1) * d);
                        calc["length_over_loops_mm"] = R4(1.02 * n * d + dm + 2 * d);
                        calc["loops"] = "half loops (simplified), initial tension not modelled";
                        desc = $"Extension spring d{F(d)} D{F(dm)} n{F(n)}";
                    }
                    if (a["working_force_n"] is not null)
                    {
                        double f = Number(a, "working_force_n", required: true);
                        calc["working_deflection_mm"] = R4(f / rate);
                        calc["working_stress_mpa"] = R4(Tau(f));
                    }
                }
            }
            calc["formulas"] = formulas;
            calc["moduli_mpa"] = new JsonObject { ["G"] = g, ["E"] = e };
            exec["description"] = desc;

            (string file, string? asmPath, double[]? frame) = NewPartTarget(s, a, name, "Springs", partAxis: 2);
            exec["file"] = file;
            bool overwrite = Args.Bool(a, "overwrite", false);
            var preview = new JsonObject { ["file"] = file, ["calc"] = calc.DeepClone(), ["spring"] = exec.DeepClone() };
            return new PlannedOp
            {
                Summary = $"{kind} spring '{name}': {desc} as {file}" + (asmPath is null ? "" : $", placed in {Path.GetFileName(asmPath)}"),
                Preview = preview,
                Apply = rt =>
                {
                    object? doc = asmPath is null ? null : rt.Doc(asmPath);
                    Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                    JsonObject result = new JsonObject();
                    rt.WriteFile(file, overwrite, () => result = rt.B.Model("spring_part", doc!, (JsonObject)exec.DeepClone(), null));
                    result["file"] = file;
                    // The part is built before the assembly transaction: features of a new part made inside it come out invalid.
                    if (doc is not null)
                        rt.EnsureTransaction(doc);
                    result["calc"] = calc.DeepClone();
                    if (doc is not null)
                        result["placed"] = rt.B.Model("add_occurrence", doc, new JsonObject
                        {
                            ["_doc"] = asmPath, ["definition_file"] = file, ["name"] = name, ["frame"] = Arr(frame!), ["grounded"] = true
                        }, null);
                    return result;
                }
            };
        }

        private static double R4(double v) => Math.Round(v, 4);

        /// <summary>
        /// Output file and optional placement of a generated part: 'file', or &lt;assembly folder&gt;\&lt;folder&gt;\&lt;name&gt;.ipt
        /// placed with its part axis (0 = X, 2 = Z) along axis_dir and its origin at axis_point_cm.
        /// </summary>
        private static (string File, string? Assembly, double[]? Frame) NewPartTarget(PlanState s, JsonObject a, string name, string folder, int partAxis)
        {
            bool overwrite = Args.Bool(a, "overwrite", false);
            string? asmPath = Args.Str(a, "assembly") is string ap ? CreatePolicy.Writable(ap, "assembly", AsmExt) : null;
            DocPlan? asm = null;
            if (asmPath is not null)
            {
                asm = Known(s, asmPath, "assembly");
                if (asm.Kind != "assembly")
                    throw new ToolException($"'{asmPath}' is a {asm.Kind}, not an assembly.");
                if (asm.Names("occurrence").Contains(name))
                    throw new ToolException($"'{Path.GetFileName(asmPath)}' already has an occurrence named '{name}'.");
            }
            string? fileArg = Args.Str(a, "file");
            if (fileArg is null && asmPath is null)
                throw new ToolException($"Give 'file' (the new .ipt) or 'assembly' (the part goes to <assembly folder>\\{folder}\\<name>.ipt).");
            string file = CreatePolicy.Writable(fileArg ?? Path.Combine(Path.GetDirectoryName(asmPath!)!, folder, SafeFileName(name) + ".ipt"), "file", PartExt);
            CheckOutput(s, file, overwrite);
            s.FileTargets.Add(file);
            if (asm is null)
                return (file, null, null);

            double[] p = a["axis_point_cm"] is null ? new double[3] : Numbers(a["axis_point_cm"], 3, "axis_point_cm");
            double[] dir = a["axis_dir"] is null ? (partAxis == 0 ? new double[] { 1, 0, 0 } : new double[] { 0, 0, 1 }) : Numbers(a["axis_dir"], 3, "axis_dir");
            double dn = Math.Sqrt(Dot3(dir, dir));
            if (dn < 1e-9)
                throw new ToolException("'axis_dir' must be a direction, not [0, 0, 0].");
            dir = dir.Select(v => v / dn).ToArray();
            // Two directions across the axis, then the part axes mapped to (dir, u, v) with a right-handed frame.
            double[] up = Math.Abs(dir[2]) > 0.9 ? new double[] { 1, 0, 0 } : new double[] { 0, 0, 1 };
            double[] u = Sub3(up, dir.Select(w => w * Dot3(up, dir)).ToArray());
            double un = Math.Sqrt(Dot3(u, u));
            u = u.Select(w => w / un).ToArray();
            double[] v = { dir[1] * u[2] - dir[2] * u[1], dir[2] * u[0] - dir[0] * u[2], dir[0] * u[1] - dir[1] * u[0] };
            // partAxis 0: X = dir, Y = v, Z = u (dir x v = u). partAxis 2: X = u, Y = v... need X x Y = Z = dir: u x v = dir.
            double[][] cols = partAxis == 0 ? new[] { dir, v, u } : new[] { u, v, dir };
            if (partAxis == 0)
            {
                // dir x v = -(v x dir) = -u, so flip v to keep the frame right-handed.
                cols[1] = v.Select(w => -w).ToArray();
            }
            var frame = new double[12];
            for (int i = 0; i < 3; i++)
            {
                frame[i * 4] = cols[0][i];
                frame[i * 4 + 1] = cols[1][i];
                frame[i * 4 + 2] = cols[2][i];
                frame[i * 4 + 3] = p[i];
            }
            asm.Names("occurrence").Add(name);
            asm.Modified = true;
            return (file, asmPath, frame);
        }
    }
}

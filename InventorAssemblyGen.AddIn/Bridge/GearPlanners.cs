// Planning and numbers of create_spur_gear (catalog: BridgeToolCatalog.General.cs; Inventor calls:
// GearBackend.cs). Stands in for the Design Accelerator spur gear generator, which has no public API:
// an external involute spur gear (ISO 53 basic rack: addendum m, dedendum 1.25 m) as a plain part, axis
// along part Z, with its gear numbers, the centre distance and contact ratio for a mate, and forces.
#nullable enable
using System;
using System.IO;
using System.Text.Json.Nodes;
using InventorAssemblyGen.Core.Mcp.Bridge;

namespace InventorAssemblyGen.AddIn.Bridge
{
    internal static partial class CreateTools
    {
        private static double Involute(double a) => Math.Tan(a) - a;

        private static PlannedOp PlanCreateSpurGear(PlanState s, JsonObject a)
        {
            string name = Name(a, "name", required: true)!;
            double m = Number(a, "module_mm", required: true);
            int z = Args.Int(a, "teeth", 0, 6, 400);
            if (a["teeth"] is null)
                throw new ToolException("'teeth' is required (6 to 400).");
            double b = Number(a, "face_width_mm", required: true);
            double alphaDeg = a["pressure_angle_deg"] is null ? 20 : Number(a, "pressure_angle_deg", required: true);
            double x = a["profile_shift"] is null ? 0 : Number(a, "profile_shift", required: true);
            double bore = a["bore_mm"] is null ? 0 : Number(a, "bore_mm", required: true);
            double phaseDeg = a["phase_deg"] is null ? 0 : Number(a, "phase_deg", required: true);
            if (m < 0.2 || m > 50) throw new ToolException("'module_mm' must be 0.2..50.");
            if (b <= 0 || b > 2000) throw new ToolException("'face_width_mm' must be 0..2000.");
            if (alphaDeg < 14.5 || alphaDeg > 30) throw new ToolException("'pressure_angle_deg' must be 14.5..30.");
            if (x < -1 || x > 1.5) throw new ToolException("'profile_shift' must be -1..1.5 (times the module).");

            double alpha = alphaDeg * Math.PI / 180;
            double d = m * z, rb = d / 2 * Math.Cos(alpha), ra = d / 2 + m * (1 + x), rf = d / 2 - m * (1.25 - x);
            if (rf <= 0) throw new ToolException("Too few teeth for this module: the root circle has no material.");
            if (bore < 0 || bore >= 2 * rf - 2 * m)
                throw new ToolException($"'bore_mm' must leave at least one module of rim under the teeth (below {F(Math.Round(2 * rf - 2 * m, 3))} mm).");
            double psi = (Math.PI / 2 + 2 * x * Math.Tan(alpha)) / z;
            double tipHalf = psi + Involute(alpha) - Involute(Math.Acos(Math.Min(1, rb / ra)));
            if (tipHalf <= 0)
                throw new ToolException("The teeth come to a point before the tip circle; lower 'profile_shift' or use more teeth.");
            double rho0 = Math.Max(rb, rf);
            if (Math.PI / z - psi - Involute(alpha) + Involute(Math.Acos(Math.Min(1, rb / rho0))) <= 0)
                throw new ToolException("The tooth gap closes at the root; raise 'profile_shift' or use more teeth.");

            var calc = new JsonObject
            {
                ["pitch_d_mm"] = R4(d), ["tip_d_mm"] = R4(2 * ra), ["root_d_mm"] = R4(2 * rf), ["base_d_mm"] = R4(2 * rb),
                ["circular_pitch_mm"] = R4(Math.PI * m), ["base_pitch_mm"] = R4(Math.PI * m * Math.Cos(alpha)),
                ["tooth_thickness_at_pitch_mm"] = R4(m * (Math.PI / 2 + 2 * x * Math.Tan(alpha))),
                ["tip_thickness_mm"] = R4(2 * tipHalf * ra)
            };
            var warnings = new JsonArray();
            double zMin = 2 * (1 - x) / Math.Pow(Math.Sin(alpha), 2);
            if (z < zMin)
                warnings.Add($"Undercut: {z} teeth is below {F(Math.Round(zMin, 1))} for this profile shift; real teeth would be undercut (the model has no undercut). Raise profile_shift to {F(Math.Round(1 - z * Math.Pow(Math.Sin(alpha), 2) / 2, 3))}.");
            if (a["mate_teeth"] is not null)
            {
                int z2 = Args.Int(a, "mate_teeth", 0, 6, 2000);
                double rb2 = m * z2 / 2 * Math.Cos(alpha), ra2 = m * z2 / 2 + m;
                // Working pressure angle from inv(aw) = inv(alpha) + 2 x tan(alpha) / (z1 + z2) (Newton), then a = a0 cos(alpha) / cos(aw).
                double target = Involute(alpha) + 2 * x * Math.Tan(alpha) / (z + z2), aw = alpha;
                for (int i = 0; i < 50; i++)
                    aw -= (Involute(aw) - target) / Math.Pow(Math.Tan(aw), 2);
                double ctr = m * (z + z2) / 2 * Math.Cos(alpha) / Math.Cos(aw);
                double eps = (Math.Sqrt(ra * ra - rb * rb) + Math.Sqrt(ra2 * ra2 - rb2 * rb2) - ctr * Math.Sin(aw)) / (Math.PI * m * Math.Cos(alpha));
                calc["mate"] = new JsonObject
                {
                    ["teeth"] = z2, ["ratio"] = R4((double)z2 / z), ["center_distance_mm"] = R4(ctr),
                    ["working_pressure_angle_deg"] = R4(aw * 180 / Math.PI), ["contact_ratio"] = R4(eps),
                    ["mate_phase_deg"] = z2 % 2 == 0 ? R4(180.0 / z2) : 0,
                    ["note"] = "Mate without profile shift, its centre on +X of this gear at center_distance_mm; give it phase_deg = mate_phase_deg so a tooth sits in this gear's gap on +X."
                };
                if (eps < 1.2)
                    warnings.Add($"Contact ratio {F(R4(eps))} is below 1.2.");
            }
            if (a["torque_nm"] is not null)
            {
                double t = Number(a, "torque_nm", required: true);
                double ft = 2000 * t / d;
                calc["tangential_force_n"] = R4(ft);
                calc["radial_force_n"] = R4(ft * Math.Tan(alpha));
            }
            calc["formulas"] = new JsonArray(
                "d = m z, da = d + 2m(1 + x), df = d - 2m(1.25 - x), db = d cos(alpha)",
                "flank: theta(r) = psi + inv(alpha) - inv(acos(rb/r)), psi = (pi/2 + 2x tan(alpha))/z, inv(a) = tan(a) - a",
                "contact ratio = (sqrt(ra1^2 - rb1^2) + sqrt(ra2^2 - rb2^2) - a sin(alpha_w)) / (pi m cos(alpha))",
                "Ft = 2T/d, Fr = Ft tan(alpha)");
            calc["warnings"] = warnings;

            string desc = $"Spur gear m{F(m)} z{z} b{F(b)}" + (x != 0 ? $" x{F(x)}" : "");
            var exec = new JsonObject
            {
                ["teeth"] = z, ["m_cm"] = m / 10, ["rb_cm"] = rb / 10, ["ra_cm"] = ra / 10, ["rf_cm"] = rf / 10,
                ["psi_rad"] = psi, ["alpha_rad"] = alpha, ["b_cm"] = b / 10, ["bore_cm"] = bore / 10,
                ["phase_rad"] = phaseDeg * Math.PI / 180, ["material"] = Args.Str(a, "material"), ["description"] = desc
            };
            (string file, string? asmPath, double[]? frame) = NewPartTarget(s, a, name, "Gears", partAxis: 2);
            exec["file"] = file;
            bool overwrite = Args.Bool(a, "overwrite", false);
            return new PlannedOp
            {
                Summary = $"spur gear '{name}': {desc} as {file}" + (asmPath is null ? "" : $", placed in {Path.GetFileName(asmPath)}"),
                Preview = new JsonObject { ["file"] = file, ["calc"] = calc.DeepClone() },
                Apply = rt =>
                {
                    object? doc = asmPath is null ? null : rt.Doc(asmPath);
                    Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                    JsonObject result = new JsonObject();
                    rt.WriteFile(file, overwrite, () => result = rt.B.Model("spur_gear_part", doc!, (JsonObject)exec.DeepClone(), null));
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
    }
}

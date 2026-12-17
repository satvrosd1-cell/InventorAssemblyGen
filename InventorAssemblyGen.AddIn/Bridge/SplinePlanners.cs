// Planning of add_spline (catalog: BridgeToolCatalog.General.cs; Inventor calls: SplineBackend.cs).
// Stands in for the Design Accelerator spline generators (no public API): ISO 14 straight-sided splines
// (light and medium series, n x d x D, width B) and DIN 5480 involute splines (30 degrees, module m,
// reference diameter dB, profile shift from dB = m z + 2 x m + 1.1 m), cut into a shaft occurrence and,
// with hub_occurrence, right through the hub. Zero clearance and sharp corners (no fillets, no run-out).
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
        /// <summary>ISO 14 straight-sided splines: series, n, d (inner), D (outer), B (width), mm.</summary>
        internal static readonly (string Series, int N, double D1, double D2, double B)[] Iso14 =
        {
            ("light", 6, 23, 26, 6), ("light", 6, 26, 30, 6), ("light", 6, 28, 32, 7), ("light", 8, 32, 36, 6),
            ("light", 8, 36, 40, 7), ("light", 8, 42, 46, 8), ("light", 8, 46, 50, 9), ("light", 8, 52, 58, 10),
            ("light", 8, 56, 62, 10), ("light", 8, 62, 68, 12), ("light", 10, 72, 78, 12), ("light", 10, 82, 88, 12),
            ("light", 10, 92, 98, 14), ("light", 10, 102, 108, 16), ("light", 10, 112, 120, 18),
            ("medium", 6, 11, 14, 3), ("medium", 6, 13, 16, 3.5), ("medium", 6, 16, 20, 4), ("medium", 6, 18, 22, 5),
            ("medium", 6, 21, 25, 5), ("medium", 6, 23, 28, 6), ("medium", 6, 26, 32, 6), ("medium", 6, 28, 34, 7),
            ("medium", 8, 32, 38, 6), ("medium", 8, 36, 42, 7), ("medium", 8, 42, 48, 8), ("medium", 8, 46, 54, 9),
            ("medium", 8, 52, 60, 10), ("medium", 8, 56, 65, 10), ("medium", 8, 62, 72, 12), ("medium", 10, 72, 82, 12),
            ("medium", 10, 82, 92, 12), ("medium", 10, 92, 102, 14), ("medium", 10, 102, 112, 16), ("medium", 10, 112, 125, 18)
        };

        private const int SplineSegments = 24;

        private static PlannedOp PlanAddSpline(PlanState s, JsonObject a)
        {
            string asmPath = CreatePolicy.Writable(Args.RequiredStr(a, "assembly"), "assembly", AsmExt);
            DocPlan asm = Known(s, asmPath, "assembly");
            if (asm.Kind != "assembly")
                throw new ToolException($"'{asmPath}' is a {asm.Kind}, not an assembly.");
            HashSet<string> names = asm.Names("occurrence");
            string shaft = Args.RequiredStr(a, "shaft_occurrence");
            string? hub = Args.Str(a, "hub_occurrence");
            foreach (string o in hub is null ? new[] { shaft } : new[] { shaft, hub })
                if (!names.Contains(o))
                    throw new ToolException($"'{Path.GetFileName(asmPath)}' has no occurrence named '{o}'.");
            string name = Name(a, "name", required: false) ?? "Spline";
            double[] axisPoint = Numbers(a["axis_point_cm"], 3, "axis_point_cm");
            double[] axisDir = Numbers(a["axis_dir"], 3, "axis_dir");
            if (Math.Sqrt(Dot3(axisDir, axisDir)) < 1e-9)
                throw new ToolException("'axis_dir' must be a direction, not [0, 0, 0].");
            double startCm = Number(a, "start_cm", required: true);
            double lengthMm = Number(a, "length_mm", required: true);
            if (lengthMm <= 0 || lengthMm > 2000)
                throw new ToolException("'length_mm' must be 0..2000.");
            string kind = (Args.Str(a, "kind") ?? "parallel").ToLowerInvariant();

            int n;
            Func<double, double> shaftHalf, hubHalf;
            double sIn, sOut, sProbe, hIn, hOut, hProbe;
            string designation, shaftDia;
            var calc = new JsonObject();
            if (kind == "parallel")
            {
                string series = (Args.Str(a, "series") ?? "light").ToLowerInvariant();
                double dIn = Number(a, "inner_d_mm", required: true);
                var row = Iso14.FirstOrDefault(r => r.Series == series && Math.Abs(r.D1 - dIn) < 1e-6);
                if (row.N == 0)
                    throw new ToolException($"No ISO 14 {series} series spline with d = {F(dIn)} mm. Sizes: " +
                        string.Join(", ", Iso14.Where(r => r.Series == series).Select(r => $"{r.N}x{F(r.D1)}x{F(r.D2)}")) + ".");
                n = row.N;
                double ri = row.D1 / 20, ro = row.D2 / 20, h = row.B / 20, aTooth = Math.PI / n;
                if (Math.Asin(h / ri) >= aTooth)
                    throw new ToolException("This spline has no space between teeth at the inner diameter.");
                // Shaft: gap centred on 0 between teeth at +-pi/n; a point h off the tooth line at radius r sits at pi/n - asin(h/r).
                shaftHalf = r => aTooth - Math.Asin(h / r);
                sIn = ri; sOut = ro + 0.05; sProbe = (ri + ro) / 2;
                // Hub: the slot a tooth sits in, width B, from just inside the bore (d) to D.
                hubHalf = r => Math.Asin(h / r);
                hIn = ri - 0.05; hOut = ro; hProbe = (ri + ro) / 2;
                designation = $"ISO 14 {n} x {F(row.D1)} x {F(row.D2)} ({series}), B = {F(row.B)}";
                shaftDia = $"the shaft must be D = {F(row.D2)} mm over the spline length and the hub bore d = {F(row.D1)} mm";
                calc["n"] = n; calc["d_mm"] = row.D1; calc["D_mm"] = row.D2; calc["B_mm"] = row.B;
            }
            else if (kind == "involute")
            {
                double dB = Number(a, "reference_d_mm", required: true);
                double m = Number(a, "module_mm", required: true);
                if (m < 0.3 || m > 10 || dB < 6 || dB > 500)
                    throw new ToolException("'module_mm' must be 0.3..10 and 'reference_d_mm' 6..500.");
                int z = a["teeth"] is null ? (int)Math.Floor((dB - 1.1 * m) / m + 1e-9) : Args.Int(a, "teeth", 0, 6, 200);
                double xs = (dB - 1.1 * m - m * z) / (2 * m);
                if (xs < -0.6 || xs > 0.6)
                    throw new ToolException($"{z} teeth give a profile shift of {F(Math.Round(xs, 3))}; DIN 5480 keeps it near -0.05..0.45. Leave 'teeth' out to pick it.");
                n = z;
                double alpha = Math.PI / 6, r = m * z / 2, rb = r * Math.Cos(alpha);
                double psi = (Math.PI / 2 + 2 * xs * Math.Tan(alpha)) / z;
                double Theta(double rho) => psi + Involute(alpha) - Involute(Math.Acos(Math.Min(1, rb / Math.Max(rho, rb))));
                double ra1 = dB / 2 - 0.1 * m, rf1 = dB / 2 - 1.1 * m, ra2 = dB / 2 - m, rf2 = dB / 2;
                if (Theta(Math.Max(ra1, rf2)) <= 0)
                    throw new ToolException("The spline teeth come to a point; check module_mm and teeth.");
                shaftHalf = rho => Math.PI / z - Theta(rho);
                sIn = rf1 / 10; sOut = (dB / 2 + 0.5 * m) / 10; sProbe = (rf1 + ra1) / 20;
                hubHalf = rho => Theta(rho);
                hIn = (ra2 - 0.1 * m) / 10; hOut = rf2 / 10; hProbe = (ra2 + rf2) / 20;
                if (shaftHalf(rf1) <= 0)
                    throw new ToolException("The spline gap closes at the root; check module_mm and teeth.");
                // The half-angle functions above take mm; convert at the sampling below.
                Func<double, double> sh = shaftHalf, hh = hubHalf;
                shaftHalf = rc => sh(rc * 10);
                hubHalf = rc => hh(rc * 10);
                designation = $"DIN 5480 W {F(dB)} x {F(m)} x {z} (30 deg, x = {F(Math.Round(xs, 3))})";
                shaftDia = $"the shaft must be {F(Math.Round(2 * ra1, 3))} mm (dB - 0.2 m) over the spline length and the hub bore {F(Math.Round(2 * ra2, 3))} mm (dB - 2 m)";
                calc["teeth"] = z; calc["profile_shift"] = Math.Round(xs, 4); calc["pitch_d_mm"] = R4(m * z);
                calc["shaft_tip_d_mm"] = R4(2 * ra1); calc["shaft_root_d_mm"] = R4(2 * rf1);
                calc["hub_tip_d_mm"] = R4(2 * ra2); calc["hub_root_d_mm"] = R4(2 * rf2);
            }
            else
            {
                throw new ToolException("'kind' must be 'parallel' (ISO 14) or 'involute' (DIN 5480).");
            }
            calc["designation"] = designation;
            calc["requires"] = shaftDia;

            JsonArray Halves(Func<double, double> half, double rIn, double rOut) =>
                new JsonArray(Enumerable.Range(0, SplineSegments + 1).Select(i => (JsonNode?)half(rIn + (rOut - rIn) * i / SplineSegments)).ToArray());
            JsonObject Cut(string occ, string part, Func<double, double> half, double rIn, double rOut, double probe) => new()
            {
                ["_doc"] = asmPath, ["occurrence"] = occ, ["kind"] = part, ["axis_point"] = Arr(axisPoint), ["axis_dir"] = Arr(axisDir),
                ["start_cm"] = startCm, ["length_cm"] = lengthMm / 10, ["count"] = n, ["r_in_cm"] = rIn, ["r_out_cm"] = rOut,
                ["probe_r_cm"] = probe, ["half_angles"] = Halves(half, rIn, rOut), ["feature_name"] = name
            };
            JsonObject shaftCut = Cut(shaft, "shaft", shaftHalf, sIn, sOut, sProbe);
            JsonObject? hubCut = hub is null ? null : Cut(hub, "hub", hubHalf, hIn, hOut, hProbe);
            asm.Modified = true;
            return new PlannedOp
            {
                Summary = $"spline '{name}': {designation}, {F(lengthMm)} mm in '{shaft}'" + (hub is null ? "" : $" and through '{hub}'") + $" in {Path.GetFileName(asmPath)}",
                Preview = new JsonObject { ["calc"] = calc.DeepClone() },
                Apply = rt =>
                {
                    object doc = rt.Doc(asmPath);
                    // No global transaction: Inventor fails to commit one over these sketch-and-cut edits in two parts.
                    var result = new JsonObject { ["shaft"] = rt.B.Model("spline_cut", doc, shaftCut, null) };
                    if (hubCut is not null)
                        result["hub"] = rt.B.Model("spline_cut", doc, hubCut, null);
                    result["calc"] = calc.DeepClone();
                    result["saveNext"] = "Save the shaft and hub parts with save_document, then the assembly.";
                    return result;
                }
            };
        }
    }
}

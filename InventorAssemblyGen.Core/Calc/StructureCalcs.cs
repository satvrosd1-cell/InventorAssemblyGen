// Tolerance stack-up (worst case and statistical RSS), beams (simple, cantilever, fixed-fixed; point load and
// uniform load by superposition of the closed-form deflection curves), columns (Euler and Johnson) and plates
// (circular; rectangular simply supported by the Navier series, clamped by Timoshenko's coefficients). Units: mm, N, MPa.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace InventorAssemblyGen.Core.Calc
{
    public static partial class EngineeringCalc
    {
        private static JsonObject ToleranceStack(Ctx c)
        {
            JsonElement dims = c.Arr("dimensions");
            if (dims.GetArrayLength() == 0 || dims.GetArrayLength() > 200) throw new CalcException("'dimensions' must have 1 to 200 entries.");
            double nominal = 0, wcMax = 0, wcMin = 0, mean = 0, variance = 0;
            double z = c.Num("sigma_level", 3, 1, 6);
            var rows = new JsonArray();
            int i = 0;
            foreach (JsonElement d in dims.EnumerateArray())
            {
                i++;
                if (d.ValueKind != JsonValueKind.Object) throw new CalcException("Each dimension must be an object {name, nominal_mm, plus_mm, minus_mm, direction}.");
                var dc = new Ctx(d);
                string name = dc.Has("name") ? dc.Str("name") : "D" + i;
                double nom = dc.Num("nominal_mm");
                double plus, minus;
                if (dc.Has("tolerance_mm")) plus = minus = dc.Num("tolerance_mm", null, 0);
                else { plus = dc.Num("plus_mm", 0); minus = dc.Num("minus_mm", 0); }
                if (minus < 0) minus = -minus;   // accept -0.1 as well as 0.1
                double dir = dc.Num("direction", 1);
                if (dir != 1 && dir != -1) throw new CalcException("'direction' must be 1 or -1 (dimension " + name + ").");
                double hi = nom + plus, lo = nom - minus, mid = (hi + lo) / 2, half = (hi - lo) / 2;
                nominal += dir * nom;
                mean += dir * mid;
                wcMax += dir > 0 ? hi : -lo;
                wcMin += dir > 0 ? lo : -hi;
                variance += Math.Pow(half / z, 2);
                rows.Add(new JsonObject { ["name"] = name, ["direction"] = dir, ["min_mm"] = R(lo), ["max_mm"] = R(hi), ["contribution_pct"] = 0 });
            }
            double sigma = Math.Sqrt(variance), totalHalf = (wcMax - wcMin) / 2;
            int k = 0;
            foreach (JsonElement d in dims.EnumerateArray())
            {
                var dc = new Ctx(d);
                double plus, minus;
                if (dc.Has("tolerance_mm")) plus = minus = dc.Num("tolerance_mm", null, 0);
                else { plus = dc.Num("plus_mm", 0); minus = Math.Abs(dc.Num("minus_mm", 0)); }
                double half = (plus + minus) / 2;
                ((JsonObject)rows[k++])["contribution_pct"] = variance > 0 ? R(100 * Math.Pow(half / z, 2) / variance) : 0;
            }
            var res = new JsonObject
            {
                ["nominal_mm"] = R(nominal),
                ["worst_case"] = new JsonObject { ["min_mm"] = R(wcMin), ["max_mm"] = R(wcMax), ["tolerance_mm"] = R(totalHalf) },
                ["statistical_rss"] = new JsonObject
                {
                    ["mean_mm"] = R(mean), ["sigma_mm"] = R(sigma),
                    ["min_mm"] = R(mean - z * sigma), ["max_mm"] = R(mean + z * sigma), ["sigma_level"] = z
                },
                ["dimensions"] = rows
            };
            if (c.Has("lower_limit_mm") || c.Has("upper_limit_mm"))
            {
                double lsl = c.Num("lower_limit_mm", double.NegativeInfinity), usl = c.Num("upper_limit_mm", double.PositiveInfinity);
                double pLow = double.IsInfinity(lsl) ? 0 : NormCdf((lsl - mean) / Math.Max(sigma, 1e-12));
                double pHigh = double.IsInfinity(usl) ? 0 : 1 - NormCdf((usl - mean) / Math.Max(sigma, 1e-12));
                double cpk = Math.Min(double.IsInfinity(usl) ? double.MaxValue : (usl - mean) / (3 * sigma), double.IsInfinity(lsl) ? double.MaxValue : (mean - lsl) / (3 * sigma));
                res["check"] = new JsonObject
                {
                    ["worst_case_passes"] = wcMin >= lsl && wcMax <= usl,
                    ["rss_out_of_spec_ppm"] = R((pLow + pHigh) * 1e6),
                    ["cpk"] = sigma > 0 ? R(cpk) : null
                };
                if (wcMin < lsl || wcMax > usl) c.Warnings.Add("The worst-case stack leaves the limits.");
            }
            c.Formulas.Add("worst case: sum of the extreme values with their directions; RSS: mean = sum(direction * mid), sigma = sqrt(sum((tolerance/2 / z)^2)), each tolerance = +-z sigma");
            c.Formulas.Add("contribution = (half tolerance / z)^2 / variance; out of spec from the normal distribution; Cpk = min(USL - mean, mean - LSL) / (3 sigma)");
            return res;
        }

        private static double NormCdf(double x)
        {
            // Abramowitz-Stegun 7.1.26 erf approximation (|error| < 1.5e-7).
            double t = 1 / (1 + 0.3275911 * Math.Abs(x) / Math.Sqrt(2));
            double y = 1 - (((((1.061405429 * t - 1.453152027) * t) + 1.421413741) * t - 0.284496736) * t + 0.254829592) * t * Math.Exp(-x * x / 2);
            return x >= 0 ? (1 + y) / 2 : (1 - y) / 2;
        }

        /// <summary>Section: I (mm^4), extreme fibre distance (mm), area (mm^2), least radius of gyration.</summary>
        private static (double I, double Y, double A, string Name) Section(Ctx c)
        {
            string s = c.Str("section", "rect").ToLowerInvariant();
            switch (s)
            {
                case "rect":
                {
                    double b = c.Num("b_mm", null, 1e-3), h = c.Num("h_mm", null, 1e-3);
                    return (b * h * h * h / 12, h / 2, b * h, $"rectangle {R(b)} x {R(h)} (h in the bending plane)");
                }
                case "round":
                {
                    double d = c.Num("d_mm", null, 1e-3);
                    return (Math.PI * Math.Pow(d, 4) / 64, d / 2, Math.PI * d * d / 4, $"round {R(d)}");
                }
                case "tube":
                {
                    double d = c.Num("d_mm", null, 1e-3), di = c.Num("inner_d_mm", null, 0);
                    if (di >= d) throw new CalcException("'inner_d_mm' must be smaller than 'd_mm'.");
                    return (Math.PI * (Math.Pow(d, 4) - Math.Pow(di, 4)) / 64, d / 2, Math.PI * (d * d - di * di) / 4, $"tube {R(d)} x {R(di)}");
                }
                case "custom":
                    return (c.Num("i_mm4", null, 1e-9), c.Num("y_mm", null, 1e-6), c.Num("area_mm2", 0, 0), "custom");
                default: throw new CalcException("'section' must be rect, round, tube or custom.");
            }
        }

        private static JsonObject Beam(Ctx c)
        {
            string sup = c.Str("support", "simple").ToLowerInvariant();
            if (sup != "simple" && sup != "cantilever" && sup != "fixed") throw new CalcException("'support' must be simple, cantilever or fixed.");
            double L = c.Num("length_mm", null, 1e-3), e = c.Num("e_mpa", 210000, 1);
            var (I, y, _, secName) = Section(c);
            double P = c.Num("point_load_n", 0), w = c.Num("udl_n_per_mm", 0);
            if (P == 0 && w == 0) throw new CalcException("Give 'point_load_n' and/or 'udl_n_per_mm'.");
            double a = c.Num("load_at_mm", sup == "cantilever" ? L : L / 2, 0, L);
            double EI = e * I;
            // M(x) sagging positive, v(x) downward positive; cantilever fixed at x = 0.
            (double M, double V) Point(double x)
            {
                double b = L - a;
                switch (sup)
                {
                    case "simple":
                        return x <= a ? (P * b / L * x, P * b * x * (L * L - b * b - x * x) / (6 * EI * L))
                                      : (P * a / L * (L - x), P * a * (L - x) * (L * L - a * a - (L - x) * (L - x)) / (6 * EI * L));
                    case "cantilever":
                        return x <= a ? (-P * (a - x), P * x * x * (3 * a - x) / (6 * EI)) : (0, P * a * a * (3 * x - a) / (6 * EI));
                    default:
                    {
                        if (x <= a)
                        {
                            double ra = P * b * b * (3 * a + b) / (L * L * L), ma = P * a * b * b / (L * L);
                            return (-ma + ra * x, P * b * b * x * x * (3 * a * L - 3 * a * x - b * x) / (6 * EI * L * L * L));
                        }
                        double xp = L - x, rb = P * a * a * (a + 3 * b) / (L * L * L), mb = P * a * a * b / (L * L);
                        return (-mb + rb * xp, P * a * a * xp * xp * (3 * b * L - 3 * b * xp - a * xp) / (6 * EI * L * L * L));
                    }
                }
            }
            (double M, double V) Udl(double x)
            {
                switch (sup)
                {
                    case "simple": return (w * x * (L - x) / 2, w * x * (L * L * L - 2 * L * x * x + x * x * x) / (24 * EI));
                    case "cantilever": return (-w * (L - x) * (L - x) / 2, w * x * x * (6 * L * L - 4 * L * x + x * x) / (24 * EI));
                    default: return (w * (6 * L * x - 6 * x * x - L * L) / 12, w * x * x * (L - x) * (L - x) / (24 * EI));
                }
            }
            double mMax = 0, xM = 0, vMax = 0, xV = 0;
            const int N = 2000;
            for (int i = 0; i <= N; i++)
            {
                double x = L * i / N;
                var p = Point(x);
                var u = Udl(x);
                double m = (P != 0 ? p.M : 0) + (w != 0 ? u.M : 0), v = (P != 0 ? p.V : 0) + (w != 0 ? u.V : 0);
                if (Math.Abs(m) > Math.Abs(mMax)) { mMax = m; xM = x; }
                if (Math.Abs(v) > Math.Abs(vMax)) { vMax = v; xV = x; }
            }
            double total = P + w * L;
            double r1, r2;
            switch (sup)
            {
                case "simple": r1 = P * (L - a) / L + w * L / 2; r2 = total - r1; break;
                case "cantilever": r1 = total; r2 = 0; break;
                default:
                    r1 = (P != 0 ? P * Math.Pow(L - a, 2) * (3 * a + (L - a)) / Math.Pow(L, 3) : 0) + w * L / 2;
                    r2 = total - r1; break;
            }
            var res = new JsonObject
            {
                ["section"] = secName, ["i_mm4"] = R(I), ["support"] = sup,
                ["reaction_left_n"] = R(r1), ["reaction_right_n"] = R(r2),
                ["max_moment_nmm"] = R(mMax), ["max_moment_at_mm"] = R(xM),
                ["max_stress_mpa"] = R(Math.Abs(mMax) * y / I), ["max_shear_n"] = R(Math.Max(Math.Abs(r1), Math.Abs(r2))),
                ["max_deflection_mm"] = R(vMax), ["max_deflection_at_mm"] = R(xV),
                ["deflection_ratio"] = vMax != 0 ? "L/" + Math.Round(L / Math.Abs(vMax)) : null
            };
            if (c.Has("yield_mpa"))
            {
                double sy = c.Num("yield_mpa", null, 1);
                res["safety_vs_yield"] = R(sy / Math.Max(Math.Abs(mMax) * y / I, 1e-12));
            }
            c.Formulas.Add("closed-form deflection curves of each load case superposed and sampled along the beam (2000 steps); sigma = M y / I");
            c.Formulas.Add(sup == "cantilever" ? "cantilever fixed at x = 0" : sup == "fixed" ? "both ends fixed: end moments P a b^2/L^2, P a^2 b/L^2, w L^2/12" : "simply supported at both ends");
            return res;
        }

        private static JsonObject Column(Ctx c)
        {
            string ends = c.Str("ends", "pinned-pinned").ToLowerInvariant();
            double k = ends switch
            {
                "pinned-pinned" => 1.0, "fixed-free" => 2.0, "fixed-pinned" => 0.699, "fixed-fixed" => 0.5,
                _ => throw new CalcException("'ends' must be pinned-pinned, fixed-free, fixed-pinned or fixed-fixed.")
            };
            double L = c.Num("length_mm", null, 1e-3), e = c.Num("e_mpa", 210000, 1);
            var (I, _, A, secName) = Section(c);
            if (c.Str("section", "rect").ToLowerInvariant() == "rect")
            {
                // Buckles about the weaker axis.
                c.Warnings.Add("Rectangle: the weaker axis is used.");
            }
            double iMin = I;
            if (c.Str("section", "rect").ToLowerInvariant() == "rect")
            {
                double b = c.Num("b_mm", null, 1e-3), h = c.Num("h_mm", null, 1e-3);
                iMin = Math.Min(b * h * h * h, h * b * b * b) / 12;
            }
            if (A <= 0) throw new CalcException("'area_mm2' is required for a custom section.");
            double rg = Math.Sqrt(iMin / A), le = k * L, slender = le / rg;
            double pe = Math.PI * Math.PI * e * iMin / (le * le);
            var res = new JsonObject
            {
                ["section"] = secName, ["effective_length_factor"] = k, ["effective_length_mm"] = R(le),
                ["radius_of_gyration_mm"] = R(rg), ["slenderness"] = R(slender), ["euler_load_n"] = R(pe)
            };
            double pcr = pe;
            string method = "Euler";
            if (c.Has("yield_mpa"))
            {
                double sy = c.Num("yield_mpa", null, 1);
                double transition = Math.PI * Math.Sqrt(2 * e / sy);
                res["transition_slenderness"] = R(transition);
                if (slender < transition)
                {
                    pcr = A * (sy - sy * sy * slender * slender / (4 * Math.PI * Math.PI * e));
                    method = "Johnson";
                }
                c.Formulas.Add("Johnson below the transition slenderness pi sqrt(2E/Sy): sigma_cr = Sy - (Sy lambda / (2 pi))^2 / E");
            }
            else if (slender < 100)
                c.Warnings.Add("Slenderness below 100: give yield_mpa so the Johnson (inelastic) formula can be used; Euler over-predicts here.");
            res["method"] = method;
            res["critical_load_n"] = R(pcr);
            res["critical_stress_mpa"] = R(pcr / A);
            if (c.Has("load_n"))
            {
                double f = c.Num("load_n", null, 1e-9);
                res["safety_factor"] = R(pcr / f);
                if (pcr / f < 2) c.Warnings.Add("Buckling safety below 2.");
            }
            c.Formulas.Add("Pe = pi^2 E I_min / (K L)^2; lambda = K L / r, r = sqrt(I_min / A); K: pinned-pinned 1, fixed-free 2, fixed-pinned 0.699, fixed-fixed 0.5");
            return res;
        }

        private static readonly double[] ClampRatio = { 1.0, 1.2, 1.4, 1.6, 1.8, 2.0, 1e9 };
        private static readonly double[] ClampW = { 0.00126, 0.00172, 0.00207, 0.00230, 0.00245, 0.00254, 0.00260 };
        private static readonly double[] ClampEdgeM = { 0.0513, 0.0639, 0.0726, 0.0780, 0.0812, 0.0829, 0.0833 };
        private static readonly double[] ClampCentreM = { 0.0231, 0.0299, 0.0349, 0.0381, 0.0401, 0.0412, 0.0417 };

        private static double Interp(double[] xs, double[] ys, double x)
        {
            // 1/x interpolation on the last (infinite) interval.
            for (int i = 1; i < xs.Length; i++)
            {
                if (x <= xs[i])
                {
                    double t = xs[i] >= 1e8 ? (1 / xs[i - 1] - 1 / x) / (1 / xs[i - 1]) : (x - xs[i - 1]) / (xs[i] - xs[i - 1]);
                    return ys[i - 1] + t * (ys[i] - ys[i - 1]);
                }
            }
            return ys[ys.Length - 1];
        }

        private static JsonObject Plate(Ctx c)
        {
            string shape = c.Str("shape", "circular").ToLowerInvariant();
            string edge = c.Str("edge", "clamped").ToLowerInvariant();
            if (edge != "clamped" && edge != "simple") throw new CalcException("'edge' must be clamped or simple.");
            double t = c.Num("thickness_mm", null, 1e-3), q = c.Num("pressure_mpa", null, 0), e = c.Num("e_mpa", 210000, 1), nu = c.Num("poisson", 0.3, 0, 0.5);
            double D = e * t * t * t / (12 * (1 - nu * nu));
            double w, sigma;
            var res = new JsonObject { ["shape"] = shape, ["edge"] = edge, ["flexural_rigidity_nmm"] = R(D) };
            if (shape == "circular")
            {
                double a = c.Num("d_mm", null, 1e-3) / 2;
                if (edge == "clamped")
                {
                    w = q * Math.Pow(a, 4) / (64 * D);
                    sigma = 3 * q * a * a / (4 * t * t);
                    res["centre_stress_mpa"] = R(3 * (1 + nu) * q * a * a / (8 * t * t));
                    c.Formulas.Add("clamped circular plate: w = q a^4 / (64 D); edge stress = 3 q a^2 / (4 t^2); centre = 3 (1 + v) q a^2 / (8 t^2)");
                }
                else
                {
                    w = (5 + nu) * q * Math.Pow(a, 4) / (64 * (1 + nu) * D);
                    sigma = 3 * (3 + nu) * q * a * a / (8 * t * t);
                    c.Formulas.Add("simply supported circular plate: w = (5 + v) q a^4 / (64 (1 + v) D); centre stress = 3 (3 + v) q a^2 / (8 t^2)");
                }
            }
            else if (shape == "rectangular")
            {
                double s1 = c.Num("a_mm", null, 1e-3), s2 = c.Num("b_mm", null, 1e-3);
                double a = Math.Min(s1, s2), b = Math.Max(s1, s2);
                if (edge == "simple")
                {
                    double ww = 0, mx = 0, my = 0;
                    for (int m = 1; m <= 99; m += 2)
                        for (int n = 1; n <= 99; n += 2)
                        {
                            double sg = (((m - 1) / 2 + (n - 1) / 2) % 2 == 0) ? 1 : -1;
                            double den = m * n * Math.Pow(m * m / (a * a) + n * n / (b * b), 2);
                            ww += sg / den;
                            mx += sg * (m * m / (a * a) + nu * n * n / (b * b)) / den;
                            my += sg * (nu * m * m / (a * a) + n * n / (b * b)) / den;
                        }
                    w = 16 * q / (Math.Pow(Math.PI, 6) * D) * ww;
                    double mxc = 16 * q / Math.Pow(Math.PI, 4) * mx, myc = 16 * q / Math.Pow(Math.PI, 4) * my;
                    sigma = 6 * Math.Max(Math.Abs(mxc), Math.Abs(myc)) / (t * t);
                    res["centre_moment_short_span_nmm_per_mm"] = R(mxc);
                    res["centre_moment_long_span_nmm_per_mm"] = R(myc);
                    c.Formulas.Add("Navier series (m, n odd up to 99): w = 16 q / (pi^6 D) sum sin sin / (m n (m^2/a^2 + n^2/b^2)^2); sigma = 6 M / t^2 at the centre");
                }
                else
                {
                    double ratio = b / a;
                    w = Interp(ClampRatio, ClampW, ratio) * q * Math.Pow(a, 4) / D;
                    double me = Interp(ClampRatio, ClampEdgeM, ratio) * q * a * a, mc = Interp(ClampRatio, ClampCentreM, ratio) * q * a * a;
                    sigma = 6 * me / (t * t);
                    res["edge_moment_nmm_per_mm"] = R(me);
                    res["centre_stress_mpa"] = R(6 * mc / (t * t));
                    c.Formulas.Add("clamped rectangular plate (Timoshenko, v = 0.3): w = alpha q a^4 / D, edge moment = beta q a^2 at the middle of the long edge (a = short side); sigma = 6 M / t^2");
                    if (Math.Abs(nu - 0.3) > 0.01) c.Warnings.Add("The clamped-plate coefficients are for Poisson's ratio 0.3.");
                }
                res["short_side_mm"] = R(a);
                res["long_side_mm"] = R(b);
            }
            else throw new CalcException("'shape' must be circular or rectangular.");
            res["max_deflection_mm"] = R(w);
            res["max_stress_mpa"] = R(sigma);
            if (w > t / 2) c.Warnings.Add("Deflection above half the thickness: small-deflection plate theory over-predicts; membrane action stiffens the plate.");
            if (c.Has("yield_mpa"))
                res["safety_vs_yield"] = R(c.Num("yield_mpa", null, 1) / Math.Max(sigma, 1e-12));
            return res;
        }
    }
}

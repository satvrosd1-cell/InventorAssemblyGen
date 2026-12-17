// Planning and numbers of create_belt_drive (catalog: BridgeToolCatalog.General.cs; Inventor calls: BeltBackend.cs
// for V-belt pulleys, CamBackend.cs OutlinePart for toothed pulleys, sprockets, belts and chain plates). Stands in
// for the Design Accelerator V-belt, synchronous belt and roller chain generators, which have no public API: two
// wheels (driver at the drive origin, driven on +X at the centre distance, axes along Z) and a simplified belt or
// chain (a band around the pitch line), with lengths, wrap angle, speed and force.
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
        // V-belt grooves (DIN 2211 / ISO 4183, rounded): datum width, groove above datum, depth below datum,
        // groove pitch e, edge f, belt height, smallest datum diameter, datum diameter above which the groove is 38 deg (else 34).
        private static readonly Dictionary<string, double[]> VGrooves = new(StringComparer.OrdinalIgnoreCase)
        {
            ["SPZ"] = new[] { 8.5, 2.0, 9.0, 12.0, 8.0, 8.0, 63, 80 },
            ["SPA"] = new[] { 11.0, 2.75, 11.0, 15.0, 10.0, 10.0, 90, 118 },
            ["SPB"] = new[] { 14.0, 3.5, 14.0, 19.0, 12.5, 13.0, 140, 190 },
            ["SPC"] = new[] { 19.0, 4.8, 19.0, 25.5, 17.0, 18.0, 224, 315 },
        };

        // HTD timing belts: pitch, pitch line differential u, pulley groove depth, belt back thickness, default belt width, fewest pulley teeth.
        private static readonly Dictionary<string, double[]> HtdBelts = new(StringComparer.OrdinalIgnoreCase)
        {
            ["3M"] = new[] { 3.0, 0.381, 1.20, 1.23, 9, 10 },
            ["5M"] = new[] { 5.0, 0.572, 2.10, 1.74, 15, 14 },
            ["8M"] = new[] { 8.0, 0.686, 3.40, 2.24, 20, 22 },
            ["14M"] = new[] { 14.0, 1.397, 6.10, 3.98, 40, 28 },
        };

        // Roller chains ISO 606 (A series = ANSI): pitch, roller diameter d1, inner width b1, plate height h2, plate thickness (rounded).
        private static readonly Dictionary<string, double[]> RollerChains = new(StringComparer.OrdinalIgnoreCase)
        {
            ["05B"] = new[] { 8.0, 5.0, 3.0, 7.1, 0.8 },
            ["06B"] = new[] { 9.525, 6.35, 5.72, 8.2, 1.3 },
            ["08B"] = new[] { 12.7, 8.51, 7.75, 11.8, 1.6 },
            ["10B"] = new[] { 15.875, 10.16, 9.65, 14.7, 1.7 },
            ["12B"] = new[] { 19.05, 12.07, 11.68, 16.1, 1.85 },
            ["16B"] = new[] { 25.4, 15.88, 17.02, 21.0, 4.0 },
            ["20B"] = new[] { 31.75, 19.05, 19.56, 26.4, 4.5 },
            ["24B"] = new[] { 38.1, 25.4, 25.4, 33.2, 6.0 },
            ["08A"] = new[] { 12.7, 7.92, 7.85, 12.07, 1.5 },
            ["10A"] = new[] { 15.875, 10.16, 9.4, 15.09, 2.03 },
            ["12A"] = new[] { 19.05, 11.91, 12.57, 18.08, 2.42 },
            ["16A"] = new[] { 25.4, 15.88, 15.75, 24.13, 3.25 },
        };

        private sealed class DrivePart
        {
            public string Role = "", Op = "", File = "";
            public JsonObject Exec = new();
            public List<(string Occ, double X, double Z)> Places = new();
        }

        /// <summary>Open belt length around two pitch circles r1 (driver), r2 at centre distance c.</summary>
        private static double LoopLength(double r1, double r2, double c)
        {
            double g = Math.Asin((r2 - r1) / c);
            return 2 * c * Math.Cos(g) + (Math.PI - 2 * g) * r1 + (Math.PI + 2 * g) * r2;
        }

        /// <summary>Centre distance that gives loop length len (bisection; the length grows with c).</summary>
        private static double CenterForLength(double r1, double r2, double len)
        {
            double lo = Math.Abs(r2 - r1) * 1.000001 + 1e-9, hi = len / 2;
            if (LoopLength(r1, r2, lo) > len)
                throw new ToolException("The belt length is too short for these pulleys.");
            for (int i = 0; i < 200; i++)
            {
                double mid = (lo + hi) / 2;
                if (LoopLength(r1, r2, mid) < len) lo = mid; else hi = mid;
            }
            return (lo + hi) / 2;
        }

        /// <summary>Closed loop around circle r1 at the origin and r2 at (c, 0), inputs in mm, points in cm: two arcs and the two tangents, counter-clockwise.</summary>
        private static (JsonArray Pts, JsonArray Corners) LoopOutline(double r1, double r2, double c)
        {
            const int N = 24;
            double g = Math.Asin((r2 - r1) / c);
            var pts = new JsonArray();
            for (int i = 0; i <= N; i++)
            {
                double t = Math.PI / 2 + g + (Math.PI - 2 * g) * i / N;
                pts.Add(new JsonArray(r1 * Math.Cos(t) / 10, r1 * Math.Sin(t) / 10));
            }
            for (int i = 0; i <= N; i++)
            {
                double t = 3 * Math.PI / 2 - g + (Math.PI + 2 * g) * i / N;
                pts.Add(new JsonArray((c + r2 * Math.Cos(t)) / 10, r2 * Math.Sin(t) / 10));
            }
            return (pts, new JsonArray(0, N, N + 1, 2 * N + 1));
        }

        /// <summary>
        /// Toothed outline (cm) with z gaps; gap k is centred at angle 2 pi k / z. Each gap is a seat arc of radius rs about the point at
        /// radius rc, spanning +-psiEnd from the inward direction, then straight flanks tangent to it out to the tip circle rt, and tip arcs between gaps.
        /// </summary>
        private static (JsonArray Pts, JsonArray Corners) ToothedOutline(int z, double rc, double rs, double psiEnd, double rt)
        {
            const int Seat = 8, Tip = 4;
            var gaps = new List<(List<double[]> Arc, double[] TMinus, double[] TPlus)>();
            double[] Flank(double[] e, double[] d)
            {
                double ed = e[0] * d[0] + e[1] * d[1], ee = e[0] * e[0] + e[1] * e[1];
                double sq = ed * ed - (ee - rt * rt);
                if (ee >= rt * rt || sq < 0)
                    throw new ToolException("The tooth gap reaches past the tip circle; this tooth form does not fit (use more teeth).");
                double s = -ed + Math.Sqrt(sq);
                return new[] { e[0] + s * d[0], e[1] + s * d[1] };
            }
            for (int k = 0; k < z; k++)
            {
                double th = 2 * Math.PI * k / z;
                double[] u = { Math.Cos(th), Math.Sin(th) }, t = { -Math.Sin(th), Math.Cos(th) };
                var arc = new List<double[]>();
                for (int i = 0; i <= Seat + 1; i++)
                {
                    double psi = -psiEnd + 2 * psiEnd * i / (Seat + 1);
                    arc.Add(new[] { rc * u[0] + rs * (-u[0] * Math.Cos(psi) + t[0] * Math.Sin(psi)), rc * u[1] + rs * (-u[1] * Math.Cos(psi) + t[1] * Math.Sin(psi)) });
                }
                double sp = Math.Sin(psiEnd), cp = Math.Cos(psiEnd);
                double[] tPlus = Flank(arc[^1], new[] { u[0] * sp + t[0] * cp, u[1] * sp + t[1] * cp });
                double[] tMinus = Flank(arc[0], new[] { u[0] * sp - t[0] * cp, u[1] * sp - t[1] * cp });
                gaps.Add((arc, tMinus, tPlus));
            }
            var pts = new JsonArray();
            var corners = new JsonArray();
            for (int k = 0; k < z; k++)
            {
                var (arc, tMinus, tPlus) = gaps[k];
                corners.Add(pts.Count);
                pts.Add(new JsonArray(tMinus[0], tMinus[1]));
                corners.Add(pts.Count);
                foreach (double[] p in arc)
                    pts.Add(new JsonArray(p[0], p[1]));
                corners.Add(pts.Count - 1);
                corners.Add(pts.Count);
                pts.Add(new JsonArray(tPlus[0], tPlus[1]));
                double a0 = Math.Atan2(tPlus[1], tPlus[0]);
                double[] next = gaps[(k + 1) % z].TMinus;
                double a1 = Math.Atan2(next[1], next[0]);
                double span = a1 - a0;
                while (span < -Math.PI) span += 2 * Math.PI;
                while (span > Math.PI) span -= 2 * Math.PI;
                if (span <= 1e-4)
                    throw new ToolException("The teeth come to a point before the tip circle (use more teeth or a smaller tooth form).");
                for (int i = 1; i <= Tip; i++)
                {
                    double ang = a0 + span * i / (Tip + 1);
                    pts.Add(new JsonArray(rt * Math.Cos(ang), rt * Math.Sin(ang)));
                }
            }
            return (pts, corners);
        }

        private static double[] ShiftFrame(double[] frame, double lx, double ly, double lz)
        {
            var f = (double[])frame.Clone();
            for (int i = 0; i < 3; i++)
                f[i * 4 + 3] += frame[i * 4] * lx + frame[i * 4 + 1] * ly + frame[i * 4 + 2] * lz;
            return f;
        }

        private static PlannedOp PlanCreateBeltDrive(PlanState s, JsonObject a)
        {
            string name = Name(a, "name", required: true)!;
            string kind = (Args.Str(a, "kind") ?? throw new ToolException("'kind' is required: v_belt, timing_belt or roller_chain.")).ToLowerInvariant();
            string section = Args.Str(a, "section") ?? throw new ToolException("'section' is required (V-belt SPZ/SPA/SPB/SPC, timing belt 3M/5M/8M/14M, chain 05B..24B or 08A..16A).");
            double Opt(string key, double def) => a[key] is null ? def : Number(a, key, required: true);
            double bore1 = Opt("driver_bore_mm", 0), bore2 = Opt("driven_bore_mm", 0);
            double rpm = Opt("rpm", 0), power = Opt("power_kw", 0);
            string? material = Args.Str(a, "material");
            var calc = new JsonObject { ["kind"] = kind, ["section"] = section.ToUpperInvariant() };
            var warnings = new JsonArray();
            var formulas = new JsonArray();
            var parts = new List<DrivePart>();
            double d1, d2, c;              // pitch (or datum) diameters and the centre distance used, mm
            string desc;

            void CheckBore(double bore, double rootD, string which)
            {
                if (bore < 0 || (bore > 0 && bore > rootD - 6))
                    throw new ToolException($"'{which}_bore_mm' must leave at least 3 mm of rim (below {F(Math.Round(rootD - 6, 2))} mm).");
            }

            if (kind == "v_belt")
            {
                if (!VGrooves.TryGetValue(section, out double[]? g))
                    throw new ToolException("V-belt 'section' must be SPZ, SPA, SPB or SPC (classical Z, A, B, C belts run in the same grooves).");
                double wd = g[0], bTop = g[1], hBot = g[2], e = g[3], f = g[4], beltH = g[5];
                d1 = Number(a, "driver_d_mm", required: true);
                d2 = Number(a, "driven_d_mm", required: true);
                int n = Args.Int(a, "grooves", 1, 1, 12);
                foreach (double dd in new[] { d1, d2 })
                {
                    if (dd < g[6]) warnings.Add($"Datum diameter {F(dd)} mm is below the {section.ToUpperInvariant()} minimum of {F(g[6])} mm; belt life drops.");
                    if (dd > 3000) throw new ToolException("Datum diameters above 3000 mm are not supported.");
                }
                if (a["belt_length_mm"] is not null)
                {
                    double len = Number(a, "belt_length_mm", required: true);
                    c = CenterForLength(d1 / 2, d2 / 2, len);
                }
                else
                {
                    c = Number(a, "center_distance_mm", required: true);
                }
                if (c <= (d1 + d2) / 2 + 2 * bTop + 1)
                    throw new ToolException("The centre distance is too small: the pulleys would touch.");
                calc["belt_datum_length_mm"] = R4(LoopLength(d1 / 2, d2 / 2, c));
                if (c < 0.7 * (d1 + d2) || c > 2 * (d1 + d2))
                    warnings.Add($"Usual centre distance is 0.7 (d1 + d2) to 2 (d1 + d2) = {F(R4(0.7 * (d1 + d2)))}..{F(R4(2 * (d1 + d2)))} mm.");
                double width = (n - 1) * e + 2 * f;
                calc["pulley_width_mm"] = R4(width);
                calc["grooves"] = n;
                formulas.Add("de = dd + 2 b; groove 34 deg up to the switch diameter, 38 deg above; pulley width = (n - 1) e + 2 f");
                double beltW = 0.75 * wd;
                foreach ((string role, double dd, double bore) in new[] { ("driver", d1, bore1), ("driven", d2, bore2) })
                {
                    double rd = dd / 2, ro = rd + bTop, rb = rd - hBot, half = Math.Tan((dd <= g[7] ? 34 : 38) * Math.PI / 360);
                    CheckBore(bore, 2 * rb, role);
                    double wt = wd / 2 + bTop * half, wb = wd / 2 - hBot * half;
                    var prof = new JsonArray(new JsonArray(bore / 20, 0.0), new JsonArray(ro / 10, 0.0));
                    for (int i = 0; i < n; i++)
                    {
                        double zc = f + i * e;
                        prof.Add(new JsonArray(ro / 10, (zc - wt) / 10));
                        prof.Add(new JsonArray(rb / 10, (zc - wb) / 10));
                        prof.Add(new JsonArray(rb / 10, (zc + wb) / 10));
                        prof.Add(new JsonArray(ro / 10, (zc + wt) / 10));
                    }
                    prof.Add(new JsonArray(ro / 10, width / 10));
                    prof.Add(new JsonArray(bore / 20, width / 10));
                    parts.Add(new DrivePart
                    {
                        Role = role, Op = "revolve_part",
                        Exec = new JsonObject
                        {
                            ["points_cm"] = prof, ["sketch_name"] = "Pulley profile", ["feature_name"] = "V-belt pulley",
                            ["material"] = material, ["description"] = $"V-belt pulley {section.ToUpperInvariant()} {n} groove(s) dd{F(dd)}"
                        },
                        Places = { ($"{name} {role}", role == "driver" ? 0 : c / 10, 0) }
                    });
                }
                var (outer, oc) = LoopOutline(d1 / 2 + 0.25 * wd, d2 / 2 + 0.25 * wd, c);
                var (inner, ic) = LoopOutline(d1 / 2 - 0.3 * wd, d2 / 2 - 0.3 * wd, c);
                var belt = new DrivePart
                {
                    Role = "belt", Op = "outline_part",
                    Exec = OutlineExec(outer, oc, inner, ic, beltW / 10, "Belt", $"V-belt {section.ToUpperInvariant()} Ld{F(Math.Round(LoopLength(d1 / 2, d2 / 2, c)))} (simplified band)", null)
                };
                for (int i = 0; i < n; i++)
                    belt.Places.Add((n == 1 ? $"{name} belt" : $"{name} belt {i + 1}", 0, (f + i * e - beltW / 2) / 10));
                parts.Add(belt);
                desc = $"V-belt drive {section.ToUpperInvariant()} x{n}, dd {F(d1)}/{F(d2)}, C {F(R4(c))}";
                calc["note"] = $"Belt band is simplified: {F(R4(beltW))} mm wide, from {F(R4(0.3 * wd))} mm below to {F(R4(0.25 * wd))} mm above the datum line.";
            }
            else if (kind == "timing_belt")
            {
                if (!HtdBelts.TryGetValue(section, out double[]? h))
                    throw new ToolException("Timing belt 'section' must be 3M, 5M, 8M or 14M (HTD).");
                double p = h[0], u = h[1], hg = h[2], back = h[3];
                int z1 = Args.Int(a, "driver_teeth", 0, 8, 300), z2 = Args.Int(a, "driven_teeth", 0, 8, 300);
                if (z1 == 0 || z2 == 0) throw new ToolException("'driver_teeth' and 'driven_teeth' are required (8 to 300).");
                foreach (int zz in new[] { z1, z2 })
                    if (zz < h[5]) warnings.Add($"{zz} teeth is below the usual {F(h[5])} for {section.ToUpperInvariant()}.");
                double w = Opt("width_mm", h[4]);
                d1 = z1 * p / Math.PI;
                d2 = z2 * p / Math.PI;
                double c0 = Number(a, "center_distance_mm", required: true);
                if (c0 <= (d1 + d2) / 2 + 1) throw new ToolException("The centre distance is too small: the pulleys would touch.");
                int teeth = (int)Math.Round(LoopLength(d1 / 2, d2 / 2, c0) / p);
                c = CenterForLength(d1 / 2, d2 / 2, teeth * p);
                calc["belt_teeth"] = teeth;
                calc["belt_pitch_length_mm"] = R4(teeth * p);
                calc["requested_center_distance_mm"] = R4(c0);
                double beta = Math.PI - 2 * Math.Asin(Math.Abs(d2 - d1) / (2 * c));
                double mesh = Math.Min(z1, z2) * beta / (2 * Math.PI);
                calc["teeth_in_mesh_small_pulley"] = R4(mesh);
                if (mesh < 6) warnings.Add($"Only {F(R4(mesh))} teeth in mesh on the small pulley (6 or more is usual).");
                formulas.Add("pitch d = z p / pi, outside d = pitch d - 2u; belt teeth = round(L(C) / p), then C from L = teeth p");
                double face = w + 2;
                foreach ((string role, int zz, double bore) in new[] { ("driver", z1, bore1), ("driven", z2, bore2) })
                {
                    double ro = zz * p / (2 * Math.PI) - u, rs = 0.75 * hg;
                    CheckBore(bore, 2 * (ro - hg), role);
                    var (pts, corners) = ToothedOutline(zz, (ro - hg + rs) / 10, rs / 10, 85 * Math.PI / 180, ro / 10);
                    parts.Add(new DrivePart
                    {
                        Role = role, Op = "outline_part",
                        Exec = OutlineExec(pts, corners, null, null, face / 10, "Pulley", $"Timing pulley {section.ToUpperInvariant()} z{zz} (approximate HTD groove)", material, bore),
                        Places = { ($"{name} {role}", role == "driver" ? 0 : c / 10, 0) }
                    });
                    calc[role + "_outside_d_mm"] = R4(2 * ro);
                }
                double o1 = d1 / 2 - u + 0.02, o2 = d2 / 2 - u + 0.02;
                var (outer, oc) = LoopOutline(o1 + back, o2 + back, c);
                var (inner, ic) = LoopOutline(o1, o2, c);
                parts.Add(new DrivePart
                {
                    Role = "belt", Op = "outline_part",
                    Exec = OutlineExec(outer, oc, inner, ic, w / 10, "Belt", $"HTD belt {teeth * p:0}-{section.ToUpperInvariant()}-{F(w)} ({teeth} teeth, back only)", null),
                    Places = { ($"{name} belt", 0, 0.1) }
                });
                desc = $"Timing belt drive {section.ToUpperInvariant()} z{z1}/z{z2} w{F(w)}, C {F(R4(c))}";
                calc["pulley_width_mm"] = R4(face);
                calc["note"] = "Pulleys have no flanges; the belt is its back only (teeth not modelled), 0.02 mm clear of the pulley tips.";
            }
            else if (kind == "roller_chain")
            {
                if (!RollerChains.TryGetValue(section, out double[]? ch))
                    throw new ToolException("Chain 'section' must be one of " + string.Join(", ", RollerChains.Keys) + " (ISO 606).");
                double p = ch[0], dr = ch[1], b1 = ch[2], h2 = ch[3], tp = ch[4];
                int z1 = Args.Int(a, "driver_teeth", 0, 9, 150), z2 = Args.Int(a, "driven_teeth", 0, 9, 150);
                if (z1 == 0 || z2 == 0) throw new ToolException("'driver_teeth' and 'driven_teeth' are required (9 to 150).");
                if (Math.Min(z1, z2) < 17) warnings.Add("Fewer than 17 teeth on a sprocket runs rough (polygon effect); 17 to 25 is usual for the small one.");
                d1 = p / Math.Sin(Math.PI / z1);
                d2 = p / Math.Sin(Math.PI / z2);
                double c0 = Number(a, "center_distance_mm", required: true);
                double k = (z2 - z1) / (2 * Math.PI);
                double x0 = 2 * c0 / p + (z1 + z2) / 2.0 + p / c0 * k * k;
                int links = 2 * (int)Math.Round(x0 / 2);
                double q = links - (z1 + z2) / 2.0;
                if (q * q - 8 * k * k <= 0) throw new ToolException("The centre distance is too small for these sprockets.");
                c = p / 4 * (q + Math.Sqrt(q * q - 8 * k * k));
                if (c <= (d1 + d2) / 2 + p) throw new ToolException("The centre distance is too small: the sprockets would touch.");
                calc["links"] = links;
                calc["chain_length_mm"] = R4(links * p);
                calc["requested_center_distance_mm"] = R4(c0);
                if (c < 30 * p || c > 50 * p) warnings.Add($"Usual centre distance is 30 to 50 pitches ({F(R4(30 * p))}..{F(R4(50 * p))} mm).");
                double bf = (p <= 12.7 ? 0.93 : 0.95) * b1;
                formulas.Add("pitch d = p / sin(180/z); tip d = d + p(1 - 1.6/z) - d1 (ISO 606 min); seat radius = 0.505 d1 + 0.069 d1^(1/3) / 2; seating angle 140 - 90/z deg");
                formulas.Add("links X = 2C/p + (z1 + z2)/2 + (p/C)((z2 - z1)/(2 pi))^2 rounded to even; C = p/4 [(X - (z1+z2)/2) + sqrt((X - (z1+z2)/2)^2 - 8((z2 - z1)/(2 pi))^2)]");
                foreach ((string role, int zz, double dd, double bore) in new[] { ("driver", z1, d1, bore1), ("driven", z2, d2, bore2) })
                {
                    double da = dd + p * (1 - 1.6 / zz) - dr, ri = 0.505 * dr + 0.0345 * Math.Cbrt(dr);
                    CheckBore(bore, dd - dr, role);
                    double psi = (140 - 90.0 / zz) / 2 * Math.PI / 180;
                    var (pts, corners) = ToothedOutline(zz, dd / 20, ri / 10, psi, da / 20);
                    parts.Add(new DrivePart
                    {
                        Role = role, Op = "outline_part",
                        Exec = OutlineExec(pts, corners, null, null, bf / 10, "Sprocket", $"Sprocket {section.ToUpperInvariant()} z{zz}", material, bore),
                        Places = { ($"{name} {role}", role == "driver" ? 0 : c / 10, 0) }
                    });
                    calc[role + "_tip_d_mm"] = R4(da);
                    calc[role + "_root_d_mm"] = R4(dd - dr);
                }
                calc["sprocket_width_mm"] = R4(bf);
                var (outer, oc) = LoopOutline(d1 / 2 + h2 / 2, d2 / 2 + h2 / 2, c);
                var (inner, ic) = LoopOutline(d1 / 2 - h2 / 2, d2 / 2 - h2 / 2, c);
                double mid = bf / 2;
                parts.Add(new DrivePart
                {
                    Role = "chain", Op = "outline_part",
                    Exec = OutlineExec(outer, oc, inner, ic, tp / 10, "Chain plates", $"Roller chain {section.ToUpperInvariant()} {links} links (plate envelope)", null),
                    Places = { ($"{name} chain plates A", 0, (mid + b1 / 2) / 10), ($"{name} chain plates B", 0, (mid - b1 / 2 - tp) / 10) }
                });
                if (rpm > 0)
                    calc["speed_variation_pct"] = R4(100 * (1 - Math.Cos(Math.PI / z1)));
                desc = $"Roller chain drive {section.ToUpperInvariant()} z{z1}/z{z2}, {links} links, C {F(R4(c))}";
                calc["note"] = "The chain is shown as two link-plate bands at the pitch line (rollers and pins not modelled).";
            }
            else
            {
                throw new ToolException("'kind' must be v_belt, timing_belt or roller_chain.");
            }

            calc["driver_pitch_d_mm"] = R4(d1);
            calc["driven_pitch_d_mm"] = R4(d2);
            calc["center_distance_mm"] = R4(c);
            calc["ratio"] = R4(d2 / d1);
            calc["wrap_angle_small_deg"] = R4(180 - 2 * Math.Asin(Math.Abs(d2 - d1) / (2 * c)) * 180 / Math.PI);
            if ((double)calc["wrap_angle_small_deg"]! < 120)
                warnings.Add("Wrap angle on the small wheel is below 120 deg; increase the centre distance.");
            if (rpm > 0)
            {
                double v = Math.PI * d1 * rpm / 60000;
                calc["speed_m_s"] = R4(v);
                calc["driven_rpm"] = R4(rpm * d1 / d2);
                if (power > 0)
                {
                    calc["effective_pull_n"] = R4(1000 * power / v);
                    calc["driver_torque_nm"] = R4(9549 * power / rpm);
                }
                if (kind == "v_belt" && v > 30) warnings.Add("Belt speed above 30 m/s needs balanced pulleys and special belts.");
                if (kind == "roller_chain" && v > 15) warnings.Add("Chain speed above 15 m/s needs forced lubrication.");
            }
            formulas.Add("L = 2C cos(g) + (pi - 2g) r1 + (pi + 2g) r2, g = asin((r2 - r1)/C); wrap = 180 - 2g deg; v = pi d1 n1 / 60000; F = P / v");
            calc["formulas"] = formulas;
            calc["warnings"] = warnings;
            calc["layout"] = "Driver at the drive origin, driven on drive +X at the centre distance, both axes along drive Z (axis_dir), wheels from z = 0.";

            // Files and placement.
            string? asmPath = Args.Str(a, "assembly") is string ap ? CreatePolicy.Writable(ap, "assembly", AsmExt) : null;
            string? folder = Args.Str(a, "folder");
            if (asmPath is null && folder is null)
                throw new ToolException("Give 'assembly' (parts go to <assembly folder>\\Drives\\) or 'folder' for the new parts.");
            bool overwrite = Args.Bool(a, "overwrite", false);
            double[]? frame = null;
            foreach (DrivePart part in parts)
            {
                string fileName = $"{name} {part.Role}";
                var a2 = (JsonObject)a.DeepClone();
                a2.Remove("file");
                if (folder is not null)
                    a2["file"] = Path.Combine(folder, SafeFileName(fileName) + ".ipt");
                if (asmPath is null)
                    a2.Remove("assembly");
                (string file, string? _, double[]? fr) = NewPartTarget(s, a2, part.Places[0].Occ, "Drives", partAxis: 2);
                part.File = file;
                part.Exec["file"] = file;
                frame ??= fr;
                if (asmPath is not null)
                {
                    DocPlan asm = Known(s, asmPath, "assembly");
                    foreach (var place in part.Places.Skip(1))
                    {
                        if (asm.Names("occurrence").Contains(place.Occ))
                            throw new ToolException($"'{Path.GetFileName(asmPath)}' already has an occurrence named '{place.Occ}'.");
                        asm.Names("occurrence").Add(place.Occ);
                    }
                }
            }

            var preview = new JsonObject { ["files"] = new JsonArray(parts.Select(p => (JsonNode)JsonValue.Create(p.File)!).ToArray()), ["calc"] = calc.DeepClone() };
            return new PlannedOp
            {
                Summary = $"{desc} '{name}': {parts.Count} parts" + (asmPath is null ? $" in {folder}" : $", placed in {Path.GetFileName(asmPath)}"),
                Preview = preview,
                Apply = rt =>
                {
                    object? doc = asmPath is null ? null : rt.Doc(asmPath);
                    var built = new JsonArray();
                    foreach (DrivePart part in parts)
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(part.File)!);
                        JsonObject r = new JsonObject();
                        rt.WriteFile(part.File, overwrite, () => r = rt.B.Model(part.Op, doc!, (JsonObject)part.Exec.DeepClone(), null));
                        r["role"] = part.Role;
                        r["file"] = part.File;
                        built.Add(r);
                    }
                    var result = new JsonObject { ["parts"] = built, ["calc"] = calc.DeepClone() };
                    // The parts are built before the assembly transaction: features of a new part made inside it come out invalid.
                    if (doc is not null)
                    {
                        rt.EnsureTransaction(doc);
                        var placed = new JsonArray();
                        foreach (DrivePart part in parts)
                            foreach (var place in part.Places)
                                placed.Add(rt.B.Model("add_occurrence", doc, new JsonObject
                                {
                                    ["_doc"] = asmPath, ["definition_file"] = part.File, ["name"] = place.Occ,
                                    ["frame"] = Arr(ShiftFrame(frame!, place.X, 0, place.Z)), ["grounded"] = true
                                }, null));
                        result["placed"] = placed;
                    }
                    return result;
                }
            };
        }

        private static JsonObject OutlineExec(JsonArray pts, JsonArray corners, JsonArray? innerPts, JsonArray? innerCorners,
            double thicknessCm, string feature, string description, string? material, double boreMm = 0)
        {
            var x = new JsonObject
            {
                ["points_cm"] = pts, ["corners"] = corners, ["thickness_cm"] = thicknessCm,
                ["bore_cm"] = boreMm / 10, ["bore_center_cm"] = new JsonArray(0.0, 0.0),
                ["sketch_name"] = feature + " outline", ["feature_name"] = feature,
                ["material"] = material, ["description"] = description
            };
            if (innerPts is not null)
                x["loops"] = new JsonArray(new JsonObject { ["points_cm"] = innerPts, ["corners"] = innerCorners });
            return x;
        }
    }
}

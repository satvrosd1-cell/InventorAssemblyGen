// Planning and gear numbers of create_bevel_gear and create_worm_drive (catalog: BridgeToolCatalog.General.cs;
// Inventor calls: GearLoftBackend.cs). Stand-ins for the Design Accelerator bevel and worm gear generators, which
// have no public API. Bevel gear: straight teeth, Tredgold back-cone approximation (the involute of the virtual spur
// gear zv = z / cos(delta) on the back cone, projected through the cone apex), teeth converging to the apex.
// Worm drive: a ZA worm (straight flanks in the axial section) and a throated wheel whose involute gaps follow
// the lead angle.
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
        /// <summary>One involute tooth gap in polar (rho, psi) about the gear centre, centred on psi = 0 (mm, rad); z may be a virtual tooth count.</summary>
        private static (List<(double Rho, double Psi)> Pts, List<int> Corners) InvoluteGap(double z, double m, double alpha, double rf, double rTop)
        {
            double rb = m * z / 2 * Math.Cos(alpha), psi0 = Math.PI / 2 / z;
            double Gamma(double rho) => Math.PI / z - psi0 - Involute(alpha) + Involute(Math.Acos(Math.Min(1, rb / rho)));
            double rho0 = Math.Max(rb, rf), g0 = Gamma(rho0);
            const int N = 12;
            var pts = new List<(double, double)>();
            var corners = new List<int> { 0 };
            for (int i = 0; i <= N; i++)
            {
                double rho = rTop - (rTop - rho0) * i / N;
                pts.Add((rho, Gamma(rho)));
            }
            corners.Add(pts.Count - 1);
            if (rf < rb - 1e-9)
            {
                pts.Add((rf, g0));
                corners.Add(pts.Count - 1);
            }
            for (int j = 1; j <= 3; j++)
                pts.Add((rf, g0 - 2 * g0 * j / 4));
            if (rf < rb - 1e-9)
            {
                corners.Add(pts.Count);
                pts.Add((rf, -g0));
            }
            corners.Add(pts.Count);
            for (int i = 0; i <= N; i++)
            {
                double rho = rho0 + (rTop - rho0) * i / N;
                pts.Add((rho, -Gamma(rho)));
            }
            corners.Add(pts.Count - 1);
            return (pts, corners);
        }

        private static JsonObject Section(double zCm, IEnumerable<(double X, double Y)> mm, List<int> corners) => new()
        {
            ["z_cm"] = zCm,
            ["points_cm"] = new JsonArray(mm.Select(p => (JsonNode)new JsonArray(p.X / 10, p.Y / 10)).ToArray()),
            ["corners"] = new JsonArray(corners.Select(c => (JsonNode)c).ToArray())
        };

        private static JsonArray RzCm(IEnumerable<(double R, double Z)> mm) =>
            new(mm.Select(p => (JsonNode)new JsonArray(p.R / 10, p.Z / 10)).ToArray());

        private static PlannedOp PlanCreateBevelGear(PlanState s, JsonObject a)
        {
            string name = Name(a, "name", required: true)!;
            double m = Number(a, "module_mm", required: true);
            int z = Args.Int(a, "teeth", 0, 6, 300), z2 = Args.Int(a, "mate_teeth", 0, 6, 300);
            if (z == 0 || z2 == 0) throw new ToolException("'teeth' and 'mate_teeth' are required (6 to 300): the mate sets the cone angle.");
            double sigmaDeg = a["shaft_angle_deg"] is null ? 90 : Number(a, "shaft_angle_deg", required: true);
            double alphaDeg = a["pressure_angle_deg"] is null ? 20 : Number(a, "pressure_angle_deg", required: true);
            double bore = a["bore_mm"] is null ? 0 : Number(a, "bore_mm", required: true);
            if (m < 0.3 || m > 30) throw new ToolException("'module_mm' must be 0.3..30.");
            if (sigmaDeg < 30 || sigmaDeg > 150) throw new ToolException("'shaft_angle_deg' must be 30..150.");
            if (alphaDeg < 14.5 || alphaDeg > 25) throw new ToolException("'pressure_angle_deg' must be 14.5..25.");
            double sigma = sigmaDeg * Math.PI / 180, alpha = alphaDeg * Math.PI / 180;
            double delta = Math.Atan2(Math.Sin(sigma), (double)z2 / z + Math.Cos(sigma)), delta2 = sigma - delta;
            double d = m * z, r = d / 2, re = r / Math.Sin(delta);
            double b = a["face_width_mm"] is null ? Math.Round(re / 3.5, 1) : Number(a, "face_width_mm", required: true);
            var warnings = new JsonArray();
            if (b <= 0 || b >= re * 0.5) throw new ToolException($"'face_width_mm' must be 0..{F(Math.Round(re * 0.5, 2))} (half the cone distance).");
            if (b > re / 3) warnings.Add($"Face width above Re/3 = {F(R4(re / 3))} mm makes the toe teeth weak.");
            double zv = z / Math.Cos(delta), k = (re - b) / re;
            if (zv < 2 / Math.Pow(Math.Sin(alpha), 2)) warnings.Add($"Virtual tooth count {F(R4(zv))} is below the undercut limit {F(R4(2 / Math.Pow(Math.Sin(alpha), 2)))}; real teeth need a profile shift.");
            double rv = r / Math.Cos(delta);
            double tipHalf = Math.PI / 2 / zv + Involute(alpha) - Involute(Math.Acos(Math.Min(1, rv * Math.Cos(alpha) / (rv + m))));
            if (tipHalf <= 0) throw new ToolException("The teeth come to a point before the tip; use more teeth.");

            // Developed back cone (virtual spur gear about B) -> 3D on the back cone -> projected through the apex onto the heel plane.
            double cd = Math.Cos(delta), sd = Math.Sin(delta), zH = -re * cd, bz = zH - rv * sd;
            var (gap, corners) = InvoluteGap(zv, m, alpha, rv - 1.25 * m, rv + 1.6 * m);
            var heel = gap.Select(p =>
            {
                double rr = p.Rho * cd, z3 = bz + p.Rho * sd, th = p.Psi / cd, lam = zH / z3;
                return (lam * rr * Math.Cos(th), lam * rr * Math.Sin(th));
            }).ToList();
            double reach = 1.4 * m * Math.Tan(delta) / re;
            double fOut = 1 + reach + 0.03, fIn = k * (1 - reach) - 0.03;
            if (fIn <= 0.05) throw new ToolException("The face width is too large for this cone angle.");
            double phase = (a["phase_deg"] is null ? 0 : Number(a, "phase_deg", required: true)) * Math.PI / 180;
            IEnumerable<(double, double)> Scaled(double f) => heel.Select(p =>
                (f * (p.Item1 * Math.Cos(phase) - p.Item2 * Math.Sin(phase)), f * (p.Item1 * Math.Sin(phase) + p.Item2 * Math.Cos(phase))));
            var sections = new JsonArray(Section(fOut * zH / 10, Scaled(fOut), corners), Section(fIn * zH / 10, Scaled(fIn), corners));

            // Blank: heel back cone, tip cone to the apex, toe back cone, hub to the bore.
            (double R, double Z) H = (r, zH), n = (cd, sd);
            (double, double) Along((double R, double Z) p, double t) => (p.R + t * n.R, p.Z + t * n.Z);
            var tipH = Along(H, m);
            var bh = Along(H, -3.25 * m);
            var tt = (k * tipH.Item1, k * tipH.Item2);
            var p5 = Along((k * r, k * zH), -2.75 * m * k);
            if (p5.Item1 - bore / 2 < 2 * m || bh.Item1 - bore / 2 < 2 * m)
                throw new ToolException($"'bore_mm' leaves no hub under the teeth (keep it below {F(Math.Round(2 * Math.Min(p5.Item1, bh.Item1) - 4 * m, 2))} mm).");
            var blank = RzCm(new[] { (bore / 2, bh.Item2), bh, tipH, tt, p5, (bore / 2, p5.Item2) });

            var calc = new JsonObject
            {
                ["pitch_d_mm"] = R4(d), ["tip_d_mm"] = R4(d + 2 * m * cd), ["root_d_mm"] = R4(d - 2.5 * m * cd),
                ["pitch_cone_angle_deg"] = R4(delta * 180 / Math.PI), ["cone_distance_mm"] = R4(re), ["face_width_mm"] = R4(b),
                ["virtual_teeth"] = R4(zv), ["back_cone_radius_mm"] = R4(rv),
                ["tip_angle_deg"] = R4((delta + Math.Atan(m / re)) * 180 / Math.PI), ["root_angle_deg"] = R4((delta - Math.Atan(1.25 * m / re)) * 180 / Math.PI),
                ["apex_to_back_face_mm"] = R4(-bh.Item2), ["ratio"] = R4((double)z2 / z)
            };
            // Mate: same apex, its body on the far side of the shared pitch generator.
            double[] mateDir = { -Math.Sin(sigma), 0, Math.Cos(sigma) };
            double[] up = Math.Abs(mateDir[2]) > 0.9 ? new double[] { 1, 0, 0 } : new double[] { 0, 0, 1 };
            double[] u = Sub3(up, mateDir.Select(w => w * Dot3(up, mateDir)).ToArray());
            double un = Math.Sqrt(Dot3(u, u));
            u = u.Select(w => w / un).ToArray();
            double[] v = { mateDir[1] * u[2] - mateDir[2] * u[1], mateDir[2] * u[0] - mateDir[0] * u[2], mateDir[0] * u[1] - mateDir[1] * u[0] };
            double[] g = { sd * Math.Cos(phase), sd * Math.Sin(phase), -cd };
            double matePhase = (Math.Atan2(Dot3(g, v), Dot3(g, u)) + Math.PI / z2) * 180 / Math.PI;
            calc["mate"] = new JsonObject
            {
                ["teeth"] = z2, ["pitch_cone_angle_deg"] = R4(delta2 * 180 / Math.PI),
                ["axis_dir"] = new JsonArray(R4(mateDir[0]), R4(mateDir[1]), R4(mateDir[2])),
                ["phase_deg"] = R4((matePhase % 360 + 360) % 360),
                ["note"] = "Make the mate with create_bevel_gear (teeth = mate teeth, mate_teeth = these teeth, same module, shaft angle and face width), " +
                           "axis_point_cm = this gear's apex and axis_dir / phase_deg as given here (valid when this gear has axis_dir [0,0,1])."
            };
            if (a["torque_nm"] is not null)
            {
                double t = Number(a, "torque_nm", required: true), dm = d - b * sd, ft = 2000 * t / dm;
                calc["tangential_force_n"] = R4(ft);
                calc["radial_force_n"] = R4(ft * Math.Tan(alpha) * cd);
                calc["axial_force_n"] = R4(ft * Math.Tan(alpha) * sd);
            }
            calc["formulas"] = new JsonArray(
                "tan(delta1) = sin(Sigma) / (z2/z1 + cos(Sigma)); Re = d / (2 sin(delta)); da = d + 2m cos(delta); df = d - 2.5m cos(delta)",
                "Tredgold: zv = z / cos(delta), back cone radius rv = r / cos(delta); flanks = involute of zv, projected through the apex",
                "Ft = 2T / dm, dm = d - b sin(delta); Fr = Ft tan(alpha) cos(delta); Fa = Ft tan(alpha) sin(delta)");
            calc["warnings"] = warnings;
            calc["layout"] = "Part Z is the gear axis, the cone apex is the part origin and the gear lies below it (negative Z); place it with axis_point_cm at the apex.";

            string desc = $"Bevel gear m{F(m)} z{z}/{z2} b{F(R4(b))}";
            var exec = new JsonObject
            {
                ["blank_rz_cm"] = blank, ["blank_name"] = "Gear blank", ["sections"] = sections, ["teeth"] = z,
                ["material"] = Args.Str(a, "material"), ["description"] = desc
            };
            (string file, string? asmPath, double[]? frame) = NewPartTarget(s, a, name, "Gears", partAxis: 2);
            exec["file"] = file;
            return GearPartOp(name, desc, file, asmPath, new[] { (file, "loft_gap_part", exec, name, frame) }, calc, Args.Bool(a, "overwrite", false));
        }

        private static PlannedOp PlanCreateWormDrive(PlanState s, JsonObject a)
        {
            string name = Name(a, "name", required: true)!;
            double m = Number(a, "module_mm", required: true);
            int z1 = Args.Int(a, "worm_starts", 1, 1, 6), z2 = Args.Int(a, "wheel_teeth", 0, 18, 200);
            if (z2 == 0) throw new ToolException("'wheel_teeth' is required (18 to 200).");
            if (m < 0.5 || m > 25) throw new ToolException("'module_mm' must be 0.5..25.");
            double d1 = a["worm_d_mm"] is null ? 10 * m : Number(a, "worm_d_mm", required: true);
            if (d1 < 5 * m || d1 > 25 * m) throw new ToolException("'worm_d_mm' must be 5..25 modules (diameter factor q = d1/m).");
            double alphaDeg = a["pressure_angle_deg"] is null ? 20 : Number(a, "pressure_angle_deg", required: true);
            double alpha = alphaDeg * Math.PI / 180, mu = a["friction"] is null ? 0.05 : Number(a, "friction", required: true);
            double px = Math.PI * m, lead = z1 * px, gamma = Math.Atan(z1 * m / d1);
            double d2 = m * z2, ctr = (d1 + d2) / 2, r1 = d1 / 2, r2 = d2 / 2;
            double ra1 = r1 + m, rf1 = r1 - 1.2 * m, da2 = d2 + 2 * m, de2 = da2 + m, rt = ctr - da2 / 2;
            double b = a["face_width_mm"] is null ? Math.Round(Math.Min(0.75 * 2 * ra1, 1.6 * rt), 1) : Number(a, "face_width_mm", required: true);
            if (b <= 0 || b >= 1.8 * rt) throw new ToolException($"'face_width_mm' must be 0..{F(Math.Round(1.8 * rt, 2))} (it must fit the throat).");
            double len = a["worm_length_mm"] is null ? Math.Round((12.5 + 0.09 * z2) * m, 1) : Number(a, "worm_length_mm", required: true);
            if (len < 4 * px) throw new ToolException($"'worm_length_mm' must be at least four axial pitches ({F(Math.Round(4 * px, 2))} mm).");
            double bore1 = a["worm_bore_mm"] is null ? 0 : Number(a, "worm_bore_mm", required: true);
            double bore2 = a["wheel_bore_mm"] is null ? 0 : Number(a, "wheel_bore_mm", required: true);
            if (bore1 < 0 || bore1 > 2 * rf1 - 2 * m) throw new ToolException($"'worm_bore_mm' must be below {F(Math.Round(2 * rf1 - 2 * m, 2))} mm.");
            if (bore2 < 0 || bore2 > d2 - 2.4 * m - 4 * m) throw new ToolException($"'wheel_bore_mm' must be below {F(Math.Round(d2 - 6.4 * m, 2))} mm.");

            double rho = Math.Atan(mu / Math.Cos(alpha));
            double eta = Math.Tan(gamma) / Math.Tan(gamma + rho);
            var warnings = new JsonArray();
            var calc = new JsonObject
            {
                ["ratio"] = (double)z2 / z1, ["center_distance_mm"] = R4(ctr), ["lead_angle_deg"] = R4(gamma * 180 / Math.PI),
                ["axial_pitch_mm"] = R4(px), ["lead_mm"] = R4(lead), ["diameter_factor_q"] = R4(d1 / m),
                ["worm_tip_d_mm"] = R4(2 * ra1), ["worm_root_d_mm"] = R4(2 * rf1), ["worm_length_mm"] = R4(len),
                ["wheel_pitch_d_mm"] = R4(d2), ["wheel_throat_d_mm"] = R4(da2), ["wheel_outside_d_mm"] = R4(de2), ["wheel_face_width_mm"] = R4(b),
                ["efficiency_worm_driving"] = R4(eta), ["self_locking"] = gamma < rho,
                ["friction_angle_deg"] = R4(rho * 180 / Math.PI)
            };
            if (gamma < rho) warnings.Add("Lead angle below the friction angle: the drive is (statically) self-locking, so the wheel cannot drive the worm.");
            if (a["rpm"] is not null)
            {
                double n1 = Number(a, "rpm", required: true);
                calc["wheel_rpm"] = R4(n1 * z1 / z2);
                calc["sliding_speed_m_s"] = R4(Math.PI * d1 * n1 / 60000 / Math.Cos(gamma));
                if (a["torque_nm"] is not null)
                {
                    double t1 = Number(a, "torque_nm", required: true), t2 = t1 * z2 / z1 * eta;
                    calc["wheel_torque_nm"] = R4(t2);
                    calc["worm_axial_force_n"] = R4(2000 * t2 / d2);
                    calc["worm_tangential_force_n"] = R4(2000 * t1 / d1);
                }
            }
            calc["formulas"] = new JsonArray(
                "px = pi m, lead = z1 px, tan(gamma) = z1 m / d1, a = (d1 + m z2) / 2",
                "efficiency = tan(gamma) / tan(gamma + rho'), rho' = atan(mu / cos(alpha)); self-locking when gamma < rho'",
                "wheel throat radius = a - da2/2; wheel gaps are the involute of z2 (module m) turned by z tan(gamma) / r2 along the face");
            calc["warnings"] = warnings;
            calc["layout"] = "Wheel at the drive origin (axis = axis_dir, mid-plane at axis_point_cm); worm axis along the wheel's +Y at the centre distance on the wheel's +X, right-hand thread.";

            // Wheel: throated blank, involute gaps on planes along the face, turned along the lead angle.
            var throat = new List<(double, double)> { (bore2 / 2, -b / 2) };
            for (int i = 0; i <= 16; i++)
            {
                double zz = -b / 2 + b * i / 16;
                throat.Add((Math.Min(de2 / 2, ctr - Math.Sqrt(rt * rt - zz * zz)), zz));
            }
            throat.Add((bore2 / 2, b / 2));
            var (gap, corners) = InvoluteGap(z2, m, alpha, r2 - 1.2 * m, de2 / 2 + m);
            var sections = new JsonArray();
            foreach (double zz in new[] { -b / 2 - 1, 0, b / 2 + 1 })
            {
                double turn = zz * Math.Tan(gamma) / r2;
                sections.Add(Section(zz / 10, gap.Select(p => (p.Rho * Math.Cos(p.Psi + turn), p.Rho * Math.Sin(p.Psi + turn))), corners));
            }
            string wheelDesc = $"Worm wheel m{F(m)} z{z2} for {z1}-start worm d{F(d1)}";
            var wheel = new JsonObject
            {
                ["blank_rz_cm"] = RzCm(throat), ["blank_name"] = "Wheel blank", ["sections"] = sections, ["teeth"] = z2,
                ["material"] = Args.Str(a, "wheel_material") ?? Args.Str(a, "material"), ["description"] = wheelDesc
            };
            // Worm: thread profile at azimuth 0 and z = zs, chosen so a thread passes the wheel's pitch point (worm azimuth -90 deg at mid-length).
            double zr = ((len / 2 + lead / 4) % px + px) % px;
            string wormDesc = $"Worm m{F(m)} z{z1} d{F(d1)} L{F(len)} right hand";
            var worm = new JsonObject
            {
                ["length_cm"] = len / 10, ["rf_cm"] = rf1 / 10, ["ra_cm"] = ra1 / 10, ["r1_cm"] = r1 / 10, ["px_cm"] = px / 10, ["lead_cm"] = lead / 10,
                ["alpha_rad"] = alpha, ["zs_cm"] = (zr - 2 * px) / 10, ["starts"] = z1, ["bore_cm"] = bore1 / 10,
                ["material"] = Args.Str(a, "material"), ["description"] = wormDesc
            };

            var a2 = (JsonObject)a.DeepClone();
            if (Args.Str(a, "folder") is string folder)
                a2["file"] = Path.Combine(folder, SafeFileName(name + " wheel") + ".ipt");
            (string wheelFile, string? asmPath, double[]? frame) = NewPartTarget(s, a2, name + " wheel", "Gears", partAxis: 2);
            if (asmPath is null && Args.Str(a, "folder") is null)
                throw new ToolException("Give 'assembly' or 'folder'.");
            var a3 = (JsonObject)a.DeepClone();
            if (Args.Str(a, "folder") is string folder2)
                a3["file"] = Path.Combine(folder2, SafeFileName(name + " worm") + ".ipt");
            (string wormFile, string? _, double[]? _) = NewPartTarget(s, a3, name + " worm", "Gears", partAxis: 2);
            wheel["file"] = wheelFile;
            worm["file"] = wormFile;
            double[]? wormFrame = null;
            if (frame is not null)
            {
                // Worm X = wheel Z, worm Y = wheel X, worm Z = wheel Y; origin at the centre distance on wheel +X, half the worm length back along wheel -Y.
                wormFrame = new double[12];
                for (int i = 0; i < 3; i++)
                {
                    wormFrame[i * 4] = frame[i * 4 + 2];
                    wormFrame[i * 4 + 1] = frame[i * 4];
                    wormFrame[i * 4 + 2] = frame[i * 4 + 1];
                    wormFrame[i * 4 + 3] = frame[i * 4 + 3] + frame[i * 4] * ctr / 10 - frame[i * 4 + 1] * len / 20;
                }
            }
            string desc = $"Worm drive m{F(m)} {z1}:{z2}, a {F(R4(ctr))}";
            return GearPartOp(name, desc, wheelFile, asmPath,
                new[] { (wheelFile, "loft_gap_part", wheel, name + " wheel", frame), (wormFile, "worm_part", worm, name + " worm", wormFrame) },
                calc, Args.Bool(a, "overwrite", false));
        }

        /// <summary>Builds the new gear parts (before the assembly transaction), then places them grounded with their frames.</summary>
        private static PlannedOp GearPartOp(string name, string desc, string file, string? asmPath,
            (string File, string Op, JsonObject Exec, string Occ, double[]? Frame)[] parts, JsonObject calc, bool overwrite)
        {
            return new PlannedOp
            {
                Summary = $"{desc} '{name}' as {string.Join(", ", parts.Select(p => Path.GetFileName(p.File)))}" + (asmPath is null ? "" : $", placed in {Path.GetFileName(asmPath)}"),
                Preview = new JsonObject { ["files"] = new JsonArray(parts.Select(p => (JsonNode)JsonValue.Create(p.File)!).ToArray()), ["calc"] = calc.DeepClone() },
                Apply = rt =>
                {
                    object? doc = asmPath is null ? null : rt.Doc(asmPath);
                    var built = new JsonArray();
                    foreach (var p in parts)
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(p.File)!);
                        JsonObject r = new JsonObject();
                        rt.WriteFile(p.File, overwrite, () => r = rt.B.Model(p.Op, doc!, (JsonObject)p.Exec.DeepClone(), null));
                        r["file"] = p.File;
                        built.Add(r);
                    }
                    var result = new JsonObject { ["parts"] = built, ["calc"] = calc.DeepClone() };
                    // The parts are built before the assembly transaction: features of a new part made inside it come out invalid.
                    if (doc is not null)
                    {
                        rt.EnsureTransaction(doc);
                        var placed = new JsonArray();
                        foreach (var p in parts)
                            placed.Add(rt.B.Model("add_occurrence", doc, new JsonObject
                            {
                                ["_doc"] = asmPath, ["definition_file"] = p.File, ["name"] = p.Occ, ["frame"] = Arr(p.Frame!), ["grounded"] = true
                            }, null));
                        result["placed"] = placed;
                    }
                    return result;
                }
            };
        }
    }
}

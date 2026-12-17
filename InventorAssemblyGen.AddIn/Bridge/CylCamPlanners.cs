// Planning and motion of create_cylindrical_cam (catalog: BridgeToolCatalog.General.cs; Inventor calls: CylCamBackend.cs).
// A barrel cam: a cylinder along part Z with a groove for a roller follower that moves parallel to the axis. The
// follower position over one turn is a list of segments like create_cam (rise/return/dwell over angle_deg with
// uniform, harmonic, cycloidal or 3-4-5 laws); the groove is roller_d_mm wide, measured across the developed track.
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
        private static PlannedOp PlanCreateCylindricalCam(PlanState s, JsonObject a)
        {
            string name = Name(a, "name", required: true)!;
            double d = Number(a, "cylinder_d_mm", required: true), len = Number(a, "length_mm", required: true);
            double roller = Number(a, "roller_d_mm", required: true);
            double depth = a["groove_depth_mm"] is null ? Math.Round(0.6 * roller, 2) : Number(a, "groove_depth_mm", required: true);
            double bore = a["bore_mm"] is null ? 0 : Number(a, "bore_mm", required: true);
            if (d <= 0 || len <= 0 || roller <= 0 || depth <= 0) throw new ToolException("Diameter, length, roller and depth must be positive.");
            if (depth > d / 2 - bore / 2 - 2) throw new ToolException("The groove is deeper than the wall under it allows (keep 2 mm under the groove).");
            if (a["segments"] is not JsonArray segs || segs.Count == 0 || segs.Count > 20)
                throw new ToolException("'segments' must be 1 to 20 objects {angle_deg, lift_mm, law}.");
            var list = new List<(double Span, double Lift, string Law)>();
            foreach (JsonNode? n in segs)
            {
                if (n is not JsonObject o) throw new ToolException("Each 'segments' entry must be an object.");
                double span = Number(o, "angle_deg", required: true);
                double lift = o["lift_mm"] is null ? 0 : Number(o, "lift_mm", required: true);
                string law = (Args.Str(o, "law") ?? "cycloidal").ToLowerInvariant().Replace("-", "");
                CamLaw(law, 0.5);
                if (span <= 0) throw new ToolException("Segment spans must be positive.");
                list.Add((span, lift, law));
            }
            if (Math.Abs(list.Sum(g => g.Span) - 360) > 1e-6) throw new ToolException("The segments must add up to 360 degrees.");
            if (Math.Abs(list.Sum(g => g.Lift)) > 1e-6) throw new ToolException("The rises and returns must cancel out over one turn (sum of lift_mm = 0).");
            double S(double deg)
            {
                double at = 0, lift = 0, q = ((deg % 360) + 360) % 360;
                foreach (var g in list)
                {
                    if (q <= at + g.Span) return lift + g.Lift * CamLaw(g.Law, (q - at) / g.Span);
                    at += g.Span;
                    lift += g.Lift;
                }
                return lift;
            }

            double minLift = 0, maxLift = 0, maxSlope = 0, maxAcc = 0;
            double rOut = d / 2, rMean = rOut - depth / 2, k = 180 / Math.PI;
            for (int i = 0; i < 1440; i++)
            {
                double q = i / 4.0, s0 = S(q), h = 0.05;
                double s1 = (S(q + h) - S(q - h)) / (2 * h) * k, s2 = (S(q + h) - 2 * s0 + S(q - h)) / (h * h) * k * k;
                minLift = Math.Min(minLift, s0);
                maxLift = Math.Max(maxLift, s0);
                maxSlope = Math.Max(maxSlope, Math.Abs(s1));
                maxAcc = Math.Max(maxAcc, Math.Abs(s2));
            }
            double z0 = a["track_start_mm"] is null ? len / 2 - (maxLift + minLift) / 2 : Number(a, "track_start_mm", required: true);
            if (z0 + minLift - roller / 2 < 1 || z0 + maxLift + roller / 2 > len - 1)
                throw new ToolException($"The groove leaves the cylinder: the track spans {F(R4(z0 + minLift - roller / 2))}..{F(R4(z0 + maxLift + roller / 2))} mm of a {F(len)} mm length.");
            double pressure = Math.Atan(maxSlope / rMean) * 180 / Math.PI;
            var warnings = new JsonArray();
            if (pressure > 30) warnings.Add("Pressure angle over 30 degrees at the mean groove radius: use a larger diameter or longer rise segments.");
            var calc = new JsonObject
            {
                ["lift_range_mm"] = new JsonArray(R4(minLift), R4(maxLift)), ["track_start_mm"] = R4(z0),
                ["groove_width_mm"] = roller, ["groove_depth_mm"] = depth,
                ["max_pressure_angle_deg"] = R4(pressure),
                ["max_velocity_mm_per_rad"] = R4(maxSlope), ["max_acceleration_mm_per_rad2"] = R4(maxAcc)
            };
            if (a["rpm"] is not null)
            {
                double w = Number(a, "rpm", required: true) * 2 * Math.PI / 60;
                calc["max_follower_velocity_m_s"] = R4(maxSlope * w / 1000);
                calc["max_follower_acceleration_m_s2"] = R4(maxAcc * w * w / 1000);
            }
            calc["formulas"] = new JsonArray(
                "laws over u in 0..1: uniform u; harmonic (1 - cos(pi u))/2; cycloidal u - sin(2 pi u)/(2 pi); 345: 10u^3 - 15u^4 + 6u^5",
                "track z(theta) = track_start + s(theta); pressure angle = atan(s'(theta) / Rm), Rm = mean groove radius");
            calc["warnings"] = warnings;
            calc["follower"] = "Roller follower moving along part Z; the groove centre is at z = track_start + s(q) at polar angle q (counter-clockwise from +X seen from +Z).";

            // Groove band, developed on the outer face: x = arc length from the quarter's middle, y = z.
            var quarters = new JsonArray();
            const int N = 40;
            for (int qi = 0; qi < 4; qi++)
            {
                double tc = qi * Math.PI / 2, span = Math.PI / 4 + 0.12;
                var upper = new List<(double, double)>();
                var lower = new List<(double, double)>();
                for (int i = 0; i <= N; i++)
                {
                    double th = tc - span + 2 * span * i / N, deg = th * k;
                    double zc = z0 + S(deg), slope = (S(deg + 0.05) - S(deg - 0.05)) / 0.1 * k / rOut;
                    double nn = Math.Sqrt(1 + slope * slope), sx = rOut * (th - tc);
                    double ox = -slope / nn * roller / 2, oy = roller / 2 / nn;
                    upper.Add(((sx + ox) / 10, (zc + oy) / 10));
                    lower.Add(((sx - ox) / 10, (zc - oy) / 10));
                }
                lower.Reverse();
                var pts = upper.Concat(lower).ToList();
                quarters.Add(new JsonObject
                {
                    ["center_rad"] = tc,
                    ["points_cm"] = new JsonArray(pts.Select(p => (JsonNode)new JsonArray(p.Item1, p.Item2)).ToArray()),
                    ["corners"] = new JsonArray(0, N, N + 1, 2 * N + 1)
                });
            }
            string desc = $"Cylindrical cam D{F(d)} L{F(len)} lift {F(R4(maxLift - minLift))} roller D{F(roller)}";
            var exec = new JsonObject
            {
                ["r_cm"] = rOut / 10, ["length_cm"] = len / 10, ["bore_cm"] = bore / 10, ["depth_cm"] = depth / 10, ["quarters"] = quarters,
                ["material"] = Args.Str(a, "material"), ["description"] = desc
            };
            (string file, string? asmPath, double[]? frame) = NewPartTarget(s, a, name, "Cams", partAxis: 2);
            exec["file"] = file;
            return GearPartOp(name, desc, file, asmPath, new[] { (file, "cylinder_cam_part", exec, name, frame) }, calc, Args.Bool(a, "overwrite", false));
        }
    }
}

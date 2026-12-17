// Planning and motion of create_cam (catalog: BridgeToolCatalog.General.cs; Inventor calls: CamBackend.cs).
// Stands in for the Design Accelerator cam generators (no public API). A disc cam with an in-line radial
// follower or a linear cam (plate) with a translating follower; the motion is a list of segments
// (rise, return or dwell over an angle or a length) with uniform, harmonic, cycloidal or 3-4-5 laws.
// The outline is the pitch curve offset inward by the roller radius (knife edge when roller_d_mm is 0).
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
        private static double CamLaw(string law, double u) => law switch
        {
            "uniform" => u,
            "harmonic" => (1 - Math.Cos(Math.PI * u)) / 2,
            "cycloidal" => u - Math.Sin(2 * Math.PI * u) / (2 * Math.PI),
            "345" => u * u * u * (10 - 15 * u + 6 * u * u),
            _ => throw new ToolException($"Unknown motion law '{law}' (uniform, harmonic, cycloidal or 345).")
        };

        private static PlannedOp PlanCreateCam(PlanState s, JsonObject a)
        {
            string name = Name(a, "name", required: true)!;
            string kind = (Args.Str(a, "kind") ?? "disc").ToLowerInvariant();
            if (kind is not ("disc" or "linear"))
                throw new ToolException("'kind' must be 'disc' or 'linear'.");
            bool disc = kind == "disc";
            double basis = Number(a, disc ? "base_d_mm" : "base_height_mm", required: true);
            double rr = (a["roller_d_mm"] is null ? 0 : Number(a, "roller_d_mm", required: true)) / 2;
            double t = Number(a, "thickness_mm", required: true);
            double bore = a["bore_mm"] is null ? 0 : Number(a, "bore_mm", required: true);
            if (basis <= 0 || t <= 0 || rr < 0)
                throw new ToolException("Base size and thickness must be positive and roller_d_mm not negative.");
            if (a["segments"] is not JsonArray segs || segs.Count == 0 || segs.Count > 20)
                throw new ToolException("'segments' must be 1 to 20 objects {" + (disc ? "angle_deg" : "length_mm") + ", lift_mm, law}.");
            var list = new List<(double Span, double Lift, string Law)>();
            foreach (JsonNode? n in segs)
            {
                if (n is not JsonObject o)
                    throw new ToolException("Each 'segments' entry must be an object.");
                double span = Number(o, disc ? "angle_deg" : "length_mm", required: true);
                double lift = o["lift_mm"] is null ? 0 : Number(o, "lift_mm", required: true);
                string law = (Args.Str(o, "law") ?? "cycloidal").ToLowerInvariant().Replace("-", "");
                CamLaw(law, 0.5);
                if (span <= 0)
                    throw new ToolException("Segment spans must be positive.");
                list.Add((span, lift, law));
            }
            double total = list.Sum(g => g.Span);
            if (disc && Math.Abs(total - 360) > 1e-6)
                throw new ToolException($"The disc cam segments must add up to 360 degrees (they add up to {F(total)}).");
            if (disc && Math.Abs(list.Sum(g => g.Lift)) > 1e-6)
                throw new ToolException("The rises and returns of a disc cam must cancel out over one turn (sum of lift_mm = 0).");

            // Follower lift s(q) over the cam coordinate q (degrees for a disc, mm for a linear cam).
            double S(double q)
            {
                double at = 0, lift = 0;
                q = disc ? ((q % 360) + 360) % 360 : Math.Clamp(q, 0, total);
                foreach (var g in list)
                {
                    if (q <= at + g.Span)
                        return lift + g.Lift * CamLaw(g.Law, (q - at) / g.Span);
                    at += g.Span;
                    lift += g.Lift;
                }
                return lift;
            }
            double minLift = 0, maxLift = 0;
            int samples = disc ? 720 : Math.Max(200, (int)Math.Min(2000, total * 2));
            var pts = new JsonArray();
            var corners = new JsonArray();
            double maxPressure = 0, minRho = double.MaxValue, maxVel = 0, maxAcc = 0;
            double step = total / samples;
            double h = step / 4;
            double baseR = disc ? basis / 2 : basis;
            // Pitch curve: disc R(q) = rb + rr + s at polar angle q; linear Y(x) = base + rr + s.
            for (int i = 0; i < samples; i++)
            {
                double q = i * step;
                double s0 = S(q), s1 = (S(q + h) - S(q - h)) / (2 * h), s2 = (S(q + h) - 2 * s0 + S(q - h)) / (h * h);
                minLift = Math.Min(minLift, s0);
                maxLift = Math.Max(maxLift, s0);
                double px, py, nx, ny;
                if (disc)
                {
                    double th = q * Math.PI / 180, k = 180 / Math.PI;   // d/dtheta = k d/dq
                    double R = baseR + rr + s0, R1 = s1 * k, R2 = s2 * k * k;
                    maxVel = Math.Max(maxVel, Math.Abs(R1));
                    maxAcc = Math.Max(maxAcc, Math.Abs(R2));
                    maxPressure = Math.Max(maxPressure, Math.Abs(Math.Atan2(R1, R)));
                    double den = R * R + 2 * R1 * R1 - R * R2;
                    if (den > 1e-12)
                        minRho = Math.Min(minRho, Math.Pow(R * R + R1 * R1, 1.5) / den);
                    double tx = R1 * Math.Cos(th) - R * Math.Sin(th), ty = R1 * Math.Sin(th) + R * Math.Cos(th);
                    double tn = Math.Sqrt(tx * tx + ty * ty);
                    px = R * Math.Cos(th); py = R * Math.Sin(th); nx = ty / tn; ny = -tx / tn;
                }
                else
                {
                    double Y = baseR + rr + s0;
                    maxVel = Math.Max(maxVel, Math.Abs(s1));
                    maxAcc = Math.Max(maxAcc, Math.Abs(s2));
                    maxPressure = Math.Max(maxPressure, Math.Abs(Math.Atan(s1)));
                    if (s2 < -1e-12)
                        minRho = Math.Min(minRho, -Math.Pow(1 + s1 * s1, 1.5) / s2);
                    double nn = Math.Sqrt(1 + s1 * s1);
                    px = q; py = Y; nx = -s1 / nn; ny = 1 / nn;
                }
                pts.Add(new JsonArray((px - rr * nx) / 10, (py - rr * ny) / 10));
            }
            if (baseR + minLift <= 0)
                throw new ToolException("The base size is too small for the returns: the profile crosses the centre.");
            if (!disc)
            {
                // Linear cam: top edge from x = 0 to total, then down the right end, along the bottom and up the left end.
                double yL = baseR + S(total);
                pts.Add(new JsonArray(total / 10, yL / 10));
                int topEnd = pts.Count - 1;
                pts.Add(new JsonArray(total / 10, 0.0));
                pts.Add(new JsonArray(0.0, 0.0));
                corners.Add(0); corners.Add(topEnd); corners.Add(topEnd + 1); corners.Add(topEnd + 2);
            }
            double at2 = 0;
            foreach (var g in list)
            {
                corners.Add((int)Math.Round(at2 / step));
                at2 += g.Span;
            }
            double rDisc = baseR + minLift;
            if (disc && bore >= 2 * (rDisc - 2))
                throw new ToolException($"'bore_mm' must leave at least 2 mm of material under the smallest cam radius ({F(Math.Round(rDisc, 3))} mm).");

            var calc = new JsonObject
            {
                ["lift_range_mm"] = new JsonArray(R4(minLift), R4(maxLift)),
                ["max_pressure_angle_deg"] = R4(maxPressure * 180 / Math.PI),
                [disc ? "max_velocity_mm_per_rad" : "max_slope"] = R4(maxVel),
                [disc ? "max_acceleration_mm_per_rad2" : "max_curvature_term_per_mm"] = R4(maxAcc),
                ["min_convex_pitch_radius_mm"] = minRho == double.MaxValue ? null : R4(minRho)
            };
            var warnings = new JsonArray();
            if (maxPressure * 180 / Math.PI > 30)
                warnings.Add("Pressure angle over 30 degrees: use a larger base size or longer rise segments.");
            if (rr > 0 && minRho > 0 && minRho < rr)
                warnings.Add("The pitch curve is tighter than the roller: the cam profile undercuts (cusp). Use a smaller roller or a larger base size.");
            if (a["rpm"] is not null && disc)
            {
                double w = Number(a, "rpm", required: true) * 2 * Math.PI / 60;
                calc["max_follower_velocity_m_s"] = R4(maxVel * w / 1000);
                calc["max_follower_acceleration_m_s2"] = R4(maxAcc * w * w / 1000);
            }
            calc["formulas"] = new JsonArray(
                "laws over u in 0..1: uniform u; harmonic (1 - cos(pi u))/2; cycloidal u - sin(2 pi u)/(2 pi); 345: 10u^3 - 15u^4 + 6u^5",
                disc ? "pitch R = rb + rr + s(theta); pressure angle = atan(R'/R); rho = (R^2 + R'^2)^1.5 / (R^2 + 2R'^2 - R R'')"
                     : "pitch Y = base + rr + s(x); pressure angle = atan(s'); rho = -(1 + s'^2)^1.5 / s''",
                "profile = pitch curve offset inward by the roller radius");
            calc["warnings"] = warnings;
            calc["follower"] = disc
                ? "In-line radial follower on part +X at angle 0; the lift at polar angle q (counter-clockwise from +X) is s(q), so turn the cam clockwise seen from +Z to run the segments in order."
                : "Follower moves along part Y; the lift at x is s(x) along the plate (part X from 0).";

            string desc = (disc ? $"Disc cam rb{F(basis / 2)}" : $"Linear cam L{F(total)}") + $" lift {F(R4(maxLift - minLift))}" + (rr > 0 ? $" roller D{F(2 * rr)}" : "");
            var exec = new JsonObject
            {
                ["points_cm"] = pts, ["corners"] = corners, ["thickness_cm"] = t / 10,
                ["bore_cm"] = disc ? bore / 10 : 0, ["bore_center_cm"] = new JsonArray(0.0, 0.0),
                ["sketch_name"] = "Cam profile", ["feature_name"] = disc ? "Disc cam" : "Linear cam",
                ["material"] = Args.Str(a, "material"), ["description"] = desc
            };
            (string file, string? asmPath, double[]? frame) = NewPartTarget(s, a, name, "Cams", partAxis: 2);
            exec["file"] = file;
            bool overwrite = Args.Bool(a, "overwrite", false);
            return new PlannedOp
            {
                Summary = $"{kind} cam '{name}': {desc} as {file}" + (asmPath is null ? "" : $", placed in {Path.GetFileName(asmPath)}"),
                Preview = new JsonObject { ["file"] = file, ["calc"] = calc.DeepClone() },
                Apply = rt =>
                {
                    object? doc = asmPath is null ? null : rt.Doc(asmPath);
                    Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                    JsonObject result = new JsonObject();
                    rt.WriteFile(file, overwrite, () => result = rt.B.Model("outline_part", doc!, (JsonObject)exec.DeepClone(), null));
                    result["file"] = file;
                    result["calc"] = calc.DeepClone();
                    if (doc is not null)
                    {
                        rt.EnsureTransaction(doc);
                        result["placed"] = rt.B.Model("add_occurrence", doc, new JsonObject
                        {
                            ["_doc"] = asmPath, ["definition_file"] = file, ["name"] = name, ["frame"] = Arr(frame!), ["grounded"] = true
                        }, null);
                    }
                    return result;
                }
            };
        }
    }
}

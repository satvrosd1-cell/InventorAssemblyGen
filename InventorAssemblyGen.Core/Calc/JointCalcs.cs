// Shaft-hub joints and brakes: press fit (thick-walled cylinders, Lame), cone (taper) joint, clamping hubs and
// disc / drum / band / cone brakes. Units: mm, N, MPa, N*m.
using System;
using System.Text.Json.Nodes;

namespace InventorAssemblyGen.Core.Calc
{
    public static partial class EngineeringCalc
    {
        private static JsonObject PressFit(Ctx c)
        {
            double d = c.Num("joint_d_mm", null, 0.5, 5000), dOut = c.Num("hub_outer_d_mm", null, 0.5, 10000);
            double di = c.Num("shaft_inner_d_mm", 0, 0, 5000), len = c.Num("length_mm", null, 0.1, 10000);
            if (dOut <= d) throw new CalcException("'hub_outer_d_mm' must be larger than 'joint_d_mm'.");
            if (di >= d) throw new CalcException("'shaft_inner_d_mm' must be smaller than 'joint_d_mm'.");
            double e1 = c.Num("shaft_e_mpa", 210000, 1000, 1e6), e2 = c.Num("hub_e_mpa", 210000, 1000, 1e6);
            double n1 = c.Num("shaft_poisson", 0.3, 0, 0.5), n2 = c.Num("hub_poisson", 0.3, 0, 0.5);
            double mu = c.Num("friction", 0.12, 0.01, 1);
            double smooth = c.Num("smoothing_um", 0, 0, 1000);
            double iMax, iMin;
            if (c.Has("interference_um"))
                iMax = iMin = c.Num("interference_um", null, 0, 10000);
            else
            {
                iMax = c.Num("max_interference_um", null, 0, 10000);
                iMin = c.Num("min_interference_um", iMax, 0, 10000);
            }
            if (iMin > iMax) throw new CalcException("'min_interference_um' must not exceed 'max_interference_um'.");
            double qa = d / dOut, qi = di / d;
            double kHub = (1 + qa * qa) / (1 - qa * qa) + n2, kShaft = (1 + qi * qi) / (1 - qi * qi) - n1;
            double P(double i) => Math.Max(0, (i - smooth) / 1000 / d / (kHub / e2 + kShaft / e1));
            JsonObject At(double i)
            {
                double p = P(i);
                double sHubT = p * (1 + qa * qa) / (1 - qa * qa), sHubVm = Math.Sqrt(sHubT * sHubT + p * p + sHubT * p);
                double sShaftT = qi > 0 ? -p * 2 / (1 - qi * qi) : -p;
                return new JsonObject
                {
                    ["interference_um"] = R(i), ["pressure_mpa"] = R(p),
                    ["torque_nm"] = R(mu * p * Math.PI * d * len * d / 2 / 1000), ["axial_force_n"] = R(mu * p * Math.PI * d * len),
                    ["hub_bore_hoop_stress_mpa"] = R(sHubT), ["hub_bore_von_mises_mpa"] = R(sHubVm),
                    ["shaft_hoop_stress_mpa"] = R(sShaftT)
                };
            }
            var res = new JsonObject { ["at_min_interference"] = At(iMin), ["at_max_interference"] = At(iMax) };
            if (c.Has("hub_yield_mpa"))
            {
                double sy = c.Num("hub_yield_mpa", null, 1, 5000);
                double vm = (double)((JsonObject)res["at_max_interference"])["hub_bore_von_mises_mpa"];
                res["hub_safety_vs_yield"] = R(sy / Math.Max(vm, 1e-9));
                if (vm > sy) c.Warnings.Add("The hub bore yields at the largest interference (von Mises above the yield strength).");
            }
            if (c.Has("expansion_per_k"))
            {
                double alpha = c.Num("expansion_per_k", null, 1e-7, 1e-3), clearance = c.Num("assembly_clearance_um", 0.001 * d * 1000, 0, 10000);
                res["hub_heating_k"] = R((iMax + clearance) / 1000 / (alpha * d));
                c.Formulas.Add("shrink fit: dT = (interference + assembly clearance) / (alpha d)");
            }
            c.Formulas.Add("p = (I - smoothing) / d / (K_hub / E_hub + K_shaft / E_shaft); K_hub = (1 + Qa^2)/(1 - Qa^2) + v_hub, K_shaft = (1 + Qi^2)/(1 - Qi^2) - v_shaft, Qa = d/D, Qi = di/d");
            c.Formulas.Add("T = mu p pi d L d/2; F = mu p pi d L; hub bore hoop stress = p (1 + Qa^2)/(1 - Qa^2)");
            return res;
        }

        private static JsonObject ConeJoint(Ctx c)
        {
            double dm = c.Num("mean_d_mm", null, 0.5, 5000), len = c.Num("length_mm", null, 0.1, 5000);
            double half;
            if (c.Has("taper_ratio"))
            {
                double ratio = c.Num("taper_ratio", null, 1, 1000);   // 1:x, diameter change per length
                half = Math.Atan(1 / (2 * ratio));
            }
            else
                half = c.Num("half_angle_deg", null, 0.1, 45) * Math.PI / 180;
            double mu = c.Num("friction", 0.12, 0.01, 1);
            double fa = c.Num("axial_force_n", null, 0, 1e9);
            double fn = fa / (Math.Sin(half) + mu * Math.Cos(half));
            double p = fn / (Math.PI * dm * len);
            var res = new JsonObject
            {
                ["half_angle_deg"] = R(half * 180 / Math.PI), ["normal_force_n"] = R(fn), ["pressure_mpa"] = R(p),
                ["torque_nm"] = R(mu * fn * dm / 2 / 1000),
                ["release_force_n"] = R(Math.Max(0, fn * (mu * Math.Cos(half) - Math.Sin(half)))),
                ["self_locking"] = Math.Tan(half) < mu
            };
            if (!(Math.Tan(half) < mu)) c.Warnings.Add("Not self-locking (tan of the half angle >= friction): the axial force must be kept on.");
            c.Formulas.Add("Fn = Fa / (sin a + mu cos a); p = Fn / (pi dm L); T = mu Fn dm/2; release = Fn (mu cos a - sin a); taper 1:x gives tan a = 1/(2x)");
            return res;
        }

        private static JsonObject Hub(Ctx c)
        {
            string kind = c.Str("kind", "split").ToLowerInvariant();
            double d = c.Num("shaft_d_mm", null, 0.5, 2000), n = c.Num("bolts", 2, 1, 20), fb = c.Num("bolt_force_n", null, 0, 1e8);
            double len = c.Num("hub_length_mm", null, 0.1, 2000), mu = c.Num("friction", 0.15, 0.01, 1);
            double fn;
            if (kind == "split")
            {
                fn = n * fb;
                c.Formulas.Add("split (separated) hub, uniform pressure: each half is pressed with the bolt forces of both joints, p = n Fb / (d L); T = mu pi d n Fb / 2");
            }
            else if (kind == "slotted")
            {
                double l = c.Num("bolt_distance_mm", null, 0.1, 5000), dOut = c.Num("hub_outer_d_mm", null, d, 10000);
                double rh = (d + dOut) / 4;   // hinge opposite the slot, assumed mid-wall
                fn = n * fb * (l + rh) / rh;
                c.Formulas.Add("slotted hub (estimate): lever about a hinge opposite the slot at the mid wall rh = (d + D)/4; pressure resultant on the clamped half n Fb (l + rh) / rh; T = mu pi d Fn / 2");
                c.Warnings.Add("The slotted-hub clamping force is a lever estimate; check against the hub stiffness for critical joints.");
            }
            else throw new CalcException("'kind' must be 'split' or 'slotted'.");
            double p = fn / (d * len);
            var res = new JsonObject
            {
                ["kind"] = kind, ["clamping_force_n"] = R(fn), ["pressure_mpa"] = R(p),
                ["torque_nm"] = R(mu * Math.PI * d * fn / 2 / 1000), ["axial_force_n"] = R(mu * Math.PI * fn)
            };
            if (c.Has("required_torque_nm"))
            {
                double t = c.Num("required_torque_nm", null, 0, 1e9);
                res["safety_factor"] = R(mu * Math.PI * d * fn / 2 / 1000 / Math.Max(t, 1e-9));
            }
            return res;
        }

        private static JsonObject Brake(Ctx c)
        {
            string kind = c.Str("kind").ToLowerInvariant();
            double mu = c.Num("friction", 0.35, 0.01, 1.5);
            var res = new JsonObject { ["kind"] = kind };
            double torque;
            switch (kind)
            {
                case "disc":
                {
                    double ro = c.Num("outer_d_mm", null, 1, 5000) / 2, ri = c.Num("inner_d_mm", null, 0, 5000) / 2;
                    if (ri >= ro) throw new CalcException("'inner_d_mm' must be smaller than 'outer_d_mm'.");
                    double f = c.Num("clamp_force_n", null, 0, 1e8), faces = c.Num("friction_faces", 2, 1, 40);
                    bool wear = c.Str("model", "wear").ToLowerInvariant() == "wear";
                    double reff = wear ? (ro + ri) / 2 : 2.0 / 3 * (ro * ro * ro - ri * ri * ri) / (ro * ro - ri * ri);
                    torque = mu * f * reff * faces / 1000;
                    res["effective_radius_mm"] = R(reff);
                    res["mean_pressure_mpa"] = R(f / (Math.PI * (ro * ro - ri * ri)));
                    c.Formulas.Add("T = mu F r_eff n_faces; r_eff = (ro + ri)/2 (uniform wear) or 2/3 (ro^3 - ri^3)/(ro^2 - ri^2) (uniform pressure)");
                    break;
                }
                case "drum":
                {
                    double r = c.Num("drum_d_mm", null, 1, 5000) / 2, f = c.Num("shoe_force_n", null, 0, 1e8), shoes = c.Num("shoes", 1, 1, 4);
                    torque = mu * f * r * shoes / 1000;
                    c.Formulas.Add("short shoe: T = mu Fn r per shoe (lever self-energising not included)");
                    break;
                }
                case "band":
                {
                    double r = c.Num("drum_d_mm", null, 1, 5000) / 2, wrap = c.Num("wrap_deg", 270, 10, 720) * Math.PI / 180;
                    double slack = c.Num("slack_force_n", null, 0, 1e8), tight = slack * Math.Exp(mu * wrap);
                    torque = (tight - slack) * r / 1000;
                    res["tight_side_force_n"] = R(tight);
                    if (c.Has("band_width_mm"))
                        res["max_pressure_mpa"] = R(tight / (r * c.Num("band_width_mm", null, 0.1, 2000)));
                    c.Formulas.Add("band: F1 / F2 = e^(mu theta); T = (F1 - F2) r; p_max = F1 / (r b)");
                    break;
                }
                case "cone":
                {
                    double ro = c.Num("outer_d_mm", null, 1, 5000) / 2, ri = c.Num("inner_d_mm", null, 0, 5000) / 2;
                    double a = c.Num("half_angle_deg", null, 5, 80) * Math.PI / 180, f = c.Num("axial_force_n", null, 0, 1e8);
                    bool wear = c.Str("model", "wear").ToLowerInvariant() == "wear";
                    double reff = wear ? (ro + ri) / 2 : 2.0 / 3 * (ro * ro * ro - ri * ri * ri) / (ro * ro - ri * ri);
                    torque = mu * f * reff / Math.Sin(a) / 1000;
                    res["effective_radius_mm"] = R(reff);
                    c.Formulas.Add("cone: T = mu Fa r_eff / sin(alpha)");
                    break;
                }
                default: throw new CalcException("'kind' must be disc, drum, band or cone.");
            }
            res["braking_torque_nm"] = R(torque);
            if (c.Has("rpm") && c.Has("inertia_kgm2"))
            {
                double w = c.Num("rpm", null, 0, 1e6) * 2 * Math.PI / 60, j = c.Num("inertia_kgm2", null, 0, 1e9);
                double load = c.Num("load_torque_nm", 0, -1e9, 1e9);
                double net = torque + load;
                if (net <= 0) throw new CalcException("The brake torque does not overcome the load torque.");
                res["stopping_time_s"] = R(j * w / net);
                res["stopping_angle_rev"] = R(j * w * w / (2 * net) / (2 * Math.PI));
                res["energy_j"] = R(j * w * w / 2);
                c.Formulas.Add("t = J w / (T + T_load); energy = J w^2 / 2");
            }
            return res;
        }
    }
}

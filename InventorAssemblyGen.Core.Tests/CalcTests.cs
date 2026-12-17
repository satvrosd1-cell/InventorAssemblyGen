using System;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using InventorAssemblyGen.Core.Calc;

namespace InventorAssemblyGen.Core.Tests;

/// <summary>Engineering calculators checked against textbook / ISO table values.</summary>
internal static class CalcTests
{
    public static int RunAll()
    {
        int failures = 0;
        var tests = new (string Name, Action Body)[]
        {
            (nameof(Iso286_H7g6At25), Iso286_H7g6At25),
            (nameof(Iso286_P7At25AndH7s6At50), Iso286_P7At25AndH7s6At50),
            (nameof(PressFit_SameSteelSolidShaft), PressFit_SameSteelSolidShaft),
            (nameof(Brake_DiscAndBand), Brake_DiscAndBand),
            (nameof(ToleranceStack_WorstCaseAndRss), ToleranceStack_WorstCaseAndRss),
            (nameof(Beam_SimplePointAndCantileverUdl), Beam_SimplePointAndCantileverUdl),
            (nameof(Column_EulerPinned), Column_EulerPinned),
            (nameof(Plate_CircularClampedAndSquareSimple), Plate_CircularClampedAndSquareSimple),
            (nameof(Calc_UnknownCalculatorAndIgnoredInputs), Calc_UnknownCalculatorAndIgnoredInputs),
        };
        foreach (var (name, body) in tests)
        {
            try { body(); Console.WriteLine("PASS " + name); }
            catch (Exception ex) { failures++; Console.Error.WriteLine($"FAIL {name}: {ex.Message}"); }
        }
        return failures;
    }

    private static JsonObject Run(string calc, string inputs)
    {
        using var doc = JsonDocument.Parse(inputs);
        return EngineeringCalc.Run(calc, doc.RootElement.Clone());
    }

    private static double D(JsonNode n, string path)
    {
        foreach (var p in path.Split('.')) n = n?[p];
        if (n == null) throw new InvalidOperationException("missing " + path);
        return n.GetValue<double>();
    }

    private static void Near(double actual, double expected, double relTol, string what)
    {
        double tol = Math.Max(Math.Abs(expected) * relTol, 1e-9);
        if (Math.Abs(actual - expected) > tol) throw new InvalidOperationException($"{what}: expected {expected}, got {actual}");
    }

    private static void Iso286_H7g6At25()
    {
        var r = Run("iso286_fit", "{\"nominal_mm\":25,\"hole\":\"H7\",\"shaft\":\"g6\"}");
        Near(D(r, "hole.upper_deviation_um"), 21, 0, "H7 ES");
        Near(D(r, "hole.lower_deviation_um"), 0, 0, "H7 EI");
        Near(D(r, "shaft.upper_deviation_um"), -7, 0, "g6 es");
        Near(D(r, "shaft.lower_deviation_um"), -20, 0, "g6 ei");
        if (r["fit"]!["type"]!.GetValue<string>() != "clearance") throw new InvalidOperationException("H7/g6 is a clearance fit");
        Near(D(r, "fit.max_clearance_um"), 41, 1e-6, "max clearance");
        Near(D(r, "fit.min_clearance_um"), 7, 1e-6, "min clearance");
    }

    private static void Iso286_P7At25AndH7s6At50()
    {
        var p = Run("iso286_fit", "{\"nominal_mm\":25,\"hole\":\"P7\"}");
        Near(D(p, "hole.upper_deviation_um"), -14, 0, "P7 ES");
        Near(D(p, "hole.lower_deviation_um"), -35, 0, "P7 EI");
        var s = Run("iso286_fit", "{\"nominal_mm\":50,\"hole\":\"H7\",\"shaft\":\"s6\"}");
        Near(D(s, "shaft.lower_deviation_um"), 43, 0, "s6 ei at 50");
        Near(D(s, "shaft.upper_deviation_um"), 59, 0, "s6 es at 50");
        if (s["fit"]!["type"]!.GetValue<string>() != "interference") throw new InvalidOperationException("H7/s6 is an interference fit");
        Near(D(s, "fit.max_interference_um"), 59, 1e-6, "max interference");
        Near(D(s, "fit.min_interference_um"), 18, 1e-6, "min interference");
    }

    private static void PressFit_SameSteelSolidShaft()
    {
        // p = E * delta / (2 d) * (1 - (d/D)^2) for equal materials and a solid shaft.
        var r = Run("press_fit", "{\"joint_d_mm\":50,\"hub_outer_d_mm\":100,\"length_mm\":40,\"interference_um\":50,\"smoothing_um\":0}");
        Near(D(r, "at_max_interference.pressure_mpa"), 210000 * 0.05 / 100 * 0.75, 0.01, "Lame pressure");
    }

    private static void Brake_DiscAndBand()
    {
        var d = Run("brake", "{\"kind\":\"disc\",\"outer_d_mm\":200,\"inner_d_mm\":100,\"clamp_force_n\":1000,\"friction\":0.4,\"friction_faces\":2}");
        Near(D(d, "braking_torque_nm"), 0.4 * 1000 * 0.075 * 2, 0.01, "disc torque (uniform wear)");
        var b = Run("brake", "{\"kind\":\"band\",\"drum_d_mm\":200,\"slack_force_n\":100,\"wrap_deg\":180,\"friction\":0.3}");
        Near(D(b, "braking_torque_nm"), 100 * (Math.Exp(0.3 * Math.PI) - 1) * 0.1, 0.01, "band torque (Euler-Eytelwein)");
    }

    private static void ToleranceStack_WorstCaseAndRss()
    {
        var r = Run("tolerance_stack", "{\"dimensions\":[{\"nominal_mm\":10,\"tolerance_mm\":0.1},{\"nominal_mm\":20,\"tolerance_mm\":0.2},{\"nominal_mm\":30,\"tolerance_mm\":0.1,\"direction\":-1}]}");
        Near(D(r, "worst_case.tolerance_mm"), 0.4, 1e-6, "worst case");
        Near(D(r, "worst_case.max_mm"), 0.4, 1e-6, "worst case max");
        Near(D(r, "statistical_rss.max_mm"), Math.Sqrt(0.06), 0.01, "RSS");
    }

    private static void Beam_SimplePointAndCantileverUdl()
    {
        double I = 20.0 * 40 * 40 * 40 / 12;
        var s = Run("beam", "{\"support\":\"simple\",\"length_mm\":1000,\"e_mpa\":210000,\"section\":\"rect\",\"b_mm\":20,\"h_mm\":40,\"point_load_n\":1000,\"load_at_mm\":500}");
        Near(D(s, "max_moment_nmm"), 250000, 0.01, "PL/4");
        Near(D(s, "max_stress_mpa"), 250000 * 20 / I, 0.01, "M y / I");
        Near(Math.Abs(D(s, "max_deflection_mm")), 1000.0 * 1e9 / (48 * 210000 * I), 0.01, "PL^3/48EI");
        var c = Run("beam", "{\"support\":\"cantilever\",\"length_mm\":1000,\"e_mpa\":210000,\"section\":\"rect\",\"b_mm\":20,\"h_mm\":40,\"udl_n_per_mm\":1}");
        Near(Math.Abs(D(c, "max_deflection_mm")), 1e12 / (8 * 210000 * I), 0.01, "wL^4/8EI");
        Near(Math.Abs(D(c, "max_moment_nmm")), 1e6 / 2, 0.01, "wL^2/2");
    }

    private static void Column_EulerPinned()
    {
        double I = Math.PI * Math.Pow(40, 4) / 64;
        var r = Run("column", "{\"ends\":\"pinned-pinned\",\"length_mm\":2000,\"e_mpa\":210000,\"yield_mpa\":250,\"section\":\"round\",\"d_mm\":40}");
        Near(D(r, "euler_load_n"), Math.PI * Math.PI * 210000 * I / 4e6, 0.01, "Euler load");
        Near(D(r, "critical_load_n"), Math.PI * Math.PI * 210000 * I / 4e6, 0.01, "slender column uses Euler");
    }

    private static void Plate_CircularClampedAndSquareSimple()
    {
        double Dc = 210000 * 125 / (12 * (1 - 0.09));
        var c = Run("plate", "{\"shape\":\"circular\",\"edge\":\"clamped\",\"d_mm\":200,\"thickness_mm\":5,\"pressure_mpa\":0.1,\"e_mpa\":210000,\"poisson\":0.3}");
        Near(D(c, "max_deflection_mm"), 0.1 * 1e8 / (64 * Dc), 0.01, "q a^4 / 64D");
        Near(D(c, "max_stress_mpa"), 3 * 0.1 * 1e4 / (4 * 25), 0.01, "3 q a^2 / 4t^2 at the edge");
        double Ds = 210000 * 1000 / (12 * (1 - 0.09));
        var s = Run("plate", "{\"shape\":\"rectangular\",\"edge\":\"simple\",\"a_mm\":500,\"b_mm\":500,\"thickness_mm\":10,\"pressure_mpa\":0.01,\"e_mpa\":210000,\"poisson\":0.3}");
        Near(D(s, "max_deflection_mm"), 0.00406 * 0.01 * 6.25e10 / Ds, 0.02, "Timoshenko alpha 0.00406");
        Near(D(s, "max_stress_mpa"), 0.2874 * 0.01 * 250000 / 100, 0.02, "beta 0.2874");
    }

    private static void Calc_UnknownCalculatorAndIgnoredInputs()
    {
        bool threw = false;
        try { Run("gearbox", "{}"); } catch (CalcException) { threw = true; }
        if (!threw) throw new InvalidOperationException("unknown calculator must throw CalcException");
        var r = Run("iso286_fit", "{\"nominal_mm\":25,\"hole\":\"H7\",\"colour\":\"red\"}");
        if (!r["warnings"]!.AsArray().Any(w => w!.GetValue<string>().Contains("colour")))
            throw new InvalidOperationException("ignored input warning missing");
        threw = false;
        try { Run("iso286_fit", "{\"nominal_mm\":600,\"hole\":\"H7\"}"); } catch (CalcException) { threw = true; }
        if (!threw) throw new InvalidOperationException("sizes over 500 mm must be refused");
    }
}

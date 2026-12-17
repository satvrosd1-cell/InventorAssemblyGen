// ISO 286-1/-2 limits and fits up to 500 mm: standard tolerance grades IT4..IT12 and the fundamental deviations of
// shafts d, e, f, g, h, js, k, m, n, p, r, s and holes D, E, F, G, H, JS, K, M, N, P, R, S (hole deviations from the
// shaft ones by the general and special rules, with the delta = IT(n) - IT(n-1) correction for K..N up to IT8 and
// P..S up to IT7). Values in micrometres.
using System;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace InventorAssemblyGen.Core.Calc
{
    public static partial class EngineeringCalc
    {
        // Upper limits of the main size ranges (over the previous value, up to and including this one).
        private static readonly double[] MainRanges = { 3, 6, 10, 18, 30, 50, 80, 120, 180, 250, 315, 400, 500 };

        private static readonly int[][] ItTable =
        {
            /* IT4  */ new[] { 3, 4, 4, 5, 6, 7, 8, 10, 12, 14, 16, 18, 20 },
            /* IT5  */ new[] { 4, 5, 6, 8, 9, 11, 13, 15, 18, 20, 23, 25, 27 },
            /* IT6  */ new[] { 6, 8, 9, 11, 13, 16, 19, 22, 25, 29, 32, 36, 40 },
            /* IT7  */ new[] { 10, 12, 15, 18, 21, 25, 30, 35, 40, 46, 52, 57, 63 },
            /* IT8  */ new[] { 14, 18, 22, 27, 33, 39, 46, 54, 63, 72, 81, 89, 97 },
            /* IT9  */ new[] { 25, 30, 36, 43, 52, 62, 74, 87, 100, 115, 130, 140, 155 },
            /* IT10 */ new[] { 40, 48, 58, 70, 84, 100, 120, 140, 160, 185, 210, 230, 250 },
            /* IT11 */ new[] { 60, 75, 90, 110, 130, 160, 190, 220, 250, 290, 320, 360, 400 },
            /* IT12 */ new[] { 100, 120, 150, 180, 210, 250, 300, 350, 400, 460, 520, 570, 630 },
        };

        // Shaft upper deviations es (d..g) and lower deviations ei (k for IT4..7, m, n, p) per main range.
        private static readonly int[] EsD = { -20, -30, -40, -50, -65, -80, -100, -120, -145, -170, -190, -210, -230 };
        private static readonly int[] EsE = { -14, -20, -25, -32, -40, -50, -60, -72, -85, -100, -110, -125, -135 };
        private static readonly int[] EsF = { -6, -10, -13, -16, -20, -25, -30, -36, -43, -50, -56, -62, -68 };
        private static readonly int[] EsG = { -2, -4, -5, -6, -7, -9, -10, -12, -14, -15, -17, -18, -20 };
        private static readonly int[] EiK = { 0, 1, 1, 1, 2, 2, 2, 3, 3, 4, 4, 4, 5 };
        private static readonly int[] EiM = { 2, 4, 6, 7, 8, 9, 11, 13, 15, 17, 20, 21, 23 };
        private static readonly int[] EiN = { 4, 8, 10, 12, 15, 17, 20, 23, 27, 31, 34, 37, 40 };
        private static readonly int[] EiP = { 6, 12, 15, 18, 22, 26, 32, 37, 43, 50, 56, 62, 68 };

        // r and s use the intermediate ranges above 50 mm.
        private static readonly double[] SubRanges = { 3, 6, 10, 18, 30, 50, 65, 80, 100, 120, 140, 160, 180, 200, 225, 250, 280, 315, 355, 400, 450, 500 };
        private static readonly int[] EiR = { 10, 15, 19, 23, 28, 34, 41, 43, 51, 54, 63, 65, 68, 77, 80, 84, 94, 98, 108, 114, 126, 132 };
        private static readonly int[] EiS = { 14, 19, 23, 28, 35, 43, 53, 59, 71, 79, 92, 100, 108, 122, 130, 140, 158, 170, 190, 208, 232, 252 };

        private static int RangeIndex(double[] ranges, double size)
        {
            for (int i = 0; i < ranges.Length; i++)
                if (size <= ranges[i]) return i;
            throw new CalcException("ISO 286 sizes here go up to 500 mm.");
        }

        private static int It(int grade, int range)
        {
            if (grade < 4 || grade > 12) throw new CalcException("Tolerance grades IT4 to IT12 are supported.");
            return ItTable[grade - 4][range];
        }

        /// <summary>Shaft limits (es, ei) in um for a letter (lower case) and grade at a size.</summary>
        private static (double Es, double Ei) ShaftLimits(string letter, int grade, double size)
        {
            int r = RangeIndex(MainRanges, size), it = It(grade, r);
            switch (letter)
            {
                case "d": return (EsD[r], EsD[r] - it);
                case "e": return (EsE[r], EsE[r] - it);
                case "f": return (EsF[r], EsF[r] - it);
                case "g": return (EsG[r], EsG[r] - it);
                case "h": return (0, -it);
                case "js": return (it / 2.0, -it / 2.0);
            }
            double ei = LowerDeviation(letter, grade, size);
            return (ei + it, ei);
        }

        private static double LowerDeviation(string letter, int grade, double size)
        {
            int r = RangeIndex(MainRanges, size);
            switch (letter)
            {
                case "k": return grade >= 4 && grade <= 7 ? EiK[r] : 0;
                case "m": return EiM[r];
                case "n": return EiN[r];
                case "p": return EiP[r];
                case "r": return EiR[RangeIndex(SubRanges, size)];
                case "s": return EiS[RangeIndex(SubRanges, size)];
            }
            throw new CalcException("Shaft letter '" + letter + "' is not supported (d, e, f, g, h, js, k, m, n, p, r, s).");
        }

        /// <summary>Hole limits (ES, EI) in um for a letter (upper case) and grade at a size.</summary>
        private static (double Es, double Ei) HoleLimits(string letter, int grade, double size)
        {
            int r = RangeIndex(MainRanges, size), it = It(grade, r);
            string s = letter.ToLowerInvariant();
            switch (s)
            {
                case "d": case "e": case "f": case "g": case "h":
                {
                    double ei = -ShaftLimits(s, grade, size).Es;   // EI = -es
                    return (ei + it, ei);
                }
                case "js": return (it / 2.0, -it / 2.0);
            }
            double delta = size <= 3 || grade < 4 ? 0 : It(grade, r) - It(Math.Max(4, grade - 1), r);
            if (grade == 4) delta = 0;
            double es;
            switch (s)
            {
                case "k": es = grade <= 8 ? -LowerDeviation("k", 7, size) + delta : 0; break;
                case "m": es = grade <= 8 ? -LowerDeviation("m", grade, size) + delta : -LowerDeviation("m", grade, size); break;
                case "n": es = grade <= 8 ? -LowerDeviation("n", grade, size) + delta : 0; break;
                case "p": case "r": case "s":
                    es = grade <= 7 ? -LowerDeviation(s, grade, size) + delta : -LowerDeviation(s, grade, size); break;
                default: throw new CalcException("Hole letter '" + letter + "' is not supported (D, E, F, G, H, JS, K, M, N, P, R, S).");
            }
            if (s == "k" && size <= 3) es = 0;
            return (es, es - it);
        }

        private static (string Letter, int Grade) ParseTol(string code, bool hole)
        {
            Match m = Regex.Match(code ?? "", @"^\s*([A-Za-z]{1,2})\s*(\d{1,2})\s*$");
            if (!m.Success) throw new CalcException("Tolerance '" + code + "' must look like " + (hole ? "H7" : "g6") + ".");
            string letter = m.Groups[1].Value;
            if (hole && letter != letter.ToUpperInvariant()) throw new CalcException("Hole tolerances use capital letters (H7), shafts small letters (g6).");
            if (!hole && letter != letter.ToLowerInvariant()) throw new CalcException("Shaft tolerances use small letters (g6), holes capital letters (H7).");
            return (letter, int.Parse(m.Groups[2].Value));
        }

        private static JsonObject Iso286Fit(Ctx c)
        {
            double size = c.Num("nominal_mm", null, 0.0001, 500);
            string holeCode = c.Has("hole") ? c.Str("hole") : null, shaftCode = c.Has("shaft") ? c.Str("shaft") : null;
            if (holeCode == null && shaftCode == null)
                throw new CalcException("Give 'hole' (for example H7), 'shaft' (for example g6) or both.");
            var res = new JsonObject { ["nominal_mm"] = size };
            double? hMax = null, hMin = null, sMax = null, sMin = null;
            if (holeCode != null)
            {
                var (l, g) = ParseTol(holeCode, hole: true);
                var (es, ei) = HoleLimits(l, g, size);
                hMax = size + es / 1000; hMin = size + ei / 1000;
                res["hole"] = new JsonObject
                {
                    ["tolerance"] = holeCode.Trim(), ["upper_deviation_um"] = R(es), ["lower_deviation_um"] = R(ei),
                    ["max_mm"] = R6(hMax.Value), ["min_mm"] = R6(hMin.Value), ["tolerance_um"] = R(es - ei)
                };
            }
            if (shaftCode != null)
            {
                var (l, g) = ParseTol(shaftCode, hole: false);
                var (es, ei) = ShaftLimits(l, g, size);
                sMax = size + es / 1000; sMin = size + ei / 1000;
                res["shaft"] = new JsonObject
                {
                    ["tolerance"] = shaftCode.Trim(), ["upper_deviation_um"] = R(es), ["lower_deviation_um"] = R(ei),
                    ["max_mm"] = R6(sMax.Value), ["min_mm"] = R6(sMin.Value), ["tolerance_um"] = R(es - ei)
                };
            }
            if (hMax.HasValue && sMax.HasValue)
            {
                double maxClear = (hMax.Value - sMin.Value) * 1000, minClear = (hMin.Value - sMax.Value) * 1000;
                string type = minClear >= 0 ? "clearance" : maxClear <= 0 ? "interference" : "transition";
                res["fit"] = new JsonObject
                {
                    ["type"] = type,
                    ["max_clearance_um"] = R(maxClear), ["min_clearance_um"] = R(minClear),
                    ["max_interference_um"] = R(Math.Max(0, -minClear)), ["min_interference_um"] = type == "interference" ? R(-maxClear) : 0
                };
            }
            c.Formulas.Add("ISO 286-1 tables up to 500 mm; holes from shafts: EI = -es (A..H), ES = -ei + delta (K..N up to IT8, P..S up to IT7), delta = IT(n) - IT(n-1)");
            c.Formulas.Add("clearance = hole - shaft; negative clearance is interference");
            return res;
        }

        private static double R6(double v) => Math.Round(v, 6);
    }
}

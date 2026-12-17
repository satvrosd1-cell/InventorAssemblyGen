// Planning and seal numbers of add_o_ring (catalog: BridgeToolCatalog.General.cs; Inventor calls: SealBackend.cs
// for the groove, BeltBackend.cs revolve_part for the ring). Content Center on this kind of install has no ISO 3601
// family, so the O-ring is its own torus part. Groove sizes follow the usual ISO 3601-2 proportions (rounded):
// radial static depth 0.78 d2 and width 1.4 d2, dynamic 0.85 d2 and 1.35 d2, axial (face) depth 0.75 d2 and width 1.5 d2.
#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using InventorAssemblyGen.Core.Mcp.Bridge;

namespace InventorAssemblyGen.AddIn.Bridge
{
    internal static partial class CreateTools
    {
        private static readonly double[] Iso3601Sections = { 1.02, 1.3, 1.6, 1.78, 2.0, 2.4, 2.62, 3.0, 3.53, 4.0, 5.0, 5.33, 5.7, 6.0, 6.99, 8.0 };

        private static PlannedOp PlanAddORing(PlanState s, JsonObject a)
        {
            string name = Name(a, "name", required: true)!;
            string kind = (Args.Str(a, "kind") ?? "piston").ToLowerInvariant();
            if (kind is not ("piston" or "rod" or "face"))
                throw new ToolException("'kind' must be 'piston' (groove in the inner part, seals in a bore), 'rod' (groove in the bore, seals on a rod) or 'face' (axial groove).");
            string duty = (Args.Str(a, "duty") ?? "static").ToLowerInvariant();
            if (duty is not ("static" or "dynamic"))
                throw new ToolException("'duty' must be 'static' or 'dynamic'.");
            if (kind == "face" && duty == "dynamic")
                throw new ToolException("Face (axial) O-rings are for static seals only.");
            double d2 = Number(a, "cross_section_mm", required: true);
            if (d2 < 0.5 || d2 > 15) throw new ToolException("'cross_section_mm' must be 0.5..15.");
            double sealD = Number(a, "sealed_d_mm", required: true);
            if (sealD < 2 * d2 || sealD > 2000) throw new ToolException("'sealed_d_mm' must be from twice the cross section to 2000.");
            var warnings = new JsonArray();
            if (!Iso3601Sections.Any(c => Math.Abs(c - d2) < 0.005))
                warnings.Add("Not a common ISO 3601 cross section (" + string.Join(", ", Iso3601Sections.Select(c => F(c))) + " mm).");

            double depth, width, d1, grooveD;
            string surface;
            if (kind == "face")
            {
                depth = 0.75 * d2;
                width = 1.5 * d2;
                grooveD = sealD;                       // groove outer diameter (internal pressure: the ring rests on the outer wall)
                d1 = a["inner_d_mm"] is null ? Math.Round((grooveD - 2 * d2) * 0.99, 2) : Number(a, "inner_d_mm", required: true);
                surface = $"groove {F(R4(grooveD - 2 * width))}..{F(R4(grooveD))} mm, {F(R4(depth))} mm deep";
            }
            else
            {
                depth = (duty == "static" ? 0.78 : 0.85) * d2;
                width = (duty == "static" ? 1.4 : 1.35) * d2;
                if (kind == "piston")
                {
                    grooveD = sealD - 2 * depth;     // groove bottom diameter on the piston
                    d1 = a["inner_d_mm"] is null ? Math.Round(grooveD / 1.03, 2) : Number(a, "inner_d_mm", required: true);
                }
                else
                {
                    grooveD = sealD + 2 * depth;     // groove bottom diameter in the bore
                    d1 = a["inner_d_mm"] is null ? Math.Round(sealD / 1.01, 2) : Number(a, "inner_d_mm", required: true);
                }
                surface = $"groove {(kind == "piston" ? "bottom" : "outer")} d {F(R4(grooveD))} mm, {F(R4(width))} mm wide";
            }
            if (d1 <= 0) throw new ToolException("The O-ring inner diameter comes out at zero or below; check the diameters.");

            // Installed ring: where it sits and how much it is stretched or squeezed.
            double ringId, stretch;
            if (kind == "piston")
            {
                ringId = grooveD;
                stretch = (grooveD - d1) / d1;
                if (stretch < 0) warnings.Add("The ring is larger than the groove bottom and will be loose; pick a smaller inner_d_mm.");
                if (stretch > 0.06) warnings.Add($"Installed stretch {F(R4(stretch * 100))} % is above 6 %; pick a larger inner_d_mm.");
            }
            else if (kind == "rod")
            {
                ringId = Math.Max(d1, sealD);
                stretch = (sealD - d1) / d1;
                if (d1 + 2 * d2 < grooveD) warnings.Add("The ring outer diameter is smaller than the groove: it will not seat against the groove bottom.");
                if (stretch > 0.03) warnings.Add($"Stretch on the rod {F(R4(stretch * 100))} % is above 3 %.");
            }
            else
            {
                ringId = d1;
                stretch = 0;
            }
            double squeeze = (d2 - depth) / d2;
            double fill = Math.PI * d2 * d2 / 4 / (width * depth);
            if (fill > 0.85) warnings.Add($"Groove fill {F(R4(fill * 100))} % is above 85 %; the ring may extrude.");
            var calc = new JsonObject
            {
                ["designation"] = $"O-ring {F(d1)} x {F(d2)} (ISO 3601 sizes: check the nearest stock size)",
                ["inner_d_mm"] = d1, ["cross_section_mm"] = d2,
                ["groove_depth_mm"] = R4(depth), ["groove_width_mm"] = R4(width), ["groove"] = surface,
                ["squeeze_pct"] = R4(squeeze * 100), ["groove_fill_pct"] = R4(fill * 100), ["stretch_pct"] = R4(stretch * 100),
                ["formulas"] = new JsonArray("squeeze = (d2 - groove depth) / d2; fill = (pi d2^2 / 4) / (width x depth); stretch = (installed id - d1) / d1"),
                ["note"] = "The ring is modelled uncompressed, so it overlaps the mating part by the squeeze; an interference check shows that overlap.",
                ["warnings"] = warnings
            };

            // Groove cut and ring placement.
            string? asmPath = Args.Str(a, "assembly") is string ap ? CreatePolicy.Writable(ap, "assembly", AsmExt) : null;
            string? occ = Args.Str(a, "occurrence");
            if (occ is not null && asmPath is null)
                throw new ToolException("'occurrence' needs 'assembly'.");
            if (occ is not null && !Known(s, asmPath!, "assembly").Names("occurrence").Contains(occ))
                throw new ToolException($"'{Path.GetFileName(asmPath)}' has no occurrence named '{occ}'.");
            double pos = a["position_cm"] is null ? 0 : Number(a, "position_cm", required: true);
            double[] axisPoint = a["axis_point_cm"] is null ? new double[3] : Numbers(a["axis_point_cm"], 3, "axis_point_cm");
            double[] axisDir = a["axis_dir"] is null ? new double[] { 0, 0, 1 } : Numbers(a["axis_dir"], 3, "axis_dir");
            double along = kind == "face" ? depth : width;
            double rIn, rOut;
            if (kind == "piston") { rIn = grooveD / 2; rOut = sealD / 2 + 0.5; }
            else if (kind == "rod") { rIn = sealD / 2 - 0.5; rOut = grooveD / 2; }
            else { rIn = grooveD / 2 - width; rOut = grooveD / 2; }
            var cut = new JsonObject
            {
                ["_doc"] = asmPath, ["occurrence"] = occ, ["axis_point"] = Arr(axisPoint), ["axis_dir"] = Arr(axisDir),
                ["start_cm"] = pos, ["length_cm"] = along / 10, ["r_in_cm"] = rIn / 10, ["r_out_cm"] = rOut / 10,
                ["feature_name"] = $"O-ring groove {name}"
            };

            // Ring section centre: radial grooves on the groove bottom, face grooves against the outer wall and the groove floor.
            double rc, zc;
            if (kind == "piston") { rc = ringId / 2 + d2 / 2; zc = width / 2; }
            else if (kind == "rod") { rc = grooveD / 2 - d2 / 2; zc = width / 2; }
            else { rc = grooveD / 2 - d2 / 2; zc = depth - d2 / 2; }
            var exec = new JsonObject
            {
                ["points_cm"] = new JsonArray(), ["circle"] = new JsonArray(rc / 10, 0.0, d2 / 20),
                ["sketch_name"] = "O-ring section", ["feature_name"] = "O-ring",
                ["material"] = Args.Str(a, "material"), ["description"] = $"O-ring {F(d1)} x {F(d2)}"
            };
            (string file, string? ringAsm, double[]? frame) = NewPartTarget(s, a, name, "Seals", partAxis: 2);
            exec["file"] = file;
            bool overwrite = Args.Bool(a, "overwrite", false);
            double zPlace = pos + zc / 10;
            return new PlannedOp
            {
                Summary = $"O-ring '{name}' {F(d1)} x {F(d2)} ({kind}, {duty}) as {file}" + (occ is null ? "" : $"; groove cut in '{occ}'"),
                Preview = new JsonObject { ["file"] = file, ["calc"] = calc.DeepClone() },
                Apply = rt =>
                {
                    object? doc = ringAsm is null ? null : rt.Doc(ringAsm);
                    Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                    JsonObject result = new JsonObject();
                    rt.WriteFile(file, overwrite, () => result = rt.B.Model("revolve_part", doc!, (JsonObject)exec.DeepClone(), null));
                    result["file"] = file;
                    result["calc"] = calc.DeepClone();
                    // The part is built before the assembly transaction: features of a new part made inside it come out invalid.
                    if (doc is not null)
                    {
                        rt.EnsureTransaction(doc);
                        if (occ is not null)
                        {
                            result["groove"] = rt.B.Model("groove_cut", doc, (JsonObject)cut.DeepClone(), null);
                            result["saveNext"] = $"Save the part of '{occ}' with save_document, then the assembly.";
                        }
                        result["placed"] = rt.B.Model("add_occurrence", doc, new JsonObject
                        {
                            ["_doc"] = ringAsm, ["definition_file"] = file, ["name"] = name, ["frame"] = Arr(ShiftFrame(frame!, 0, 0, zPlace)), ["grounded"] = true
                        }, null);
                    }
                    return result;
                }
            };
        }
    }
}

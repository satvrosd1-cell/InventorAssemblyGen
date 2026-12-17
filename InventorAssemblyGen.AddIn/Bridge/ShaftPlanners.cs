// Planning of create_shaft (catalog: BridgeToolCatalog.General.cs; Inventor calls: ShaftBackend.cs).
// Stands in for the Design Accelerator shaft generator, which has no public API: a stepped shaft as a
// plain revolved part (axis along part X from 0), with end chamfers and retaining-ring grooves, saved as
// its own file and, when an assembly is given, placed grounded with its start at axis_point_cm.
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
        private static PlannedOp PlanCreateShaft(PlanState s, JsonObject a)
        {
            if (a["sections"] is not JsonArray secs || secs.Count == 0 || secs.Count > 30)
                throw new ToolException("'sections' must be 1 to 30 objects {diameter_mm, length_mm}, from the shaft start.");
            var sections = new List<(double D, double L)>();
            foreach (JsonNode? n in secs)
            {
                if (n is not JsonObject o)
                    throw new ToolException("Each 'sections' entry must be an object {diameter_mm, length_mm}.");
                double d = Number(o, "diameter_mm", required: true), l = Number(o, "length_mm", required: true);
                if (d < 1 || d > 2000 || l < 0.5 || l > 10000)
                    throw new ToolException("Section diameter_mm must be 1..2000 and length_mm 0.5..10000.");
                sections.Add((d, l));
            }
            double total = sections.Sum(t => t.L);
            double chamfer = a["chamfer_mm"] is null ? 1 : Number(a, "chamfer_mm", required: true);
            double endLimit = Math.Min(Math.Min(sections[0].D, sections[^1].D) / 2, Math.Min(sections[0].L, sections[^1].L));
            if (chamfer < 0 || chamfer >= endLimit)
                throw new ToolException($"'chamfer_mm' must be from 0 to less than {F(endLimit)} (end radius and end section length).");

            var grooves = new List<(double At, double W, double D)>();
            if (a["grooves"] is JsonArray gs)
            {
                foreach (JsonNode? n in gs)
                {
                    if (n is not JsonObject o)
                        throw new ToolException("Each 'grooves' entry must be an object {at_mm, width_mm, diameter_mm}.");
                    double at = Number(o, "at_mm", required: true), w = Number(o, "width_mm", required: true), gd = Number(o, "diameter_mm", required: true);
                    if (w <= 0 || at < 0 || at + w > total)
                        throw new ToolException($"Groove at {F(at)} mm, width {F(w)} mm must lie on the shaft (0..{F(total)} mm).");
                    double min = MinDiameter(sections, at, at + w);
                    if (gd <= 0 || gd >= min)
                        throw new ToolException($"Groove at {F(at)} mm: diameter_mm must be below the shaft diameter there ({F(min)} mm).");
                    if (grooves.Any(g => at < g.At + g.W && g.At < at + w))
                        throw new ToolException($"Groove at {F(at)} mm overlaps another groove.");
                    grooves.Add((at, w, gd));
                }
            }
            string? material = Args.Str(a, "material");
            bool overwrite = Args.Bool(a, "overwrite", false);
            string name = Name(a, "name", required: true)!;

            string? asmPath = Args.Str(a, "assembly") is string ap ? CreatePolicy.Writable(ap, "assembly", AsmExt) : null;
            DocPlan? asm = null;
            if (asmPath is not null)
            {
                asm = Known(s, asmPath, "assembly");
                if (asm.Kind != "assembly")
                    throw new ToolException($"'{asmPath}' is a {asm.Kind}, not an assembly.");
                if (asm.Names("occurrence").Contains(name))
                    throw new ToolException($"'{Path.GetFileName(asmPath)}' already has an occurrence named '{name}'.");
            }
            string? fileArg = Args.Str(a, "file");
            if (fileArg is null && asmPath is null)
                throw new ToolException("Give 'file' (the new .ipt) or 'assembly' (the shaft goes to <assembly folder>\\Shafts\\<name>.ipt).");
            string file = CreatePolicy.Writable(fileArg ?? Path.Combine(Path.GetDirectoryName(asmPath!)!, "Shafts", SafeFileName(name) + ".ipt"), "file", PartExt);
            CheckOutput(s, file, overwrite);
            s.FileTargets.Add(file);

            double[]? frame = null;
            if (asm is not null)
            {
                double[] p = a["axis_point_cm"] is null ? new double[3] : Numbers(a["axis_point_cm"], 3, "axis_point_cm");
                double[] dir = a["axis_dir"] is null ? new double[] { 1, 0, 0 } : Numbers(a["axis_dir"], 3, "axis_dir");
                double dn = Math.Sqrt(Dot3(dir, dir));
                if (dn < 1e-9)
                    throw new ToolException("'axis_dir' must be a direction, not [0, 0, 0].");
                dir = dir.Select(v => v / dn).ToArray();
                double[] up = DefaultToward(dir);
                double[] z = Sub3(up, dir.Select(v => v * Dot3(up, dir)).ToArray());
                double zn = Math.Sqrt(Dot3(z, z));
                z = z.Select(v => v / zn).ToArray();
                double[] y = { z[1] * dir[2] - z[2] * dir[1], z[2] * dir[0] - z[0] * dir[2], z[0] * dir[1] - z[1] * dir[0] };
                frame = new double[12];
                for (int i = 0; i < 3; i++)
                {
                    frame[i * 4] = dir[i];
                    frame[i * 4 + 1] = y[i];
                    frame[i * 4 + 2] = z[i];
                    frame[i * 4 + 3] = p[i];
                }
                asm.Names("occurrence").Add(name);
                asm.Modified = true;
            }

            var exec = new JsonObject
            {
                ["file"] = file,
                ["sections_cm"] = new JsonArray(sections.Select(t => (JsonNode?)new JsonArray(t.D / 10, t.L / 10)).ToArray()),
                ["grooves_cm"] = new JsonArray(grooves.Select(g => (JsonNode?)new JsonArray(g.At / 10, g.W / 10, g.D / 10)).ToArray()),
                ["chamfer_cm"] = chamfer / 10,
                ["material"] = material
            };
            string steps = string.Join(" / ", sections.Select(t => $"D{F(t.D)}x{F(t.L)}"));
            string summary = $"shaft '{name}' {steps} ({F(total)} mm), chamfer {F(chamfer)} mm" +
                             (grooves.Count > 0 ? $", {grooves.Count} groove(s)" : "") + $" as {file}" +
                             (asmPath is null ? "" : $", placed in {Path.GetFileName(asmPath)}");
            var preview = new JsonObject { ["file"] = file, ["shaft"] = exec.DeepClone() };
            if (frame is not null)
                preview["frame"] = Arr(frame);
            return new PlannedOp
            {
                Summary = summary,
                Preview = preview,
                Apply = rt =>
                {
                    object? doc = asmPath is null ? null : rt.Doc(asmPath);
                    Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                    JsonObject result = new JsonObject();
                    rt.WriteFile(file, overwrite, () => result = rt.B.Model("shaft_part", doc!, (JsonObject)exec.DeepClone(), null));
                    result["file"] = file;
                    // The part is built before the assembly transaction: features of a new part made inside it come out invalid.
                    if (doc is not null)
                        rt.EnsureTransaction(doc);
                    if (doc is not null)
                        result["placed"] = rt.B.Model("add_occurrence", doc, new JsonObject
                        {
                            ["_doc"] = asmPath, ["definition_file"] = file, ["name"] = name, ["frame"] = Arr(frame!), ["grounded"] = true
                        }, null);
                    return result;
                }
            };
        }

        /// <summary>Smallest section diameter between two positions along the shaft (mm).</summary>
        private static double MinDiameter(List<(double D, double L)> sections, double from, double to)
        {
            double at = 0, d = double.MaxValue;
            foreach (var (sd, l) in sections)
            {
                if (at < to && at + l > from)
                    d = Math.Min(d, sd);
                at += l;
            }
            return d;
        }
    }
}

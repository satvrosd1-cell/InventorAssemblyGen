// Planning of convert_to_weldment and add_fillet_weld (catalog: BridgeToolCatalog.General.cs; Inventor
// calls: WeldBackend.cs and WeldCommandDriver.cs; weld_report: WeldReport.cs). The Inventor API can read
// weld beads but has no call that creates one, so add_fillet_weld drives Inventor's own Fillet Weld
// command in the weldment's Welds group: a real weld bead, no extra part, nothing grounded.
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
        /// <summary>Entry of the "subtype" name category that marks a weldment assembly.</summary>
        internal const string WeldmentTag = "weldment";

        internal const string DefaultWeldMaterial = "Steel, Mild, Welded";

        private static PlannedOp PlanConvertToWeldment(PlanState s, JsonObject a)
        {
            string asmPath = CreatePolicy.Writable(Args.RequiredStr(a, "assembly"), "assembly", AsmExt);
            DocPlan asm = Known(s, asmPath, "assembly");
            if (asm.Kind != "assembly")
                throw new ToolException($"'{asmPath}' is a {asm.Kind}, not an assembly.");
            string material = Args.Str(a, "weld_material") ?? DefaultWeldMaterial;
            bool already = asm.Names("subtype").Contains(WeldmentTag);
            asm.Names("subtype").Add(WeldmentTag);
            asm.Modified = true;
            var exec = new JsonObject { ["_doc"] = asmPath, ["weld_material"] = material };
            return ModelOp(asmPath, "weldment_convert", exec,
                (already ? "keep weldment" : "convert to weldment") + $", weld bead material '{material}', in {Path.GetFileName(asmPath)}");
        }

        private static PlannedOp PlanAddFilletWeld(PlanState s, JsonObject a)
        {
            string asmPath = CreatePolicy.Writable(Args.RequiredStr(a, "assembly"), "assembly", AsmExt);
            DocPlan asm = Known(s, asmPath, "assembly");
            if (asm.Kind != "assembly")
                throw new ToolException($"'{asmPath}' is a {asm.Kind}, not an assembly.");
            if (!asm.Names("subtype").Contains(WeldmentTag))
                throw new ToolException($"'{Path.GetFileName(asmPath)}' is not a weldment. Call convert_to_weldment first (a batch that converts and welds needs transaction='none').");
            HashSet<string> names = asm.Names("occurrence");
            string member = Args.RequiredStr(a, "occurrence");
            if (!names.Contains(member))
                throw new ToolException($"'{Path.GetFileName(asmPath)}' has no occurrence named '{member}'.");
            double[]? box = a["edge_box_cm"] is null ? null : Numbers(a["edge_box_cm"], 6, "edge_box_cm");
            if (a["leg_mm"] is not null && a["throat_mm"] is not null)
                throw new ToolException("Give either 'leg_mm' or 'throat_mm' (a), not both.");
            double leg = a["throat_mm"] is not null ? Math.Round(Number(a, "throat_mm", required: true) * Math.Sqrt(2), 3)
                : a["leg_mm"] is null ? 5 : Number(a, "leg_mm", required: true);
            if (leg < 1 || leg > 50)
                throw new ToolException("'leg_mm' must be from 1 to 50 (throat_mm from 0.71 to 35).");
            int maxEdges = Args.Int(a, "max_edges", 50, 1, 200);
            string? name = Name(a, "name", required: false);
            double gap = a["gap_mm"] is null ? 0.1 : Number(a, "gap_mm", required: true);
            if (gap < 0 || gap > 3)
                throw new ToolException("'gap_mm' (accepted fit-up gap) must be from 0 to 3.");
            double length = a["intermittent_length_mm"] is null ? 0 : Number(a, "intermittent_length_mm", required: true);
            double? pitchArg = a["intermittent_pitch_mm"] is null ? null : Number(a, "intermittent_pitch_mm", required: true);
            double? spaceArg = a["intermittent_gap_mm"] is null ? null : Number(a, "intermittent_gap_mm", required: true);
            if (pitchArg is not null && spaceArg is not null)
                throw new ToolException("Give either 'intermittent_pitch_mm' (centre to centre) or 'intermittent_gap_mm' (between segments), not both.");
            double pitch = pitchArg ?? (spaceArg is null ? 0 : length + spaceArg.Value);
            if (length > 0 && pitch <= length)
                throw new ToolException("An intermittent weld needs 'intermittent_length_mm' and a pitch larger than it ('intermittent_pitch_mm', or 'intermittent_gap_mm' > 0).");
            if (length <= 0 && (pitchArg is not null || spaceArg is not null))
                throw new ToolException("'intermittent_length_mm' is required for an intermittent weld.");
            bool staggered = Args.Bool(a, "staggered", false);
            if (staggered && length <= 0)
                throw new ToolException("'staggered' applies to intermittent welds only.");
            double start = a["start_offset_mm"] is null ? 0 : Number(a, "start_offset_mm", required: true);
            double end = a["end_offset_mm"] is null ? 0 : Number(a, "end_offset_mm", required: true);
            if (start < 0 || end < 0)
                throw new ToolException("'start_offset_mm' and 'end_offset_mm' must not be negative.");
            string? contour = Args.Str(a, "contour");
            if (contour is not null && !string.Equals(contour, "flat", StringComparison.OrdinalIgnoreCase))
                throw new ToolException("'contour' other than 'flat' is not automated yet: Inventor's contour picker is a pop-up menu the tool cannot drive. Use 'flat' or set it on the weld in Inventor.");
            if (!Args.Bool(a, "faces_only", false))
                asm.Modified = true;

            var exec = new JsonObject
            {
                ["_doc"] = asmPath, ["occurrence"] = member, ["leg_mm"] = leg, ["max_edges"] = maxEdges, ["name"] = name,
                ["gap_mm"] = gap, ["intermittent_length_mm"] = length, ["intermittent_pitch_mm"] = pitch, ["staggered"] = staggered,
                ["start_offset_mm"] = start, ["end_offset_mm"] = end, ["welding_symbol"] = Args.Bool(a, "welding_symbol", false), ["include_ends"] = Args.Bool(a, "include_ends", false), ["faces_only"] = Args.Bool(a, "faces_only", false),
                ["weld_material"] = Args.Str(a, "weld_material")
            };
            if (box is not null)
                exec["box_cm"] = Arr(box);
            string where = box is null ? "every joint where it touches another part" : $"the joint edges in [{string.Join(", ", box)}]";
            return new PlannedOp
            {
                Summary = $"fillet weld{(name is null ? string.Empty : $" '{name}'")}, leg {F(leg)} mm" +
                    (length > 0 ? $", intermittent {F(length)} mm every {F(pitch)} mm{(staggered ? " staggered" : string.Empty)}" : string.Empty) +
                    $", on '{member}' at {where}, in the Welds group of {Path.GetFileName(asmPath)}",
                Preview = new JsonObject { ["weld"] = exec.DeepClone() },
                Apply = rt =>
                {
                    // Inventor's Fillet Weld command commits its own change only when no transaction is open.
                    if (rt.TransactionState == "started")
                        throw new ToolException("add_fillet_weld runs Inventor's own Fillet Weld command, which cannot run inside the batch's global transaction. " +
                            "Call it on its own, or run the batch with transaction='none'.");
                    object doc = rt.Doc(asmPath);
                    return rt.B.Model("weld_fillet_native", doc, (JsonObject)exec.DeepClone(), null);
                }
            };
        }

        private static readonly string[] StaggerKinds = { "none", "iso", "ansi", "mirror" };
        private static readonly string[] IdentificationLines = { "below", "above", "none" };

        private static PlannedOp PlanAddWeldingSymbol(PlanState s, JsonObject a)
        {
            string asmPath = CreatePolicy.Writable(Args.RequiredStr(a, "assembly"), "assembly", AsmExt);
            DocPlan asm = Known(s, asmPath, "assembly");
            if (asm.Kind != "assembly")
                throw new ToolException($"'{asmPath}' is a {asm.Kind}, not an assembly.");
            if (!asm.Names("subtype").Contains(WeldmentTag))
                throw new ToolException($"'{Path.GetFileName(asmPath)}' is not a weldment.");
            List<string> entries = Args.StrList(a, "beads");
            if (entries.Count == 0)
                throw new ToolException("'beads' is required: weld bead names, one entry per symbol ('A', or 'A|B' for a symbol on both sides).");
            if (entries.Count > 100)
                throw new ToolException("At most 100 symbols per call.");
            var symbols = new JsonArray();
            foreach (string e in entries)
            {
                string[] parts = e.Split('|');
                if (parts.Length > 2 || parts.Any(p => p.Trim().Length == 0))
                    throw new ToolException($"Bead entry '{e}' must be 'A' or 'A|B' (A = arrow side, B = other side).");
                symbols.Add(new JsonArray(parts.Select(p => (JsonNode?)JsonValue.Create(p.Trim())).ToArray()));
            }
            string stagger = (Args.Str(a, "stagger") ?? "none").ToLowerInvariant();
            if (Array.IndexOf(StaggerKinds, stagger) < 0)
                throw new ToolException("'stagger' must be one of: " + string.Join(", ", StaggerKinds) + ".");
            string line = (Args.Str(a, "identification_line") ?? "below").ToLowerInvariant();
            if (Array.IndexOf(IdentificationLines, line) < 0)
                throw new ToolException("'identification_line' must be one of: " + string.Join(", ", IdentificationLines) + ".");
            string? size = Args.Str(a, "size");
            if (size is null && a["throat_mm"] is not null)
                size = F(Number(a, "throat_mm", required: true));
            if (size is null)
                throw new ToolException("'size' is required (e.g. '3' with prefix 'a' for ISO a3).");
            asm.Modified = true;
            var exec = new JsonObject
            {
                ["_doc"] = asmPath, ["symbols"] = symbols,
                ["prefix"] = Args.Str(a, "prefix") ?? "a", ["size"] = size,
                ["number"] = Args.Str(a, "number") ?? string.Empty, ["length"] = Args.Str(a, "length") ?? string.Empty,
                ["spacing"] = Args.Str(a, "spacing") ?? string.Empty,
                ["stagger"] = stagger, ["identification_line"] = line, ["tail_note"] = Args.Str(a, "tail_note") ?? string.Empty,
                ["all_around"] = Args.Bool(a, "all_around", false), ["field_weld"] = Args.Bool(a, "field_weld", false)
            };
            string text = $"{exec["prefix"]}{size}" + (((string?)exec["length"])!.Length > 0 ? $" {exec["number"]}x{exec["length"]}" : string.Empty) +
                (((string?)exec["spacing"])!.Length > 0 ? $" ({exec["spacing"]})" : string.Empty);
            return new PlannedOp
            {
                Summary = $"{symbols.Count} model welding symbol(s) '{text}'{(stagger == "none" ? string.Empty : $" {stagger} stagger")}" +
                    (((string?)exec["tail_note"])!.Length > 0 ? $", tail '{exec["tail_note"]}'" : string.Empty) + $", on existing weld beads of {Path.GetFileName(asmPath)}",
                Preview = new JsonObject { ["welding_symbol"] = exec.DeepClone() },
                Apply = rt =>
                {
                    object doc = rt.Doc(asmPath);
                    return rt.B.Model("weld_symbol_add", doc, (JsonObject)exec.DeepClone(), null);
                }
            };
        }
    }
}

// Planning of insert_fastener and add_bolted_connection (catalog: BridgeToolCatalog.General.cs; Inventor
// calls: FastenerBackend.cs). Both place Content Center members (ISO families by default) and constrain
// them into a hole with insert constraints; the fastener's own mating edge is found automatically.
#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using InventorAssemblyGen.Core.Mcp.Bridge;

namespace InventorAssemblyGen.AddIn.Bridge
{
    internal static partial class CreateTools
    {
        /// <summary>A Content Center family a fastener kind maps to, and which of its edges seats it.</summary>
        internal sealed record FastenerPreset(string[] Category, string Family, bool NeedsLength, string Role, string Prefix, (string Column, string Value)[] Extra);

        internal static readonly IReadOnlyDictionary<string, FastenerPreset> FastenerPresets = new Dictionary<string, FastenerPreset>(StringComparer.OrdinalIgnoreCase)
        {
            ["hex_bolt"] = new(new[] { "Fasteners", "Bolts", "Hex Head" }, "ISO 4017", true, "head", "M", Array.Empty<(string, string)>()),
            ["socket_screw"] = new(new[] { "Fasteners", "Bolts", "Socket Head" }, "ISO 4762", true, "head", "M", Array.Empty<(string, string)>()),
            ["nut"] = new(new[] { "Fasteners", "Nuts", "Hex" }, "ISO 4032", false, "bore", "M", Array.Empty<(string, string)>()),
            ["washer"] = new(new[] { "Fasteners", "Washers", "Plain" }, "ISO 7089", false, "bore", "", Array.Empty<(string, string)>()),
            ["dowel_pin"] = new(new[] { "Fasteners", "Pins", "Cylindrical" }, "ISO 2338", true, "end", "", new[] { ("Tolerance class to NND", "m6") }),
            ["clevis_pin"] = new(new[] { "Fasteners", "Pins", "Clevis Pins", "Clevis Pins With Head" }, "ISO 2341 A", true, "head", "", Array.Empty<(string, string)>()),
            ["grooved_pin"] = new(new[] { "Fasteners", "Pins", "Grooved", "Grooved Pins Without Head" }, "ISO 8742", true, "end", "", Array.Empty<(string, string)>()),
            ["bearing"] = new(new[] { "Shaft Parts", "Bearings", "Ball Bearings", "Deep Groove Ball Bearings" }, "ISO 15", false, "bore", "", Array.Empty<(string, string)>()),
        };

        /// <summary>ISO coarse pitch, ISO 4032 nut height and ISO 7089 washer thickness (mm) by thread size.</summary>
        private static readonly Dictionary<double, (double Pitch, double Nut, double Washer)> MetricThreads = new()
        {
            [3] = (0.5, 2.4, 0.5), [4] = (0.7, 3.2, 0.8), [5] = (0.8, 4.7, 1.0), [6] = (1.0, 5.2, 1.6),
            [8] = (1.25, 6.8, 1.6), [10] = (1.5, 8.4, 2.0), [12] = (1.75, 10.8, 2.5), [14] = (2.0, 12.8, 2.5),
            [16] = (2.0, 14.8, 3.0), [20] = (2.5, 18.0, 3.0), [24] = (3.0, 21.5, 4.0), [30] = (3.5, 25.6, 4.0),
        };

        /// <summary>Preferred bolt lengths (mm, ISO 4017 / ISO 4762 range).</summary>
        private static readonly double[] BoltLengths =
            { 6, 8, 10, 12, 16, 20, 25, 30, 35, 40, 45, 50, 55, 60, 65, 70, 80, 90, 100, 110, 120, 130, 140, 150, 160, 180, 200 };

        /// <summary>A number as Content Center shows it on this computer (it uses the Windows decimal separator).</summary>
        private static string CcNumber(double v) => v.ToString("0.###", CultureInfo.CurrentCulture);

        /// <summary>Which edge seats a part of this Content Center category: under a bolt or rivet head, a pin end, or else its bore.</summary>
        private static string DefaultSeat(string[] category)
        {
            string path = string.Join("/", category);
            // Sheet metal hardware (PEM nuts, studs, standoffs): the body sits on the sheet, the shank in the hole.
            if (path.StartsWith("Sheet Metal", StringComparison.OrdinalIgnoreCase))
                return "head";
            if (path.Contains("Clevis", StringComparison.OrdinalIgnoreCase) || path.Contains("Bolts", StringComparison.OrdinalIgnoreCase) ||
                path.Contains("Rivets", StringComparison.OrdinalIgnoreCase) || path.Contains("Screws", StringComparison.OrdinalIgnoreCase))
                return "head";
            return path.Contains("Pins", StringComparison.OrdinalIgnoreCase) ? "end" : "bore";
        }

        private static PlannedOp PlanInsertFastener(PlanState s, JsonObject a)
        {
            string asmPath = CreatePolicy.Writable(Args.RequiredStr(a, "assembly"), "assembly", AsmExt);
            DocPlan asm = Known(s, asmPath, "assembly");
            if (asm.Kind != "assembly")
                throw new ToolException($"'{asmPath}' is a {asm.Kind}, not an assembly.");
            string kind = Args.Str(a, "kind") ?? "any";
            FastenerPreset? preset;
            if (kind.Equals("any", StringComparison.OrdinalIgnoreCase))
            {
                // Any Content Center fastener or shaft part: category, family and row given explicitly.
                if (a["category_path"] is null || a["family"] is null || a["row"] is not JsonObject)
                    throw new ToolException("Without 'kind' (or with kind 'any'), give 'category_path', 'family' and 'row' for the part (see list_content_center).");
                string[] cat = Args.StrList(a, "category_path").ToArray();
                string seat = (Args.Str(a, "seat") ?? DefaultSeat(cat)).ToLowerInvariant();
                if (seat is not ("head" or "bore" or "end"))
                    throw new ToolException("'seat' must be 'head' (under a head), 'bore' (a nut, washer, bearing, collar or ring bore) or 'end' (a pin end).");
                preset = new FastenerPreset(cat, Args.RequiredStr(a, "family"), false, seat, "", Array.Empty<(string, string)>());
            }
            else if (!FastenerPresets.TryGetValue(kind, out preset))
                throw new ToolException($"'kind' must be one of any, {string.Join(", ", FastenerPresets.Keys)}.");
            else if (a["seat"] is not null)
                preset = preset with { Role = Args.RequiredStr(a, "seat").ToLowerInvariant() };

            string[] category = a["category_path"] is null ? preset.Category : Args.StrList(a, "category_path").ToArray();
            string family = Args.Str(a, "family") ?? preset.Family;
            List<(string Column, string Value)> row;
            string stem;
            if (a["row"] is JsonObject explicitRow)
            {
                row = RowArg(explicitRow).Select(r => (r.Column, LocalDecimals(r.Value))).ToList();
                stem = family + " " + string.Join(" ", row.Select(r => r.Value));
            }
            else if (kind.Equals("bearing", StringComparison.OrdinalIgnoreCase))
            {
                string designation = Args.Str(a, "designation") ?? throw new ToolException("A bearing needs 'designation' (e.g. '6204') or 'row'.");
                row = new List<(string, string)> { ("Designation", designation) };
                stem = $"{family} {designation}";
            }
            else
            {
                double d = Number(a, "diameter_mm", required: true);
                if (d <= 0 || d > 200)
                    throw new ToolException("'diameter_mm' must be greater than 0 and at most 200.");
                row = new List<(string, string)> { ("Nominal Diameter", CcNumber(d)) };
                string size = preset.Prefix + F(d);
                if (preset.NeedsLength)
                {
                    double len = Number(a, "length_mm", required: true);
                    if (len <= 0 || len > 1000)
                        throw new ToolException("'length_mm' must be greater than 0 and at most 1000.");
                    row.Add(("Nominal Length", CcNumber(len)));
                    size += "x" + F(len);
                }
                else if (a["length_mm"] is not null)
                {
                    throw new ToolException($"A {kind} has no 'length_mm'.");
                }
                row.AddRange(preset.Extra);
                stem = $"{family} {size}";
            }

            string name = Name(a, "name", required: true)!;
            HashSet<string> names = asm.Names("occurrence");
            if (names.Contains(name))
                throw new ToolException($"'{Path.GetFileName(asmPath)}' already has an occurrence named '{name}'.");
            string target = Args.RequiredStr(a, "target_occurrence");
            if (!names.Contains(target))
                throw new ToolException($"'{Path.GetFileName(asmPath)}' has no occurrence named '{target}'.");
            double[] box = Numbers(a["target_edge_box_cm"], 6, "target_edge_box_cm");
            bool flip = Args.Bool(a, "flip", false);
            double offsetMm = a["offset_mm"] is null ? 0 : Number(a, "offset_mm", required: true);

            (string file, bool reuse, string member) = FastenerFile(s, a, asmPath, category, family, row, stem);
            names.Add(name);
            asm.Modified = true;

            JsonObject create = MemberArgs(asmPath, category, family, row, file);
            var insert = new JsonObject
            {
                ["occurrence"] = name, ["role"] = preset.Role, ["target_occurrence"] = target,
                ["box_cm"] = Arr(box), ["axes_opposed"] = SeatOpposed(preset.Role) != flip, ["offset_cm"] = offsetMm / 10
            };
            return new PlannedOp
            {
                Summary = $"insert {family} [{member}] as '{name}' into the hole edge of '{target}'" + (reuse ? $" (reusing {Path.GetFileName(file)})" : $" (new part {file})") + $" in {Path.GetFileName(asmPath)}",
                Preview = new JsonObject { ["member"] = member, ["file"] = file, ["reuseFile"] = reuse, ["insert"] = insert.DeepClone() },
                Apply = rt =>
                {
                    object doc = rt.Doc(asmPath);
                    rt.EnsureTransaction(doc);
                    JsonObject result = PlaceFastener(rt, doc, asmPath, create, file, reuse, name, insert);
                    result["member"] = member;
                    return result;
                }
            };
        }

        private static PlannedOp PlanBoltedConnection(PlanState s, JsonObject a)
        {
            string asmPath = CreatePolicy.Writable(Args.RequiredStr(a, "assembly"), "assembly", AsmExt);
            DocPlan asm = Known(s, asmPath, "assembly");
            if (asm.Kind != "assembly")
                throw new ToolException($"'{asmPath}' is a {asm.Kind}, not an assembly.");
            double d = Number(a, "diameter_mm", required: true);
            if (!MetricThreads.TryGetValue(d, out var thread))
                throw new ToolException($"'diameter_mm' must be a metric coarse thread size: {string.Join(", ", MetricThreads.Keys)}.");
            string boltKind = (Args.Str(a, "bolt") ?? "hex").ToLowerInvariant() switch
            {
                "hex" => "hex_bolt",
                "socket" => "socket_screw",
                _ => throw new ToolException("'bolt' must be 'hex' or 'socket'.")
            };
            bool washers = Args.Bool(a, "washers", true);
            bool nut = Args.Bool(a, "nut", true);
            double? lengthMm = a["length_mm"] is null ? null : Number(a, "length_mm", required: true);

            string prefix = Name(a, "name", required: true)!;
            HashSet<string> names = asm.Names("occurrence");
            string top = Args.RequiredStr(a, "top_occurrence"), bottom = Args.RequiredStr(a, "bottom_occurrence");
            foreach (string occ in new[] { top, bottom })
                if (!names.Contains(occ))
                    throw new ToolException($"'{Path.GetFileName(asmPath)}' has no occurrence named '{occ}'.");
            double[] topBox = Numbers(a["top_edge_box_cm"], 6, "top_edge_box_cm");
            double[] bottomBox = Numbers(a["bottom_edge_box_cm"], 6, "bottom_edge_box_cm");

            var parts = new List<(string Name, string Kind)> { (prefix + "_bolt", boltKind) };
            if (washers)
                parts.Add((prefix + "_washer_top", "washer"));
            if (washers && nut)
                parts.Add((prefix + "_washer_bottom", "washer"));
            if (nut)
                parts.Add((prefix + "_nut", "nut"));
            foreach (var p in parts)
                if (names.Contains(p.Name))
                    throw new ToolException($"'{Path.GetFileName(asmPath)}' already has an occurrence named '{p.Name}'.");

            // Washer and nut rows are fixed by the size, so check them now; the bolt row depends on the grip.
            var fixedFiles = new Dictionary<string, (string File, bool Reuse, string Member, JsonObject Create)>();
            foreach (string k in parts.Select(p => p.Kind).Where(k => k != boltKind).Distinct())
            {
                FastenerPreset fp = FastenerPresets[k];
                var row = new List<(string, string)> { ("Nominal Diameter", CcNumber(d)) };
                (string file, bool reuse, string member) = FastenerFile(s, new JsonObject(), asmPath, fp.Category, fp.Family, row, $"{fp.Family} {fp.Prefix}{F(d)}");
                fixedFiles[k] = (file, reuse, member, MemberArgs(asmPath, fp.Category, fp.Family, row, file));
            }
            FastenerPreset bp = FastenerPresets[boltKind];
            if (lengthMm is not null)
                s.Backend.ResolveContentCenterRow(bp.Category, bp.Family, new List<(string, string)> { ("Nominal Diameter", CcNumber(d)), ("Nominal Length", CcNumber(lengthMm.Value)) });
            string folder = Path.Combine(Path.GetDirectoryName(asmPath)!, "Fasteners");
            CreatePolicy.Writable(Path.Combine(folder, "check.ipt"), "assembly folder", PartExt);
            foreach (var p in parts)
                names.Add(p.Name);
            asm.Modified = true;

            return new PlannedOp
            {
                Summary = $"bolted connection '{prefix}': {bp.Family} M{F(d)}" + (lengthMm is null ? " (length from the grip)" : $"x{F(lengthMm.Value)}")
                    + (washers ? " + ISO 7089 washers" : string.Empty) + (nut ? " + ISO 4032 nut" : string.Empty)
                    + $" through '{top}' to '{bottom}' in {Path.GetFileName(asmPath)}",
                Preview = new JsonObject { ["parts"] = new JsonArray(parts.Select(p => (JsonNode?)JsonValue.Create(p.Name + " (" + p.Kind + ")")).ToArray()) },
                Apply = rt =>
                {
                    object doc = rt.Doc(asmPath);
                    rt.EnsureTransaction(doc);
                    JsonObject topEdge = rt.B.Model("circular_edge_info", doc, new JsonObject { ["occurrence"] = top, ["box_cm"] = Arr(topBox) }, null);
                    JsonObject bottomEdge = rt.B.Model("circular_edge_info", doc, new JsonObject { ["occurrence"] = bottom, ["box_cm"] = Arr(bottomBox) }, null);
                    double[] ct = Vec(topEdge["center_cm"]), cb = Vec(bottomEdge["center_cm"]), n = Vec(topEdge["normal"]);
                    double gripMm = Math.Abs((ct[0] - cb[0]) * n[0] + (ct[1] - cb[1]) * n[1] + (ct[2] - cb[2]) * n[2]) * 10;
                    double washerMm = washers ? thread.Washer : 0;
                    double needMm = gripMm + washerMm * (nut ? 2 : 1) + (nut ? thread.Nut + 2 * thread.Pitch : 0);

                    // Shortest standard length that covers the stack and that the library has.
                    double chosen = 0;
                    string boltMember = string.Empty;
                    foreach (double len in lengthMm is null ? BoltLengths.Where(l => l >= needMm) : new[] { lengthMm.Value })
                    {
                        try
                        {
                            boltMember = rt.B.ResolveContentCenterRow(bp.Category, bp.Family, new List<(string, string)> { ("Nominal Diameter", CcNumber(d)), ("Nominal Length", CcNumber(len)) });
                            chosen = len;
                            break;
                        }
                        catch (ToolException) when (lengthMm is null) { }
                    }
                    if (chosen == 0)
                        throw new ToolException($"{bp.Family} has no M{F(d)} bolt of at least {F(Math.Ceiling(needMm))} mm.");

                    var boltRow = new List<(string, string)> { ("Nominal Diameter", CcNumber(d)), ("Nominal Length", CcNumber(chosen)) };
                    string boltFile = Path.Combine(folder, SafeFileName($"{bp.Family} M{F(d)}x{F(chosen)}") + ".ipt");
                    bool boltReuse = File.Exists(boltFile);
                    var placed = new JsonArray();
                    foreach (var p in parts)
                    {
                        bool isBolt = p.Kind == boltKind;
                        bool onTop = isBolt || p.Name.EndsWith("_washer_top", StringComparison.Ordinal);
                        double offsetCm = isBolt ? washerMm / 10 : (p.Kind == "nut" ? washerMm / 10 : 0);
                        var insert = new JsonObject
                        {
                            ["occurrence"] = p.Name, ["role"] = FastenerPresets[p.Kind].Role,
                            ["target_occurrence"] = onTop ? top : bottom, ["box_cm"] = Arr(onTop ? topBox : bottomBox),
                            ["axes_opposed"] = SeatOpposed(FastenerPresets[p.Kind].Role), ["offset_cm"] = offsetCm
                        };
                        JsonObject r = isBolt
                            ? PlaceFastener(rt, doc, asmPath, MemberArgs(asmPath, bp.Category, bp.Family, boltRow, boltFile), boltFile, boltReuse, p.Name, insert)
                            : PlaceFastener(rt, doc, asmPath, fixedFiles[p.Kind].Create, fixedFiles[p.Kind].File, fixedFiles[p.Kind].Reuse || File.Exists(fixedFiles[p.Kind].File), p.Name, insert);
                        r["name"] = p.Name;
                        placed.Add(r);
                    }
                    return new JsonObject
                    {
                        ["bolt"] = boltMember, ["length_mm"] = chosen, ["grip_mm"] = Math.Round(gripMm, 2), ["parts"] = placed
                    };
                }
            };
        }

        private static JsonObject PlaceFastener(BatchRuntime rt, object doc, string asmPath, JsonObject create, string file, bool reuse, string name, JsonObject insert)
        {
            JsonObject result = new JsonObject();
            if (!reuse && !File.Exists(file))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                rt.WriteFile(file, false, () => result["created"] = rt.B.Model("content_center_member", doc, create, null));
            }
            var place = new JsonObject
            {
                ["_doc"] = asmPath, ["definition_file"] = file, ["name"] = name,
                ["frame"] = new JsonArray(1.0, 0.0, 0.0, 0.0, 0.0, 1.0, 0.0, 0.0, 0.0, 0.0, 1.0, 0.0), ["grounded"] = false
            };
            result["placed"] = rt.B.Model("add_occurrence", doc, place, null);
            result["constraint"] = rt.B.Model("fastener_insert", doc, insert, null);
            result["file"] = file;
            return result;
        }

        /// <summary>The part file for a member: 'file', or '&lt;assembly folder&gt;\Fasteners\&lt;stem&gt;.ipt', reused when it exists.</summary>
        private static (string File, bool Reuse, string Member) FastenerFile(PlanState s, JsonObject a, string asmPath, string[] category, string family,
            List<(string Column, string Value)> row, string stem)
        {
            string file = CreatePolicy.Writable(Args.Str(a, "file") ?? Path.Combine(Path.GetDirectoryName(asmPath)!, "Fasteners", SafeFileName(stem) + ".ipt"), "file", PartExt);
            bool reuse = File.Exists(file) || s.FileTargets.Contains(file);
            // The library lookup is read-only: the category, family and exactly one row must exist now.
            string member = s.Backend.ResolveContentCenterRow(category, family, row);
            if (!reuse)
            {
                CheckOutput(s, file, false);
                s.FileTargets.Add(file);
            }
            return (file, reuse, member);
        }

        private static JsonObject MemberArgs(string asmPath, string[] category, string family, List<(string Column, string Value)> row, string file)
        {
            var rowJson = new JsonObject();
            foreach (var (column, value) in row)
                rowJson[column] = value;
            return new JsonObject
            {
                ["_doc"] = asmPath, ["category_path"] = new JsonArray(category.Select(c => (JsonNode?)JsonValue.Create(c)).ToArray()),
                ["family"] = family, ["row"] = rowJson, ["file"] = file
            };
        }

        private static List<(string Column, string Value)> RowArg(JsonObject rowArg)
        {
            if (rowArg.Count is 0 or > 10)
                throw new ToolException("'row' needs 1-10 {column: value} pairs.");
            var row = new List<(string, string)>();
            foreach (KeyValuePair<string, JsonNode?> p in rowArg)
            {
                if (p.Value is not JsonValue v || p.Value.GetValueKind() is not (JsonValueKind.String or JsonValueKind.Number))
                    throw new ToolException($"row['{p.Key}'] must be text or a number.");
                row.Add((p.Key, p.Value.GetValueKind() == JsonValueKind.String ? v.GetValue<string>() : p.Value.ToJsonString()));
            }
            return row;
        }

        /// <summary>
        /// Insert direction that puts the fastener's body into the hole: the face under a head or a bore faces the part
        /// (axes opposed), while a pin's end face points out of the hole (axes aligned). Checked in Inventor 2027.
        /// </summary>
        private static bool SeatOpposed(string role) => role != "end";

        private static double[] Vec(JsonNode? node) => ((JsonArray)node!).Select(n => (double)n!).ToArray();

        private static string SafeFileName(string stem)
        {
            char[] bad = Path.GetInvalidFileNameChars();
            return new string(stem.Select(c => bad.Contains(c) ? '_' : c).ToArray()).Trim();
        }
    }
}

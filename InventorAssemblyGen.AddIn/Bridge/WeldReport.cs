// weld_report: the fillet welds that add_fillet_weld made in an assembly (weld parts tagged with
// InventorModelBackend.WeldAttributeSet), with leg, throat, length, volume and deposit mass, plus the
// weld beads and cosmetic welds Inventor itself holds when the assembly is a weldment. Read-only.
#nullable enable
using System;
using System.Text.Json.Nodes;
using InventorAssemblyGen.Core.Mcp.Bridge;
using Inv = Inventor;
using static InventorAssemblyGen.AddIn.Bridge.InvHelp;

namespace InventorAssemblyGen.AddIn.Bridge
{
    internal static partial class ReadTools2
    {
        private static JsonNode WeldReport(Inv.Application app, JsonObject a)
        {
            Inv.AssemblyDocument asm = RequireAssembly(ResolveDocument(app, Args.Str(a, "document")));
            var welds = new JsonArray();
            double length = 0, volume = 0, mass = 0;
            foreach (Inv.ComponentOccurrence occ in asm.ComponentDefinition.Occurrences.AllLeafOccurrences)
            {
                if (Safe(() => occ.Suppressed, false) || occ.DefinitionDocumentType != Inv.DocumentTypeEnum.kPartDocumentObject)
                    continue;
                var part = (Inv.PartDocument)((Inv.PartComponentDefinition)occ.Definition).Document;
                if (!Safe(() => part.AttributeSets.get_NameIsUsed(InventorModelBackend.WeldAttributeSet), false))
                    continue;
                Inv.AttributeSet tag = part.AttributeSets[InventorModelBackend.WeldAttributeSet];
                double leg = AttrNum(tag, "leg_cm"), len = AttrNum(tag, "length_cm");
                double vol = Safe(() => part.ComponentDefinition.MassProperties.Volume, 0);
                double kg = Safe(() => part.ComponentDefinition.MassProperties.Mass, 0);
                length += len;
                volume += vol;
                mass += kg;
                welds.Add(new JsonObject
                {
                    ["occurrence"] = Safe(() => occ.Name, (string?)null),
                    ["type"] = Safe(() => (string?)tag["kind"].Value, "fillet"),
                    ["member"] = Safe(() => (string?)tag["member"].Value, null),
                    ["beads"] = Safe(() => (int?)Convert.ToInt32(tag["beads"].Value), null),
                    ["leg_mm"] = Math.Round(leg * 10, 2),
                    ["throat_mm"] = Math.Round(leg * 10 * Math.Sqrt(0.5), 2),
                    ["length_mm"] = Math.Round(len * 10, 1),
                    ["volume_cm3"] = Math.Round(vol, 3),
                    ["mass_kg"] = Math.Round(kg, 4),
                    ["material"] = Safe(() => (string?)part.ActiveMaterial.DisplayName, null),
                    ["file"] = Safe(() => (string?)part.FullFileName, null)
                });
            }

            bool weldment = InventorModelBackend.IsWeldment(asm);
            var native = new JsonArray();
            int cosmetic = 0;
            string? beadMaterial = null;
            if (weldment)
            {
                var cd = (Inv.WeldmentComponentDefinition)asm.ComponentDefinition;
                beadMaterial = Safe(() => (string?)cd.WeldBeadMaterial.DisplayName, null);
                cosmetic = Safe(() => cd.Welds.CosmeticWelds.Count, 0);
                foreach (Inv.WeldBead bead in cd.Welds.WeldBeads)
                {
                    native.Add(new JsonObject
                    {
                        ["name"] = Safe(() => bead.Name, (string?)null),
                        ["length_mm"] = Safe(() => (double?)Math.Round(bead.BeadLength * 10, 1), null)
                    });
                }
            }

            return new JsonObject
            {
                ["assembly"] = Safe(() => asm.FullFileName, (string?)null),
                ["weldment"] = weldment,
                ["weldBeadMaterial"] = beadMaterial,
                ["welds"] = welds,
                ["totals"] = new JsonObject
                {
                    ["welds"] = welds.Count,
                    ["length_mm"] = Math.Round(length * 10, 1),
                    ["volume_cm3"] = Math.Round(volume, 3),
                    ["mass_kg"] = Math.Round(mass, 4)
                },
                ["inventorWeldBeads"] = native,
                ["cosmeticWelds"] = cosmetic,
                ["lastAddFilletWeld"] = FilletWeldJob.LastStatus?.DeepClone(),
                ["note"] = "throat = leg x 0.707 (equal-leg fillet). Mass is the deposited weld metal from the weld part's material."
            };
        }

        private static double AttrNum(Inv.AttributeSet set, string name) =>
            Safe(() => Convert.ToDouble(set[name].Value, System.Globalization.CultureInfo.InvariantCulture), 0.0);
    }
}

// Content Center library tools (implemented by the add-in's Bridge\ContentLibraryTools.cs):
// list the desktop libraries, add a read-write library to projects, and publish a downloaded
// part (McMaster-Carr, TraceParts, a manufacturer's STEP) as a Content Center family.
#nullable disable
using System.Collections.Generic;

namespace InventorAssemblyGen.Core.Mcp.Bridge
{
    public static partial class BridgeToolCatalog
    {
        private static List<BridgeToolDefinition> ContentLibraryDefinitions()
        {
            string allow = CreatePaths.Allowlist;
            return new List<BridgeToolDefinition>
            {
                Read("list_content_libraries",
                    "Content Center libraries: those in the active project (name, id, read-only), every .idcl file in the desktop libraries folder (and whether the active project uses it), " +
                    "and the projects Inventor knows. publish_to_content_center needs a read-write library, by default '" + ContentFamilyXml.StavrosLibraryName + "'.",
                    S.Obj()),

                Write("configure_content_library",
                    "Adds a desktop Content Center library read-write to project files (.ipj), so its families show in Content Center for that project: by default '" + ContentFamilyXml.StavrosLibraryName + "' to the active project. " +
                    "'projects' lists .ipj files; all_known_projects=true does every project in Inventor's project list. Other libraries are kept. The active project can only change with no documents open. " +
                    "Not undoable with Undo." + GateHelp,
                    S.Obj(S.Str("library", "Library name (default '" + ContentFamilyXml.StavrosLibraryName + "'; see list_content_libraries)."),
                          S.StrArray("projects", "Full paths of .ipj files (default: the active project)."),
                          S.Bool("all_known_projects", "Every project in Inventor's project list (default false)."),
                          S.DryRun)),

                Write("publish_to_content_center",
                    "Publishes one downloaded part as a Content Center family with one member, in a read-write library (default '" + ContentFamilyXml.StavrosLibraryName + "'): " +
                    "for a McMaster-Carr, TraceParts or manufacturer part, download its STEP (or native .ipt) and pass it as 'source'. A STEP file is imported to 'template_file' (.ipt) first. " +
                    "The family gets the part number, designation, description, manufacturer and material; place it afterwards with place_content_center_part (category_path, family, row {\"Part Number\": part_number}). " +
                    "category_path is an existing Content Center category whose parameters a single part can fill (default [\"Other Parts\"]; categories with required sizes such as Other Parts / Plates are refused). A thumbnail is rendered from the part. The library is added to the active project first when needed (no documents may be open then). " +
                    "Not undoable with Undo: delete the family in Content Center Editor." + allow + GateHelp,
                    S.Obj(S.Str("source", "Full path of the downloaded .stp/.step or .ipt (allowlisted read folder).", required: true),
                          S.Str("part_number", "Vendor part number, e.g. '91290A115'.", required: true),
                          S.Str("family", "Family name shown in Content Center (default: manufacturer + part number)."),
                          S.Str("designation", "Size text, e.g. 'M3 x 0.5 x 8 mm' (default: the part number)."),
                          S.Str("description", "Description, e.g. 'Alloy steel socket head screw'."),
                          S.Str("manufacturer", "Vendor, e.g. 'McMaster-Carr'."),
                          S.Str("material", "Inventor material name (default 'Generic')."),
                          S.StrArray("category_path", "Existing category names from the top (default [\"Other Parts\"]), e.g. [\"Fasteners\",\"Bolts\",\"Socket Head\"]."),
                          S.Str("library", "Target library (default '" + ContentFamilyXml.StavrosLibraryName + "')."),
                          S.Str("template_file", "Where the template .ipt is written (allowlisted write folder; default Documents\\Inventor AI\\Content Templates\\<family>.ipt)."),
                          S.Bool("overwrite", "Replace an existing template_file (default false)."),
                          S.Bool("inch", "The part is inch-based (default false = metric)."),
                          S.Bool("add_library_to_project", "Add the library read-write to the active project when it is missing (default true)."),
                          S.DryRun)),
            };
        }
    }
}

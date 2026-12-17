// Content Center library tools: list_content_libraries (read), configure_content_library and
// publish_to_content_center (writes, through the WriteGate). publish_to_content_center turns one
// downloaded part (an .ipt, or a STEP file from McMaster-Carr, TraceParts, a manufacturer site)
// into a real single-member Content Center family in a read-write desktop library, by default
// "Stavros Library" (one .idcl shared by every project; the tools add it to a project's library
// list when needed). The family XML is built by Core ContentFamilyXml (unit tested).
// These writes change a library file or a project file, not a document: no Inventor transaction,
// not undoable with Undo; the plan says what to delete to revert.
#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using InventorAssemblyGen.Core.Mcp.Bridge;
using Inv = Inventor;
using static InventorAssemblyGen.AddIn.Bridge.InvHelp;

namespace InventorAssemblyGen.AddIn.Bridge
{
    internal static class ContentLibraryTools
    {
        public static IReadOnlyDictionary<string, Func<Inv.Application, JsonObject, JsonNode>> Handlers { get; } =
            new Dictionary<string, Func<Inv.Application, JsonObject, JsonNode>>(StringComparer.Ordinal)
            {
                ["list_content_libraries"] = ListLibraries,
            };

        public static IReadOnlyDictionary<string, Func<Inv.Application, JsonObject, WritePlan>> Planners { get; } =
            new Dictionary<string, Func<Inv.Application, JsonObject, WritePlan>>(StringComparer.Ordinal)
            {
                ["configure_content_library"] = PlanConfigure,
                ["publish_to_content_center"] = PlanPublish,
            };

        private static readonly string[] SourceExt = { ".ipt", ".stp", ".step" };
        private static readonly Regex GuidAfterKey = new Regex(@"_LibraryId([0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12})", RegexOptions.Compiled);
        private static readonly Regex DisplayNameAfterKey = new Regex(@"_LibraryDisplayName([\x20-\x7E]{1,120}?)[\x00-\x1F]", RegexOptions.Compiled);

        // ================================================================== reads

        internal sealed record DesktopLibrary(string File, string AttachName, string? LibraryId, string? DisplayName);

        /// <summary>Desktop Content Center libraries folder (.idcl files) of this Inventor.</summary>
        internal static string LibrariesFolder(Inv.Application app)
        {
            string? location = null;
            try
            {
                app.ContentCenterOptions.GetAccessOption(out Inv.ContentCenterAccessOptionEnum _, out string loc);
                location = loc;
            }
            catch (COMException)
            {
            }
            if (!string.IsNullOrWhiteSpace(location) && Directory.Exists(location))
                return location!;
            int year = 1996 + Safe(() => app.SoftwareVersion.Major, 31);
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                "Autodesk", $"Inventor {year}", "Content Center", "Libraries");
        }

        /// <summary>Every .idcl in the libraries folder with its id and display name (read from the file's header pages).</summary>
        internal static List<DesktopLibrary> DesktopLibraries(Inv.Application app)
        {
            string folder = LibrariesFolder(app);
            var list = new List<DesktopLibrary>();
            if (!Directory.Exists(folder))
                return list;
            foreach (string file in Directory.GetFiles(folder, "*.idcl").OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
            {
                (string? id, string? name) = ReadLibraryHeader(file);
                list.Add(new DesktopLibrary(file, Path.GetFileNameWithoutExtension(file), id, name));
            }
            return list;
        }

        /// <summary>
        /// An .idcl is a SQLite database; its KnowledgeOption table holds '_LibraryId' and '_LibraryDisplayName'
        /// in the first pages, stored as key text directly followed by the value text.
        /// </summary>
        internal static (string? Id, string? DisplayName) ReadLibraryHeader(string file)
        {
            try
            {
                using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                var buffer = new byte[(int)Math.Min(fs.Length, 65536)];
                int read = fs.Read(buffer, 0, buffer.Length);
                string text = Encoding.Latin1.GetString(buffer, 0, read);
                Match id = GuidAfterKey.Match(text);
                Match name = DisplayNameAfterKey.Match(text);
                return (id.Success ? id.Groups[1].Value.ToLowerInvariant() : null, name.Success ? name.Groups[1].Value : null);
            }
            catch (IOException)
            {
                return (null, null);
            }
            catch (UnauthorizedAccessException)
            {
                return (null, null);
            }
        }

        private static JsonNode ListLibraries(Inv.Application app, JsonObject a)
        {
            Inv.DesignProject project = app.DesignProjectManager.ActiveDesignProject;
            string config = Safe(() => project.ContentCenterConfiguration.ConfigurationXML, string.Empty) ?? string.Empty;
            List<ContentFamilyXml.ConfiguredLibrary> configured = ContentFamilyXml.ParseConfiguration(config);
            var inProject = new JsonArray();
            foreach (ContentFamilyXml.ConfiguredLibrary l in configured)
                inProject.Add(new JsonObject { ["name"] = l.DisplayName, ["id"] = l.InternalName, ["readOnly"] = l.ReadOnly, ["attachName"] = l.AttachName });

            var files = new JsonArray();
            foreach (DesktopLibrary d in DesktopLibraries(app))
            {
                ContentFamilyXml.ConfiguredLibrary? c = configured.FirstOrDefault(x => d.LibraryId is not null && string.Equals(x.InternalName, d.LibraryId, StringComparison.OrdinalIgnoreCase));
                files.Add(new JsonObject
                {
                    ["file"] = d.File,
                    ["name"] = d.DisplayName ?? d.AttachName,
                    ["id"] = d.LibraryId,
                    ["inActiveProject"] = c is not null,
                    ["readOnlyInProject"] = c?.ReadOnly
                });
            }

            var projects = new JsonArray();
            foreach (Inv.DesignProject p in app.DesignProjectManager.DesignProjects)
                projects.Add(Safe(() => p.FullFileName, "?"));

            return new JsonObject
            {
                ["activeProject"] = Safe(() => project.FullFileName, "?"),
                ["librariesInActiveProject"] = inProject,
                ["libraryFiles"] = files,
                ["librariesFolder"] = LibrariesFolder(app),
                ["knownProjects"] = projects,
                ["note"] = "publish_to_content_center needs a library that is read-write in the active project (default '" + ContentFamilyXml.StavrosLibraryName + "'); configure_content_library adds one."
            };
        }

        // ================================================================== configure_content_library

        private static WritePlan PlanConfigure(Inv.Application app, JsonObject a)
        {
            DesktopLibrary lib = FindLibrary(app, Args.Str(a, "library") ?? ContentFamilyXml.StavrosLibraryName);
            List<string> requested = Args.StrList(a, "projects");
            bool allKnown = Args.Bool(a, "all_known_projects", false);
            if (allKnown && requested.Count > 0)
                throw new ToolException("Give 'projects' or all_known_projects=true, not both.");

            var targets = new List<string>();
            if (allKnown)
            {
                foreach (Inv.DesignProject p in app.DesignProjectManager.DesignProjects)
                    targets.Add(Safe(() => p.FullFileName, string.Empty));
            }
            else if (requested.Count > 0)
            {
                foreach (string p in requested)
                {
                    if (!p.EndsWith(".ipj", StringComparison.OrdinalIgnoreCase) || !File.Exists(p))
                        throw new ToolException($"'{p}' is not an existing .ipj file.");
                    targets.Add(Path.GetFullPath(p));
                }
            }
            else
            {
                targets.Add(app.DesignProjectManager.ActiveDesignProject.FullFileName);
            }
            targets = targets.Where(t => t.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (targets.Count == 0)
                throw new ToolException("No projects to configure.");

            string active = app.DesignProjectManager.ActiveDesignProject.FullFileName;
            var changes = new JsonArray();
            var pending = new List<string>();
            foreach (string t in targets)
            {
                string? config = ProjectConfig(app, t);
                string? updated = config is null ? null : ContentFamilyXml.WithLibrary(config, lib.DisplayName ?? lib.AttachName, lib.LibraryId!, lib.AttachName);
                changes.Add(new JsonObject
                {
                    ["project"] = t,
                    ["active"] = string.Equals(t, active, StringComparison.OrdinalIgnoreCase),
                    ["change"] = config is null ? "cannot read this project" : updated is null ? "already read-write: no change" : "add read-write"
                });
                if (updated is not null)
                    pending.Add(t);
            }
            if (pending.Count > 0 && app.Documents.Count > 0 && pending.Contains(active, StringComparer.OrdinalIgnoreCase))
                throw new ToolException($"The active project's libraries can only change with no documents open ({app.Documents.Count} open). Close them, or configure other projects.", BridgeErrorCodes.InventorError);

            return new WritePlan(
                string.Join(", ", pending.DefaultIfEmpty("(no change)")),
                $"Add Content Center library '{lib.DisplayName ?? lib.AttachName}' read-write to {pending.Count} project(s)",
                new JsonObject { ["library"] = lib.DisplayName ?? lib.AttachName, ["libraryId"] = lib.LibraryId, ["projects"] = changes },
                "Not undoable with Undo: remove the library again in Projects > Configure Content Center Libraries.",
                () =>
                {
                    var done = new JsonArray();
                    foreach (string t in pending)
                        done.Add(new JsonObject { ["project"] = t, ["result"] = AddLibraryToProject(app, t, lib) });
                    return new JsonObject { ["library"] = lib.DisplayName ?? lib.AttachName, ["projects"] = done };
                });
        }

        private static DesktopLibrary FindLibrary(Inv.Application app, string name)
        {
            List<DesktopLibrary> libs = DesktopLibraries(app);
            DesktopLibrary? lib = libs.FirstOrDefault(l => string.Equals(l.DisplayName, name, StringComparison.OrdinalIgnoreCase))
                ?? libs.FirstOrDefault(l => string.Equals(l.AttachName, name, StringComparison.OrdinalIgnoreCase));
            if (lib is null)
                throw new ToolException($"No Content Center library '{name}' in {LibrariesFolder(app)}. Libraries: {string.Join(", ", libs.Select(l => l.DisplayName ?? l.AttachName))}. " +
                                        "Create one in Inventor: Manage > Content Center Editor > Libraries, or Projects > Configure Content Center Libraries > Create Library.");
            if (lib.LibraryId is null)
                throw new ToolException($"Could not read the library id of '{lib.File}'.", BridgeErrorCodes.InventorError);
            return lib;
        }

        private static Inv.DesignProject LoadProject(Inv.Application app, string path)
        {
            foreach (Inv.DesignProject p in app.DesignProjectManager.DesignProjects)
            {
                if (string.Equals(Safe(() => p.FullFileName, string.Empty), path, StringComparison.OrdinalIgnoreCase))
                    return p;
            }
            return app.DesignProjectManager.DesignProjects.AddExisting(path);
        }

        private static string? ProjectConfig(Inv.Application app, string path)
        {
            try
            {
                return LoadProject(app, path).ContentCenterConfiguration.ConfigurationXML ?? string.Empty;
            }
            catch (COMException)
            {
                return null;
            }
        }

        /// <summary>Adds the library read-write to one project and saves the project file. Returns what happened.</summary>
        private static string AddLibraryToProject(Inv.Application app, string path, DesktopLibrary lib)
        {
            Inv.DesignProject p = LoadProject(app, path);
            string config = p.ContentCenterConfiguration.ConfigurationXML ?? string.Empty;
            string? updated = ContentFamilyXml.WithLibrary(config, lib.DisplayName ?? lib.AttachName, lib.LibraryId!, lib.AttachName);
            if (updated is null)
                return "already read-write";
            try
            {
                p.ContentCenterConfiguration.ConfigurationXML = updated;
                p.Save();
            }
            catch (COMException ex)
            {
                throw new ToolException($"Inventor refused the library list of '{path}': {ex.Message}", BridgeErrorCodes.InventorError);
            }
            List<ContentFamilyXml.ConfiguredLibrary> after = ContentFamilyXml.ParseConfiguration(p.ContentCenterConfiguration.ConfigurationXML ?? string.Empty);
            bool ok = after.Any(l => string.Equals(l.InternalName, lib.LibraryId, StringComparison.OrdinalIgnoreCase) && !l.ReadOnly);
            if (!ok)
                throw new ToolException($"Inventor did not keep '{lib.DisplayName}' in the library list of '{path}'.", BridgeErrorCodes.InventorError);
            if (string.Equals(path, app.DesignProjectManager.ActiveDesignProject.FullFileName, StringComparison.OrdinalIgnoreCase))
                Safe(() => { app.ContentCenter.Refresh(true); return true; }, false);
            return "added read-write";
        }

        // ================================================================== publish_to_content_center

        private static WritePlan PlanPublish(Inv.Application app, JsonObject a)
        {
            string source = CreatePolicy.Readable(Args.RequiredStr(a, "source"), "source", SourceExt);
            if (!File.Exists(source))
                throw new ToolException($"'{source}' does not exist.", BridgeErrorCodes.DocumentNotFound);
            bool isStep = !source.EndsWith(".ipt", StringComparison.OrdinalIgnoreCase);
            string partNumber = Args.RequiredStr(a, "part_number").Trim();
            string manufacturer = (Args.Str(a, "manufacturer") ?? string.Empty).Trim();
            string family = (Args.Str(a, "family") ?? (manufacturer.Length > 0 ? manufacturer + " " + partNumber : partNumber)).Trim();
            string designation = (Args.Str(a, "designation") ?? partNumber).Trim();
            string description = (Args.Str(a, "description") ?? string.Empty).Trim();
            string material = (Args.Str(a, "material") ?? "Generic").Trim();
            foreach ((string field, string value, int max) in new[] { ("part_number", partNumber, 120), ("family", family, 120), ("designation", designation, 200), ("description", description, 400), ("manufacturer", manufacturer, 120), ("material", material, 120) })
            {
                if ((field is "part_number" or "family" or "material") && value.Length == 0)
                    throw new ToolException($"'{field}' is empty.");
                if (value.Length > max)
                    throw new ToolException($"'{field}' is longer than {max} characters.");
            }
            List<string> categoryPath = Args.StrList(a, "category_path");
            if (categoryPath.Count == 0)
                categoryPath.Add(ContentFamilyXml.OtherParts.DisplayName);
            if (categoryPath.Count > 6)
                throw new ToolException("'category_path' takes 1-6 category names.");

            // Template: the part Inventor copies into the library. A STEP source is imported to this .ipt first.
            string template = Args.Str(a, "template_file") is string t
                ? CreatePolicy.Writable(t, "template_file", ".ipt")
                : DefaultTemplatePath(isStep ? null : source, family);
            bool overwrite = Args.Bool(a, "overwrite", false);
            if (isStep && File.Exists(template) && !overwrite)
                throw new ToolException($"'{template}' already exists. Pass overwrite=true or another template_file.");

            DesktopLibrary lib = FindLibrary(app, Args.Str(a, "library") ?? ContentFamilyXml.StavrosLibraryName);
            string activeProject = app.DesignProjectManager.ActiveDesignProject.FullFileName;
            ContentFamilyXml.ConfiguredLibrary? configured = ContentFamilyXml
                .ParseConfiguration(Safe(() => app.DesignProjectManager.ActiveDesignProject.ContentCenterConfiguration.ConfigurationXML, string.Empty) ?? string.Empty)
                .FirstOrDefault(l => string.Equals(l.InternalName, lib.LibraryId, StringComparison.OrdinalIgnoreCase));
            bool addToProject = configured is null || configured.ReadOnly;
            if (addToProject && !Args.Bool(a, "add_library_to_project", true))
                throw new ToolException($"'{lib.DisplayName}' is not read-write in the active project '{activeProject}'. Allow add_library_to_project or run configure_content_library.");
            if (addToProject && app.Documents.Count > 0)
                throw new ToolException($"'{lib.DisplayName}' must first be added to the active project, and Inventor only allows that with no documents open ({app.Documents.Count} open). Close them or run configure_content_library later.", BridgeErrorCodes.InventorError);

            // The category must exist in Content Center (categories come from the read-only libraries);
            // its definition, with the hidden DataType / Part categories, goes into the family XML.
            Inv.ContentTreeViewNode node = ContentCenterLookup.Node(app, categoryPath);
            ExistingFamily(app, categoryPath, family, lib.LibraryId!);
            string assets = Path.Combine(Path.GetDirectoryName(template)!, Path.GetFileNameWithoutExtension(template));
            var spec = new ContentPartSpec
            {
                FamilyName = family, PartNumber = partNumber, Designation = designation, Description = description,
                Manufacturer = manufacturer, Material = material, TemplateFile = template,
                CategoryId = node.InternalName,
                CategoryXml = CategoryXml(app, node.InternalName, lib.LibraryId!),
                DataTypeXml = CategoryXml(app, ContentFamilyXml.PartDataType, lib.LibraryId!),
                ThumbnailFile = assets + ".jpg",
                FamilyStringsFile = assets + ".FamilyStrings.en-US.xml",
                Metric = !Args.Bool(a, "inch", false)
            };
            try
            {
                ContentFamilyXml.Build(spec, lib.LibraryId!); // validates (category parameters, names) before anything is written
            }
            catch (ArgumentException ex)
            {
                throw new ToolException(ex.Message);
            }
            string libName = lib.DisplayName ?? lib.AttachName;
            return new WritePlan(
                $"{libName} / {string.Join(" / ", categoryPath)} / {family}",
                $"Publish '{family}' (part number {partNumber}) from {Path.GetFileName(source)} into Content Center library '{libName}', category {string.Join(" / ", categoryPath)}" +
                (addToProject ? $"; first add '{libName}' read-write to the active project {Path.GetFileName(activeProject)}" : string.Empty),
                new JsonObject
                {
                    ["source"] = source, ["importStep"] = isStep, ["template"] = template,
                    ["library"] = libName, ["libraryId"] = lib.LibraryId, ["category"] = string.Join(" / ", categoryPath),
                    ["family"] = family, ["partNumber"] = partNumber, ["designation"] = designation, ["description"] = description,
                    ["manufacturer"] = manufacturer, ["material"] = material, ["addLibraryToActiveProject"] = addToProject
                },
                "Not undoable with Undo: delete the family in Content Center Editor (library '" + libName + "').",
                () =>
                {
                    var result = new JsonObject();
                    if (addToProject)
                        result["project"] = AddLibraryToProject(app, activeProject, lib);
                    if (isStep)
                        result["imported"] = ImportStep(app, source, template, overwrite);
                    else if (!string.Equals(template, source, StringComparison.OrdinalIgnoreCase))
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(template)!);
                        File.Copy(source, template, overwrite: true);
                    }
                    result["thumbnail"] = WriteThumbnail(app, template, spec.ThumbnailFile);
                    File.WriteAllText(spec.FamilyStringsFile, ContentFamilyXml.FamilyStrings(spec), Encoding.Unicode);
                    string xml = ContentFamilyXml.Build(spec, lib.LibraryId!);
                    string familyId;
                    try
                    {
                        familyId = app.ContentCenter.FamilyManager.PublishFamily(xml, lib.LibraryId);
                    }
                    catch (COMException ex)
                    {
                        string detail = Safe(() => app.ContentCenter.MemberManager.GetLastError(out Inv.MemberManagerErrorsEnum _), string.Empty) ?? string.Empty;
                        throw new ToolException($"Content Center refused the family: {ex.Message} {detail}".Trim(), BridgeErrorCodes.InventorError);
                    }
                    Safe(() => { app.ContentCenter.Refresh(true); return true; }, false);
                    result["familyId"] = familyId;
                    result["library"] = libName;
                    result["category_path"] = new JsonArray(categoryPath.Select(c => (JsonNode)JsonValue.Create(c)!).ToArray());
                    result["family"] = family;
                    result["place_with"] = new JsonObject
                    {
                        ["tool"] = "place_content_center_part",
                        ["category_path"] = new JsonArray(categoryPath.Select(c => (JsonNode)JsonValue.Create(c)!).ToArray()),
                        ["family"] = family,
                        ["row"] = new JsonObject { ["Part Number"] = partNumber }
                    };
                    return result;
                });
        }

        /// <summary>Default template location: next to an .ipt source in Documents\Inventor AI\Content Templates.</summary>
        private static string DefaultTemplatePath(string? iptSource, string family)
        {
            string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Inventor AI", "Content Templates");
            string name = ContentFamilyXml.FolderName(family);
            return CreatePolicy.Writable(Path.Combine(root, name + ".ipt"), "template_file", ".ipt");
        }

        /// <summary>
        /// CategoryManager.GetCategory output for a category: from the target library when it already has the
        /// category, else from the first library of the active project that does (the standard libraries).
        /// </summary>
        private static string CategoryXml(Inv.Application app, string categoryId, string targetLibrary)
        {
            var libraries = new List<string> { targetLibrary };
            string config = Safe(() => app.DesignProjectManager.ActiveDesignProject.ContentCenterConfiguration.ConfigurationXML, string.Empty) ?? string.Empty;
            libraries.AddRange(ContentFamilyXml.ParseConfiguration(config).Select(l => l.InternalName));
            foreach (string library in libraries.Where(l => l.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                string xml = Safe(() => app.ContentCenter.CategoryManager.GetCategory(categoryId, library), string.Empty) ?? string.Empty;
                if (xml.Contains(categoryId, StringComparison.OrdinalIgnoreCase))
                    return xml;
            }
            throw new ToolException($"Content Center has no definition for category {categoryId} in the active project's libraries.", BridgeErrorCodes.InventorError);
        }

        /// <summary>
        /// Renders an isometric 256x256 .jpg of the part for the Content Center thumbnail (Camera.SaveAsBitmap on
        /// the part opened invisibly); a blank white image when rendering fails. A part the user already has open is left open.
        /// </summary>
        private static string WriteThumbnail(Inv.Application app, string part, string jpg)
        {
            Inv._Document? doc = null;
            bool openedHere = false;
            try
            {
                foreach (Inv._Document d in app.Documents)
                {
                    if (string.Equals(Safe(() => d.FullFileName, string.Empty), part, StringComparison.OrdinalIgnoreCase))
                        doc = d;
                }
                if (doc is null)
                {
                    doc = app.Documents.Open(part, false);
                    openedHere = true;
                }
                Inv.Camera camera = app.TransientObjects.CreateCamera();
                camera.SceneObject = ((Inv.PartDocument)doc).ComponentDefinition;
                camera.ViewOrientationType = Inv.ViewOrientationTypeEnum.kIsoTopRightViewOrientation;
                camera.Fit();
                camera.ApplyWithoutTransition();
                Inv.Color white = app.TransientObjects.CreateColor(255, 255, 255);
                camera.SaveAsBitmap(jpg, 256, 256, white, white);
                return "rendered";
            }
            catch (Exception ex) when (ex is COMException or InvalidCastException)
            {
                using var bitmap = new System.Drawing.Bitmap(256, 256);
                using (var g = System.Drawing.Graphics.FromImage(bitmap))
                    g.Clear(System.Drawing.Color.White);
                bitmap.Save(jpg, System.Drawing.Imaging.ImageFormat.Jpeg);
                return "blank (" + ex.Message + ")";
            }
            finally
            {
                if (openedHere && doc is not null)
                    Safe(() => { doc.Close(true); return true; }, false);
            }
        }

        private static void ExistingFamily(Inv.Application app, List<string> categoryPath, string family, string libraryId)
        {
            Inv.ContentTreeViewNode node = ContentCenterLookup.Node(app, categoryPath);
            foreach (Inv.ContentFamily f in node.Families)
            {
                if (string.Equals(Safe(() => f.DisplayName, string.Empty), family, StringComparison.OrdinalIgnoreCase))
                    throw new ToolException($"Category {string.Join(" / ", categoryPath)} already has a family '{family}' (library {Safe(() => f.LibraryName, "?")}). Choose another 'family' name.");
            }
        }

        /// <summary>Opens a STEP file with Inventor's STEP translator and saves the single part as <paramref name="template"/>.</summary>
        private static JsonObject ImportStep(Inv.Application app, string step, string template, bool overwrite)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(template)!);
            if (File.Exists(template) && !overwrite)
                throw new ToolException($"'{template}' already exists.");
            Inv._Document doc;
            bool silent = app.SilentOperation;
            app.SilentOperation = true;
            try
            {
                doc = app.Documents.Open(step, false);
            }
            catch (COMException ex)
            {
                throw new ToolException($"Inventor could not import '{step}': {ex.Message}", BridgeErrorCodes.InventorError);
            }
            finally
            {
                app.SilentOperation = silent;
            }
            try
            {
                if (doc.DocumentType != Inv.DocumentTypeEnum.kPartDocumentObject)
                    throw new ToolException($"'{Path.GetFileName(step)}' imports as an assembly (several parts). publish_to_content_center takes one part: export a single body from the vendor site, or derive it into one part first.");
                int bodies = Safe(() => ((Inv.PartDocument)doc).ComponentDefinition.SurfaceBodies.Count, 1);
                doc.SaveAs(template, false);
                return new JsonObject { ["step"] = step, ["part"] = template, ["bodies"] = bodies };
            }
            finally
            {
                Safe(() => { doc.Close(true); return true; }, false);
            }
        }
    }
}

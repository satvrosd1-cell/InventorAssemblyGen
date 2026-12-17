// Builds the XML that Inventor's Content Center FamilyManager.PublishFamily accepts for a
// single-member part family (one purchased part = one family with one row), and edits the
// project's Content Center library list (DesignProject.ContentCenterConfiguration.ConfigurationXML).
// Pure string work, no Inventor: the layout mirrors FamilyManager.GetFamily output (schema 2.0)
// of a family in Inventor 2027's Custom Content library, which PublishFamily was tested with live
// (2026-11-27). The category blocks are CategoryManager.GetCategory output, pruned to the path;
// PublishFamily also wants a thumbnail .jpg and a FamilyStrings file. A category with a required
// member parameter the family does not map (e.g. Plates needs Thickness) crashed Inventor, so
// Build refuses those. The GUIDs are Inventor's fixed category parameter ids (DataType / Part
// categories) and iProperty ids.
#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Xml.Linq;

namespace InventorAssemblyGen.Core.Mcp.Bridge
{
    /// <summary>One purchased part to publish as a single-member Content Center family.</summary>
    public sealed class ContentPartSpec
    {
        public string FamilyName { get; set; } = string.Empty;
        public string PartNumber { get; set; } = string.Empty;
        public string Designation { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
        public string Manufacturer { get; set; } = string.Empty;
        public string Material { get; set; } = "Generic";
        public string Standard { get; set; } = string.Empty;
        public string StandardsOrganization { get; set; } = string.Empty;
        /// <summary>Full path of the template part (.ipt) Inventor copies into the library.</summary>
        public string TemplateFile { get; set; } = string.Empty;
        /// <summary>InternalName of the category the family goes into (the innermost one).</summary>
        public string CategoryId { get; set; } = ContentFamilyXml.OtherParts.InternalName;
        /// <summary>CategoryManager.GetCategory(CategoryId, library) output: the category with its ancestors (and children, which are dropped).</summary>
        public string CategoryXml { get; set; } = string.Empty;
        /// <summary>CategoryManager.GetCategory(<see cref="ContentFamilyXml.PartDataType"/>, library) output: the hidden DataType / Part categories.</summary>
        public string DataTypeXml { get; set; } = string.Empty;
        /// <summary>Thumbnail .jpg shown in Content Center.</summary>
        public string ThumbnailFile { get; set; } = string.Empty;
        /// <summary>FamilyStrings .xml written from <see cref="ContentFamilyXml.FamilyStrings"/>.</summary>
        public string FamilyStringsFile { get; set; } = string.Empty;
        public bool Metric { get; set; } = true;
    }

    public static class ContentFamilyXml
    {
        public const string StavrosLibraryName = "Stavros Library";
        public const string PartDataType = "c0e0b642-3bcb-4cc8-9e80-f96d35c4afa4";
        public const string DataTypeCategory = "23b78d0f-2648-40c6-8793-ca6db495c9e8";
        public const string StandardPartsDomain = "uri://www.autodesk.com/MSD/AIS/StandardParts";
        public static readonly (string DisplayName, string InternalName, string Mnemonic) OtherParts =
            ("Other Parts", "5aa15e00-363f-49f2-933f-16f664388e3f", "OTHER");

        // Category parameters of the hidden DataType / Part categories (same ids in every library).
        private const string CpInternalName = "cf1d0246-76d9-4b4a-8305-fa0409afb5c1";
        private const string CpRevisionGuid = "45a75005-10b1-4dfc-8d6d-dfe629f0b93c";
        private const string CpFolderName = "3f06958e-8713-4116-9be7-ed6184ecc97b";
        private const string CpStdsOrg = "8f5914e1-4693-403f-8ab5-d37768198c9d";
        private const string CpStandard = "0c0a119c-1e12-4c84-803f-101930972f5e";
        private const string CpStandardRevision = "91d5a463-65c2-4fde-b823-3b7fea5e8e17";
        private const string CpManufacturer = "cd6c7a72-a28a-4e50-99a9-2c7f4e13e5ad";
        private const string CpDescription = "13903e3d-64b1-4950-80da-f627842ea37f";
        private const string CpDisplayName = "05415f3d-3907-474b-a020-eb9d644f4cf3";
        private const string CpFamilyVersion = "914462f6-6e19-4b14-ba84-155b9680b1d0";
        private const string CpClipFormat = "bc51e27b-3422-4e78-93ef-cec197ddf230";
        private const string CpIsMetric = "e2385c5b-1ea4-4823-96a8-8de651266ec3";
        private const string CpDefaultRow = "2af9ec52-faaa-4026-b378-f9fa4afca842";
        private const string CpFileName = "8b46a4cc-9585-4fed-90c3-899f57e09a73";
        private const string CpDesignation = "2675968c-4ce5-49e0-a4f5-552d29089031";
        private const string CpPartNumber = "016b6077-bfbe-49bd-92c9-d8d59c39c941";
        private const string CpMaterial = "818a152a-d3c3-49ca-80ee-df7d91421b8e";
        private const string CpMemberRevision = "a65d44b9-392f-4f4f-857b-e4b3d54996fe";

        private const string ContentLibraryProps = "{B9600981-DEE8-4547-8D7C-E525B3A1727A}";
        private const string DesignTrackingProps = "{32853F0F-3444-11d1-9E93-0060B03C1CA6}";

        /// <summary>Inventor's localized-string cell blob for a material name ("NAMES\nMaterials\n...").</summary>
        public static string MaterialBlob(string material)
        {
            if (string.IsNullOrWhiteSpace(material))
                throw new ArgumentException("material is empty", nameof(material));
            byte[] payload = Encoding.Unicode.GetBytes("NAMES\nMaterials\n" + material + "\n1:" + material + "\nEND\n\0");
            var all = new byte[8 + payload.Length];
            all[0] = 6; all[1] = 1; all[2] = 1; all[3] = 0;
            BitConverter.GetBytes(payload.Length).CopyTo(all, 4);
            payload.CopyTo(all, 8);
            return Convert.ToBase64String(all);
        }

        /// <summary>Material name back from <see cref="MaterialBlob"/>, or null when the text is not a blob.</summary>
        public static string? MaterialFromBlob(string blob)
        {
            try
            {
                byte[] b = Convert.FromBase64String(blob);
                if (b.Length < 8 || b[0] != 6)
                    return null;
                string[] lines = Encoding.Unicode.GetString(b, 8, b.Length - 8).TrimEnd('\0').Split('\n');
                return lines.Length > 2 ? lines[2] : null;
            }
            catch (FormatException)
            {
                return null;
            }
        }

        /// <summary>Family XML for PublishFamily. Ids are generated unless given (tests pass fixed ones).</summary>
        public static string Build(ContentPartSpec spec, string libraryId, Guid? familyId = null, Guid? revisionId = null, Guid? rowId = null, Guid? memberRevision = null)
        {
            Validate(spec, libraryId);
            string fam = (familyId ?? Guid.NewGuid()).ToString();
            string rev = (revisionId ?? Guid.NewGuid()).ToString();
            string row = (rowId ?? Guid.NewGuid()).ToString();
            string memRev = (memberRevision ?? Guid.NewGuid()).ToString().ToUpperInvariant();
            string template = TemplateName(spec);
            string material = MaterialBlob(spec.Material);

            XElement Column(string id, string value, bool hidden, int keyWeight, string title, string valueType, bool withTitle = true)
            {
                var c = new XElement("Column",
                    new XAttribute("ColumnId", id), new XAttribute("ColumnwideValue", value), new XAttribute("Custom", "false"),
                    new XAttribute("Hidden", hidden ? "true" : "false"), new XAttribute("KeyWeight", keyWeight.ToString(CultureInfo.InvariantCulture)));
                if (withTitle)
                    c.Add(new XAttribute("Title", title));
                c.Add(new XAttribute("UnitType", ""), new XAttribute("ValueType", valueType));
                return c;
            }

            XElement Cell(string id, string text) => new XElement("Cell", new XAttribute("ColumnId", id), text);

            XElement Generalized(int id, string objectType, string? referenceKey, string subObjectId) =>
                new XElement("GeneralizedParameter",
                    new XAttribute("Id", id), new XAttribute("ValueType", "string"), new XAttribute("UnitType", "ul"),
                    new XAttribute("ObjectType", objectType),
                    referenceKey is null ? null : new XAttribute("ObjectReferenceKey", referenceKey),
                    new XAttribute("SubObjectId", subObjectId));

            XElement TemplateRef(int id) => new XElement("TemplatesParameter",
                new XElement("TemplateParameter", new XAttribute("TemplateName", template), new XAttribute("ParameterId", id)));

            XElement FamilyValue(string constant, string categoryParameter, int? templateParameter) =>
                new XElement("ParamTemplateValue", new XAttribute("ConstantValue", constant),
                    new XElement("CategoryParameterRef", new XAttribute("CategoryParameter", categoryParameter)),
                    templateParameter is int t ? TemplateRef(t) : null);

            XElement ToColumn(string column, string categoryParameter) =>
                new XElement("ParamToColumn", new XAttribute("TableColumn", column),
                    new XElement("CategoryParameterRef", new XAttribute("CategoryParameter", categoryParameter)));

            XElement ColumnToTemplate(string column, int id) =>
                new XElement("ColumnToTemplate", new XAttribute("TableColumn", column), TemplateRef(id));

            XElement categories = CategoryPath(spec.CategoryXml, spec.CategoryId, libraryId);
            XElement dataType = DataTypeCategories(spec.DataTypeXml, libraryId);

            XNamespace xmlNs = XNamespace.Xml;
            var family = new XElement("Family",
                new XAttribute(xmlNs + "lang", "en-US"),
                new XAttribute("InternalName", fam),
                new XAttribute("SchemaVersion", "2.0"),
                new XAttribute("DisplayName", spec.FamilyName),
                new XAttribute("Manufacturer", spec.Manufacturer),
                new XAttribute("StandardsOrg", spec.StandardsOrganization),
                new XAttribute("Description", spec.Description),
                new XAttribute("Standard", spec.Standard),
                new XAttribute("FolderName", FolderName(spec.FamilyName)),
                new XAttribute("CreationTime", ""),
                new XAttribute("DataTypeCategory", PartDataType),
                new XAttribute("ClipboardFormat", "CF_INVENTOR.STDPARTS"),
                new XAttribute("HealthStatus", "0"),
                new XAttribute("SrcActive", ""),
                new XAttribute("EditStatus", "0"),
                new XAttribute("RevisionId", rev),
                new XAttribute("Library", libraryId),
                new XElement("FamilyTable",
                    new XElement("Columns",
                        Column("RID", "", true, 0, "", "integer"),
                        Column("Status", "", true, 0, "", "string"),
                        Column("FILENAME", "{PARTNUMBER}", false, 0, "FileName", "string"),
                        Column("DESIGNATION", "", false, 1, "Designation", "string"),
                        Column("PARTNUMBER", "", false, 0, "Part Number", "string"),
                        Column("MATERIAL", material, false, 0, "Material", "string"),
                        Column("MEMBER_REVISION", memRev, true, 0, "", "string", withTitle: false)),
                    new XElement("Rows",
                        new XElement("Row", new XAttribute("RowId", row),
                            Cell("RID", row), Cell("DESIGNATION", spec.Designation), Cell("PARTNUMBER", spec.PartNumber),
                            Cell("MATERIAL", material), Cell("MEMBER_REVISION", memRev)))),
                new XElement("FamilyTemplates", new XAttribute("SchemaVersion", "2.0"),
                    new XElement("FamilyTemplate", new XAttribute("Name", template), new XAttribute("FileName", spec.TemplateFile),
                        Generalized(17, "kPropertyObject", ContentLibraryProps, "17"),
                        Generalized(18, "kPropertyObject", ContentLibraryProps, "9"),
                        Generalized(19, "kPropertyObject", ContentLibraryProps, "19"),
                        Generalized(21, "kPropertyObject", DesignTrackingProps, "49"),
                        Generalized(22, "kPropertyObject", DesignTrackingProps, "37"),
                        Generalized(23, "kPropertyObject", DesignTrackingProps, "47"),
                        Generalized(24, "kPropertyObject", DesignTrackingProps, "48"),
                        Generalized(26, "kPropertyObject", DesignTrackingProps, "29"),
                        Generalized(27, "kPartComponentDefinitionObject", null, "Material"),
                        Generalized(31, "kPropertyObject", DesignTrackingProps, "5"),
                        Generalized(32, "kPropertyObject", DesignTrackingProps, "52"))),
                new XElement("ParameterMap", new XAttribute("SchemaVersion", "2.0"), new XAttribute(xmlNs + "lang", "en-US"),
                    new XElement("FamilyParametersMap",
                        new XElement("ParamsToTemplate",
                            FamilyValue(fam, CpInternalName, 17),
                            FamilyValue(rev, CpRevisionGuid, 18),
                            FamilyValue(FolderName(spec.FamilyName), CpFolderName, 19),
                            FamilyValue(spec.StandardsOrganization, CpStdsOrg, 21),
                            FamilyValue(spec.Standard, CpStandard, 22),
                            FamilyValue("", CpStandardRevision, 23),
                            FamilyValue(spec.Manufacturer, CpManufacturer, 24),
                            FamilyValue(spec.Description, CpDescription, 26),
                            FamilyValue(spec.FamilyName, CpDisplayName, null),
                            FamilyValue("1", CpFamilyVersion, null),
                            FamilyValue("CF_INVENTOR.STDPARTS", CpClipFormat, null),
                            FamilyValue(spec.Metric ? "true" : "false", CpIsMetric, null),
                            FamilyValue("1", CpDefaultRow, null))),
                    new XElement("MemberParametersMap",
                        new XElement("ParamsToTemplate"),
                        new XElement("ParamsToColumn",
                            ToColumn("FILENAME", CpFileName),
                            ToColumn("DESIGNATION", CpDesignation),
                            ToColumn("PARTNUMBER", CpPartNumber),
                            ToColumn("MATERIAL", CpMaterial),
                            ToColumn("MEMBER_REVISION", CpMemberRevision),
                            new XElement("ParamToColumn", new XAttribute("TableColumn", "MEMBER_REVISION"),
                                new XElement("CategoryParameterRef", new XAttribute("Category", DataTypeCategory), new XAttribute("CategoryParameter", CpMemberRevision)))),
                        new XElement("ColumnsToTemplate",
                            ColumnToTemplate("DESIGNATION", 32),
                            ColumnToTemplate("MATERIAL", 27),
                            ColumnToTemplate("PARTNUMBER", 31)))),
                new XElement("Categories", categories, dataType),
                new XElement("Thumbnail", new XElement("File", new XAttribute("FullFileName", spec.ThumbnailFile))),
                new XElement("FamilyStrings", new XElement("File", new XAttribute("FullFileName", spec.FamilyStringsFile))));

            return "<?xml version=\"1.0\" encoding=\"utf-16\"?>\r\n" + family.ToString(SaveOptions.DisableFormatting);
        }

        /// <summary>
        /// The FamilyStrings file PublishFamily reads (the localized names; same shape as
        /// FamilyStrings.en-US.xml in Inventor's family cache). Write it as UTF-16.
        /// </summary>
        public static string FamilyStrings(ContentPartSpec spec)
        {
            XElement Strings(string id, string? title, string? columnwide = null) =>
                new XElement("ColumnStrings", new XAttribute("ColumnId", id),
                    title is null ? null : new XElement("Title", title),
                    columnwide is null ? null : new XElement("ColumnwideValue", columnwide));

            XNamespace xmlNs = XNamespace.Xml;
            var root = new XElement("FamilyStrings",
                new XAttribute(xmlNs + "lang", "en-US"), new XAttribute("InternalName", ""), new XAttribute("SchemaVersion", "2.0"),
                new XElement("DisplayName", spec.FamilyName),
                new XElement("Description", spec.Description),
                new XElement("Table",
                    Strings("RID", null), Strings("Status", null),
                    Strings("FILENAME", "FileName", "{PARTNUMBER}"),
                    Strings("DESIGNATION", "Designation"),
                    Strings("PARTNUMBER", "Part Number"),
                    Strings("MATERIAL", "Material"),
                    Strings("MEMBER_REVISION", null)),
                new XElement("ConstantValues"));
            return "<?xml version=\"1.0\" encoding=\"utf-16\"?>" + root.ToString(SaveOptions.DisableFormatting);
        }

        /// <summary>
        /// The category chain from the top down to <paramref name="categoryId"/>, from GetCategory output:
        /// sibling and child categories are dropped and every category is labelled with the target library.
        /// </summary>
        public static XElement CategoryPath(string getCategoryXml, string categoryId, string libraryId)
        {
            XElement root = ParseCategory(getCategoryXml, "category");
            XElement target = root.DescendantsAndSelf("Category").FirstOrDefault(c =>
                string.Equals((string?)c.Attribute("InternalName"), categoryId, StringComparison.OrdinalIgnoreCase))
                ?? throw new ArgumentException($"category {categoryId} is not in the category XML");
            target.Elements("Category").Remove();
            for (XElement node = target; node.Parent is XElement parent; node = parent)
                parent.Elements("Category").Where(c => c != node).Remove();
            foreach (XElement c in root.DescendantsAndSelf("Category"))
                c.SetAttributeValue("Library", libraryId);
            return root;
        }

        /// <summary>The hidden DataType / Part categories (GetCategory output for <see cref="PartDataType"/>), labelled with the target library.</summary>
        public static XElement DataTypeCategories(string getCategoryXml, string libraryId)
        {
            XElement root = ParseCategory(getCategoryXml, "DataType");
            if (!string.Equals((string?)root.Attribute("InternalName"), DataTypeCategory, StringComparison.OrdinalIgnoreCase) ||
                !root.Elements("Category").Any(c => string.Equals((string?)c.Attribute("InternalName"), PartDataType, StringComparison.OrdinalIgnoreCase)))
                throw new ArgumentException("DataType XML must be the DataType category holding the Part data type");
            foreach (XElement c in root.DescendantsAndSelf("Category"))
                c.SetAttributeValue("Library", libraryId);
            return root;
        }

        /// <summary>
        /// Member parameters the category path requires (Optional="false", DefinitionOnly="false") that a
        /// single-member purchased-part family cannot fill, e.g. Thickness under Other Parts / Plates.
        /// </summary>
        public static IReadOnlyList<string> RequiredCategoryParameters(XElement categoryPath) =>
            categoryPath.DescendantsAndSelf("Category").Elements("CategoryParameter")
                .Where(p => string.Equals((string?)p.Attribute("Optional"), "false", StringComparison.OrdinalIgnoreCase) &&
                            string.Equals((string?)p.Attribute("DefinitionOnly"), "false", StringComparison.OrdinalIgnoreCase))
                .Select(p => (string?)p.Attribute("DisplayName") ?? (string?)p.Attribute("Mnemonic") ?? "?")
                .ToList();

        /// <summary>Display names of the category path from the top, e.g. ["Other Parts"].</summary>
        public static IReadOnlyList<string> CategoryNames(XElement categoryPath) =>
            categoryPath.DescendantsAndSelf("Category").Select(c => (string?)c.Attribute("DisplayName") ?? "?").ToList();

        private static XElement ParseCategory(string xml, string what)
        {
            if (string.IsNullOrWhiteSpace(xml))
                throw new ArgumentException(what + " XML is empty");
            try
            {
                XElement root = XElement.Parse(xml.TrimStart('\uFEFF'));
                if (root.Name != "Category")
                    throw new ArgumentException(what + " XML must start with a Category element");
                return root;
            }
            catch (System.Xml.XmlException ex)
            {
                throw new ArgumentException(what + " XML is not valid: " + ex.Message);
            }
        }

        /// <summary>Template name inside the family: the template file name without extension.</summary>
        public static string TemplateName(ContentPartSpec spec) =>
            System.IO.Path.GetFileNameWithoutExtension(spec.TemplateFile);

        /// <summary>Content Center folder names cannot hold path characters.</summary>
        public static string FolderName(string familyName)
        {
            var sb = new StringBuilder(familyName.Length);
            foreach (char ch in familyName)
                sb.Append(System.IO.Path.GetInvalidFileNameChars().Contains(ch) ? '_' : ch);
            return sb.ToString().Trim();
        }

        private static void Validate(ContentPartSpec spec, string libraryId)
        {
            if (!Guid.TryParse(libraryId, out _))
                throw new ArgumentException("libraryId must be a GUID", nameof(libraryId));
            if (string.IsNullOrWhiteSpace(spec.FamilyName) || spec.FamilyName.Length > 120)
                throw new ArgumentException("family name must be 1-120 characters");
            if (string.IsNullOrWhiteSpace(spec.PartNumber) || spec.PartNumber.Length > 120)
                throw new ArgumentException("part number must be 1-120 characters");
            if (string.IsNullOrWhiteSpace(spec.TemplateFile) || !spec.TemplateFile.EndsWith(".ipt", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("template must be an .ipt file");
            if (!Guid.TryParse(spec.CategoryId, out _))
                throw new ArgumentException("category id must be a GUID");
            if (string.IsNullOrWhiteSpace(spec.ThumbnailFile) || !spec.ThumbnailFile.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("thumbnail must be a .jpg file");
            if (string.IsNullOrWhiteSpace(spec.FamilyStringsFile) || !spec.FamilyStringsFile.EndsWith(".xml", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("family strings must be an .xml file");
            XElement path = CategoryPath(spec.CategoryXml, spec.CategoryId, libraryId);
            IReadOnlyList<string> required = RequiredCategoryParameters(path);
            if (required.Count > 0)
                throw new ArgumentException($"category {string.Join(" / ", CategoryNames(path))} requires {string.Join(", ", required)}, which a single purchased part does not fill; choose a category without required size parameters (e.g. Other Parts)");
        }

        // ------------------------------------------------------------------ project library list

        /// <summary>One library entry of a project's Content Center configuration.</summary>
        public sealed record ConfiguredLibrary(string DisplayName, string InternalName, bool ReadOnly, string AttachName);

        public static List<ConfiguredLibrary> ParseConfiguration(string configurationXml)
        {
            var list = new List<ConfiguredLibrary>();
            if (string.IsNullOrWhiteSpace(configurationXml))
                return list;
            XElement root = XElement.Parse(configurationXml);
            foreach (XElement lib in root.Descendants("Library"))
            {
                list.Add(new ConfiguredLibrary(
                    (string?)lib.Attribute("DisplayName") ?? string.Empty,
                    (string?)lib.Attribute("InternalName") ?? string.Empty,
                    !string.Equals((string?)lib.Attribute("IsReadOnly"), "False", StringComparison.OrdinalIgnoreCase),
                    (string?)lib.Attribute("LibraryAttachName") ?? string.Empty));
            }
            return list;
        }

        /// <summary>
        /// The configuration with <paramref name="library"/> added read-write (or switched to read-write when
        /// it is already listed). Every other library is kept as it is. Returns null when nothing changes.
        /// </summary>
        public static string? WithLibrary(string configurationXml, string displayName, string internalName, string attachName)
        {
            XElement root = string.IsNullOrWhiteSpace(configurationXml)
                ? new XElement("ContentCenterConfig", new XElement("ConfiguredLibraries"))
                : XElement.Parse(configurationXml);
            XElement libs = root.Element("ConfiguredLibraries") ?? AddChild(root, "ConfiguredLibraries");
            XElement? existing = libs.Elements("Library").FirstOrDefault(l =>
                string.Equals((string?)l.Attribute("InternalName"), internalName, StringComparison.OrdinalIgnoreCase));
            if (existing is not null)
            {
                if (string.Equals((string?)existing.Attribute("IsReadOnly"), "False", StringComparison.OrdinalIgnoreCase))
                    return null;
                existing.SetAttributeValue("IsReadOnly", "False");
                return root.ToString();
            }
            libs.Add(new XElement("Library",
                new XAttribute("DisplayName", displayName), new XAttribute("InternalName", internalName),
                new XAttribute("IsReadOnly", "False"), new XAttribute("LibraryAttachName", attachName),
                new XAttribute("ServerName", "localhost")));
            return root.ToString();
        }

        private static XElement AddChild(XElement parent, string name)
        {
            var child = new XElement(name);
            parent.Add(child);
            return child;
        }
    }
}

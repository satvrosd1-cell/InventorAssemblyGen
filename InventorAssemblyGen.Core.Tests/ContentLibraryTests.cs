using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml.Linq;
using InventorAssemblyGen.AddIn.Bridge;
using InventorAssemblyGen.Core.Mcp.Bridge;

namespace InventorAssemblyGen.Core.Tests;

/// <summary>Content Center publishing without Inventor: family XML, material blobs, project library lists, .idcl headers.</summary>
internal static class ContentLibraryTests
{
    private const string Lib = "854b0fc6-d778-4951-9a7d-fe28e98859cd";

    public static int RunAll()
    {
        int failures = 0;
        var tests = new (string Name, Action Body)[]
        {
            (nameof(Content_MaterialBlobMatchesInventorFormat), Content_MaterialBlobMatchesInventorFormat),
            (nameof(Content_FamilyXmlHasOneRowAndMappedColumns), Content_FamilyXmlHasOneRowAndMappedColumns),
            (nameof(Content_FamilyXmlPrunesCategoryPath), Content_FamilyXmlPrunesCategoryPath),
            (nameof(Content_FamilyXmlRefusesRequiredCategoryParameters), Content_FamilyXmlRefusesRequiredCategoryParameters),
            (nameof(Content_FamilyXmlHasThumbnailAndStrings), Content_FamilyXmlHasThumbnailAndStrings),
            (nameof(Content_FamilyXmlEscapesText), Content_FamilyXmlEscapesText),
            (nameof(Content_FamilyXmlRejectsBadInput), Content_FamilyXmlRejectsBadInput),
            (nameof(Content_WithLibraryAddsReadWriteAndKeepsOthers), Content_WithLibraryAddsReadWriteAndKeepsOthers),
            (nameof(Content_WithLibrarySwitchesReadOnlyAndIsIdempotent), Content_WithLibrarySwitchesReadOnlyAndIsIdempotent),
            (nameof(Content_ReadLibraryHeaderFindsIdAndName), Content_ReadLibraryHeaderFindsIdAndName),
            (nameof(Vendor_GuessFromMcMasterFileName), Vendor_GuessFromMcMasterFileName),
            (nameof(Vendor_GuessFromUrlAndTitle), Vendor_GuessFromUrlAndTitle),
            (nameof(Vendor_FileTypesAndFreePath), Vendor_FileTypesAndFreePath),
        };
        foreach ((string name, Action body) in tests)
        {
            try
            {
                body();
                Console.WriteLine("PASS " + name);
            }
            catch (Exception ex)
            {
                failures++;
                Console.WriteLine("FAIL " + name + ": " + ex.Message);
            }
        }
        return failures;
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }

    private const string Custom = "8d24ac1f-7b83-45c7-8174-f5f0bfde3674";
    private const string Plates = "68c93ff6-4e8d-4eb7-8f6b-7193118faa00";
    private const string Round = "351ad23f-03b5-4354-9340-1b70ffef0c07";

    // Trimmed CategoryManager.GetCategory output from Inventor 2027 (Custom Content library).
    private const string OtherPartsXml =
        "<Category DisplayName=\"Other Parts\" InternalName=\"5aa15e00-363f-49f2-933f-16f664388e3f\" Domain=\"uri://www.autodesk.com/MSD/AIS/StandardParts\" RevisionId=\"5141cec1-1ece-477e-a7a2-619e07d099bf\" Mnemonic=\"OTHER\" Hidden=\"false\" VersionTime=\"2026-02-02 13:44:50Z\" Library=\"" + Custom + "\" SpecialAuthoring=\"\">" +
        "<CategoryParameter DisplayName=\"Thread Pitch\" InternalName=\"1854ac5d-a2fd-4d96-a38b-f2efa4e7d85e\" Optional=\"false\" DefinitionOnly=\"true\" IndexedSearch=\"true\" Mnemonic=\"pitch2\" ValueType=\"double\" UnitType=\"cm\"/>" +
        "<Category DisplayName=\"Plates\" InternalName=\"" + Plates + "\" Domain=\"uri://www.autodesk.com/MSD/AIS/StandardParts\" Mnemonic=\"ENDCPS\" Hidden=\"false\" Library=\"" + Custom + "\" SpecialAuthoring=\"\">" +
        "<CategoryParameter DisplayName=\"Thickness\" InternalName=\"9be01ee9-2b90-4dd5-b218-41fb7aa436e5\" Optional=\"false\" DefinitionOnly=\"false\" IndexedSearch=\"true\" Mnemonic=\"THICKNESS\" ValueType=\"double\" UnitType=\"cm\"/>" +
        "<Category DisplayName=\"Round\" InternalName=\"" + Round + "\" Domain=\"uri://www.autodesk.com/MSD/AIS/StandardParts\" Mnemonic=\"ROUNDENDCPS\" Hidden=\"false\" Library=\"" + Custom + "\" SpecialAuthoring=\"\">" +
        "<CategoryParameter DisplayName=\"Diameter\" InternalName=\"aae67b26-425d-40bd-8601-a1858ff8c0b2\" Optional=\"false\" DefinitionOnly=\"false\" IndexedSearch=\"true\" Mnemonic=\"DIAMETER\" ValueType=\"double\" UnitType=\"cm\"/>" +
        "</Category></Category>" +
        "<Category DisplayName=\"Shims\" InternalName=\"0b0b0b0b-0000-0000-0000-000000000001\" Domain=\"uri://www.autodesk.com/MSD/AIS/StandardParts\" Mnemonic=\"SHIMS\" Hidden=\"false\" Library=\"" + Custom + "\" SpecialAuthoring=\"\">" +
        "<CategoryParameter DisplayName=\"Chamfer\" InternalName=\"27fa188d-6fef-4c28-a142-8b3beccff299\" Optional=\"true\" DefinitionOnly=\"false\" IndexedSearch=\"true\" Mnemonic=\"chamfer\" ValueType=\"double\" UnitType=\"cm\"/>" +
        "</Category></Category>";

    private const string DataTypeXml =
        "<Category DisplayName=\"DataType\" InternalName=\"23b78d0f-2648-40c6-8793-ca6db495c9e8\" Domain=\"uri://www.autodesk.com/MSD/AIS/DataType\" Mnemonic=\"DATATYPE\" Hidden=\"true\" Library=\"" + Custom + "\" SpecialAuthoring=\"\">" +
        "<CategoryParameter DisplayName=\"Member Revision\" InternalName=\"a65d44b9-392f-4f4f-857b-e4b3d54996fe\" Optional=\"false\" DefinitionOnly=\"false\" IndexedSearch=\"true\" Mnemonic=\"MEMBERREVISION\" AppliesToMember=\"true\" ValueType=\"string\" UnitType=\"\"/>" +
        "<Category DisplayName=\"Part\" InternalName=\"c0e0b642-3bcb-4cc8-9e80-f96d35c4afa4\" Domain=\"uri://www.autodesk.com/MSD/AIS/DataType\" Mnemonic=\"PART\" Hidden=\"true\" Library=\"" + Custom + "\" SpecialAuthoring=\"\">" +
        "<CategoryParameter DisplayName=\"Part Number\" InternalName=\"016b6077-bfbe-49bd-92c9-d8d59c39c941\" Optional=\"false\" DefinitionOnly=\"false\" IndexedSearch=\"true\" Mnemonic=\"PARTNUMBER\" ValueType=\"string\" UnitType=\"\" ValueLocalized=\"true\"/>" +
        "</Category></Category>";

    private static ContentPartSpec Spec() => new ContentPartSpec
    {
        CategoryXml = OtherPartsXml,
        DataTypeXml = DataTypeXml,
        ThumbnailFile = @"C:\Users\x\Documents\Inventor AI\Content Templates\McMaster-Carr 91290A115.jpg",
        FamilyStringsFile = @"C:\Users\x\Documents\Inventor AI\Content Templates\McMaster-Carr 91290A115.FamilyStrings.en-US.xml",
        FamilyName = "McMaster-Carr 91290A115",
        PartNumber = "91290A115",
        Designation = "M3 x 0.5 x 8 mm",
        Description = "Alloy steel socket head screw",
        Manufacturer = "McMaster-Carr",
        Material = "Steel, Alloy",
        TemplateFile = @"C:\Users\x\Documents\Inventor AI\Content Templates\McMaster-Carr 91290A115.ipt",
    };

    private static void Content_MaterialBlobMatchesInventorFormat()
    {
        // Captured from Inventor 2027 (Custom Content, Plates family).
        const string captured = "BgEBAF4AAABOAEEATQBFAFMACgBNAGEAdABlAHIAaQBhAGwAcwAKAFMAdABlAGUAbAAsACAATQBpAGwAZAAKADEAOgBTAHQAZQBlAGwALAAgAE0AaQBsAGQACgBFAE4ARAAKAAAA";
        Assert(ContentFamilyXml.MaterialBlob("Steel, Mild") == captured, "blob differs from Inventor's");
        Assert(ContentFamilyXml.MaterialFromBlob(captured) == "Steel, Mild", "blob does not decode");
        Assert(ContentFamilyXml.MaterialFromBlob("not base64!") is null, "garbage must decode to null");
    }

    private static void Content_FamilyXmlHasOneRowAndMappedColumns()
    {
        Guid fam = Guid.Parse("11111111-2222-3333-4444-555555555555");
        string xml = ContentFamilyXml.Build(Spec(), Lib, familyId: fam);
        Assert(xml.StartsWith("<?xml version=\"1.0\" encoding=\"utf-16\"?>", StringComparison.Ordinal), "declaration");
        XElement f = XElement.Parse(xml.Substring(xml.IndexOf('<', 1)));
        Assert((string)f.Attribute("InternalName") == fam.ToString(), "family id");
        Assert((string)f.Attribute("Library") == Lib, "library");
        Assert((string)f.Attribute("DisplayName") == "McMaster-Carr 91290A115", "name");
        Assert(f.Descendants("Row").Count() == 1, "one row");
        XElement row = f.Descendants("Row").Single();
        Assert(row.Elements("Cell").Single(c => (string)c.Attribute("ColumnId") == "PARTNUMBER").Value == "91290A115", "part number cell");
        Assert(row.Elements("Cell").Single(c => (string)c.Attribute("ColumnId") == "RID").Value == (string)row.Attribute("RowId"), "RID = RowId");
        string[] columns = f.Descendants("Column").Select(c => (string)c.Attribute("ColumnId")).ToArray();
        Assert(columns.SequenceEqual(new[] { "RID", "Status", "FILENAME", "DESIGNATION", "PARTNUMBER", "MATERIAL", "MEMBER_REVISION" }), "columns: " + string.Join(",", columns));
        // Every template parameter referenced by the map exists in the template.
        string template = (string)f.Descendants("FamilyTemplate").Single().Attribute("Name");
        Assert(template == "McMaster-Carr 91290A115", "template name = file name");
        var ids = f.Descendants("GeneralizedParameter").Select(g => (string)g.Attribute("Id")).ToHashSet();
        foreach (XElement tp in f.Descendants("TemplateParameter"))
        {
            Assert((string)tp.Attribute("TemplateName") == template, "template ref name");
            Assert(ids.Contains((string)tp.Attribute("ParameterId")), "dangling template parameter " + (string)tp.Attribute("ParameterId"));
        }
        // Every mapped column exists.
        foreach (XElement c in f.Descendants("ParamToColumn").Concat(f.Descendants("ColumnToTemplate")))
            Assert(columns.Contains((string)c.Attribute("TableColumn")), "unknown column " + (string)c.Attribute("TableColumn"));
        Assert(f.Descendants("ParamTemplateValue").Any(v => (string)v.Attribute("ConstantValue") == fam.ToString()), "InternalName constant");
        Assert(f.Descendants("ParamToColumn").Count(c => (string)c.Attribute("TableColumn") == "MEMBER_REVISION") == 2, "member revision mapped plain and through DataType");
    }

    private static void Content_FamilyXmlPrunesCategoryPath()
    {
        string xml = ContentFamilyXml.Build(Spec(), Lib);
        XElement f = XElement.Parse(xml.Substring(xml.IndexOf('<', 1)));
        XElement[] tops = f.Element("Categories")!.Elements("Category").ToArray();
        Assert(tops.Length == 2, "category path + DataType");
        Assert((string)tops[0].Attribute("DisplayName") == "Other Parts" && !tops[0].Elements("Category").Any(), "Other Parts without its children");
        Assert(tops[0].Elements("CategoryParameter").Count() == 1, "definition-only parameters kept");
        Assert((string)tops[1].Attribute("Mnemonic") == "DATATYPE" && tops[1].Element("Category") is not null, "DataType / Part");
        Assert(f.Element("Categories")!.Descendants("Category").Concat(tops).All(c => (string)c.Attribute("Library") == Lib), "categories carry the target library");

        XElement shims = ContentFamilyXml.CategoryPath(OtherPartsXml, "0B0B0B0B-0000-0000-0000-000000000001", Lib);
        Assert(ContentFamilyXml.CategoryNames(shims).SequenceEqual(new[] { "Other Parts", "Shims" }), "path to Shims: " + string.Join("/", ContentFamilyXml.CategoryNames(shims)));
        Assert(ContentFamilyXml.RequiredCategoryParameters(shims).Count == 0, "optional size parameter is fine");
    }

    private static void Content_FamilyXmlRefusesRequiredCategoryParameters()
    {
        XElement round = ContentFamilyXml.CategoryPath(OtherPartsXml, Round, Lib);
        Assert(ContentFamilyXml.CategoryNames(round).SequenceEqual(new[] { "Other Parts", "Plates", "Round" }), "path to Round");
        Assert(ContentFamilyXml.RequiredCategoryParameters(round).SequenceEqual(new[] { "Thickness", "Diameter" }), "required: " + string.Join(",", ContentFamilyXml.RequiredCategoryParameters(round)));
        ContentPartSpec s = Spec();
        s.CategoryId = Plates;
        try
        {
            ContentFamilyXml.Build(s, Lib);
            throw new InvalidOperationException("Plates must be refused");
        }
        catch (ArgumentException ex)
        {
            Assert(ex.Message.Contains("Thickness") && ex.Message.Contains("Other Parts / Plates"), ex.Message);
        }
    }

    private static void Content_FamilyXmlHasThumbnailAndStrings()
    {
        ContentPartSpec s = Spec();
        string xml = ContentFamilyXml.Build(s, Lib);
        XElement f = XElement.Parse(xml.Substring(xml.IndexOf('<', 1)));
        Assert((string)f.Element("Thumbnail")!.Element("File")!.Attribute("FullFileName") == s.ThumbnailFile, "thumbnail");
        Assert((string)f.Element("FamilyStrings")!.Element("File")!.Attribute("FullFileName") == s.FamilyStringsFile, "family strings");
        Assert(f.Elements().Select(e => e.Name.LocalName).SequenceEqual(new[] { "FamilyTable", "FamilyTemplates", "ParameterMap", "Categories", "Thumbnail", "FamilyStrings" }), "element order");

        string strings = ContentFamilyXml.FamilyStrings(s);
        Assert(strings.StartsWith("<?xml version=\"1.0\" encoding=\"utf-16\"?>", StringComparison.Ordinal), "strings declaration");
        XElement st = XElement.Parse(strings.Substring(strings.IndexOf('<', 1)));
        Assert((string)st.Element("DisplayName")! == s.FamilyName && (string)st.Element("Description")! == s.Description, "strings names");
        string[] family = f.Descendants("Column").Select(c => (string)c.Attribute("ColumnId")).ToArray();
        Assert(st.Element("Table")!.Elements("ColumnStrings").Select(c => (string)c.Attribute("ColumnId")).SequenceEqual(family), "a ColumnStrings per column");
        Assert((string)st.Descendants("ColumnStrings").Single(c => (string)c.Attribute("ColumnId") == "FILENAME").Element("ColumnwideValue")! == "{PARTNUMBER}", "file name expression");
    }

    private static void Content_FamilyXmlEscapesText()
    {
        ContentPartSpec s = Spec();
        s.Description = "Screw \"<M3>\" & washer";
        string xml = ContentFamilyXml.Build(s, Lib);
        XElement f = XElement.Parse(xml.Substring(xml.IndexOf('<', 1)));
        Assert((string)f.Attribute("Description") == "Screw \"<M3>\" & washer", "round trip of special characters");
        Assert(ContentFamilyXml.FolderName("A/B:C*D") == "A_B_C_D", "folder name sanitised");
    }

    private static void Content_FamilyXmlRejectsBadInput()
    {
        int refused = 0;
        foreach (Action bad in new Action[]
        {
            () => ContentFamilyXml.Build(Spec(), "not-a-guid"),
            () => { var s = Spec(); s.PartNumber = " "; ContentFamilyXml.Build(s, Lib); },
            () => { var s = Spec(); s.TemplateFile = @"C:\x\part.stp"; ContentFamilyXml.Build(s, Lib); },
            () => { var s = Spec(); s.CategoryXml = ""; ContentFamilyXml.Build(s, Lib); },
            () => { var s = Spec(); s.CategoryId = Guid.NewGuid().ToString(); ContentFamilyXml.Build(s, Lib); },
            () => { var s = Spec(); s.DataTypeXml = OtherPartsXml; ContentFamilyXml.Build(s, Lib); },
            () => { var s = Spec(); s.ThumbnailFile = @"C:\x\thumb.png"; ContentFamilyXml.Build(s, Lib); },
            () => ContentFamilyXml.MaterialBlob(""),
        })
        {
            try { bad(); } catch (ArgumentException) { refused++; }
        }
        Assert(refused == 8, $"refused {refused} of 8");
    }

    private const string Config =
        "<ContentCenterConfig><ConfiguredLibraries>" +
        "<Library DisplayName=\"Inventor ISO\" InternalName=\"2558d7ef-04ac-43eb-8a44-e3748e516d14\" IsReadOnly=\"True\" LibraryAttachName=\"Inventor ISO\" ServerName=\"localhost\"/>" +
        "<Library DisplayName=\"Custom Content\" InternalName=\"8d24ac1f-7b83-45c7-8174-f5f0bfde3674\" IsReadOnly=\"True\" LibraryAttachName=\"Custom\" ServerName=\"localhost\"/>" +
        "</ConfiguredLibraries></ContentCenterConfig>";

    private static void Content_WithLibraryAddsReadWriteAndKeepsOthers()
    {
        string updated = ContentFamilyXml.WithLibrary(Config, "Stavros Library", Lib, "Stavros Library");
        Assert(updated is not null, "change expected");
        var libs = ContentFamilyXml.ParseConfiguration(updated);
        Assert(libs.Count == 3, "three libraries");
        Assert(libs.Take(2).All(l => l.ReadOnly), "others stay read-only");
        Assert(libs[2].InternalName == Lib && !libs[2].ReadOnly && libs[2].AttachName == "Stavros Library", "new one read-write");
        Assert(ContentFamilyXml.ParseConfiguration(ContentFamilyXml.WithLibrary("", "S", Lib, "S")).Single().InternalName == Lib, "empty config");
    }

    private static void Content_WithLibrarySwitchesReadOnlyAndIsIdempotent()
    {
        string once = ContentFamilyXml.WithLibrary(Config, "Custom Content", "8d24ac1f-7b83-45c7-8174-f5f0bfde3674", "Custom");
        Assert(once is not null, "read-only -> read-write is a change");
        Assert(!ContentFamilyXml.ParseConfiguration(once).Single(l => l.AttachName == "Custom").ReadOnly, "switched");
        Assert(ContentFamilyXml.WithLibrary(once, "Custom Content", "8D24AC1F-7B83-45C7-8174-F5F0BFDE3674", "Custom") is null, "second call changes nothing (id case-insensitive)");
    }

    private static void Content_ReadLibraryHeaderFindsIdAndName()
    {
        // Same byte layout as a SQLite KnowledgeOption record in an .idcl: key text directly followed by the value.
        string path = Path.Combine(Path.GetTempPath(), "iag-test-" + Guid.NewGuid().ToString("N") + ".idcl");
        try
        {
            byte[] page = new byte[4096];
            byte[] body = Encoding.ASCII.GetBytes("SQLite format 3\0........\x11\r_LibraryId" + Lib + "\0\0\0\x0c\r_LibraryDisplayNameStavros Library\x0f\r\x03%\r_LibraryIcon");
            body.CopyTo(page, 0);
            File.WriteAllBytes(path, page);
            (string id, string name) = ContentLibraryTools.ReadLibraryHeader(path);
            Assert(id == Lib, "id: " + id);
            Assert(name == "Stavros Library", "name: " + name);
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static void Vendor_GuessFromMcMasterFileName()
    {
        VendorPartGuess g = VendorDownload.Guess("91290A115_Alloy Steel Socket Head Screw.STEP", "https://www.mcmaster.com/91290A115/", "McMaster-Carr");
        Assert(g.PartNumber == "91290A115", "pn " + g.PartNumber);
        Assert(g.Description == "Alloy Steel Socket Head Screw", "desc " + g.Description);
        Assert(g.Manufacturer == "McMaster-Carr" && g.Family == "McMaster-Carr 91290A115", "family " + g.Family);
        // Same file name downloaded from elsewhere is still recognised as McMaster's.
        Assert(VendorDownload.Guess("5234K61_Hose_Clamp.step", null, null).Manufacturer == "McMaster-Carr", "manufacturer from file name");
    }

    private static void Vendor_GuessFromUrlAndTitle()
    {
        VendorPartGuess g = VendorDownload.Guess("download.stp", "https://www.mcmaster.com/products/screws/91290A115/", "Alloy Steel Socket Head Screw | McMaster-Carr");
        Assert(g.PartNumber == "91290A115" && g.Description == "Alloy Steel Socket Head Screw", g.PartNumber + " / " + g.Description);
        VendorPartGuess t = VendorDownload.Guess("SKF_6204-2RSH.stp", "https://www.traceparts.com/en/product/skf-deep-groove-ball-bearing?Product=10-123", "Deep groove ball bearings 6204-2RSH - TraceParts");
        Assert(t.PartNumber == "SKF_6204-2RSH" && t.Manufacturer == "" && t.Family == "SKF_6204-2RSH", "traceparts " + t.Family);
        Assert(t.Description == "Deep groove ball bearings 6204-2RSH", "title " + t.Description);
        Assert(VendorDownload.Vendor("not a url") == "" && VendorDownload.Vendor("https://mcmaster.com/x") == "McMaster-Carr", "vendor");
    }

    private static void Vendor_FileTypesAndFreePath()
    {
        Assert(VendorDownload.IsCad("a.STEP") && VendorDownload.IsCad("a.stp") && VendorDownload.IsCad("a.ipt") && !VendorDownload.IsCad("a.zip"), "cad types");
        Assert(VendorDownload.IsCadOrZip("a.zip") && !VendorDownload.IsCadOrZip("a.pdf"), "zip");
        string dir = Path.Combine(Path.GetTempPath(), "iag-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string first = VendorDownload.FreePath(dir, "x*y.stp");
            Assert(Path.GetFileName(first) == "x_y.stp", first);
            File.WriteAllText(first, "");
            Assert(Path.GetFileName(VendorDownload.FreePath(dir, "x*y.stp")) == "x_y (2).stp", "second name");
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }
}

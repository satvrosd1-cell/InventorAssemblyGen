using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using InventorAssemblyGen.AddIn.Bridge;
using ToolException = InventorAssemblyGen.AddIn.Bridge.ToolException;

namespace InventorAssemblyGen.Core.Tests;

/// <summary>Planning of the sheet metal tools against a fake Inventor (nothing is applied).</summary>
internal static class SheetMetalTests
{
    public static int RunAll()
    {
        int failures = 0;
        var tests = new (string Name, Action Body)[]
        {
            (nameof(SheetMetal_ToolsRefuseAPartThatIsNotSheetMetal), SheetMetal_ToolsRefuseAPartThatIsNotSheetMetal),
            (nameof(SheetMetal_ConvertThenFaceFlangeFlatPatternPlanInOneBatch), SheetMetal_ConvertThenFaceFlangeFlatPatternPlanInOneBatch),
            (nameof(SheetMetal_FlangeValidatesAngleAndThickness), SheetMetal_FlangeValidatesAngleAndThickness),
            (nameof(SheetMetal_DxfExportNeedsSheetMetalPart), SheetMetal_DxfExportNeedsSheetMetalPart),
            (nameof(Drawing_PartDrawingPlansWithDefaults), Drawing_PartDrawingPlansWithDefaults),
            (nameof(Drawing_RejectsBadOptions), Drawing_RejectsBadOptions),
            (nameof(Fastener_RejectsBadArguments), Fastener_RejectsBadArguments),
            (nameof(Weld_RejectsBadArguments), Weld_RejectsBadArguments),
            (nameof(Weld_FilletNeedsAWeldment), Weld_FilletNeedsAWeldment),
            (nameof(Weld_FilletPlansARealWeldWithoutFiles), Weld_FilletPlansARealWeldWithoutFiles),
            (nameof(Weld_FilletIntermittentAndThroatArguments), Weld_FilletIntermittentAndThroatArguments),
            (nameof(Weld_SymbolOnExistingBeads), Weld_SymbolOnExistingBeads),
        };
        foreach (var (name, body) in tests)
        {
            Func<object, IModelBackend> saved = CreatePolicy.BackendFactory;
            try
            {
                body();
                Console.WriteLine($"PASS {name}");
            }
            catch (Exception ex)
            {
                failures++;
                Console.WriteLine($"FAIL {name}: {ex.GetType().Name}: {ex.Message}");
            }
            finally
            {
                CreatePolicy.BackendFactory = saved;
            }
        }
        return failures;
    }

    private static readonly string Folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Inventor AI");
    private static readonly string PartPath = Path.Combine(Folder, "sm-test-plate.ipt");

    /// <summary>One loaded part with the given names per category ("feature", "sketch", "subtype").</summary>
    private sealed class FakeBackend : IModelBackend
    {
        private readonly object _doc = new object();
        public readonly Dictionary<string, string[]> Names_ = new();
        public string Path_ = PartPath;
        public string Kind_ = "part";

        public object FindLoaded(string fullPath) => string.Equals(fullPath, Path_, StringComparison.OrdinalIgnoreCase) ? _doc : null;
        public string KindOf(object document) => Kind_;
        public ICollection<string> Names(object document, string category) =>
            Names_.TryGetValue(category, out string[] n) ? n.ToList() : new List<string>();
        public bool IsDirty(object document) => false;
        public IDisposable Silent() => throw new NotSupportedException();
        public object CreateDocument(bool assembly, bool visible) => throw new NotSupportedException();
        public object Open(string path, bool visible) => throw new NotSupportedException();
        public void SaveAs(object document, string path, bool copy) => throw new NotSupportedException();
        public void Save(object document) => throw new NotSupportedException();
        public void Close(object document) => throw new NotSupportedException();
        public object StartGlobalTransaction(object anchor, string name) => throw new NotSupportedException();
        public int TransactionId(object transaction) => throw new NotSupportedException();
        public void EndTransaction(object transaction) => throw new NotSupportedException();
        public void AbortTransaction(object transaction) => throw new NotSupportedException();
        public int? LastCommittedTransactionId() => null;
        public void UndoLast() => throw new NotSupportedException();
        public JsonObject Model(string op, object document, JsonObject exec, object related) => throw new NotSupportedException();
        public JsonObject ExistingTool(string tool, JsonObject arguments, IReadOnlyDictionary<string, object> batchDocuments) => throw new NotSupportedException();
        public void Export(string format, object document, string path) => throw new NotSupportedException();
        public string ResolveContentCenterRow(string[] categoryPath, string family, IReadOnlyList<(string Column, string Value)> row) => throw new NotSupportedException();
    }

    private static FakeBackend Use(params (string Category, string[] Names)[] names)
    {
        var fake = new FakeBackend();
        foreach (var (category, list) in names)
            fake.Names_[category] = list;
        CreatePolicy.BackendFactory = _ => fake;
        return fake;
    }

    private static void Plan(params (string Tool, JsonObject Args)[] ops) =>
        CreateTools.BuildPlan(null, ops.Length == 1 ? ops[0].Tool : "batch_apply", ops.ToList(), "global");

    private static JsonObject J(string json) => JsonNode.Parse(json.Replace('\'', '"'))!.AsObject();

    private static string Doc => PartPath.Replace("\\", "\\\\");

    private static string ExpectError(Action action)
    {
        try
        {
            action();
        }
        catch (ToolException ex)
        {
            return ex.Message;
        }
        throw new Exception("Expected a ToolException.");
    }

    private static void SheetMetal_ToolsRefuseAPartThatIsNotSheetMetal()
    {
        Use(("feature", new[] { "Extrusion1" }), ("sketch", new[] { "S1" }));
        string m = ExpectError(() => Plan(("sheet_metal_face", J($"{{'document':'{Doc}','sketch':'S1'}}"))));
        Assert(m.Contains("needs a sheet metal part") && m.Contains("sheet_metal_convert"), m);
        m = ExpectError(() => Plan(("sheet_metal_flange", J($"{{'document':'{Doc}','edges':{{'box_cm':[0,0,0,1,1,1]}},'height_cm':2}}"))));
        Assert(m.Contains("needs a sheet metal part"), m);
    }

    private static void SheetMetal_ConvertThenFaceFlangeFlatPatternPlanInOneBatch()
    {
        Use(("sketch", new[] { "Base" }));
        Plan(
            ("sheet_metal_convert", J($"{{'document':'{Doc}','thickness_cm':0.2}}")),
            ("sheet_metal_face", J($"{{'document':'{Doc}','sketch':'Base','name':'Plate'}}")),
            ("sheet_metal_flange", J($"{{'document':'{Doc}','edges':{{'box_cm':[0,3.9,0.1,6,4.1,0.3]}},'height_cm':3,'name':'Lip'}}")),
            ("sheet_metal_flat_pattern", J($"{{'document':'{Doc}'}}")));
    }

    private static void SheetMetal_FlangeValidatesAngleAndThickness()
    {
        Use(("subtype", new[] { CreateTools.SheetMetalTag }), ("feature", new[] { "Face1" }));
        string m = ExpectError(() => Plan(("sheet_metal_flange", J($"{{'document':'{Doc}','edges':{{'box_cm':[0,0,0,1,1,1]}},'height_cm':2,'angle_deg':200}}"))));
        Assert(m.Contains("angle_deg"), m);
        m = ExpectError(() => Plan(("sheet_metal_convert", J($"{{'document':'{Doc}','thickness_cm':8}}"))));
        Assert(m.Contains("thickness_cm"), m);
    }

    private static void SheetMetal_DxfExportNeedsSheetMetalPart()
    {
        Use(("feature", new[] { "Extrusion1" }));
        string dxf = Path.Combine(Folder, "sm-test-plate.dxf").Replace("\\", "\\\\");
        string m = ExpectError(() => Plan(("export_model", J($"{{'document':'{Doc}','format':'dxf','path':'{dxf}'}}"))));
        Assert(m.Contains("needs a sheet metal part"), m);
    }

    private static string Dwg => Path.Combine(Folder, "sm-test-plate.idw").Replace("\\", "\\\\");

    private static void Drawing_PartDrawingPlansWithDefaults()
    {
        Use(("subtype", new[] { CreateTools.SheetMetalTag }), ("feature", new[] { "Face1" }));
        string pdf = Path.Combine(Folder, "sm-test-plate.pdf").Replace("\\", "\\\\");
        Plan(("create_drawing", J($"{{'document':'{Doc}','path':'{Dwg}','flat_pattern_view':true,'pdf_path':'{pdf}'}}")));
        Plan(("create_drawing", J($"{{'document':'{Doc}','path':'{Dwg}','sheet_size':'a4','projected_views':['left','bottom'],'scale':0.5,'style':'shaded'}}")));
    }

    private static void Drawing_RejectsBadOptions()
    {
        Use(("feature", new[] { "Extrusion1" }));
        string m = ExpectError(() => Plan(("create_drawing", J($"{{'document':'{Doc}','path':'{Dwg}','parts_list':true}}"))));
        Assert(m.Contains("need an assembly"), m);
        m = ExpectError(() => Plan(("create_drawing", J($"{{'document':'{Doc}','path':'{Dwg}','projected_views':['left','right']}}"))));
        Assert(m.Contains("at most one of left/right"), m);
        m = ExpectError(() => Plan(("create_drawing", J($"{{'document':'{Doc}','path':'{Dwg}','sheet_size':'B2'}}"))));
        Assert(m.Contains("sheet_size"), m);
        m = ExpectError(() => Plan(("create_drawing", J($"{{'document':'{Doc}','path':'{Dwg}','flat_pattern_view':true}}"))));
        Assert(m.Contains("needs a sheet metal part"), m);
        m = ExpectError(() => Plan(("create_drawing", J($"{{'document':'{Doc}','path':'{Dwg}','scale':0}}"))));
        Assert(m.Contains("scale"), m);
    }

    private static void Fastener_RejectsBadArguments()
    {
        Use(("feature", new[] { "Extrusion1" }));
        string m = ExpectError(() => Plan(("insert_fastener", J($"{{'assembly':'{Doc}','kind':'hex_bolt','diameter_mm':8,'length_mm':30,'name':'B','target_occurrence':'P','target_edge_box_cm':[0,0,0,1,1,1]}}"))));
        Assert(m.Contains("not an assembly") || m.Contains(".iam"), m);
        string asmPath = Path.Combine(Folder, "fastener-unit.iam").Replace("\\", "\\\\");
        m = ExpectError(() => Plan(("insert_fastener", J($"{{'assembly':'{asmPath}','kind':'rivet','name':'B','target_occurrence':'P','target_edge_box_cm':[0,0,0,1,1,1]}}"))));
        Assert(m.Contains("kind") || m.Contains("not loaded"), m);
        m = ExpectError(() => Plan(("add_bolted_connection", J($"{{'assembly':'{asmPath}','diameter_mm':7,'name':'J','top_occurrence':'A','top_edge_box_cm':[0,0,0,1,1,1],'bottom_occurrence':'A','bottom_edge_box_cm':[0,0,0,1,1,1]}}"))));
        Assert(m.Contains("diameter_mm") || m.Contains("not loaded"), m);
    }

    private static void Weld_RejectsBadArguments()
    {
        Use(("feature", new[] { "Extrusion1" }));
        string m = ExpectError(() => Plan(("convert_to_weldment", J($"{{'assembly':'{Doc}'}}"))));
        Assert(m.Contains("not an assembly") || m.Contains(".iam"), m);
        m = ExpectError(() => Plan(("add_fillet_weld", J($"{{'assembly':'{Doc}','occurrence':'P','edge_box_cm':[0,0,0,1,1,1],'name':'W1'}}"))));
        Assert(m.Contains("not an assembly") || m.Contains(".iam"), m);
        string asmPath = Path.Combine(Folder, "weld-unit.iam").Replace("\\", "\\\\");
        m = ExpectError(() => Plan(("add_fillet_weld", J($"{{'assembly':'{asmPath}','occurrence':'P','edge_box_cm':[0,0,0,1,1],'name':'W1'}}"))));
        Assert(m.Contains("edge_box_cm") || m.Contains("not loaded"), m);
        m = ExpectError(() => Plan(("add_frame_member", J($"{{'assembly':'{Doc}','name':'M1','category':'Angles','family':'X','row':{{'Designation':'1'}},'start_cm':[0,0,0],'end_cm':[10,0,0]}}"))));
        Assert(m.Contains("not an assembly") || m.Contains(".iam"), m);
        m = ExpectError(() => Plan(("frame_end_cut", J($"{{'assembly':'{asmPath}','occurrence':'A','other_occurrence':'A','mode':'mitre'}}"))));
        Assert(m.Contains("different") || m.Contains("not loaded") || m.Contains("no occurrence"), m);
    }

    private static readonly string WeldAsmPath = Path.Combine(Folder, "weld-test", "fillet-unit.iam");

    private static FakeBackend UseWeldAssembly(bool weldment)
    {
        FakeBackend fake = weldment
            ? Use(("occurrence", new[] { "Base", "Upright" }), ("subtype", new[] { CreateTools.WeldmentTag }))
            : Use(("occurrence", new[] { "Base", "Upright" }));
        fake.Path_ = WeldAsmPath;
        fake.Kind_ = "assembly";
        return fake;
    }

    private static string WeldAsm => WeldAsmPath.Replace("\\", "\\\\");

    private static void Weld_FilletNeedsAWeldment()
    {
        UseWeldAssembly(weldment: false);
        string m = ExpectError(() => Plan(("add_fillet_weld", J($"{{'assembly':'{WeldAsm}','occurrence':'Upright'}}"))));
        Assert(m.Contains("not a weldment") && m.Contains("convert_to_weldment"), m);

        UseWeldAssembly(weldment: true);
        m = ExpectError(() => Plan(("add_fillet_weld", J($"{{'assembly':'{WeldAsm}','occurrence':'Nope'}}"))));
        Assert(m.Contains("no occurrence named 'Nope'"), m);
        m = ExpectError(() => Plan(("add_fillet_weld", J($"{{'assembly':'{WeldAsm}','occurrence':'Upright','leg_mm':0.5}}"))));
        Assert(m.Contains("leg_mm"), m);
    }

    private static void Weld_FilletPlansARealWeldWithoutFiles()
    {
        UseWeldAssembly(weldment: true);
        WritePlan plan = CreateTools.BuildPlan(null, "add_fillet_weld",
            new List<(string, JsonObject)> { ("add_fillet_weld", J($"{{'assembly':'{WeldAsm}','occurrence':'Upright','leg_mm':6,'name':'W1'}}")) }, "global");
        Assert(plan.Summary.Contains("Welds group") && plan.Summary.Contains("'W1'") && plan.Summary.Contains("6 mm"), plan.Summary);
        string preview = plan.Preview.ToJsonString();
        Assert(preview.Contains("\"filesWritten\":[]"), preview);
        Assert(!preview.Contains(".ipt") && !preview.Contains("grounded"), preview);

        // An edge box is optional but must still have six numbers when given.
        string m = ExpectError(() => Plan(("add_fillet_weld", J($"{{'assembly':'{WeldAsm}','occurrence':'Upright','edge_box_cm':[0,0,0,1,1]}}"))));
        Assert(m.Contains("edge_box_cm"), m);
        Plan(("add_fillet_weld", J($"{{'assembly':'{WeldAsm}','occurrence':'Upright','edge_box_cm':[7,7,0,13,13,2]}}")));
    }

    private static void Weld_FilletIntermittentAndThroatArguments()
    {
        UseWeldAssembly(weldment: true);
        WritePlan plan = CreateTools.BuildPlan(null, "add_fillet_weld", new List<(string, JsonObject)>
        {
            ("add_fillet_weld", J($"{{'assembly':'{WeldAsm}','occurrence':'Upright','throat_mm':3,'intermittent_length_mm':50,'intermittent_gap_mm':50,'staggered':true}}"))
        }, "global");
        string preview = plan.Preview.ToJsonString();
        Assert(preview.Contains("\"leg_mm\":4.243") && preview.Contains("\"intermittent_pitch_mm\":100") && preview.Contains("\"staggered\":true"), preview);
        Assert(plan.Summary.Contains("50 mm every 100 mm staggered"), plan.Summary);

        string m = ExpectError(() => Plan(("add_fillet_weld", J($"{{'assembly':'{WeldAsm}','occurrence':'Upright','leg_mm':5,'throat_mm':3}}"))));
        Assert(m.Contains("either"), m);
        m = ExpectError(() => Plan(("add_fillet_weld", J($"{{'assembly':'{WeldAsm}','occurrence':'Upright','intermittent_length_mm':50,'intermittent_pitch_mm':40}}"))));
        Assert(m.Contains("pitch"), m);
        m = ExpectError(() => Plan(("add_fillet_weld", J($"{{'assembly':'{WeldAsm}','occurrence':'Upright','staggered':true}}"))));
        Assert(m.Contains("intermittent"), m);
        m = ExpectError(() => Plan(("add_fillet_weld", J($"{{'assembly':'{WeldAsm}','occurrence':'Upright','gap_mm':5}}"))));
        Assert(m.Contains("gap_mm"), m);
        m = ExpectError(() => Plan(("add_fillet_weld", J($"{{'assembly':'{WeldAsm}','occurrence':'Upright','contour':'convex'}}"))));
        Assert(m.Contains("contour"), m);
    }

    private static void Weld_SymbolOnExistingBeads()
    {
        UseWeldAssembly(weldment: true);
        WritePlan plan = CreateTools.BuildPlan(null, "add_welding_symbol", new List<(string, JsonObject)>
        {
            ("add_welding_symbol", J($"{{'assembly':'{WeldAsm}','beads':['S-1|S-2','T-1'],'size':'3','number':'n','length':'50','spacing':'50','stagger':'iso','tail_note':'ISO 5817-C'}}"))
        }, "global");
        string preview = plan.Preview.ToJsonString();
        Assert(preview.Contains("[\"S-1\",\"S-2\"]") && preview.Contains("[\"T-1\"]") && preview.Contains("\"stagger\":\"iso\"") && preview.Contains("\"identification_line\":\"below\""), preview);
        Assert(plan.Summary.Contains("2 model welding symbol(s) 'a3 nx50 (50)' iso stagger, tail 'ISO 5817-C'"), plan.Summary);

        string m = ExpectError(() => Plan(("add_welding_symbol", J($"{{'assembly':'{WeldAsm}','beads':['A|B|C'],'size':'3'}}"))));
        Assert(m.Contains("'A|B'"), m);
        m = ExpectError(() => Plan(("add_welding_symbol", J($"{{'assembly':'{WeldAsm}','beads':['A'],'size':'3','stagger':'zigzag'}}"))));
        Assert(m.Contains("stagger"), m);
        m = ExpectError(() => Plan(("add_welding_symbol", J($"{{'assembly':'{WeldAsm}','beads':['A']}}"))));
        Assert(m.Contains("size"), m);
        m = ExpectError(() => Plan(("add_welding_symbol", J($"{{'assembly':'{WeldAsm}','size':'3'}}"))));
        Assert(m.Contains("beads"), m);
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition)
            throw new Exception(message);
    }
}

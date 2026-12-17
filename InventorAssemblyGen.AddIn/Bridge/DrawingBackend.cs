// Inventor calls of create_drawing (planning: DrawingPlanners.cs). Builds a new drawing of a part or
// assembly from the metric ISO template: base view, projected and iso views laid out on a 2 x 2 grid that
// follows the standard's projection angle, a parts list at the top right, balloons on the base view,
// optional retrieved model dimensions and a flat pattern sheet for sheet metal, then saves it.
#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using InventorAssemblyGen.Core.Mcp.Bridge;
using Inv = Inventor;
using static InventorAssemblyGen.AddIn.Bridge.InvHelp;

namespace InventorAssemblyGen.AddIn.Bridge
{
    internal sealed partial class InventorModelBackend
    {
        private const double SheetMarginCm = 1.0;

        /// <summary>Standard drawing scales, largest first (2 = 2:1, 0.5 = 1:2).</summary>
        private static readonly double[] StandardScales =
            { 20, 10, 5, 4, 2, 1, 0.5, 0.4, 0.25, 0.2, 0.1, 0.05, 0.04, 0.02, 0.01, 0.005, 0.002, 0.001 };

        private JsonObject CreateDrawing(object model, JsonObject x)
        {
            string path = (string)x["path"]!;
            var warnings = new JsonArray();
            var dd = (Inv.DrawingDocument)_app.Documents.Add(Inv.DocumentTypeEnum.kDrawingDocumentObject,
                DrawingTemplate(path.EndsWith(".dwg", StringComparison.OrdinalIgnoreCase)), true);
            try
            {
                Inv.TransientGeometry tg = _app.TransientGeometry;
                Inv.Sheet sheet = dd.Sheets[1];
                sheet.Size = SheetSize((string)x["sheet_size"]!);
                sheet.Orientation = Inv.PageOrientationTypeEnum.kLandscapePageOrientation;
                double w = sheet.Width, h = sheet.Height;
                var doc = (Inv._Document)model;
                bool assembly = doc.DocumentType == Inv.DocumentTypeEnum.kAssemblyDocumentObject;

                Inv.DrawingViewStyleEnum style = ViewStyle((string)x["style"]!);
                Inv.DrawingView baseView = sheet.DrawingViews.AddBaseView(doc, tg.CreatePoint2d(w / 3, h / 2), 1.0,
                    Orientation((string)x["base_view"]!), style);

                // Parts list first: its width decides how much of the sheet is left for the views.
                double viewsRight = w - SheetMarginCm;
                int rows = 0;
                if ((bool)x["parts_list"]!)
                {
                    Inv.PartsList pl = sheet.PartsLists.Add(baseView, tg.CreatePoint2d(w - SheetMarginCm, h - SheetMarginCm),
                        Inv.PartsListLevelEnum.kStructured);
                    Inv.Box2d box = pl.RangeBox;
                    Inv.Point2d pos = pl.Position;
                    pl.Position = tg.CreatePoint2d(pos.X + (w - SheetMarginCm - box.MaxPoint.X), pos.Y + (h - SheetMarginCm - box.MaxPoint.Y));
                    viewsRight = pl.RangeBox.MinPoint.X - 0.5;
                    rows = pl.PartsListRows.Count;
                }

                double viewsBottom = SheetMarginCm + TitleBlockHeight(sheet);
                double viewsLeft = 2.0, viewsTop = h - SheetMarginCm;
                double colW = (viewsRight - viewsLeft) / 2, rowH = (viewsTop - viewsBottom) / 2;
                if (colW < 3 || rowH < 3)
                    throw new ToolException($"The {(string)x["sheet_size"]!} sheet has no room for the views next to the parts list and title block; use a larger sheet_size.");

                double scale = x["scale"] is null
                    ? FitScale(ModelExtentCm(doc), Math.Min(colW, rowH) * 0.8)
                    : (double)x["scale"]!;
                baseView.Scale = scale;

                // Where each projection goes relative to the base view (first angle mirrors third angle).
                bool firstAngle = false;
                try { firstAngle = dd.StylesManager.ActiveStandardStyle.FirstAngleProjection; } catch { }
                List<string> projected = ((JsonArray)x["projected_views"]!).Select(n => (string)n!).ToList();
                string? horizontal = projected.FirstOrDefault(v => v is "left" or "right");
                string? vertical = projected.FirstOrDefault(v => v is "top" or "bottom");
                int hSide = horizontal is null ? 1 : ((horizontal == "right") != firstAngle ? 1 : -1);   // +1 = right of base
                int vSide = vertical is null ? -1 : ((vertical == "top") != firstAngle ? 1 : -1);        // +1 = above base
                int baseCol = hSide == 1 ? 0 : 1, baseRow = vSide == 1 ? 1 : 0;                          // row 0 = top

                Inv.Point2d Cell(int col, int row) => tg.CreatePoint2d(viewsLeft + colW * (col + 0.5), viewsTop - rowH * (row + 0.5));
                baseView.Position = Cell(baseCol, baseRow);

                var views = new JsonArray { "base:" + (string)x["base_view"]! };
                if (horizontal is not null)
                {
                    sheet.DrawingViews.AddProjectedView(baseView, Cell(1 - baseCol, baseRow), style);
                    views.Add(horizontal);
                }
                if (vertical is not null)
                {
                    sheet.DrawingViews.AddProjectedView(baseView, Cell(baseCol, 1 - baseRow), style);
                    views.Add(vertical);
                }
                if (projected.Contains("iso"))
                {
                    sheet.DrawingViews.AddProjectedView(baseView, Cell(1 - baseCol, 1 - baseRow), Inv.DrawingViewStyleEnum.kShadedDrawingViewStyle);
                    views.Add("iso");
                }

                int balloons = 0;
                if ((bool)x["balloons"]!)
                    balloons = AddBalloons(sheet, baseView, (Inv.AssemblyDocument)doc, warnings);

                int dims = 0;
                if ((bool)x["retrieve_dimensions"]!)
                {
                    try
                    {
                        dims = sheet.DrawingDimensions.GeneralDimensions.Retrieve(baseView).Count;
                    }
                    catch (Exception ex)
                    {
                        warnings.Add("Model dimensions could not be retrieved: " + ex.Message);
                    }
                }

                JsonObject? flat = null;
                if ((bool)x["flat_pattern_view"]!)
                    flat = AddFlatPatternSheet(dd, doc, (string)x["sheet_size"]!);
                sheet.Activate();

                dd.SaveAs(path, false);
                var result = new JsonObject
                {
                    ["sheet"] = (string)x["sheet_size"]!,
                    ["projection"] = firstAngle ? "first angle" : "third angle",
                    ["scale"] = ScaleText(scale),
                    ["views"] = views,
                    ["partsListRows"] = rows,
                    ["balloons"] = balloons,
                    ["dimensions"] = dims,
                    ["warnings"] = warnings
                };
                if (flat is not null)
                    result["flatPatternSheet"] = flat;
                return result;
            }
            catch
            {
                try { dd.Close(true); } catch { }
                throw;
            }
        }

        private string DrawingTemplate(bool dwg)
        {
            string? iso = Safe(() => _app.FileManager.GetTemplateFile(Inv.DocumentTypeEnum.kDrawingDocumentObject,
                Inv.SystemOfMeasureEnum.kMetricSystemOfMeasure, Inv.DraftingStandardEnum.kISO_DraftingStandard), null);
            if (!string.IsNullOrEmpty(iso))
            {
                string wanted = Path.ChangeExtension(iso, dwg ? ".dwg" : ".idw");
                if (File.Exists(wanted))
                    return wanted;
            }
            return string.Empty;   // Inventor's default drawing template
        }

        private static Inv.DrawingSheetSizeEnum SheetSize(string size) => size switch
        {
            "A4" => Inv.DrawingSheetSizeEnum.kA4DrawingSheetSize,
            "A2" => Inv.DrawingSheetSizeEnum.kA2DrawingSheetSize,
            "A1" => Inv.DrawingSheetSizeEnum.kA1DrawingSheetSize,
            "A0" => Inv.DrawingSheetSizeEnum.kA0DrawingSheetSize,
            _ => Inv.DrawingSheetSizeEnum.kA3DrawingSheetSize
        };

        private static Inv.ViewOrientationTypeEnum Orientation(string view) => view switch
        {
            "back" => Inv.ViewOrientationTypeEnum.kBackViewOrientation,
            "top" => Inv.ViewOrientationTypeEnum.kTopViewOrientation,
            "bottom" => Inv.ViewOrientationTypeEnum.kBottomViewOrientation,
            "left" => Inv.ViewOrientationTypeEnum.kLeftViewOrientation,
            "right" => Inv.ViewOrientationTypeEnum.kRightViewOrientation,
            _ => Inv.ViewOrientationTypeEnum.kFrontViewOrientation
        };

        private static Inv.DrawingViewStyleEnum ViewStyle(string style) => style switch
        {
            "hidden_line" => Inv.DrawingViewStyleEnum.kHiddenLineDrawingViewStyle,
            "shaded" => Inv.DrawingViewStyleEnum.kShadedDrawingViewStyle,
            _ => Inv.DrawingViewStyleEnum.kHiddenLineRemovedDrawingViewStyle
        };

        private static double TitleBlockHeight(Inv.Sheet sheet)
        {
            try
            {
                dynamic? tb = sheet.TitleBlock;
                if (tb is null)
                    return 0;
                Inv.Box2d box = tb.RangeBox;
                return Math.Max(0, box.MaxPoint.Y - box.MinPoint.Y) + 0.5;
            }
            catch
            {
                return 6.0;
            }
        }

        private static double ModelExtentCm(Inv._Document doc)
        {
            dynamic cd = ((dynamic)doc).ComponentDefinition;
            Inv.Box box = cd.RangeBox;
            return Math.Max(box.MaxPoint.X - box.MinPoint.X, Math.Max(box.MaxPoint.Y - box.MinPoint.Y, box.MaxPoint.Z - box.MinPoint.Z));
        }

        internal static double FitScale(double extentCm, double roomCm)
        {
            if (extentCm <= 1e-6)
                return 1;
            foreach (double s in StandardScales)
                if (extentCm * s <= roomCm)
                    return s;
            return StandardScales[StandardScales.Length - 1];
        }

        internal static string ScaleText(double scale)
        {
            string N(double v) => v.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
            return scale >= 1 ? N(scale) + ":1" : "1:" + N(1 / scale);
        }

        /// <summary>
        /// One balloon per distinct component, attached to a curve of its first visible occurrence that no
        /// earlier balloon uses, and placed outside the view on the ray from the view centre through that
        /// point, turned in 15 degree steps until it is clear of the other balloons.
        /// </summary>
        private int AddBalloons(Inv.Sheet sheet, Inv.DrawingView view, Inv.AssemblyDocument asm, JsonArray warnings)
        {
            Inv.TransientGeometry tg = _app.TransientGeometry;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var attached = new List<(double X, double Y)>();
            var placed = new List<(double X, double Y)>();
            Inv.Point2d c = view.Center;
            double reach = Math.Max(view.Width, view.Height) / 2 + 1.5;
            const double clear = 1.4;
            int count = 0;
            foreach (Inv.ComponentOccurrence occ in asm.ComponentDefinition.Occurrences)
            {
                string key = Safe(() => ((Inv._Document)occ.Definition.Document).FullFileName, occ.Name);
                if (!seen.Add(key))
                    continue;
                // Parts the parts list leaves out (phantom/reference, e.g. weld beads and a weldment's
                // internal bead occurrence) would get balloons with no item number.
                Inv.BOMStructureEnum bom = Safe(() => occ.BOMStructure, Inv.BOMStructureEnum.kDefaultBOMStructure);
                if (bom == Inv.BOMStructureEnum.kPhantomBOMStructure || bom == Inv.BOMStructureEnum.kReferenceBOMStructure ||
                    occ.Name.StartsWith("_Weldbead", StringComparison.OrdinalIgnoreCase))
                    continue;
                try
                {
                    Inv.DrawingCurvesEnumerator curves = view.get_DrawingCurves(occ);
                    if (curves.Count == 0)
                    {
                        warnings.Add($"No balloon for '{occ.Name}': it is not visible in the base view.");
                        continue;
                    }
                    Inv.DrawingCurve? curve = null;
                    Inv.Point2d? p = null;
                    for (int i = 1; i <= curves.Count && i <= 50; i++)
                    {
                        Inv.DrawingCurve candidate = curves[i];
                        Inv.Point2d? q = Safe(() => candidate.MidPoint, null) ?? Safe(() => candidate.StartPoint, null) ?? Safe(() => candidate.CenterPoint, null);
                        if (q is null)
                            continue;
                        curve ??= candidate;
                        p ??= q;
                        if (attached.All(a => Distance(a.X, a.Y, q.X, q.Y) > 0.3))
                        {
                            curve = candidate;
                            p = q;
                            break;
                        }
                    }
                    if (curve is null || p is null)
                    {
                        warnings.Add($"No balloon for '{occ.Name}': none of its curves has a point to attach to.");
                        continue;
                    }
                    double angle = Math.Atan2(p.Y - c.Y, p.X - c.X);
                    if (Math.Abs(p.X - c.X) < 1e-6 && Math.Abs(p.Y - c.Y) < 1e-6)
                        angle = Math.PI / 4;
                    (double X, double Y) spot = (c.X + Math.Cos(angle) * reach, c.Y + Math.Sin(angle) * reach);
                    for (int step = 1; step < 24 && placed.Any(b => Distance(b.X, b.Y, spot.X, spot.Y) < clear); step++)
                    {
                        double turn = (step + 1) / 2 * (Math.PI / 12) * (step % 2 == 1 ? 1 : -1);
                        spot = (c.X + Math.Cos(angle + turn) * reach, c.Y + Math.Sin(angle + turn) * reach);
                    }
                    Inv.ObjectCollection leader = _app.TransientObjects.CreateObjectCollection();
                    leader.Add(tg.CreatePoint2d(spot.X, spot.Y));
                    leader.Add(sheet.CreateGeometryIntent(curve, p));
                    sheet.Balloons.Add(leader);
                    attached.Add((p.X, p.Y));
                    placed.Add(spot);
                    count++;
                }
                catch (Exception ex)
                {
                    warnings.Add($"No balloon for '{occ.Name}': {ex.Message}");
                }
            }
            return count;
        }

        private static double Distance(double x1, double y1, double x2, double y2) => Math.Sqrt((x1 - x2) * (x1 - x2) + (y1 - y2) * (y1 - y2));

        private JsonObject AddFlatPatternSheet(Inv.DrawingDocument dd, Inv._Document doc, string size)
        {
            Inv.TransientGeometry tg = _app.TransientGeometry;
            var cd = (Inv.SheetMetalComponentDefinition)((Inv.PartDocument)doc).ComponentDefinition;
            if (!cd.HasFlatPattern)
            {
                cd.Unfold();
                cd.FlatPattern.ExitEdit();
            }
            Inv.Sheet sheet = dd.Sheets.Add(SheetSize(size), Inv.PageOrientationTypeEnum.kLandscapePageOrientation, "Flat pattern");
            // A new sheet has no format: give it the border and title block of the first sheet.
            try { sheet.AddDefaultBorder(); } catch { }
            try { Inv.TitleBlock? first = dd.Sheets[1].TitleBlock; if (first is not null) sheet.AddTitleBlock(first.Definition); } catch { }
            double w = sheet.Width, h = sheet.Height;
            double extent = Math.Max(cd.FlatPattern.Length, cd.FlatPattern.Width);
            double scale = FitScale(extent, Math.Min(w, h - TitleBlockHeight(sheet)) * 0.7);
            Inv.NameValueMap options = _app.TransientObjects.CreateNameValueMap();
            options.Add("SheetMetalFoldedModel", false);
            sheet.DrawingViews.AddBaseView(doc, tg.CreatePoint2d(w * 0.4, h * 0.55), scale,
                Inv.ViewOrientationTypeEnum.kDefaultViewOrientation, Inv.DrawingViewStyleEnum.kHiddenLineRemovedDrawingViewStyle,
                string.Empty, null, options);
            return new JsonObject
            {
                ["scale"] = ScaleText(scale),
                ["length_cm"] = cd.FlatPattern.Length,
                ["width_cm"] = cd.FlatPattern.Width
            };
        }
    }
}

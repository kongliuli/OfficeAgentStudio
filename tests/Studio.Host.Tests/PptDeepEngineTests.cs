using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;
using Studio.Host.Adapters.Pdf;
using Studio.Host.Adapters.Ppt;
using A = DocumentFormat.OpenXml.Drawing;
using P = DocumentFormat.OpenXml.Presentation;
using Xunit;

namespace Studio.Host.Tests;

public sealed class PptDeepEngineTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(
        Path.GetTempPath(),
        "office-agent-studio-ppt-deep-tests",
        Guid.NewGuid().ToString("N"));

    // Valid 1x1 red PNG
    private const string TinyPngBase64 =
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==";

    public PptDeepEngineTests()
    {
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempRoot))
            {
                Directory.Delete(_tempRoot, recursive: true);
            }
        }
        catch
        {
            // Ignore temp cleanup race
        }
    }

    [Fact]
    public void GroupShapeRecursiveTraversal_EditStyleMoveAndDelete_Persists()
    {
        var pptxPath = Path.Combine(_tempRoot, "grouped.pptx");
        OpenXmlPptEngine.CreateDefaultSampleDeck(pptxPath);

        // Inject a GroupShape containing a textbox onto slide 1
        using (var doc = PresentationDocument.Open(pptxPath, isEditable: true))
        {
            var presPart = doc.PresentationPart!;
            var slideId = presPart.Presentation!.SlideIdList!.Elements<P.SlideId>().First();
            var slidePart = (SlidePart)presPart.GetPartById(slideId.RelationshipId!);
            var shapeTree = slidePart.Slide!.CommonSlideData!.ShapeTree!;

            var innerShape = new P.Shape(
                new P.NonVisualShapeProperties(
                    new P.NonVisualDrawingProperties { Id = 101U, Name = "GroupedLabel" },
                    new P.NonVisualShapeDrawingProperties { TextBox = true },
                    new P.ApplicationNonVisualDrawingProperties()),
                new P.ShapeProperties(
                    new A.Transform2D(
                        new A.Offset { X = 100_000, Y = 100_000 },
                        new A.Extents { Cx = 2_000_000, Cy = 600_000 }),
                    new A.PresetGeometry(new A.AdjustValueList()) { Preset = A.ShapeTypeValues.Rectangle },
                    new A.SolidFill(new A.RgbColorModelHex { Val = "E2E8F0" })),
                new P.TextBody(
                    new A.BodyProperties(),
                    new A.ListStyle(),
                    new A.Paragraph(
                        new A.Run(
                            new A.RunProperties { Language = "en-US", FontSize = 1400 },
                            new A.Text("Inside Group")))));

            var grp = new P.GroupShape(
                new P.NonVisualGroupShapeProperties(
                    new P.NonVisualDrawingProperties { Id = 100U, Name = "CardGroup" },
                    new P.NonVisualGroupShapeDrawingProperties(),
                    new P.ApplicationNonVisualDrawingProperties()),
                new P.GroupShapeProperties(
                    new A.TransformGroup(
                        new A.Offset { X = 1_000_000, Y = 4_000_000 },
                        new A.Extents { Cx = 4_000_000, Cy = 1_200_000 },
                        new A.ChildOffset { X = 0, Y = 0 },
                        new A.ChildExtents { Cx = 4_000_000, Cy = 1_200_000 })),
                innerShape);

            shapeTree.AppendChild(grp);
            slidePart.Slide.Save();
        }

        AssertValidPptxSchema(pptxPath);

        var engine = new OpenXmlPptEngine();
        var slide1 = engine.ReadSlide(pptxPath, 1);
        var groupedShape = slide1.Shapes.First(s => s.Name == "GroupedLabel");
        Assert.Equal("Inside Group", groupedShape.Text);

        // Edit text inside group
        var edit = engine.EditSlideContent(pptxPath, new PptEditSlideRequest(
            SlideNumber: 1,
            ShapeId: groupedShape.ShapeId,
            NewText: "Updated Inside Group"));
        Assert.Equal("Updated Inside Group", edit.UpdatedSlide.Shapes.First(s => s.ShapeId == groupedShape.ShapeId).Text);
        AssertValidPptxSchema(pptxPath);

        // Style shape inside group
        var styled = engine.ManageShapes(pptxPath, new PptManageShapesRequest(
            SlideNumber: 1,
            Action: "style",
            ShapeId: groupedShape.ShapeId,
            FillColorHex: "#10B981",
            BorderColorHex: "#065F46",
            BorderWidthPt: 2.0,
            TextColorHex: "#FFFFFF",
            Bold: true));
        var afterStyle = styled.UpdatedSlide.Shapes.First(s => s.ShapeId == groupedShape.ShapeId);
        Assert.Equal("#10B981", afterStyle.FillColorHex);
        Assert.Equal("#065F46", afterStyle.BorderColorHex);
        Assert.True(afterStyle.Bold);
        AssertValidPptxSchema(pptxPath);

        // Move/resize shape inside group
        var moved = engine.ManageShapes(pptxPath, new PptManageShapesRequest(
            SlideNumber: 1,
            Action: "move_resize",
            ShapeId: groupedShape.ShapeId,
            BBox: new NormalizedBBox(0.20, 0.65, 0.60, 0.85)));
        var afterMove = moved.UpdatedSlide.Shapes.First(s => s.ShapeId == groupedShape.ShapeId);
        Assert.InRange(afterMove.BBox.X0, 0.18, 0.22);
        Assert.InRange(afterMove.BBox.X1, 0.58, 0.62);
        AssertValidPptxSchema(pptxPath);

        // Delete shape inside group
        var deleted = engine.ManageShapes(pptxPath, new PptManageShapesRequest(
            SlideNumber: 1,
            Action: "delete",
            ShapeId: groupedShape.ShapeId));
        Assert.DoesNotContain(deleted.UpdatedSlide.Shapes, s => s.Name == "GroupedLabel");
        AssertValidPptxSchema(pptxPath);
    }

    [Fact]
    public void StyleResolver_ResolvesThemeLumModOff_AndPlaceholderInheritance()
    {
        var pptxPath = Path.Combine(_tempRoot, "theme-ph.pptx");
        OpenXmlPptEngine.CreateDefaultSampleDeck(pptxPath);

        // Verify pure lumMod/lumOff math produces distinct lighter/darker hex colors
        var baseAccent = "#2563EB";
        var lighter = PptStyleResolver.ApplyLumTransforms(baseAccent, lumModPercent1000: 40_000, lumOffPercent1000: 60_000);
        var darker = PptStyleResolver.ApplyLumTransforms(baseAccent, lumModPercent1000: 60_000, lumOffPercent1000: null);
        Assert.NotEqual(baseAccent, lighter);
        Assert.NotEqual(baseAccent, darker);
        Assert.StartsWith("#", lighter);
        Assert.Equal(7, lighter.Length);

        // Add theme-colored shape (accent1 + lumMod + lumOff) and placeholder on layout + slide
        using (var doc = PresentationDocument.Open(pptxPath, isEditable: true))
        {
            var presPart = doc.PresentationPart!;
            var masterPart = presPart.SlideMasterParts.First();
            var layoutPart = masterPart.SlideLayoutParts.First();

            // Add a Title placeholder with transform + font size + color on layout
            var layoutTree = layoutPart.SlideLayout!.CommonSlideData!.ShapeTree!;
            layoutTree.AppendChild(new P.Shape(
                new P.NonVisualShapeProperties(
                    new P.NonVisualDrawingProperties { Id = 10U, Name = "LayoutTitlePH" },
                    new P.NonVisualShapeDrawingProperties(new A.ShapeLocks { NoGrouping = true }),
                    new P.ApplicationNonVisualDrawingProperties(new P.PlaceholderShape { Type = P.PlaceholderValues.Title })),
                new P.ShapeProperties(
                    new A.Transform2D(
                        new A.Offset { X = 600_000, Y = 500_000 },
                        new A.Extents { Cx = 9_000_000, Cy = 900_000 }),
                    new A.PresetGeometry(new A.AdjustValueList()) { Preset = A.ShapeTypeValues.Rectangle }),
                new P.TextBody(
                    new A.BodyProperties(),
                    new A.ListStyle(),
                    new A.Paragraph(
                        new A.Run(
                            new A.RunProperties { Language = "en-US", FontSize = 3200, Bold = true },
                            new A.Text("Title"))))));
            layoutPart.SlideLayout.Save();

            var slideId = presPart.Presentation!.SlideIdList!.Elements<P.SlideId>().First();
            var slidePart = (SlidePart)presPart.GetPartById(slideId.RelationshipId!);
            var shapeTree = slidePart.Slide!.CommonSlideData!.ShapeTree!;

            // Shape using SchemeColor Accent1 + LumMod/LumOff
            shapeTree.AppendChild(new P.Shape(
                new P.NonVisualShapeProperties(
                    new P.NonVisualDrawingProperties { Id = 20U, Name = "ThemeCard" },
                    new P.NonVisualShapeDrawingProperties(new A.ShapeLocks { NoGrouping = true }),
                    new P.ApplicationNonVisualDrawingProperties()),
                new P.ShapeProperties(
                    new A.Transform2D(
                        new A.Offset { X = 600_000, Y = 4_200_000 },
                        new A.Extents { Cx = 3_000_000, Cy = 1_000_000 }),
                    new A.PresetGeometry(new A.AdjustValueList()) { Preset = A.ShapeTypeValues.RoundRectangle },
                    new A.SolidFill(
                        new A.SchemeColor(
                            new A.LuminanceModulation { Val = 40_000 },
                            new A.LuminanceOffset { Val = 60_000 })
                        { Val = A.SchemeColorValues.Accent1 })),
                new P.TextBody(
                    new A.BodyProperties(),
                    new A.ListStyle(),
                    new A.Paragraph(new A.Run(new A.RunProperties { Language = "en-US" }, new A.Text("Accent"))))));

            // Placeholder shape with NO explicit Transform2D or FontSize (must inherit from Layout!)
            shapeTree.AppendChild(new P.Shape(
                new P.NonVisualShapeProperties(
                    new P.NonVisualDrawingProperties { Id = 21U, Name = "InheritedTitle" },
                    new P.NonVisualShapeDrawingProperties(new A.ShapeLocks { NoGrouping = true }),
                    new P.ApplicationNonVisualDrawingProperties(new P.PlaceholderShape { Type = P.PlaceholderValues.Title })),
                new P.ShapeProperties(),
                new P.TextBody(
                    new A.BodyProperties(),
                    new A.ListStyle(),
                    new A.Paragraph(new A.Run(new A.RunProperties { Language = "en-US" }, new A.Text("Inherited Heading"))))));

            slidePart.Slide.Save();
        }

        AssertValidPptxSchema(pptxPath);

        var engine = new OpenXmlPptEngine();
        var proj = engine.BuildProjection(pptxPath, "theme-ph");
        Assert.NotNull(proj.Theme);
        Assert.Equal("#2563EB", proj.Theme!.ColorScheme["accent1"]);
        Assert.Equal("Calibri", proj.Theme.MajorFont);

        var themeCard = proj.Slides[0].Shapes.First(s => s.Name == "ThemeCard");
        Assert.True(themeCard.IsRoundedRect);
        Assert.Equal(lighter, themeCard.FillColorHex);

        var inherited = proj.Slides[0].Shapes.First(s => s.Name == "InheritedTitle");
        Assert.Equal(32.0, inherited.FontSizePt);
        Assert.True(inherited.Bold);
        Assert.True(inherited.BBox.X1 > inherited.BBox.X0);
    }

    [Fact]
    public void RichTextBulletsAndParagraphProperties_PreservedAcrossEdit()
    {
        var pptxPath = Path.Combine(_tempRoot, "bullets.pptx");
        OpenXmlPptEngine.CreateDefaultSampleDeck(pptxPath);

        using (var doc = PresentationDocument.Open(pptxPath, isEditable: true))
        {
            var presPart = doc.PresentationPart!;
            var slideId = presPart.Presentation!.SlideIdList!.Elements<P.SlideId>().Skip(2).First();
            var slidePart = (SlidePart)presPart.GetPartById(slideId.RelationshipId!);
            var body = slidePart.Slide!.CommonSlideData!.ShapeTree!.Elements<P.Shape>().Skip(1).First();

            body.TextBody!.RemoveAllChildren<A.Paragraph>();
            body.TextBody.AppendChild(new A.Paragraph(
                new A.ParagraphProperties(new A.CharacterBullet { Char = "•" })
                {
                    Level = 0,
                    Alignment = A.TextAlignmentTypeValues.Left
                },
                new A.Run(
                    new A.RunProperties { Language = "en-US", FontSize = 1600, Bold = true },
                    new A.Text("Item One"))));
            body.TextBody.AppendChild(new A.Paragraph(
                new A.ParagraphProperties(new A.CharacterBullet { Char = "–" })
                {
                    Level = 1,
                    Alignment = A.TextAlignmentTypeValues.Left
                },
                new A.Run(
                    new A.RunProperties { Language = "en-US", FontSize = 1400, Italic = true },
                    new A.Text("Sub Item"))));
            slidePart.Slide.Save();
        }

        AssertValidPptxSchema(pptxPath);

        var engine = new OpenXmlPptEngine();
        var edit = engine.EditSlideContent(pptxPath, new PptEditSlideRequest(
            SlideNumber: 3,
            ShapeId: "s03_sh002",
            NewText: "Renamed Item One\nRenamed Sub Item\nThird Item"));

        var updatedBody = edit.UpdatedSlide.Shapes.First(s => s.ShapeId == "s03_sh002");
        Assert.NotNull(updatedBody.Paragraphs);
        Assert.Equal(3, updatedBody.Paragraphs!.Count);
        Assert.True(updatedBody.Paragraphs[0].IsBullet);
        Assert.Equal("•", updatedBody.Paragraphs[0].BulletChar);
        Assert.Equal(0, updatedBody.Paragraphs[0].Level);
        Assert.True(updatedBody.Paragraphs[1].IsBullet);
        Assert.Equal("–", updatedBody.Paragraphs[1].BulletChar);
        Assert.Equal(1, updatedBody.Paragraphs[1].Level);
        Assert.True(updatedBody.Paragraphs[2].IsBullet);
        Assert.Equal(1, updatedBody.Paragraphs[2].Level);
        AssertValidPptxSchema(pptxPath);
    }

    [Fact]
    public void CreateSlide_Shapes_Media_Tables_AndCharts_AllPassOpenXmlValidator()
    {
        var pptxPath = Path.Combine(_tempRoot, "full-features.pptx");
        OpenXmlPptEngine.CreateDefaultSampleDeck(pptxPath);
        var engine = new OpenXmlPptEngine();

        // 1. CreateSlideFromLayout
        var created = engine.CreateSlideFromLayout(pptxPath, new PptCreateSlideRequest(
            Title: "Deep Engine Showcase",
            Body: "Bullet A\nBullet B",
            NotesText: "Explain v2.0 canvas features."));
        Assert.Equal(4, created.SlideCount);
        Assert.Equal(4, created.SlideNumber);
        Assert.Equal("Deep Engine Showcase", created.Slide.Title);
        Assert.Equal("Explain v2.0 canvas features.", created.Slide.Notes);
        AssertValidPptxSchema(pptxPath);

        // 2. ManageShapes: add roundRect + bring_to_front + send_to_back
        var added = engine.ManageShapes(pptxPath, new PptManageShapesRequest(
            SlideNumber: 4,
            Action: "add",
            ShapeKind: "roundRect",
            Name: "HighlightCard",
            BBox: new NormalizedBBox(0.10, 0.55, 0.45, 0.80),
            Text: "Key KPI",
            FillColorHex: "#4F46E5",
            BorderColorHex: "#312E81",
            BorderWidthPt: 1.5,
            TextColorHex: "#FFFFFF",
            FontSizePt: 20,
            Bold: true,
            Align: "center"));
        Assert.NotNull(added.TargetShapeId);
        var cardShape = added.UpdatedSlide.Shapes.First(s => s.ShapeId == added.TargetShapeId);
        Assert.True(cardShape.IsRoundedRect);
        Assert.Equal("#4F46E5", cardShape.FillColorHex);
        Assert.Equal("#312E81", cardShape.BorderColorHex);
        AssertValidPptxSchema(pptxPath);

        engine.ManageShapes(pptxPath, new PptManageShapesRequest(4, "send_to_back", ShapeId: added.TargetShapeId));
        engine.ManageShapes(pptxPath, new PptManageShapesRequest(4, "bring_to_front", ShapeId: added.TargetShapeId));
        AssertValidPptxSchema(pptxPath);

        // 3. ManageMedia: insert PNG 1x1 + reject external URL
        Assert.Throws<ArgumentException>(() => engine.ManageMedia(pptxPath, new PptManageMediaRequest(
            SlideNumber: 4,
            Action: "insert",
            Base64Data: "https://evil.example/a.png")));

        var insertedImg = engine.ManageMedia(pptxPath, new PptManageMediaRequest(
            SlideNumber: 4,
            Action: "insert",
            Base64Data: TinyPngBase64,
            BBox: new NormalizedBBox(0.55, 0.55, 0.90, 0.85),
            Name: "TinyLogo"));
        Assert.Equal("image/png", insertedImg.ContentType);
        Assert.Equal(1, insertedImg.WidthPx);
        Assert.Equal(1, insertedImg.HeightPx);
        Assert.Contains(insertedImg.UpdatedSlide.Shapes, s => s.ShapeId == insertedImg.ShapeId && s.Kind == "picture");
        AssertValidPptxSchema(pptxPath);

        // 4. Table CRUD on slide 4
        var tbl = engine.ManageTableOrChart(pptxPath, new PptManageTableOrChartRequest(
            SlideNumber: 4,
            Action: "create_table",
            Headers: ["Metric", "Q3", "Q4"],
            Rows: [["ARR", "100", "140"], ["NRR", "112%", "118%"]],
            HeaderFillHex: "#1E293B",
            BBox: new NormalizedBBox(0.08, 0.25, 0.52, 0.50)));
        Assert.Equal(3, tbl.TableRows!.Count);
        AssertValidPptxSchema(pptxPath);

        var tblRowAdded = engine.ManageTableOrChart(pptxPath, new PptManageTableOrChartRequest(
            SlideNumber: 4,
            Action: "add_table_row",
            TargetId: tbl.TargetId,
            RowValues: ["GM%", "72%", "75%"]));
        Assert.Equal(4, tblRowAdded.TableRows!.Count);
        AssertValidPptxSchema(pptxPath);

        var tblColAdded = engine.ManageTableOrChart(pptxPath, new PptManageTableOrChartRequest(
            SlideNumber: 4,
            Action: "add_table_column",
            TargetId: tbl.TargetId,
            ColumnValues: ["YoY", "+40%", "+6%", "+3%"]));
        Assert.Equal(4, tblColAdded.TableRows![0].Count);
        AssertValidPptxSchema(pptxPath);

        var tblCell = engine.ManageTableOrChart(pptxPath, new PptManageTableOrChartRequest(
            SlideNumber: 4,
            Action: "set_table_cell",
            TargetId: tbl.TargetId,
            RowIndex: 2,
            ColumnIndex: 3,
            CellText: "155"));
        Assert.Equal("155", tblCell.TableRows![1][2]);
        AssertValidPptxSchema(pptxPath);

        var tblRowDel = engine.ManageTableOrChart(pptxPath, new PptManageTableOrChartRequest(
            SlideNumber: 4,
            Action: "delete_table_row",
            TargetId: tbl.TargetId,
            RowIndex: 4));
        Assert.Equal(3, tblRowDel.TableRows!.Count);

        var tblColDel = engine.ManageTableOrChart(pptxPath, new PptManageTableOrChartRequest(
            SlideNumber: 4,
            Action: "delete_table_column",
            TargetId: tbl.TargetId,
            ColumnIndex: 4));
        Assert.Equal(3, tblColDel.TableRows![0].Count);
        AssertValidPptxSchema(pptxPath);

        // 5. Native Charts: column, line, pie (create, read, update)
        var colChart = engine.ManageTableOrChart(pptxPath, new PptManageTableOrChartRequest(
            SlideNumber: 4,
            Action: "create_chart",
            ChartType: "column",
            ChartTitle: "Quarterly Revenue",
            Categories: ["Q1", "Q2", "Q3", "Q4"],
            Series:
            [
                new PptChartSeriesData("2026", [100, 120, 145, 180], "#2563EB"),
                new PptChartSeriesData("2025", [80, 95, 110, 130], "#059669")
            ],
            BBox: new NormalizedBBox(0.55, 0.22, 0.94, 0.52)));
        Assert.Equal("column", colChart.Chart!.ChartType);
        Assert.Equal(2, colChart.Chart.Series.Count);
        AssertValidPptxSchema(pptxPath);

        var readChart = engine.ManageTableOrChart(pptxPath, new PptManageTableOrChartRequest(
            SlideNumber: 4,
            Action: "read_chart",
            TargetId: colChart.TargetId));
        Assert.Equal("Quarterly Revenue", readChart.Chart!.Title);
        Assert.Equal(180, readChart.Chart.Series[0].Values[3]);

        var updatedChart = engine.ManageTableOrChart(pptxPath, new PptManageTableOrChartRequest(
            SlideNumber: 4,
            Action: "update_chart_data",
            TargetId: colChart.TargetId,
            ChartTitle: "Updated Revenue",
            Series: [new PptChartSeriesData("2026", [110, 135, 160, 210], "#7C3AED")]));
        Assert.Equal("Updated Revenue", updatedChart.Chart!.Title);
        Assert.Equal(210, updatedChart.Chart.Series[0].Values[3]);
        AssertValidPptxSchema(pptxPath);

        var lineChart = engine.ManageTableOrChart(pptxPath, new PptManageTableOrChartRequest(
            SlideNumber: 3,
            Action: "create_chart",
            ChartType: "line",
            ChartTitle: "Growth Trend",
            Categories: ["Jan", "Feb", "Mar"],
            Series: [new PptChartSeriesData("MAU", [10, 24, 39])]));
        Assert.Equal("line", lineChart.Chart!.ChartType);
        AssertValidPptxSchema(pptxPath);

        var pieChart = engine.ManageTableOrChart(pptxPath, new PptManageTableOrChartRequest(
            SlideNumber: 2,
            Action: "create_chart",
            ChartType: "pie",
            ChartTitle: "Share",
            Categories: ["North", "South", "East"],
            Series: [new PptChartSeriesData("Mix", [45, 35, 20])]));
        Assert.Equal("pie", pieChart.Chart!.ChartType);
        AssertValidPptxSchema(pptxPath);
    }

    [Fact]
    public void ThemeEngine_AppliesPresetsAndCustomOverrides_ValidatesOpenXmlAndPersists()
    {
        var pptxPath = Path.Combine(_tempRoot, "theme-skin.pptx");
        OpenXmlPptEngine.CreateDefaultSampleDeck(pptxPath);
        AssertValidPptxSchema(pptxPath);

        var engine = new OpenXmlPptEngine();

        // 1. Inspect available presets & current theme
        var initial = engine.GetTheme(pptxPath);
        Assert.Equal(6, initial.AvailablePresets.Count);
        Assert.Contains(initial.AvailablePresets, p => p.PresetId == "executive-blue");
        Assert.Contains(initial.AvailablePresets, p => p.PresetId == "midnight-dark");
        Assert.NotNull(initial.Theme);

        // 2. Apply midnight-dark preset with slide harmonization
        var darkResult = engine.ManageTheme(pptxPath, new PptManageThemeRequest(
            Action: "apply_preset",
            PresetId: "midnight-dark",
            ApplyToSlides: true));
        Assert.Equal("midnight-dark", darkResult.AppliedPresetId);
        Assert.Equal("midnight-dark", darkResult.Theme.ThemeName);
        Assert.Equal("#38BDF8", darkResult.Theme.ColorScheme["accent1"]);
        Assert.Equal("#0F172A", darkResult.Theme.ColorScheme["lt1"]);
        Assert.Equal("Inter", darkResult.Theme.MajorFont);
        Assert.Equal(3, darkResult.SlidesUpdated);
        AssertValidPptxSchema(pptxPath);

        // Re-read from disk to confirm real OpenXML ThemePart persistence
        var reloadedDark = engine.GetTheme(pptxPath);
        Assert.Equal("midnight-dark", reloadedDark.Theme.ThemeName);
        Assert.Equal("#38BDF8", reloadedDark.Theme.ColorScheme["accent1"]);
        var darkProj = engine.BuildProjection(pptxPath, "theme-skin");
        Assert.All(darkProj.Slides, s => Assert.Equal("0F172A", s.BackgroundColorHex?.TrimStart('#')));

        // 3. Apply custom color & font overrides on top of emerald-finance
        var customResult = engine.ManageTheme(pptxPath, new PptManageThemeRequest(
            Action: "set_custom",
            PresetId: "emerald-finance",
            MajorFont: "Georgia",
            MinorFont: "Verdana",
            CustomColorScheme: new Dictionary<string, string>
            {
                ["accent1"] = "#DC2626",
                ["accent2"] = "#0EA5E9"
            },
            ApplyToSlides: true));
        Assert.Equal("Georgia", customResult.Theme.MajorFont);
        Assert.Equal("Verdana", customResult.Theme.MinorFont);
        Assert.Equal("#DC2626", customResult.Theme.ColorScheme["accent1"]);
        Assert.Equal("#0EA5E9", customResult.Theme.ColorScheme["accent2"]);
        AssertValidPptxSchema(pptxPath);
    }

    [Fact]
    public void OutlineToDeck_GeneratesMultiLayoutDeckWithNotesAndTheme_ValidatesOpenXml()
    {
        var pptxPath = Path.Combine(_tempRoot, "outline-deck.pptx");
        var engine = new OpenXmlPptEngine();

        var markdownOutline = """
            # 2027 AI Productivity Strategy
            > Q1 Board Review · Executive Briefing

            ## Core KPI Highlights
            - Active Workspaces: 12,480 (+68% YoY)
            - Avg Task Completion: 4.2 min (-54%)
            - Enterprise Retention: 96.4% (+3.1pt)
            - NPS Score: 74 (+12pt)
            > Notes: Emphasize the 54% latency reduction driven by local-first execution.

            ## Architecture Comparison
            ### Cloud-Only Legacy
            - High token latency and data egress risk
            - No deterministic local OpenXML validation
            - Fragile format round-tripping
            ### OfficeAgentStudio Local-First
            - Native OpenXML + LayerFS time-travel commits
            - Strict CSP zero-build web workbench
            - Isolated MCP tool surfaces per product

            ## Quarterly Revenue Breakdown
            | Region | Q3 Revenue | Q4 Revenue | YoY Growth |
            | --- | --- | --- | --- |
            | North America | $4.2M | $5.8M | +38% |
            | Europe | $2.9M | $3.7M | +28% |
            | APAC | $3.1M | $4.6M | +48% |

            ## Execution Roadmap
            - Ship Presenter Mode with teleprompter & dwell timer
            - Roll out One-Click Master Theme Skinning
            - Launch Outline-to-Deck end-to-end Skill

            ## Key Takeaways & Next Steps
            - Prioritize enterprise security and zero-error OpenXML output
            - Expand community skill ecosystem in Q2
            """;

        var result = engine.GenerateDeckFromOutline(pptxPath, new PptGenerateDeckFromOutlineRequest(
            SourceText: markdownOutline,
            ThemePresetId: "tech-cyber",
            IncludeAgenda: true,
            GenerateNotes: true,
            MaxSlides: 12));

        Assert.Equal("2027 AI Productivity Strategy", result.DeckTitle);
        Assert.Equal("tech-cyber", result.AppliedThemeId);
        Assert.True(result.SlideCount >= 6, $"Expected at least 6 slides, got {result.SlideCount}");
        Assert.Contains(result.Slides, s => s.LayoutKind == "cover");
        Assert.Contains(result.Slides, s => s.LayoutKind == "agenda");
        Assert.Contains(result.Slides, s => s.LayoutKind == "metric_cards");
        Assert.Contains(result.Slides, s => s.LayoutKind == "two_column");
        Assert.Contains(result.Slides, s => s.LayoutKind == "table");
        Assert.Contains(result.Slides, s => s.LayoutKind == "summary");
        Assert.All(result.Slides, s => Assert.True(s.HasNotes, $"Slide {s.SlideNumber} ({s.LayoutKind}) missing speaker notes"));

        // Verify valid OpenXML schema & zero overlap warnings
        AssertValidPptxSchema(pptxPath);
        var audit = engine.AuditLayout(pptxPath);
        Assert.DoesNotContain(audit.Warnings, w => w.Code == "shape_overlap");

        // Verify explicit speaker note was preserved
        var kpiSlideMeta = result.Slides.First(s => s.LayoutKind == "metric_cards");
        var kpiSlide = engine.ReadSlide(pptxPath, kpiSlideMeta.SlideNumber);
        Assert.Contains("54% latency reduction", kpiSlide.Notes ?? string.Empty);

        // Verify plain long-document fallback (no Markdown headings) also generates a valid deck
        var plainDocPath = Path.Combine(_tempRoot, "plain-doc-deck.pptx");
        var plainResult = engine.GenerateDeckFromOutline(plainDocPath, new PptGenerateDeckFromOutlineRequest(
            SourceText: "Enterprise AI Adoption Report\n\nOrganizations are accelerating deployment of local-first agent tools to protect sensitive financial and legal documents while boosting analyst velocity.\n\nSecurity teams require deterministic audit trails, strict CSP boundaries, and instant rollback across spreadsheets, contracts, and executive decks.\n\nNext quarter milestones focus on deeper presenter workflows, theme governance, and automated outline synthesis.",
            ThemePresetId: "academic-serif",
            IncludeAgenda: false,
            GenerateNotes: true));
        Assert.True(plainResult.SlideCount >= 2);
        AssertValidPptxSchema(plainDocPath);
    }

    [Fact]
    public async Task PptDocumentStore_TracksThemeAndOutlineGeneration_InLayerFs()
    {
        var dataDir = Path.Combine(_tempRoot, "layerfs-ppt-v3");
        var hotEngine = new Studio.Core.GitEngine.SqliteHotSnapshotEngine(Path.Combine(dataDir, "hot.db"));
        var coldRepo = new Studio.Core.GitEngine.NativeGitColdRepository(Path.Combine(dataDir, "cold-repo"));
        await hotEngine.InitializeAsync();
        await coldRepo.EnsureInitializedAsync();

        var store = new PptDocumentStore(Path.Combine(dataDir, "ppt-docs"), new OpenXmlPptEngine(), hotEngine, coldRepo);

        var (genResult, genTrack) = await store.GenerateDeckFromOutlineAndTrackAsync(
            "ws-ppt-v3",
            "main",
            "v3-deck",
            new PptGenerateDeckFromOutlineRequest(
                SourceText: "# Launch Plan\n## Milestones\n- Alpha in April\n- GA in June\n## Metrics\n- Users: 50K (+120%)\n- SLA: 99.95% (+0.2%)",
                ThemePresetId: "warm-amber",
                IncludeAgenda: false,
                GenerateNotes: true));

        Assert.True(genTrack.ColdCommitted);
        Assert.Equal("warm-amber", genResult.AppliedThemeId);
        Assert.True(genResult.SlideCount >= 3);

        var (themeResult, themeTrack) = await store.ManageThemeAndTrackAsync(
            "ws-ppt-v3",
            "main",
            "v3-deck",
            new PptManageThemeRequest(Action: "apply_preset", PresetId: "executive-blue", ApplyToSlides: true));

        Assert.True(themeTrack!.ColdCommitted);
        Assert.Equal("executive-blue", themeResult.AppliedPresetId);
        Assert.NotEqual(genTrack.HotCommitId, themeTrack.HotCommitId);

        var currentTheme = await store.GetThemeAsync("v3-deck");
        Assert.NotNull(currentTheme);
        Assert.Equal("executive-blue", currentTheme!.Theme.ThemeName);
    }

    private static void AssertValidPptxSchema(string pptxPath)
    {
        using var doc = PresentationDocument.Open(pptxPath, isEditable: false);
        var validator = new OpenXmlValidator(FileFormatVersions.Office2019);
        var errors = validator.Validate(doc)
            .Select(e => $"{e.Path?.XPath}: {e.Description}")
            .ToList();
        Assert.True(errors.Count == 0, string.Join(Environment.NewLine, errors));
    }
}

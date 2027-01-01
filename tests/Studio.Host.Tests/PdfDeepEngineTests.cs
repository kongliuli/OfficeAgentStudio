using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;
using Studio.Core.Bridge;
using Studio.Core.GitEngine;
using Studio.Core.Mcp;
using Studio.Core.Security;
using Studio.Core.Workspace;
using Studio.Host.Adapters.Excel;
using Studio.Host.Adapters.Pdf;
using Studio.Host.Adapters.Ppt;
using Studio.Host.Adapters.Word;
using Studio.Host.Mcp;
using Studio.Host.Security;
using Studio.Host.Workspace;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;
using Xunit;
using PdfPigDocument = UglyToad.PdfPig.PdfDocument;
using SharpDocument = PdfSharp.Pdf.PdfDocument;

namespace Studio.Host.Tests;

public sealed class PdfDeepEngineTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(
        Path.GetTempPath(),
        "office-agent-studio-pdf-deep-tests",
        Guid.NewGuid().ToString("N"));

    public PdfDeepEngineTests()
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
    public void ExportBakedPdf_ReordersPagesAndBakesHighlights()
    {
        var srcPath = Path.Combine(_tempRoot, "source.pdf");
        var outPath = Path.Combine(_tempRoot, "baked.pdf");
        CreateMultiPagePdf(srcPath, ["Page One Alpha", "Page Two Beta", "Page Three Gamma"]);

        var writer = new PdfPhysicalWriter();
        var overlay = new PdfOverlayState(
            DocumentId: "source",
            PageCount: 3,
            Highlights:
            [
                new PdfOverlayHighlight("hl1", 2, "highlight", new NormalizedBBox(0.1, 0.1, 0.5, 0.18), "#FACC15", "重要数据", "agent:test", DateTimeOffset.UtcNow),
                new PdfOverlayHighlight("hl2", 1, "underline", new NormalizedBBox(0.1, 0.2, 0.4, 0.25), "#22C55E", null, "agent:test", DateTimeOffset.UtcNow),
                new PdfOverlayHighlight("hl3", 3, "note", new NormalizedBBox(0.1, 0.3, 0.3, 0.35), "#38BDF8", "核对备注", "agent:test", DateTimeOffset.UtcNow)
            ],
            FormFields: new Dictionary<string, string>(),
            PageOrder: [3, 1, 2]);

        var summary = writer.ExportBakedPdf(srcPath, outPath, overlay);
        Assert.Equal(3, summary.PageCount);
        Assert.Equal(3, summary.AppliedHighlights);

        using var reopened = PdfPigDocument.Open(outPath);
        Assert.Equal(3, reopened.NumberOfPages);
        Assert.Contains("Page Three Gamma", reopened.GetPage(1).Text);
        Assert.Contains("Page One Alpha", reopened.GetPage(2).Text);
        Assert.Contains("Page Two Beta", reopened.GetPage(3).Text);
    }

    [Fact]
    public void MergeSplitRotateWatermark_RoundTripWithPdfPig_IncludingCjkWatermark()
    {
        var pdfA = Path.Combine(_tempRoot, "a.pdf");
        var pdfB = Path.Combine(_tempRoot, "b.pdf");
        var merged = Path.Combine(_tempRoot, "merged.pdf");
        var rotated = Path.Combine(_tempRoot, "rotated.pdf");
        var watermarked = Path.Combine(_tempRoot, "watermarked.pdf");
        var splitDir = Path.Combine(_tempRoot, "splits");

        CreateMultiPagePdf(pdfA, ["DocA P1", "DocA P2"]);
        CreateMultiPagePdf(pdfB, ["DocB P1"]);

        var writer = new PdfPhysicalWriter();

        var mergedPages = writer.MergePdfs([pdfA, pdfB], merged);
        Assert.Equal(3, mergedPages);
        using (var doc = PdfPigDocument.Open(merged))
        {
            Assert.Equal(3, doc.NumberOfPages);
            Assert.Contains("DocA P1", doc.GetPage(1).Text);
            Assert.Contains("DocB P1", doc.GetPage(3).Text);
        }

        var parts = writer.SplitPdf(merged, splitDir, "merged", "1-2,3");
        Assert.Equal(2, parts.Count);
        using (var p1 = PdfPigDocument.Open(parts[0]))
        using (var p2 = PdfPigDocument.Open(parts[1]))
        {
            Assert.Equal(2, p1.NumberOfPages);
            Assert.Equal(1, p2.NumberOfPages);
        }

        var rotCount = writer.RotatePages(merged, rotated, [2], 90);
        Assert.Equal(3, rotCount);
        using (var rotSharp = PdfReader.Open(rotated, PdfDocumentOpenMode.Import))
        {
            Assert.Equal(0, rotSharp.Pages[0].Rotate);
            Assert.Equal(90, rotSharp.Pages[1].Rotate);
            Assert.Equal(0, rotSharp.Pages[2].Rotate);
        }

        var wmCount = writer.AddWatermark(merged, watermarked, "内部机密 DRAFT", 0.25);
        Assert.Equal(3, wmCount);
        using (var wmDoc = PdfPigDocument.Open(watermarked))
        {
            Assert.Equal(3, wmDoc.NumberOfPages);
            var text = wmDoc.GetPage(1).Text;
            Assert.Contains("DRAFT", text);
        }
    }

    [Fact]
    public void RedactRegions_WritesOpaqueMaskRectanglesToTargetPages()
    {
        var src = Path.Combine(_tempRoot, "redact-src.pdf");
        var dst = Path.Combine(_tempRoot, "redact-out.pdf");
        CreateMultiPagePdf(src, ["Secret SSN 123-45-6789"]);

        var writer = new PdfPhysicalWriter();
        var pages = writer.RedactRegions(
            src,
            dst,
            [new PdfRedactRegion(1, new NormalizedBBox(0.08, 0.08, 0.55, 0.14), "已脱敏")]);

        Assert.Equal(1, pages);
        Assert.True(File.Exists(dst));

        using var doc = PdfPigDocument.Open(dst);
        Assert.Equal(1, doc.NumberOfPages);
        Assert.True(doc.GetPage(1).Paths.Count > 0);
    }

    [Fact]
    public void TableLayoutEngine_OrdersDualColumnXyCut_AndExtractsBorderedTableAndMarkdown()
    {
        var twoColPath = Path.Combine(_tempRoot, "two-col.pdf");
        CreateTwoColumnPdf(twoColPath);

        var inspector = new PdfPigInspector();
        var md = inspector.ExtractPagesMarkdown(twoColPath, 1, 1, stripHiddenText: true);
        Assert.Single(md.Pages);
        var text = md.Pages[0].Markdown;
        Assert.Contains("[Page 1]", text);
        Assert.DoesNotContain("HIDDEN_MICRO_INJECTION", text);

        // 左栏行必须全部出现在右栏之前
        var leftIdx1 = text.IndexOf("LEFT_TOP", StringComparison.Ordinal);
        var leftIdx2 = text.IndexOf("LEFT_BOTTOM", StringComparison.Ordinal);
        var rightIdx1 = text.IndexOf("RIGHT_TOP", StringComparison.Ordinal);
        Assert.True(leftIdx1 >= 0 && leftIdx2 > leftIdx1 && rightIdx1 > leftIdx2,
            $"Expected XY-Cut order LEFT_TOP < LEFT_BOTTOM < RIGHT_TOP, got:\n{text}");

        var tablePath = Path.Combine(_tempRoot, "bordered-table.pdf");
        CreateBorderedTablePdf(tablePath);

        var tblRes = inspector.ExtractTables(tablePath, 1, 1);
        Assert.True(tblRes.TableCount >= 1);
        var first = tblRes.Tables[0];
        Assert.True(first.RowCount >= 3);
        Assert.True(first.ColumnCount >= 3);
        Assert.Contains("|", first.Markdown);
        Assert.Contains("Region", first.Markdown);
        Assert.Contains("North", first.Markdown);
    }

    [Fact]
    public void AcroForms_InspectAndFill_RoundTripSuccessfully()
    {
        var formSrc = Path.Combine(_tempRoot, "form.pdf");
        var formOut = Path.Combine(_tempRoot, "form-filled.pdf");
        CreateAcroFormPdf(formSrc);

        var writer = new PdfPhysicalWriter();
        var initial = writer.InspectAcroForms(formSrc);
        Assert.Equal(2, initial.Count);
        Assert.Contains(initial, f => f.Name == "ApplicantName" && f.FieldType == "text" && f.PageNumber == 1 && f.BBox is not null);
        Assert.Contains(initial, f => f.Name == "Approved" && f.FieldType == "checkbox");

        var updated = writer.FillAcroForms(formSrc, formOut, new Dictionary<string, string>
        {
            ["ApplicantName"] = "Alice Wang",
            ["Approved"] = "true"
        });
        Assert.Equal(2, updated);

        var after = writer.InspectAcroForms(formOut);
        Assert.Equal("Alice Wang", after.First(f => f.Name == "ApplicantName").Value);
        Assert.Equal("true", after.First(f => f.Name == "Approved").Value);
    }

    [Fact]
    public async Task PdfDocumentStore_DeepMethods_ExportManageDeleteAndSyncForms()
    {
        var hotDb = Path.Combine(_tempRoot, "hot.db");
        var pdfDir = Path.Combine(_tempRoot, "pdf-docs");
        var hotEngine = new SqliteHotSnapshotEngine(hotDb);
        await hotEngine.InitializeAsync();

        var store = new PdfDocumentStore(pdfDir, new PdfPigInspector(), hotEngine);
        var (hl, _) = await store.AddHighlightOrAnnotationAsync(
            "ws-deep",
            "main",
            "doc-deep",
            new PdfAnnotateRequest(1, "highlight", new NormalizedBBox(0.1, 0.1, 0.4, 0.2), "#FACC15", "Check me"));

        var baked = await store.ExportBakedAsync("doc-deep");
        Assert.True(File.Exists(baked.OutputPath));
        Assert.Equal(1, baked.AppliedHighlights);

        var managed = await store.ManagePagesAsync(
            "ws-deep",
            "main",
            "doc-deep",
            new PdfManagePagesRequest("watermark", WatermarkText: "CONFIDENTIAL 机密", OutputDocumentId: "doc-deep-wm"));
        Assert.Single(managed.OutputFiles);
        Assert.True(File.Exists(managed.OutputFiles[0]));

        var afterDel = await store.DeleteHighlightAsync("ws-deep", "main", "doc-deep", hl.Id);
        Assert.Empty(afterDel.OverlayState.Highlights);

        // 确认真实 AcroForm 字段在 FillFormOrOrganizeAsync 中同步物理写回
        var formDocId = "form-doc";
        CreateAcroFormPdf(Path.Combine(pdfDir, $"{formDocId}.pdf"));
        await store.FillFormOrOrganizeAsync(
            "ws-deep",
            "main",
            formDocId,
            new PdfFillOrOrganizeRequest("fill_form", FormFields: new Dictionary<string, string> { ["ApplicantName"] = "Bob" }));

        var inspected = await store.InspectFormsAsync(formDocId);
        Assert.Equal("Bob", inspected.Fields.First(f => f.Name == "ApplicantName").Value);
    }

    [Fact]
    public async Task McpDeepPdfTools_RedactRequiresApproval_AndRenderImageDegradesGracefully()
    {
        var pdfTools = StudioHostMcpExtensions.CreateFullSuiteSchemaRegistry().GetToolsForKinds(["pdf"])
            .Select(t => t!["name"]!.GetValue<string>())
            .ToHashSet(StringComparer.Ordinal);
        Assert.Contains("pdf_export_baked", pdfTools);
        Assert.Contains("pdf_manage_pages", pdfTools);
        Assert.Contains("pdf_inspect_forms", pdfTools);
        Assert.Contains("pdf_render_page_image", pdfTools);

        var hotEngine = new SqliteHotSnapshotEngine(Path.Combine(_tempRoot, "mcp-hot.db"));
        await hotEngine.InitializeAsync();
        var coldRepo = new NativeGitColdRepository(Path.Combine(_tempRoot, "mcp-cold"));
        var coldExporter = new ColdWorkbookExporter(Path.Combine(_tempRoot, "mcp-cold"));
        var pdfStore = new PdfDocumentStore(Path.Combine(_tempRoot, "mcp-pdf"), new PdfPigInspector(), hotEngine);
        var wordStore = new WordDocumentStore(Path.Combine(_tempRoot, "mcp-word"), new OpenXmlWordEngine(), hotEngine, coldRepo);
        var pptStore = new PptDocumentStore(Path.Combine(_tempRoot, "mcp-ppt"), new OpenXmlPptEngine(), hotEngine, coldRepo);
        var catalog = new WorkspaceDocumentCatalog(
            _tempRoot,
            new OpenXmlUniverConverter(),
            new WorkbookComplexityGuard(),
            hotEngine,
            coldRepo);

        var executor = StudioHostMcpExtensions.CreateFullSuiteExecutor(
            new WorkspaceStateRegistry("ws-pdf-deep", "filing-q4-01"),
            catalog,
            hotEngine,
            wordStore,
            pdfStore,
            pptStore,
            coldExporter,
            new CanvasRpcBridge(),
            new CanvasCursorRegistry(),
            new ApprovalGateService(),
            new HttpContextAccessor());

        // Redact 必须触发 SEP-2322 审批（Wave 2 接入 ExecutePdfAsync -> TryExecutePdfDeepToolAsync 后生效）
        var redactRes = await executor.ExecuteToolDirectAsync("pdf_manage_pages", new JsonObject
        {
            ["workspace_id"] = "ws-pdf-deep",
            ["branch_id"] = "main",
            ["document_id"] = "filing-q4-01",
            ["action"] = "redact",
            ["redact_regions"] = new JsonArray
            {
                new JsonObject
                {
                    ["page_number"] = 1,
                    ["bbox"] = new JsonObject { ["x0"] = 0.1, ["y0"] = 0.1, ["x1"] = 0.4, ["y1"] = 0.2 }
                }
            }
        });
        Assert.NotEqual(true, redactRes.IsError);
        Assert.Equal("input_required", redactRes.StructuredContent?.GetProperty("status").GetString());

        // 无浏览器画布连接时 pdf_render_page_image 应优雅降级而非报错
        var imgRes = await executor.ExecuteToolDirectAsync("pdf_render_page_image", new JsonObject
        {
            ["workspace_id"] = "ws-pdf-deep",
            ["branch_id"] = "main",
            ["document_id"] = "filing-q4-01",
            ["page_number"] = 1
        });
        Assert.NotEqual(true, imgRes.IsError);
        Assert.Equal("canvas_unavailable", imgRes.StructuredContent?.GetProperty("status").GetString());
    }

    private static void CreateMultiPagePdf(string path, IReadOnlyList<string> pageTexts)
    {
        var builder = new PdfDocumentBuilder();
        var font = builder.AddStandard14Font(Standard14Font.Helvetica);
        foreach (var text in pageTexts)
        {
            var page = builder.AddPage(PageSize.A4);
            page.AddText(text, 14, new PdfPoint(60, 760), font);
        }
        File.WriteAllBytes(path, builder.Build());
    }

    private static void CreateTwoColumnPdf(string path)
    {
        var builder = new PdfDocumentBuilder();
        var font = builder.AddStandard14Font(Standard14Font.Helvetica);
        var page = builder.AddPage(PageSize.A4);

        // 左栏
        page.AddText("LEFT_TOP line one", 11, new PdfPoint(50, 720), font);
        page.AddText("LEFT_MID line two", 11, new PdfPoint(50, 695), font);
        page.AddText("LEFT_BOTTOM line three", 11, new PdfPoint(50, 670), font);

        // 右栏（宽竖向空白走廊）
        page.AddText("RIGHT_TOP line one", 11, new PdfPoint(340, 720), font);
        page.AddText("RIGHT_MID line two", 11, new PdfPoint(340, 695), font);
        page.AddText("RIGHT_BOTTOM line three", 11, new PdfPoint(340, 670), font);

        // 隐写微字号文本
        page.AddText("HIDDEN_MICRO_INJECTION", 1.1, new PdfPoint(50, 600), font);

        File.WriteAllBytes(path, builder.Build());
    }

    private static void CreateBorderedTablePdf(string path)
    {
        var builder = new PdfDocumentBuilder();
        var font = builder.AddStandard14Font(Standard14Font.Helvetica);
        var page = builder.AddPage(PageSize.A4);

        double[] xs = [60, 180, 300, 420];
        double[] ys = [720, 690, 660, 630];

        foreach (var y in ys)
        {
            page.DrawLine(new PdfPoint(xs[0], y), new PdfPoint(xs[^1], y), 1.0);
        }
        foreach (var x in xs)
        {
            page.DrawLine(new PdfPoint(x, ys[0]), new PdfPoint(x, ys[^1]), 1.0);
        }

        page.AddText("Region", 10, new PdfPoint(70, 700), font);
        page.AddText("Q3", 10, new PdfPoint(190, 700), font);
        page.AddText("Q4", 10, new PdfPoint(310, 700), font);

        page.AddText("North", 10, new PdfPoint(70, 670), font);
        page.AddText("1200", 10, new PdfPoint(190, 670), font);
        page.AddText("1560", 10, new PdfPoint(310, 670), font);

        page.AddText("South", 10, new PdfPoint(70, 640), font);
        page.AddText("980", 10, new PdfPoint(190, 640), font);
        page.AddText("1120", 10, new PdfPoint(310, 640), font);

        File.WriteAllBytes(path, builder.Build());
    }

    private static void CreateAcroFormPdf(string path)
    {
        using var doc = new SharpDocument();
        var page = doc.AddPage();

        var acroForm = new PdfDictionary(doc);
        var fields = new PdfArray(doc);
        acroForm.Elements["/Fields"] = fields;
        doc.Internals.Catalog.Elements["/AcroForm"] = acroForm;

        var annots = new PdfArray(doc);
        page.Elements["/Annots"] = annots;

        var textField = new PdfDictionary(doc);
        textField.Elements["/Type"] = new PdfName("/Annot");
        textField.Elements["/Subtype"] = new PdfName("/Widget");
        textField.Elements["/FT"] = new PdfName("/Tx");
        textField.Elements["/T"] = new PdfString("ApplicantName");
        textField.Elements["/V"] = new PdfString("");
        textField.Elements["/Rect"] = new PdfArray(doc, new PdfReal(72), new PdfReal(700), new PdfReal(260), new PdfReal(722));
        textField.Elements["/P"] = page.Reference!;
        doc.Internals.AddObject(textField);
        fields.Elements.Add(textField.Reference!);
        annots.Elements.Add(textField.Reference!);

        var checkBox = new PdfDictionary(doc);
        checkBox.Elements["/Type"] = new PdfName("/Annot");
        checkBox.Elements["/Subtype"] = new PdfName("/Widget");
        checkBox.Elements["/FT"] = new PdfName("/Btn");
        checkBox.Elements["/T"] = new PdfString("Approved");
        checkBox.Elements["/V"] = new PdfName("/Off");
        checkBox.Elements["/Rect"] = new PdfArray(doc, new PdfReal(72), new PdfReal(660), new PdfReal(90), new PdfReal(678));
        checkBox.Elements["/P"] = page.Reference!;
        doc.Internals.AddObject(checkBox);
        fields.Elements.Add(checkBox.Reference!);
        annots.Elements.Add(checkBox.Reference!);

        doc.Save(path);
    }
}

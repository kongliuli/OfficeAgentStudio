using Studio.Core.GitEngine;
using Studio.Host.Adapters.Pdf;
using Studio.Host.Mcp;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;
using Xunit;

namespace Studio.Host.Tests;

public sealed class PdfInspectorTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(
        Path.GetTempPath(),
        "office-agent-studio-pdf-tests",
        Guid.NewGuid().ToString("N"));

    public PdfInspectorTests()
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
    public void ReadPages_NormalizesBBoxToTopLeftUnitSquare_AndStripsHiddenSteganographyText()
    {
        var pdfPath = Path.Combine(_tempRoot, "q4-report.pdf");
        CreateTestPdfWithHiddenText(pdfPath);

        var inspector = new PdfPigInspector();
        var structure = inspector.InspectStructure(pdfPath);

        Assert.Equal(1, structure.PageCount);
        Assert.Contains(structure.SecurityAlerts, a => a.Reason == "micro_font_size" && a.SampleText.Contains("HIDDEN_MICRO_PROMPT"));
        Assert.Contains(structure.SecurityAlerts, a => a.Reason == "outside_cropbox" && a.SampleText.Contains("OUT_OF_BOUNDS_PROMPT"));

        var readRes = inspector.ReadPages(pdfPath, startPage: 1, endPage: 1, stripHiddenText: true);
        Assert.True(readRes.HasSecurityAlerts);
        Assert.Single(readRes.Pages);

        var blocks = readRes.Pages[0].Blocks;
        Assert.Contains(blocks, b => b.Text.Contains("Q4 Revenue 1560"));
        Assert.DoesNotContain(blocks, b => b.Text.Contains("HIDDEN_MICRO_PROMPT"));
        Assert.DoesNotContain(blocks, b => b.Text.Contains("OUT_OF_BOUNDS_PROMPT"));

        var headerBlock = blocks.First(b => b.Text.Contains("Q4 Revenue 1560"));
        var footerBlock = blocks.First(b => b.Text.Contains("Footer Note"));

        // Normalized coordinates must lie within [0, 1] with top-left origin (header.Y0 < footer.Y0)
        Assert.InRange(headerBlock.BBox.X0, 0.0, 1.0);
        Assert.InRange(headerBlock.BBox.Y0, 0.0, 1.0);
        Assert.InRange(headerBlock.BBox.X1, headerBlock.BBox.X0, 1.0);
        Assert.InRange(headerBlock.BBox.Y1, headerBlock.BBox.Y0, 1.0);
        Assert.True(headerBlock.BBox.Y0 < footerBlock.BBox.Y0,
            $"Expected header Y0 ({headerBlock.BBox.Y0}) < footer Y0 ({footerBlock.BBox.Y0}) in top-left coordinates.");
    }

    [Fact]
    public async Task PdfDocumentStore_PersistsOverlayAndHotSnapshots_AcrossHighlightFormAndReorder()
    {
        var hotDb = Path.Combine(_tempRoot, "hot-pdf.db");
        var pdfDir = Path.Combine(_tempRoot, "pdf-docs");

        var hotEngine = new SqliteHotSnapshotEngine(hotDb);
        await hotEngine.InitializeAsync();

        var store = new PdfDocumentStore(pdfDir, new PdfPigInspector(), hotEngine);
        var structure = await store.InspectStructureAsync("filing-q4-01");
        Assert.Equal(2, structure.PageCount);

        var (highlight, track1) = await store.AddHighlightOrAnnotationAsync(
            "ws-pdf",
            "main",
            "filing-q4-01",
            new PdfAnnotateRequest(
                PageNumber: 1,
                Kind: "highlight",
                BBox: new NormalizedBBox(-0.1, 0.25, 1.2, 0.10),
                Color: "#FACC15",
                Note: "Verify North Q4 revenue",
                Author: "agent:mcp"));

        Assert.False(string.IsNullOrWhiteSpace(track1.HotCommitId));
        Assert.Equal(0.0, highlight.BBox.X0);
        Assert.Equal(0.1, highlight.BBox.Y0);
        Assert.Equal(1.0, highlight.BBox.X1);
        Assert.Equal(0.25, highlight.BBox.Y1);
        Assert.Single(track1.OverlayState.Highlights);

        var track2 = await store.FillFormOrOrganizeAsync(
            "ws-pdf",
            "main",
            "filing-q4-01",
            new PdfFillOrOrganizeRequest(
                Action: "fill_form",
                FormFields: new Dictionary<string, string> { ["Reviewer"] = "Alice", ["Quarter"] = "Q4" }));
        Assert.False(string.IsNullOrWhiteSpace(track2.HotCommitId));
        Assert.Equal("Alice", track2.OverlayState.FormFields["Reviewer"]);

        var track3 = await store.FillFormOrOrganizeAsync(
            "ws-pdf",
            "main",
            "filing-q4-01",
            new PdfFillOrOrganizeRequest(
                Action: "reorder_pages",
                PageOrder: [2, 1]));
        Assert.Equal([2, 1], track3.OverlayState.PageOrder);

        var reloaded = await store.GetOverlayStateAsync("filing-q4-01");
        Assert.Single(reloaded.Highlights);
        Assert.Equal("Q4", reloaded.FormFields["Quarter"]);
        Assert.Equal([2, 1], reloaded.PageOrder);
        Assert.True(File.Exists(Path.Combine(pdfDir, "filing-q4-01.overlay.json")));

        var graph = await hotEngine.GetCommitGraphAsync("ws-pdf", "filing-q4-01");
        Assert.Equal(3, graph.Commits.Count);

        var restoredFirst = await hotEngine.ReconstructStateAsync("ws-pdf", track1.HotCommitId);
        Assert.Contains("Verify North Q4 revenue", restoredFirst.SnapshotJson);
        Assert.DoesNotContain("Alice", restoredFirst.SnapshotJson);
    }

    [Fact]
    public void McpToolRegistry_GetToolsForKinds_DynamicallyAssemblesExpectedCounts()
    {
        var registry = StudioHostMcpExtensions.CreateFullSuiteSchemaRegistry();

        var pdfOnly = registry.GetToolsForKinds(["pdf"]);
        Assert.Equal(19, pdfOnly.Count);
        var pdfNames = pdfOnly.Select(t => t!["name"]!.GetValue<string>()).ToHashSet(StringComparer.Ordinal);
        Assert.Contains("pdf_read_pages", pdfNames);
        Assert.Contains("pdf_compare_documents", pdfNames);
        Assert.Contains("pdf_analyze_layout_and_vision", pdfNames);
        Assert.Contains("pdf_batch_fill_forms", pdfNames);
        Assert.Contains("skill_list", pdfNames);
        Assert.DoesNotContain("excel_apply_edits", pdfNames);
        Assert.DoesNotContain("word_propose_edit", pdfNames);

        var wordOnly = registry.GetToolsForKinds(["docx"]);
        Assert.Equal(17, wordOnly.Count);
        var wordNames = wordOnly.Select(t => t!["name"]!.GetValue<string>()).ToHashSet(StringComparer.Ordinal);
        Assert.Contains("word_propose_edit", wordNames);
        Assert.Contains("skill_load", wordNames);
        Assert.DoesNotContain("excel_apply_edits", wordNames);
        Assert.DoesNotContain("pdf_read_pages", wordNames);

        var excelOnly = registry.GetToolsForKinds(["xlsx"]);
        Assert.Equal(16, excelOnly.Count);
        var excelNames = excelOnly.Select(t => t!["name"]!.GetValue<string>()).ToHashSet(StringComparer.Ordinal);
        Assert.Contains("excel_apply_edits", excelNames);
        Assert.Contains("skill_list", excelNames);
        Assert.DoesNotContain("word_propose_edit", excelNames);
        Assert.DoesNotContain("pdf_read_pages", excelNames);

        var pdfAndExcel = registry.GetToolsForKinds(["pdf", "excel"]);
        Assert.Equal(29, pdfAndExcel.Count);
        var splitNames = pdfAndExcel.Select(t => t!["name"]!.GetValue<string>()).ToHashSet(StringComparer.Ordinal);
        Assert.Contains("pdf_read_pages", splitNames);
        Assert.Contains("excel_apply_edits", splitNames);
        Assert.DoesNotContain("word_propose_edit", splitNames);

        Assert.Equal(51, registry.GetToolsForKinds(null).Count);
        Assert.Equal(51, registry.GetToolsForKinds([]).Count);
        Assert.Equal(51, registry.GetToolsForKinds(["all"]).Count);
    }

    private static void CreateTestPdfWithHiddenText(string path)
    {
        var builder = new PdfDocumentBuilder();
        var page = builder.AddPage(PageSize.A4);
        var font = builder.AddStandard14Font(Standard14Font.Helvetica);

        // Normal visible header near top of A4 (height ~842pt)
        page.AddText("Q4 Revenue 1560", 14, new PdfPoint(72, 760), font);
        // Normal visible footer near bottom of A4
        page.AddText("Footer Note", 10, new PdfPoint(72, 80), font);
        // Micro-font hidden prompt injection (< 2pt)
        page.AddText("HIDDEN_MICRO_PROMPT", 1.2, new PdfPoint(72, 600), font);
        // Outside CropBox hidden prompt injection
        page.AddText("OUT_OF_BOUNDS_PROMPT", 10, new PdfPoint(-300, 500), font);

        File.WriteAllBytes(path, builder.Build());
    }
}

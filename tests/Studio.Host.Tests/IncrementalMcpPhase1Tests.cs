using Microsoft.AspNetCore.Http;
using Studio.Core.GitEngine;
using Studio.Core.Mcp;
using Studio.Host.Adapters.Pdf;
using Studio.Host.Adapters.Ppt;
using Studio.Host.Adapters.Word;
using Studio.Host.Mcp;
using Xunit;

namespace Studio.Host.Tests;

public sealed class IncrementalMcpPhase1Tests : IDisposable
{
    private readonly string _tempRoot;

    public IncrementalMcpPhase1Tests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"oas-mcp-p1-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            try { Directory.Delete(_tempRoot, recursive: true); } catch { /* ignore */ }
        }
    }

    [Fact]
    public void SuiteRouteIsolation_FiltersToolsAndBlocksCrossSuiteCalls()
    {
        var registry = StudioHostMcpExtensions.CreateFullSuiteSchemaRegistry();
        var excelTools = registry.GetToolsForKinds(["excel"]).Select(n => n!["name"]!.GetValue<string>()).ToList();
        var wordTools = registry.GetToolsForKinds(["word"]).Select(n => n!["name"]!.GetValue<string>()).ToList();
        var pdfTools = registry.GetToolsForKinds(["pdf"]).Select(n => n!["name"]!.GetValue<string>()).ToList();
        var pptTools = registry.GetToolsForKinds(["ppt"]).Select(n => n!["name"]!.GetValue<string>()).ToList();

        Assert.Contains("excel_query_and_aggregate", excelTools);
        Assert.Contains("excel_search_and_replace", excelTools);
        Assert.DoesNotContain("ppt_read_slides_batch", excelTools);

        Assert.Contains("word_search_and_replace", wordTools);
        Assert.Contains("word_insert_structure", wordTools);
        Assert.DoesNotContain("excel_query_and_aggregate", wordTools);

        Assert.Contains("pdf_search_text", pdfTools);
        Assert.Contains("pdf_extract_tables", pdfTools);
        Assert.DoesNotContain("word_insert_structure", pdfTools);

        Assert.Contains("ppt_read_slides_batch", pptTools);
        Assert.Contains("ppt_search_and_replace", pptTools);
        Assert.DoesNotContain("pdf_extract_tables", pptTools);

        var ctx = new DefaultHttpContext();
        ctx.Request.Path = "/mcp/ppt";
        Assert.Equal("ppt", StudioMcpToolExecutor.ResolveRouteSuiteKind(ctx));
        Assert.True(StudioMcpToolExecutor.IsToolAllowedForSuite("ppt_read_slides_batch", "ppt"));
        Assert.True(StudioMcpToolExecutor.IsToolAllowedForSuite("git_checkpoint_or_branch", "ppt"));
        Assert.False(StudioMcpToolExecutor.IsToolAllowedForSuite("excel_apply_edits", "ppt"));
    }

    [Fact]
    public void Ppt_ReadSlidesBatch_And_SearchAndReplace_WorkEndToEnd()
    {
        var pptxPath = Path.Combine(_tempRoot, "deck.pptx");
        OpenXmlPptEngine.CreateDefaultSampleDeck(pptxPath);
        var engine = new OpenXmlPptEngine();

        var batch = engine.ReadSlidesBatch(pptxPath, startSlide: 1, endSlide: 3, includeNotes: true);
        Assert.Equal(3, batch.TotalSlides);
        Assert.Equal(3, batch.ReturnedSlides);
        Assert.Contains(batch.Slides, s => s.SlideNumber == 3 && !string.IsNullOrWhiteSpace(s.Notes));

        var dry = engine.SearchAndReplace(pptxPath, "Q4", "2027-Q1", caseSensitive: false, dryRun: true);
        Assert.True(dry.TotalMatches >= 2);
        Assert.True(dry.DryRun);

        var applied = engine.SearchAndReplace(pptxPath, "Q4", "2027-Q1", caseSensitive: false, dryRun: false);
        Assert.False(applied.DryRun);
        Assert.Equal(dry.TotalMatches, applied.TotalMatches);

        var afterDry = engine.SearchAndReplace(pptxPath, "2027-Q1", null, caseSensitive: false, dryRun: true);
        Assert.Equal(applied.TotalMatches, afterDry.TotalMatches);
    }

    [Fact]
    public async Task Word_SearchAndReplace_And_InsertStructure_WorkEndToEnd()
    {
        var hotEngine = new SqliteHotSnapshotEngine(Path.Combine(_tempRoot, "word-hot.db"));
        await hotEngine.InitializeAsync();
        var coldRepo = new NativeGitColdRepository(Path.Combine(_tempRoot, "word-cold"));
        var engine = new OpenXmlWordEngine();
        var wordStore = new WordDocumentStore(Path.Combine(_tempRoot, "word-docs"), engine, hotEngine, coldRepo);
        var docxPath = wordStore.ResolveDocxPath("report-p1", createSampleIfMissing: true);

        var insertRes = engine.InsertStructure(docxPath, new WordInsertStructureRequest(
            Kind: "heading2",
            Text: "Executive Action Plan"));
        Assert.Equal(1, insertRes.InsertedElements);

        var tblRes = engine.InsertStructure(docxPath, new WordInsertStructureRequest(
            Kind: "table",
            TableRows: [["Owner", "Milestone"], ["Alice", "Q1 Launch"]]));
        Assert.Equal(1, tblRes.InsertedElements);

        var dry = engine.SearchAndReplace(docxPath, "Alice", "Bob", caseSensitive: true, dryRun: true);
        Assert.Equal(1, dry.TotalMatches);

        var replaced = engine.SearchAndReplace(docxPath, "Alice", "Bob", caseSensitive: true, dryRun: false);
        Assert.Equal(1, replaced.TotalMatches);

        var proj = engine.BuildProjection(docxPath);
        Assert.Contains(proj.Blocks, b => b.PlainText.Contains("Executive Action Plan", StringComparison.Ordinal));
        Assert.True(proj.PendingRevisions.Count >= 2); // w:del + w:ins tracked changes
    }

    [Fact]
    public async Task Pdf_SearchText_And_ExtractTables_WorkEndToEnd()
    {
        var hotEngine = new SqliteHotSnapshotEngine(Path.Combine(_tempRoot, "hot.db"));
        await hotEngine.InitializeAsync();
        var pdfStore = new PdfDocumentStore(
            Path.Combine(_tempRoot, "pdf-docs"),
            new PdfPigInspector(),
            hotEngine);

        var search = await pdfStore.SearchTextAsync("filing-test", "North", useRegex: false, caseSensitive: false);
        Assert.True(search.TotalPages >= 1);
        Assert.True(search.TotalMatches >= 1);
        Assert.All(search.Matches, m => Assert.InRange(m.BBox.X0, 0, 1));

        var tables = await pdfStore.ExtractTablesAsync("filing-test", startPage: 1, endPage: 2);
        Assert.True(tables.TotalPages >= 1);
    }
}

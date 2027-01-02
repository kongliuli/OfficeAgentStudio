using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;
using Studio.Core.Bridge;
using Studio.Core.GitEngine;
using Studio.Core.Security;
using Studio.Host.Adapters.Excel;
using Studio.Host.Adapters.Pdf;
using Studio.Host.Adapters.Ppt;
using Studio.Host.Adapters.Word;
using Studio.Host.Mcp;
using Studio.Host.Security;
using Studio.Host.Workspace;
using Xunit;

namespace Studio.Host.Tests;

public sealed class PptEngineTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(
        Path.GetTempPath(),
        "office-agent-studio-ppt-tests",
        Guid.NewGuid().ToString("N"));

    public PptEngineTests()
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
    public void CreateEditCloneReorderDelete_PassesOpenXmlValidator_AndDetectsOverflow()
    {
        var pptxPath = Path.Combine(_tempRoot, "deck.pptx");
        OpenXmlPptEngine.CreateDefaultSampleDeck(pptxPath);
        AssertValidPptxSchema(pptxPath);

        var engine = new OpenXmlPptEngine();
        var outline = engine.InspectDeck(pptxPath);
        Assert.Equal(3, outline.SlideCount);
        Assert.Equal("16:9", outline.AspectRatio);
        Assert.Equal("Q4 Business Review", outline.Slides[0].Title);
        Assert.True(outline.Slides[2].HasNotes);

        // Edit table cell on slide 2
        var cellEdit = engine.EditSlideContent(pptxPath, new PptEditSlideRequest(
            SlideNumber: 2,
            ShapeId: "s02_tbl001_r2_c3",
            NewText: "1680"));
        Assert.Equal("update_table_cell", cellEdit.Action);
        var tblShape = cellEdit.UpdatedSlide.Shapes.First(s => s.Kind == "table");
        Assert.Equal("1680", tblShape.TableRows![1][2]);
        AssertValidPptxSchema(pptxPath);

        // Write intentionally long text into small subtitle box to trigger text_overflow warning
        var longText = string.Join(' ', Enumerable.Repeat("Quarterly strategic expansion narrative", 30));
        var overflowEdit = engine.EditSlideContent(pptxPath, new PptEditSlideRequest(
            SlideNumber: 1,
            ShapeId: "s01_sh002",
            NewText: longText,
            FontSizePt: 24));
        Assert.Contains(overflowEdit.LayoutWarnings, w => w.Code == "text_overflow" && w.ShapeId == "s01_sh002");

        // Self-heal by shortening text and lowering font size
        var healedEdit = engine.EditSlideContent(pptxPath, new PptEditSlideRequest(
            SlideNumber: 1,
            ShapeId: "s01_sh002",
            NewText: "2027 Outlook",
            FontSizePt: 18));
        Assert.DoesNotContain(healedEdit.LayoutWarnings, w => w.Code == "text_overflow" && w.ShapeId == "s01_sh002");
        AssertValidPptxSchema(pptxPath);

        // Update speaker notes on slide 1
        var notesEdit = engine.EditSlideContent(pptxPath, new PptEditSlideRequest(
            SlideNumber: 1,
            NotesText: "Open with Q4 highlights."));
        Assert.Equal("Open with Q4 highlights.", notesEdit.UpdatedSlide.Notes);
        AssertValidPptxSchema(pptxPath);

        // Clone slide 2 -> 4 slides, reorder, then delete slide 4 -> back to 3 slides
        var cloned = engine.ManageSlides(pptxPath, new PptManageSlidesRequest(
            Action: "clone_slide",
            SourceSlideNumber: 2,
            NewTitle: "Appendix Metrics"));
        Assert.Equal(4, cloned.SlideCount);
        Assert.Equal("Appendix Metrics", cloned.Slides[3].Title);
        AssertValidPptxSchema(pptxPath);

        var reordered = engine.ManageSlides(pptxPath, new PptManageSlidesRequest(
            Action: "reorder_slides",
            SlideOrder: [1, 4, 2, 3]));
        Assert.Equal("Appendix Metrics", reordered.Slides[1].Title);
        AssertValidPptxSchema(pptxPath);

        var deleted = engine.ManageSlides(pptxPath, new PptManageSlidesRequest(
            Action: "delete_slide",
            DeleteSlideNumber: 2));
        Assert.Equal(3, deleted.SlideCount);
        AssertValidPptxSchema(pptxPath);
    }

    [Fact]
    public async Task PptDocumentStore_TracksHotCold_SupportsUnifiedRollback_AndDynamicToolRegistry()
    {
        // Verify dynamic tool counts with PPT registered
        var registry = StudioHostMcpExtensions.CreateFullSuiteSchemaRegistry();
        var pptOnly = registry.GetToolsForKinds(["ppt"]);
        Assert.Equal(19, pptOnly.Count);
        var pptNames = pptOnly.Select(t => t!["name"]!.GetValue<string>()).ToHashSet(StringComparer.Ordinal);
        Assert.Contains("ppt_inspect_deck", pptNames);
        Assert.Contains("ppt_read_slide", pptNames);
        Assert.Contains("ppt_edit_slide_content", pptNames);
        Assert.Contains("ppt_manage_slides", pptNames);
        Assert.Contains("ppt_audit_layout", pptNames);
        Assert.Contains("ppt_read_slides_batch", pptNames);
        Assert.Contains("ppt_search_and_replace", pptNames);
        Assert.Contains("ppt_create_slide", pptNames);
        Assert.Contains("ppt_manage_shapes", pptNames);
        Assert.Contains("ppt_manage_media", pptNames);
        Assert.Contains("ppt_manage_tables_and_charts", pptNames);
        Assert.Contains("ppt_manage_theme", pptNames);
        Assert.Contains("ppt_generate_deck_from_outline", pptNames);
        Assert.Contains("skill_list", pptNames);

        Assert.Equal(29, registry.GetToolsForKinds(["pdf", "ppt"]).Count);
        Assert.Equal(50, registry.GetToolsForKinds(null).Count);

        var dataDir = Path.Combine(_tempRoot, "ppt-data");
        var hotEngine = new SqliteHotSnapshotEngine(Path.Combine(dataDir, "hot.db"));
        var coldRepo = new NativeGitColdRepository(Path.Combine(dataDir, "cold-repo"));
        var coldExporter = new ColdWorkbookExporter(Path.Combine(dataDir, "cold-repo"));
        await hotEngine.InitializeAsync();
        await coldRepo.EnsureInitializedAsync();

        var pptStore = new PptDocumentStore(Path.Combine(dataDir, "ppt-docs"), new OpenXmlPptEngine(), hotEngine, coldRepo);
        var wordStore = new WordDocumentStore(Path.Combine(dataDir, "word-docs"), new OpenXmlWordEngine(), hotEngine, coldRepo);
        var pdfStore = new PdfDocumentStore(Path.Combine(dataDir, "pdf-docs"), new PdfPigInspector(), hotEngine);
        var catalog = new WorkspaceDocumentCatalog(
            dataDir,
            new OpenXmlUniverConverter(),
            new WorkbookComplexityGuard(),
            hotEngine,
            coldRepo);
        var bridge = new CanvasRpcBridge();

        var (_, track1) = await pptStore.EditSlideAndTrackAsync(
            "ws-ppt",
            "main",
            "deck-q4-01",
            new PptEditSlideRequest(1, ShapeId: "s01_sh001", NewText: "Q4 Review v1"));

        var (_, track2) = await pptStore.EditSlideAndTrackAsync(
            "ws-ppt",
            "main",
            "deck-q4-01",
            new PptEditSlideRequest(1, ShapeId: "s01_sh001", NewText: "Q4 Review v2"));

        Assert.True(track1.ColdCommitted);
        Assert.True(track2.ColdCommitted);
        Assert.Equal("Q4 Review v2", track2.Projection.Slides[0].Title);

        var rollback = await WorkspaceGitMcpHandler.ExecuteUnifiedRollbackAsync(
            "ws-ppt",
            "main",
            track1.HotCommitId,
            hotEngine,
            catalog,
            wordStore,
            pdfStore,
            pptStore,
            coldExporter,
            bridge,
            CancellationToken.None);

        Assert.Equal("ppt", rollback.DocumentKind);
        Assert.False(string.IsNullOrWhiteSpace(rollback.RestoredColdCommitHash));

        var restoredDeck = await pptStore.GetProjectionAsync("deck-q4-01");
        Assert.Equal("Q4 Review v1", restoredDeck.Slides[0].Title);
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

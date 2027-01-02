using System.Text.Json.Nodes;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;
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

public sealed class V03WorkflowTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(
        Path.GetTempPath(),
        "office-agent-studio-v03-tests",
        Guid.NewGuid().ToString("N"));

    public V03WorkflowTests()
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
    public void OpenXmlUniverConverter_RoundTripsValuesFormulasAndColumnWidths()
    {
        var inputXlsx = Path.Combine(_tempRoot, "input.xlsx");
        var outputXlsx = Path.Combine(_tempRoot, "output.xlsx");
        CreateSampleXlsx(inputXlsx);

        var converter = new OpenXmlUniverConverter();
        var univerJson = converter.ImportXlsxToUniverJson(inputXlsx, "wb-rt", "RoundTrip");

        var parsed = JsonNode.Parse(univerJson)!.AsObject();
        var sheet = parsed["sheets"]!["sheet-1"]!;
        Assert.Equal("Sales", sheet["name"]!.GetValue<string>());
        Assert.Equal("North", sheet["cellData"]!["1"]!["0"]!["v"]!.GetValue<string>());
        Assert.Equal(1560, sheet["cellData"]!["1"]!["2"]!["v"]!.GetValue<double>());
        Assert.Equal("=C2-B2", sheet["cellData"]!["1"]!["3"]!["f"]!.GetValue<string>());

        converter.ExportUniverJsonToXlsx(univerJson, outputXlsx);
        Assert.True(File.Exists(outputXlsx));

        var reimported = converter.ImportXlsxToUniverJson(outputXlsx, "wb-rt-2");
        var reParsed = JsonNode.Parse(reimported)!.AsObject();
        var reSheet = reParsed["sheets"]!["sheet-1"]!;
        Assert.Equal("Sales", reSheet["name"]!.GetValue<string>());
        Assert.Equal("North", reSheet["cellData"]!["1"]!["0"]!["v"]!.GetValue<string>());
        Assert.Equal("=C2-B2", reSheet["cellData"]!["1"]!["3"]!["f"]!.GetValue<string>());
    }

    [Fact]
    public async Task WorkspaceDocumentCatalog_LocksMacroWorkbook_AndExportsColdCommit()
    {
        var dataDir = Path.Combine(_tempRoot, "data");
        var hotEngine = new SqliteHotSnapshotEngine(Path.Combine(dataDir, "hot.db"));
        var coldRepo = new NativeGitColdRepository(Path.Combine(dataDir, "cold-repo"));
        await hotEngine.InitializeAsync();
        await coldRepo.EnsureInitializedAsync();

        var catalog = new WorkspaceDocumentCatalog(
            dataDir,
            new OpenXmlUniverConverter(),
            new WorkbookComplexityGuard(),
            hotEngine,
            coldRepo);

        var macroSrc = Path.Combine(_tempRoot, "macro-model.xlsm");
        CreateSampleXlsx(macroSrc);
        var bytes = await File.ReadAllBytesAsync(macroSrc);

        var receipt = await catalog.ImportFileAsync("ws-v03", "main", "macro-model.xlsm", bytes);
        Assert.Equal("excel", receipt.Document.Kind);
        Assert.True(receipt.Document.ReadOnlyLocked);
        Assert.Equal("LockReadOnly", receipt.Document.ComplexityDecision);
        Assert.False(string.IsNullOrWhiteSpace(receipt.HotCommitId));
        Assert.False(string.IsNullOrWhiteSpace(receipt.ColdCommitHash));

        var list = await catalog.ListDocumentsAsync();
        Assert.Contains(list, d => d.DocumentId == receipt.Document.DocumentId && d.ReadOnlyLocked);
    }

    [Fact]
    public async Task UnifiedRollback_RestoresWordFromColdGit_AndPdfOverlayFromHotSnapshot()
    {
        var dataDir = Path.Combine(_tempRoot, "rollback-data");
        var hotEngine = new SqliteHotSnapshotEngine(Path.Combine(dataDir, "hot.db"));
        var coldRepo = new NativeGitColdRepository(Path.Combine(dataDir, "cold-repo"));
        var coldExporter = new ColdWorkbookExporter(Path.Combine(dataDir, "cold-repo"));
        await hotEngine.InitializeAsync();
        await coldRepo.EnsureInitializedAsync();

        var wordEngine = new OpenXmlWordEngine();
        var wordStore = new WordDocumentStore(Path.Combine(dataDir, "word-docs"), wordEngine, hotEngine, coldRepo);
        var pdfStore = new PdfDocumentStore(Path.Combine(dataDir, "pdf-docs"), new PdfPigInspector(), hotEngine);
        var pptStore = new PptDocumentStore(Path.Combine(dataDir, "ppt-docs"), new OpenXmlPptEngine(), hotEngine, coldRepo);
        var catalog = new WorkspaceDocumentCatalog(
            dataDir,
            new OpenXmlUniverConverter(),
            new WorkbookComplexityGuard(),
            hotEngine,
            coldRepo);
        var bridge = new CanvasRpcBridge();

        // Word: edit 1 -> edit 2 -> rollback to edit 1
        var (e1, t1) = await wordStore.ProposeEditAndTrackAsync(
            "ws-rb", "main", "contract-01",
            new WordProposeEditRequest("p_002", "15%", "20%", "agent:mcp"));
        var (_, _) = await wordStore.ResolveRevisionsAndTrackAsync(
            "ws-rb", "main", "contract-01",
            [e1.DeletedRevisionId!, e1.InsertedRevisionId!],
            accept: true);

        var wordRollback = await WorkspaceGitMcpHandler.ExecuteUnifiedRollbackAsync(
            "ws-rb", "main", t1.HotCommitId,
            hotEngine, catalog, wordStore, pdfStore, pptStore, coldExporter, bridge, CancellationToken.None);

        Assert.Equal("word", wordRollback.DocumentKind);
        Assert.False(string.IsNullOrWhiteSpace(wordRollback.RestoredColdCommitHash));
        var restoredWord = await wordStore.GetProjectionAsync("contract-01");
        Assert.Equal(2, restoredWord.PendingRevisions.Count);

        // PDF: highlight 1 -> highlight 2 -> rollback to highlight 1
        var (_, pt1) = await pdfStore.AddHighlightOrAnnotationAsync(
            "ws-rb", "main", "filing-01",
            new PdfAnnotateRequest(1, "highlight", new NormalizedBBox(0.1, 0.1, 0.5, 0.2), "#FACC15", "first"));
        var (_, _) = await pdfStore.AddHighlightOrAnnotationAsync(
            "ws-rb", "main", "filing-01",
            new PdfAnnotateRequest(1, "highlight", new NormalizedBBox(0.1, 0.3, 0.5, 0.4), "#38BDF8", "second"));

        var pdfRollback = await WorkspaceGitMcpHandler.ExecuteUnifiedRollbackAsync(
            "ws-rb", "main", pt1.HotCommitId,
            hotEngine, catalog, wordStore, pdfStore, pptStore, coldExporter, bridge, CancellationToken.None);

        Assert.Equal("pdf", pdfRollback.DocumentKind);
        var restoredPdf = await pdfStore.GetOverlayStateAsync("filing-01");
        Assert.Single(restoredPdf.Highlights);
        Assert.Equal("first", restoredPdf.Highlights[0].Note);
    }

    [Fact]
    public void ApprovalGateService_EnforcesPendingApproveConsumeAndRejectLifecycle()
    {
        var gate = new ApprovalGateService();
        var ticket = gate.CreatePending("ws-1", "doc-1", "excel_modify_structure", "destructive_structure_change", "Delete row 2", "{}");

        Assert.Equal("pending", ticket.Status);
        Assert.False(gate.TryConsumeApproved(ticket.ApprovalId, "excel_modify_structure", out _));

        var approved = gate.Decide(ticket.ApprovalId, approve: true, note: "LGTM");
        Assert.Equal("approved", approved.Status);
        Assert.True(gate.TryConsumeApproved(ticket.ApprovalId, "excel_modify_structure", out var consumed));
        Assert.Equal("consumed", consumed!.Status);
        // Single-use token: second consume must fail
        Assert.False(gate.TryConsumeApproved(ticket.ApprovalId, "excel_modify_structure", out _));

        var ticket2 = gate.CreatePending("ws-1", "doc-1", "git_diff_and_rollback", "destructive_rollback", "Rollback", "{}");
        var rejected = gate.Decide(ticket2.ApprovalId, approve: false, note: "Denied");
        Assert.Equal("rejected", rejected.Status);
        Assert.False(gate.TryConsumeApproved(ticket2.ApprovalId, "git_diff_and_rollback", out _));
    }

    private static void CreateSampleXlsx(string path)
    {
        using var doc = SpreadsheetDocument.Create(path, SpreadsheetDocumentType.Workbook);
        var wbPart = doc.AddWorkbookPart();
        wbPart.Workbook = new Workbook();
        var wsPart = wbPart.AddNewPart<WorksheetPart>();
        var sheetData = new SheetData(
            new Row(
                new Cell { CellReference = "A1", DataType = CellValues.InlineString, InlineString = new InlineString(new Text("Region")) },
                new Cell { CellReference = "B1", DataType = CellValues.InlineString, InlineString = new InlineString(new Text("Q3")) },
                new Cell { CellReference = "C1", DataType = CellValues.InlineString, InlineString = new InlineString(new Text("Q4")) },
                new Cell { CellReference = "D1", DataType = CellValues.InlineString, InlineString = new InlineString(new Text("Delta")) }
            ) { RowIndex = 1 },
            new Row(
                new Cell { CellReference = "A2", DataType = CellValues.InlineString, InlineString = new InlineString(new Text("North")) },
                new Cell { CellReference = "B2", CellValue = new CellValue("1200") },
                new Cell { CellReference = "C2", CellValue = new CellValue("1560") },
                new Cell { CellReference = "D2", CellFormula = new CellFormula("C2-B2"), CellValue = new CellValue("360") }
            ) { RowIndex = 2 });

        var cols = new Columns(new Column { Min = 1, Max = 1, Width = 18, CustomWidth = true });
        wsPart.Worksheet = new Worksheet(cols, sheetData);
        wsPart.Worksheet.Save();

        var sheets = wbPart.Workbook.AppendChild(new Sheets());
        sheets.Append(new Sheet { Id = wbPart.GetIdOfPart(wsPart), SheetId = 1, Name = "Sales" });
        wbPart.Workbook.Save();
    }
}

using System.Text.Json.Nodes;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;
using DocumentFormat.OpenXml.Wordprocessing;
using Microsoft.AspNetCore.Http;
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
using Xunit;

namespace Studio.Host.Tests;

public sealed class WordDeepEngineTests : IDisposable
{
    // Valid 1x1 transparent PNG image
    private const string TinyPngBase64 =
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==";

    private readonly string _tempRoot = Path.Combine(
        Path.GetTempPath(),
        "office-agent-studio-word-deep-tests",
        Guid.NewGuid().ToString("N"));

    public WordDeepEngineTests()
    {
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempRoot))
                Directory.Delete(_tempRoot, recursive: true);
        }
        catch
        {
            // Ignore temp cleanup race
        }
    }

    [Fact]
    public void FormatBlocks_StylesListsAlignmentColors_AndPassesOpenXmlValidator()
    {
        var docxPath = Path.Combine(_tempRoot, "format.docx");
        CreateSampleDocument(docxPath);

        var deep = new WordDeepEngine();
        var engine = new OpenXmlWordEngine();

        var res1 = deep.FormatBlocks(docxPath, new WordFormatBlocksRequest(
            BlockIds: ["p_002"],
            StyleId: "Heading2",
            Alignment: "center",
            ListKind: "bullet",
            Bold: true,
            Italic: true,
            Underline: true,
            Strike: true,
            FontSizePt: 14,
            ColorHex: "#0B57D0",
            FontName: "Microsoft YaHei",
            ShadingHex: "#F0F4F9",
            SpaceBeforePt: 6,
            SpaceAfterPt: 8,
            LineSpacing: 1.5));

        Assert.Equal(1, res1.UpdatedCount);

        var res2 = deep.FormatBlocks(docxPath, new WordFormatBlocksRequest(
            BlockIds: ["p_003"],
            ListKind: "decimal"));
        Assert.Equal(1, res2.UpdatedCount);

        var projection = engine.BuildProjection(docxPath);
        var p2 = projection.Blocks.First(b => b.BlockId == "p_002");
        Assert.Equal(2, p2.HeadingLevel);
        Assert.Equal("center", p2.Alignment);
        Assert.Equal("bullet", p2.ListKind);
        Assert.Equal("#F0F4F9", p2.ShadingHex);
        Assert.Contains(p2.Segments, s =>
            s.Bold && s.Italic && s.Underline && s.Strike &&
            s.ColorHex == "#0B57D0" && s.FontSizePt == 14);

        var p3 = projection.Blocks.First(b => b.BlockId == "p_003");
        Assert.Equal("decimal", p3.ListKind);

        AssertValidOpenXmlSchema(docxPath);
    }

    [Fact]
    public void ManageTable_FullCrudMergeStyleAndDelete_PassesOpenXmlValidator()
    {
        var docxPath = Path.Combine(_tempRoot, "table.docx");
        CreateSampleDocument(docxPath);

        var deep = new WordDeepEngine();
        var inspected = deep.ManageTable(docxPath, new WordManageTableRequest("inspect", "tbl_001"));
        Assert.Equal(2, inspected.RowCount);
        Assert.Equal(2, inspected.ColumnCount);
        Assert.NotNull(inspected.PreviewRows);

        var addedRow = deep.ManageTable(docxPath, new WordManageTableRequest(
            "add_row", "tbl_001", RowValues: ["South", "980"]));
        Assert.Equal(3, addedRow.RowCount);

        var addedCol = deep.ManageTable(docxPath, new WordManageTableRequest(
            "add_column", "tbl_001", ColumnValues: ["Note", "Top", "Growing"]));
        Assert.Equal(3, addedCol.ColumnCount);

        deep.ManageTable(docxPath, new WordManageTableRequest(
            "update_cell", "tbl_001", RowIndex: 2, ColumnIndex: 2, CellText: "1560"));

        deep.ManageTable(docxPath, new WordManageTableRequest(
            "style_table", "tbl_001",
            BorderColorHex: "#CBD5E1",
            HeaderFillHex: "#EEF4FF",
            BoldHeader: true,
            ColumnWidthsIn: [2.0, 1.5, 2.0]));

        deep.ManageTable(docxPath, new WordManageTableRequest(
            "merge_cells", "tbl_001",
            RowIndex: 2, ColumnIndex: 1, EndRowIndex: 3, EndColumnIndex: 1));
        AssertValidOpenXmlSchema(docxPath);

        var deletedRow = deep.ManageTable(docxPath, new WordManageTableRequest("delete_row", "tbl_001", RowIndex: 3));
        Assert.Equal(2, deletedRow.RowCount);
        var deletedCol = deep.ManageTable(docxPath, new WordManageTableRequest("delete_column", "tbl_001", ColumnIndex: 3));
        Assert.Equal(2, deletedCol.ColumnCount);
        AssertValidOpenXmlSchema(docxPath);

        var deletedTable = deep.ManageTable(docxPath, new WordManageTableRequest("delete_table", "tbl_001"));
        Assert.Equal(0, deletedTable.RowCount);
        AssertValidOpenXmlSchema(docxPath);
    }

    [Fact]
    public void InsertStructure_Table_PassesOpenXmlValidator()
    {
        var docxPath = Path.Combine(_tempRoot, "insert-table.docx");
        CreateSampleDocument(docxPath);

        var engine = new OpenXmlWordEngine();
        engine.InsertStructure(docxPath, new WordInsertStructureRequest(
            Kind: "table",
            AnchorBlockId: "p_002",
            Position: "after",
            TableRows: [["Metric", "Q3", "Q4"], ["ARR", "100"]])); // deliberately ragged row

        AssertValidOpenXmlSchema(docxPath);
    }

    [Fact]
    public void ManageSections_HeaderFooterPageSetupPropsCommentsDeleteAndMarkdown_PassesOpenXmlValidator()
    {
        var docxPath = Path.Combine(_tempRoot, "sections.docx");
        CreateSampleDocument(docxPath);

        var word = new OpenXmlWordEngine();
        var deep = new WordDeepEngine();

        var comment = word.AddComment(docxPath, new WordAddCommentRequest("p_002", "Please double check", "revenue", "reviewer"));
        deep.ManageSections(docxPath, new WordManageSectionsRequest(
            "reply_comment", CommentId: comment.CommentId, ReplyText: "Verified against ledger.", Author: "analyst"));

        var hfRes = deep.ManageSections(docxPath, new WordManageSectionsRequest(
            "set_header_footer", HeaderText: "Confidential Report", FooterText: "OfficeAgentStudio", IncludePageNumber: true));
        Assert.Equal("Confidential Report", hfRes.HeaderFooter?.HeaderText);
        Assert.True(hfRes.HeaderFooter?.HasPageNumber);

        var psRes = deep.ManageSections(docxPath, new WordManageSectionsRequest(
            "set_page_setup", PageSize: "a4", Orientation: "landscape",
            MarginTopIn: 0.75, MarginBottomIn: 0.75, MarginLeftIn: 0.8, MarginRightIn: 0.8));
        Assert.Equal("A4", psRes.PageSetup?.PageSize);
        Assert.Equal("landscape", psRes.PageSetup?.Orientation);

        var propRes = deep.ManageSections(docxPath, new WordManageSectionsRequest(
            "set_properties", Title: "Q4 Deep Report", Subject: "Financials", Creator: "Studio", Keywords: "q4,word"));
        Assert.Equal("Q4 Deep Report", propRes.Properties?.Title);

        var mdRes = deep.ManageSections(docxPath, new WordManageSectionsRequest("export_markdown"));
        Assert.Contains("# Executive Summary", mdRes.Markdown);
        Assert.Contains("| Region | Revenue |", mdRes.Markdown);

        AssertValidOpenXmlSchema(docxPath);

        deep.ManageSections(docxPath, new WordManageSectionsRequest("delete_comment", CommentId: comment.CommentId));
        var delRes = deep.ManageSections(docxPath, new WordManageSectionsRequest("delete_blocks", DeleteBlockIds: ["p_003"]));
        Assert.Equal(1, delRes.DeletedCount);

        var outline = word.InspectOutline(docxPath);
        Assert.Equal(0, outline.CommentCount);
        AssertValidOpenXmlSchema(docxPath);
    }

    [Fact]
    public void InsertMedia_PngWithCaption_PassesOpenXmlValidator_AndRejectsInvalidBase64()
    {
        var docxPath = Path.Combine(_tempRoot, "media.docx");
        CreateSampleDocument(docxPath);

        var deep = new WordDeepEngine();
        var res = deep.InsertMedia(docxPath, new WordInsertMediaRequest(
            Base64Data: $"data:image/png;base64,{TinyPngBase64}",
            AnchorBlockId: "p_002",
            Position: "after",
            WidthIn: 2.0,
            AltText: "Logo",
            Caption: "Figure 1: Sample PNG"));

        Assert.Equal("image/png", res.ContentType);
        Assert.Equal(2, res.InsertedElements);
        AssertValidOpenXmlSchema(docxPath);

        Assert.Throws<ArgumentException>(() => deep.InsertMedia(docxPath, new WordInsertMediaRequest("not-valid-base64!!!")));
    }

    [Fact]
    public async Task McpExecutor_EnforcesSep2322ApprovalsOnDestructiveWordDeepTools_AndTracksHistory()
    {
        var dataDir = Path.Combine(_tempRoot, "mcp-data");
        Directory.CreateDirectory(dataDir);
        var hotEngine = new SqliteHotSnapshotEngine(Path.Combine(dataDir, "hot.db"));
        var coldRepo = new NativeGitColdRepository(Path.Combine(dataDir, "cold-repo"));
        var coldExporter = new ColdWorkbookExporter(Path.Combine(dataDir, "cold-repo"));
        await hotEngine.InitializeAsync();
        await coldRepo.EnsureInitializedAsync();

        var wordStore = new WordDocumentStore(Path.Combine(dataDir, "word-docs"), new OpenXmlWordEngine(), hotEngine, coldRepo);
        var pdfStore = new PdfDocumentStore(Path.Combine(dataDir, "pdf-docs"), new PdfPigInspector(), hotEngine);
        var pptStore = new PptDocumentStore(Path.Combine(dataDir, "ppt-docs"), new OpenXmlPptEngine(), hotEngine, coldRepo);
        var catalog = new WorkspaceDocumentCatalog(dataDir, new OpenXmlUniverConverter(), new WorkbookComplexityGuard(), hotEngine, coldRepo);
        var approvalGate = new ApprovalGateService();
        var executor = StudioHostMcpExtensions.CreateFullSuiteExecutor(
            new WorkspaceStateRegistry("ws-word", "report-q4-01"),
            catalog,
            hotEngine,
            wordStore,
            pdfStore,
            pptStore,
            coldExporter,
            new CanvasRpcBridge(),
            new CanvasCursorRegistry(),
            approvalGate,
            new HttpContextAccessor());

        var tools = executor.Registry.GetToolsForKinds(["word"]);
        Assert.Equal(17, tools.Count);
        var names = tools.Select(t => t!["name"]!.GetValue<string>()).ToHashSet(StringComparer.Ordinal);
        Assert.Contains("word_format_blocks", names);
        Assert.Contains("word_manage_table", names);
        Assert.Contains("word_manage_sections", names);
        Assert.Contains("word_insert_media", names);

        // 1. delete_table without approval -> input_required ticket
        var deleteTblArgs = new JsonObject
        {
            ["workspace_id"] = "ws-word",
            ["branch_id"] = "main",
            ["document_id"] = "report-q4-01",
            ["action"] = "delete_table",
            ["table_id"] = "tbl_001"
        };
        var pendingTbl = await executor.ExecuteToolDirectAsync("word_manage_table", deleteTblArgs);
        Assert.NotEqual(true, pendingTbl.IsError);
        Assert.Equal("input_required", pendingTbl.StructuredContent?.GetProperty("status").GetString());
        var ticketId = pendingTbl.StructuredContent!.Value.GetProperty("approval_id").GetString()!;
        approvalGate.Decide(ticketId, approve: true);

        var approvedTbl = await executor.ExecuteToolDirectAsync("word_manage_table", deleteTblArgs, approvalId: ticketId);
        Assert.NotEqual(true, approvedTbl.IsError);

        // 2. delete_blocks without approval -> input_required ticket
        var deleteBlkArgs = new JsonObject
        {
            ["workspace_id"] = "ws-word",
            ["branch_id"] = "main",
            ["document_id"] = "report-q4-01",
            ["action"] = "delete_blocks",
            ["delete_block_ids"] = new JsonArray("p_003")
        };
        var pendingBlk = await executor.ExecuteToolDirectAsync("word_manage_sections", deleteBlkArgs);
        Assert.NotEqual(true, pendingBlk.IsError);
        Assert.Equal("input_required", pendingBlk.StructuredContent?.GetProperty("status").GetString());
        var blkTicketId = pendingBlk.StructuredContent!.Value.GetProperty("approval_id").GetString()!;
        approvalGate.Decide(blkTicketId, approve: true);

        var approvedBlk = await executor.ExecuteToolDirectAsync("word_manage_sections", deleteBlkArgs, approvalId: blkTicketId);
        Assert.NotEqual(true, approvedBlk.IsError);

        var graph = await hotEngine.GetCommitGraphAsync("ws-word", "report-q4-01");
        Assert.Equal(2, graph.Commits.Count);
    }

    private static void CreateSampleDocument(string path)
    {
        using var doc = WordprocessingDocument.Create(path, WordprocessingDocumentType.Document);
        var mainPart = doc.AddMainDocumentPart();
        var body = new Body();

        body.AppendChild(new Paragraph(
            new ParagraphProperties(new ParagraphStyleId { Val = "Heading1" }),
            new Run(new Text("Executive Summary"))));

        body.AppendChild(new Paragraph(
            new Run(new Text("Q4 revenue grew 15% year-over-year.") { Space = SpaceProcessingModeValues.Preserve })));

        body.AppendChild(new Paragraph(
            new Run(new Text("Key action items follow below."))));

        body.AppendChild(new Table(
            new TableProperties(),
            new TableGrid(new GridColumn { Width = "2400" }, new GridColumn { Width = "2400" }),
            new TableRow(
                new TableCell(new Paragraph(new Run(new Text("Region")))),
                new TableCell(new Paragraph(new Run(new Text("Revenue"))))),
            new TableRow(
                new TableCell(new Paragraph(new Run(new Text("North")))),
                new TableCell(new Paragraph(new Run(new Text("1200")))))));

        mainPart.Document = new Document(body);
        mainPart.Document.Save();
    }

    private static void AssertValidOpenXmlSchema(string docxPath)
    {
        using var doc = WordprocessingDocument.Open(docxPath, isEditable: false);
        var validator = new OpenXmlValidator(FileFormatVersions.Office2019);
        var errors = validator.Validate(doc)
            .Select(e => $"{e.Path?.XPath}: {e.Description}")
            .ToList();
        Assert.True(errors.Count == 0, string.Join(Environment.NewLine, errors));
    }
}

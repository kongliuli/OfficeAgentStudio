using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;
using DocumentFormat.OpenXml.Wordprocessing;
using Studio.Core.GitEngine;
using Studio.Host.Adapters.Word;
using Studio.Host.Mcp;
using Xunit;

namespace Studio.Host.Tests;

public sealed class WordEngineTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(
        Path.GetTempPath(),
        "office-agent-studio-word-tests",
        Guid.NewGuid().ToString("N"));

    public WordEngineTests()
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
    public void ProposeEdit_SplitsFormattedRuns_CreatesValidTrackChanges_AndPassesOpenXmlValidator()
    {
        var docxPath = Path.Combine(_tempRoot, "contract.docx");
        CreateSampleDocument(docxPath);

        var engine = new OpenXmlWordEngine();
        var outline = engine.InspectOutline(docxPath);
        Assert.Equal(4, outline.TotalBlocks);
        Assert.Equal(1, outline.TableCount);
        Assert.Single(outline.Headings);
        Assert.Equal("p_001", outline.Headings[0].BlockId);

        // Replace text spanning across a normal Run and a bold Run in p_002
        var editResult = engine.ProposeEdit(docxPath, new WordProposeEditRequest(
            BlockId: "p_002",
            FindText: "revenue grew 15% year",
            ReplaceText: "revenue grew 22% year",
            Author: "agent:analyst"));

        Assert.NotNull(editResult.DeletedRevisionId);
        Assert.NotNull(editResult.InsertedRevisionId);
        Assert.Contains(editResult.UpdatedBlock.Segments, s => s.Kind == "del" && s.Text == "revenue grew 15% year");
        Assert.Contains(editResult.UpdatedBlock.Segments, s => s.Kind == "ins" && s.Text == "revenue grew 22% year");
        Assert.Equal("Q4 revenue grew 22% year-over-year.", editResult.UpdatedBlock.PlainText);

        // Also propose an edit inside a table cell
        var cellEdit = engine.ProposeEdit(docxPath, new WordProposeEditRequest(
            BlockId: "tbl_001_r1_c2",
            FindText: "1200",
            ReplaceText: "1560",
            Author: "agent:analyst"));

        Assert.Equal("1560", cellEdit.UpdatedBlock.PlainText);

        AssertValidOpenXmlSchema(docxPath);
    }

    [Fact]
    public void AddComment_AnchorsToSpan_AndPassesOpenXmlValidator()
    {
        var docxPath = Path.Combine(_tempRoot, "commented.docx");
        CreateSampleDocument(docxPath);

        var engine = new OpenXmlWordEngine();
        var commentRes = engine.AddComment(docxPath, new WordAddCommentRequest(
            BlockId: "p_002",
            AnchorText: "15%",
            CommentText: "Verify against audited Q4 Excel sheet.",
            Author: "agent:reviewer",
            Initials: "AR"));

        Assert.False(string.IsNullOrWhiteSpace(commentRes.CommentId));

        var outline = engine.InspectOutline(docxPath);
        Assert.Equal(1, outline.CommentCount);
        Assert.Equal("p_002", outline.Comments[0].BlockId);
        Assert.Equal("Verify against audited Q4 Excel sheet.", outline.Comments[0].Text);

        AssertValidOpenXmlSchema(docxPath);
    }

    [Fact]
    public void ResolveRevisions_AcceptAndReject_RestoreExactTextAndSchemaValidity()
    {
        var docxAccept = Path.Combine(_tempRoot, "accept.docx");
        var docxReject = Path.Combine(_tempRoot, "reject.docx");
        CreateSampleDocument(docxAccept);
        CreateSampleDocument(docxReject);

        var engine = new OpenXmlWordEngine();

        var r1 = engine.ProposeEdit(docxAccept, new WordProposeEditRequest("p_002", "15%", "25%"));
        var acceptRes = engine.ResolveRevisions(docxAccept, [r1.DeletedRevisionId!, r1.InsertedRevisionId!], accept: true);
        Assert.Equal(2, acceptRes.AcceptedCount);
        Assert.Equal(0, acceptRes.RejectedCount);

        var acceptedBlock = engine.ReadBlocks(docxAccept, "p_002", 1)[0];
        Assert.Equal("Q4 revenue grew 25% year-over-year.", acceptedBlock.PlainText);
        Assert.DoesNotContain(acceptedBlock.Segments, s => s.Kind is "ins" or "del");
        AssertValidOpenXmlSchema(docxAccept);

        var r2 = engine.ProposeEdit(docxReject, new WordProposeEditRequest("p_002", "15%", "25%"));
        var rejectRes = engine.ResolveRevisions(docxReject, [r2.DeletedRevisionId!, r2.InsertedRevisionId!], accept: false);
        Assert.Equal(0, rejectRes.AcceptedCount);
        Assert.Equal(2, rejectRes.RejectedCount);

        var rejectedBlock = engine.ReadBlocks(docxReject, "p_002", 1)[0];
        Assert.Equal("Q4 revenue grew 15% year-over-year.", rejectedBlock.PlainText);
        Assert.DoesNotContain(rejectedBlock.Segments, s => s.Kind is "ins" or "del");
        AssertValidOpenXmlSchema(docxReject);
    }

    [Fact]
    public async Task WordDocumentStore_RecordsHotAndColdTracks_AndRegistryExposes5WordTools()
    {
        var tools = StudioHostMcpExtensions.CreateFullSuiteSchemaRegistry().GetTools(includeExcel: true, includeWord: true);
        Assert.Equal(30, tools.Count);
        var toolNames = tools.Select(t => t!["name"]!.GetValue<string>()).ToHashSet(StringComparer.Ordinal);
        Assert.Contains("word_inspect_outline", toolNames);
        Assert.Contains("word_read_blocks", toolNames);
        Assert.Contains("word_propose_edit", toolNames);
        Assert.Contains("word_manage_comments", toolNames);
        Assert.Contains("word_resolve_revisions", toolNames);

        var hotDb = Path.Combine(_tempRoot, "hot-word.db");
        var coldDir = Path.Combine(_tempRoot, "cold-word");
        var docsDir = Path.Combine(_tempRoot, "word-docs");

        var hotEngine = new SqliteHotSnapshotEngine(hotDb);
        var coldRepo = new NativeGitColdRepository(coldDir);
        await hotEngine.InitializeAsync();
        await coldRepo.EnsureInitializedAsync();

        var store = new WordDocumentStore(docsDir, new OpenXmlWordEngine(), hotEngine, coldRepo);
        var (edit, track1) = await store.ProposeEditAndTrackAsync(
            "ws-word",
            "main",
            "report-q4-01",
            new WordProposeEditRequest("p_002", "15%", "22%", "agent:mcp"));

        Assert.False(string.IsNullOrWhiteSpace(track1.HotCommitId));
        Assert.True(track1.ColdCommitted);
        Assert.False(string.IsNullOrWhiteSpace(track1.ColdCommitHash));
        Assert.Equal(2, track1.Projection.PendingRevisions.Count);

        var (resolved, track2) = await store.ResolveRevisionsAndTrackAsync(
            "ws-word",
            "main",
            "report-q4-01",
            [edit.DeletedRevisionId!, edit.InsertedRevisionId!],
            accept: true);

        Assert.Equal(2, resolved.AcceptedCount);
        Assert.Empty(track2.Projection.PendingRevisions);
        Assert.True(track2.ColdCommitted);

        var graph = await hotEngine.GetCommitGraphAsync("ws-word", "report-q4-01");
        Assert.Equal(2, graph.Commits.Count);
    }

    private static void CreateSampleDocument(string path)
    {
        using var doc = WordprocessingDocument.Create(path, WordprocessingDocumentType.Document);
        var mainPart = doc.AddMainDocumentPart();
        var body = new Body();

        // p_001: Heading1
        var heading = new Paragraph(
            new ParagraphProperties(new ParagraphStyleId { Val = "Heading1" }),
            new Run(new Text("Executive Summary")));
        body.AppendChild(heading);

        // p_002: Mixed normal + bold runs
        var mixedParagraph = new Paragraph(
            new Run(new Text("Q4 revenue grew ") { Space = SpaceProcessingModeValues.Preserve }),
            new Run(
                new RunProperties(new Bold()),
                new Text("15%") { Space = SpaceProcessingModeValues.Preserve }),
            new Run(new Text(" year-over-year.") { Space = SpaceProcessingModeValues.Preserve }));
        body.AppendChild(mixedParagraph);

        // tbl_001: 1x2 table (with required tblPr + tblGrid for strict OOXML schema validity)
        var table = new Table(
            new TableProperties(),
            new TableGrid(new GridColumn { Width = "2400" }, new GridColumn { Width = "2400" }),
            new TableRow(
                new TableCell(new Paragraph(new Run(new Text("North")))),
                new TableCell(new Paragraph(new Run(new Text("1200"))))));
        body.AppendChild(table);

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

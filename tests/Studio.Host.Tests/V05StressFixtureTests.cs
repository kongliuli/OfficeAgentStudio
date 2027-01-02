using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;
using DocumentFormat.OpenXml.Wordprocessing;
using Word = DocumentFormat.OpenXml.Wordprocessing;
using Studio.Host.Adapters.Excel;
using Studio.Host.Adapters.Pdf;
using Studio.Host.Adapters.Ppt;
using Studio.Host.Adapters.Word;
using Studio.Core.GitEngine;
using Xunit;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Content;
using PdfPageSize = UglyToad.PdfPig.Content.PageSize;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;

namespace Studio.Host.Tests;

public sealed class V05StressFixtureTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "office-studio-v05-stress-" + Guid.NewGuid().ToString("N"));

    public V05StressFixtureTests() => Directory.CreateDirectory(_root);
    public void Dispose() { try { Directory.Delete(_root, true); } catch { } }

    [Fact]
    public async Task Deterministic_office_fixtures_round_trip_and_commit_without_external_io()
    {
        var xlsx = Path.Combine(_root, "cross-sheet.xlsx");
        CreateWorkbook(xlsx);
        var converter = new OpenXmlUniverConverter();
        var json = converter.ImportXlsxToUniverJson(xlsx, "stress-book");
        Assert.Contains("Summary", json, StringComparison.Ordinal);
        var xlsxRoundTrip = Path.Combine(_root, "cross-sheet-roundtrip.xlsx");
        converter.ExportUniverJsonToXlsx(json, xlsxRoundTrip);
        Assert.Contains("Summary", converter.ImportXlsxToUniverJson(xlsxRoundTrip, "stress-book"));

        var docx = Path.Combine(_root, "tracked.docx");
        CreateWordFixture(docx);
        var word = new OpenXmlWordEngine();
        var edit = word.ProposeEdit(docx, new WordProposeEditRequest("p_001", "Revenue", "Revenue (audited)", "fixture"));
        Assert.Contains("audited", edit.UpdatedBlock.PlainText, StringComparison.Ordinal);

        var pdf = Path.Combine(_root, "multi-page.pdf");
        CreatePdfFixture(pdf);
        var pdfResult = new PdfPigInspector().ReadPages(pdf, 1, 2);
        Assert.Equal(2, pdfResult.TotalPages);
        Assert.Equal(2, pdfResult.Pages.Count);

        var pptx = Path.Combine(_root, "ten-slides.pptx");
        OpenXmlPptEngine.CreateDefaultSampleDeck(pptx);
        var ppt = new OpenXmlPptEngine();
        while (ppt.InspectDeck(pptx).SlideCount < 10)
        {
            ppt.ManageSlides(pptx, new PptManageSlidesRequest("clone_slide", SourceSlideNumber: 1, NewTitle: "Stress slide"));
        }
        Assert.Equal(10, ppt.InspectDeck(pptx).SlideCount);

        var hot = new SqliteHotSnapshotEngine(Path.Combine(_root, "hot.db"));
        await hot.InitializeAsync();
        var first = await hot.CommitAsync("stress", "main", "doc", "{\"revision\":1}", "fixture", "initial");
        var second = await hot.CommitAsync("stress", "main", "doc", "{\"revision\":2}", "fixture", "edited");
        var restored = await hot.ReconstructStateAsync("stress", second.Commit.CommitId);
        Assert.Contains("revision", restored.SnapshotJson, StringComparison.Ordinal);
        Assert.Equal(first.Commit.CommitId, second.Commit.ParentCommitId);
    }

    private static void CreateWorkbook(string path)
    {
        using var doc = SpreadsheetDocument.Create(path, SpreadsheetDocumentType.Workbook);
        var wb = doc.AddWorkbookPart();
        wb.Workbook = new Workbook(new Sheets());
        AddSheet(wb, "Inputs", 1, "10");
        AddSheet(wb, "Summary", 2, "=Inputs!A1*2");
        wb.Workbook.Save();
    }

    private static void AddSheet(WorkbookPart wb, string name, uint id, string value)
    {
        var part = wb.AddNewPart<WorksheetPart>();
        part.Worksheet = new Worksheet(new SheetData(new Row(new Cell { CellReference = "A1", DataType = CellValues.String, CellValue = new CellValue(value) })));
        var rel = wb.GetIdOfPart(part);
        wb.Workbook!.Sheets!.Append(new Sheet { Name = name, SheetId = id, Id = rel });
    }

    private static void CreateWordFixture(string path)
    {
        using var doc = WordprocessingDocument.Create(path, WordprocessingDocumentType.Document);
        var main = doc.AddMainDocumentPart();
        main.Document = new Word.Document(new Word.Body(new Word.Paragraph(new Word.Run(new Word.Text("Revenue baseline")))));
        main.Document.Save();
    }

    private static void CreatePdfFixture(string path)
    {
        var builder = new PdfDocumentBuilder();
        var font = builder.AddStandard14Font(Standard14Font.Helvetica);
        for (var i = 1; i <= 2; i++)
        {
            var page = builder.AddPage(PdfPageSize.A4);
            page.AddText($"Stress fixture page {i}", 12, new PdfPoint(48, 780), font);
            page.AddText("Table: North | 1200", 10, new PdfPoint(48, 740), font);
        }
        File.WriteAllBytes(path, builder.Build());
    }
}

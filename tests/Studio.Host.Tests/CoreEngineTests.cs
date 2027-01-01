using System.IO.Compression;
using System.Text.Json.Nodes;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;
using Studio.Core.GitEngine;
using Studio.Core.Security;
using Studio.Host.Security;
using Xunit;

namespace Studio.Host.Tests;

public sealed class CoreEngineTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(
        Path.GetTempPath(),
        "office-agent-studio-tests",
        Guid.NewGuid().ToString("N"));

    public CoreEngineTests()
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
            // Ignore SQLite file lock race on Windows temp cleanup
        }
    }

    [Fact]
    public async Task SqliteHotSnapshotEngine_CommitBranchAndRollback_PreservesDagAndIntegrity()
    {
        var dbPath = Path.Combine(_tempRoot, "hot.db");
        var engine = new SqliteHotSnapshotEngine(dbPath, keyframeInterval: 3, deltaPromoteRatio: 0.95);
        await engine.InitializeAsync();

        var s1 = """{"id":"wb-1","sheets":{"s1":{"name":"Sales","cellData":{"0":{"0":{"v":"North"},"1":{"v":100}}}}}}""";
        var s2 = """{"id":"wb-1","sheets":{"s1":{"name":"Sales","cellData":{"0":{"0":{"v":"North"},"1":{"v":200}}}}}}""";
        var s3 = """{"id":"wb-1","sheets":{"s1":{"name":"Sales","cellData":{"0":{"0":{"v":"North"},"1":{"v":300}}}}}}""";
        var s4 = """{"id":"wb-1","sheets":{"s1":{"name":"Sales","cellData":{"0":{"0":{"v":"North"},"1":{"v":400}}}}}}""";

        var c1 = await engine.CommitAsync("ws-1", "main", "doc-1", s1, "human", "init");
        var c2 = await engine.CommitAsync("ws-1", "main", "doc-1", s2, "agent", "step2");
        var c3 = await engine.CommitAsync("ws-1", "main", "doc-1", s3, "agent", "step3");
        var c4 = await engine.CommitAsync("ws-1", "main", "doc-1", s4, "agent", "step4-keyframe");

        Assert.True(c1.Commit.IsKeyframe);
        Assert.Equal(0, c1.Commit.DepthFromKeyframe);
        Assert.False(c2.Commit.IsKeyframe);
        Assert.Equal(1, c2.Commit.DepthFromKeyframe);
        Assert.False(c3.Commit.IsKeyframe);
        Assert.Equal(2, c3.Commit.DepthFromKeyframe);
        Assert.True(c4.Commit.IsKeyframe);
        Assert.Equal(0, c4.Commit.DepthFromKeyframe);

        // Create experiment branch from c2
        var branch = await engine.CreateBranchAsync("ws-1", "exp", c2.Commit.CommitId);
        Assert.Equal(c2.Commit.CommitId, branch.HeadCommitId);

        // Rollback main branch to c3 and verify reconstructed JSON
        var restored = await engine.RollbackBranchAsync("ws-1", "main", c3.Commit.CommitId);
        Assert.Equal(c3.Commit.CommitId, restored.CommitId);
        Assert.Equal(2, restored.DeltasReplayed);

        var restoredNode = JsonNode.Parse(restored.SnapshotJson)!;
        Assert.Equal(300, restoredNode["sheets"]!["s1"]!["cellData"]!["0"]!["1"]!["v"]!.GetValue<int>());

        var graph = await engine.GetCommitGraphAsync("ws-1", "doc-1");
        Assert.Equal(4, graph.Commits.Count);
        Assert.Contains(graph.Branches, b => b.BranchId == "main" && b.HeadCommitId == c3.Commit.CommitId);
        Assert.Contains(graph.Branches, b => b.BranchId == "exp" && b.HeadCommitId == c2.Commit.CommitId);
    }

    [Fact]
    public void WorkbookComplexityGuard_DetectsNamedRangesAndMacroExtension()
    {
        var guard = new WorkbookComplexityGuard(new ComplexityGuardOptions(
            NamedRangeWarnThreshold: 2,
            NamedRangeLockThreshold: 5));

        var normalPath = Path.Combine(_tempRoot, "normal.xlsx");
        CreateTestWorkbook(normalPath, definedNameCount: 1);
        var normalRes = guard.Inspect(normalPath);
        Assert.Equal(CircuitBreakerDecision.Allow, normalRes.Decision);
        Assert.Equal(1, normalRes.Metrics.NamedRangeCount);

        var warnPath = Path.Combine(_tempRoot, "warn.xlsx");
        CreateTestWorkbook(warnPath, definedNameCount: 3);
        var warnRes = guard.Inspect(warnPath);
        Assert.Equal(CircuitBreakerDecision.Warn, warnRes.Decision);
        Assert.Equal(3, warnRes.Metrics.NamedRangeCount);

        var macroPath = Path.Combine(_tempRoot, "macro.xlsm");
        CreateTestWorkbook(macroPath, definedNameCount: 0);
        var macroRes = guard.Inspect(macroPath);
        Assert.Equal(CircuitBreakerDecision.LockReadOnly, macroRes.Decision);
        Assert.True(macroRes.Metrics.HasVbaMacros);
    }

    [Fact]
    public async Task OoxmlCanonicalizer_StripsCalcChainAndRsidAndSortsAttributes()
    {
        var zipPath = Path.Combine(_tempRoot, "noisy.xlsx");
        var outDir = Path.Combine(_tempRoot, "unpacked");

        using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            WriteZipEntry(zip, "[Content_Types].xml",
                """<?xml version="1.0" encoding="utf-8"?><Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"><Override PartName="/xl/calcChain.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.calcChain+xml"/><Override PartName="/xl/workbook.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"/></Types>""");

            WriteZipEntry(zip, "xl/_rels/workbook.xml.rels",
                """<?xml version="1.0" encoding="utf-8"?><Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId9" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/calcChain" Target="calcChain.xml"/><Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="worksheets/sheet1.xml"/></Relationships>""");

            WriteZipEntry(zip, "xl/calcChain.xml",
                """<?xml version="1.0" encoding="utf-8"?><calcChain xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main"><c r="A1" i="1"/></calcChain>""");

            WriteZipEntry(zip, "word/document.xml",
                """<?xml version="1.0" encoding="utf-8"?><w:document xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main"><w:rsids><w:rsid w:val="00AA11BB"/></w:rsids><w:body><w:p w:rsidR="00112233" z="last" a="first"><w:r><w:t>Hello</w:t></w:r></w:p></w:body></w:document>""");
        }

        var canonicalizer = new OoxmlCanonicalizer();
        var result = await canonicalizer.UnpackCanonicalAsync(zipPath, outDir);

        Assert.Equal(1, result.StrippedParts);
        Assert.False(File.Exists(Path.Combine(outDir, "xl", "calcChain.xml")));

        var ctXml = await File.ReadAllTextAsync(Path.Combine(outDir, "[Content_Types].xml"));
        Assert.DoesNotContain("calcChain.xml", ctXml, StringComparison.OrdinalIgnoreCase);

        var relsXml = await File.ReadAllTextAsync(Path.Combine(outDir, "xl", "_rels", "workbook.xml.rels"));
        Assert.DoesNotContain("calcChain.xml", relsXml, StringComparison.OrdinalIgnoreCase);

        var docXml = await File.ReadAllTextAsync(Path.Combine(outDir, "word", "document.xml"));
        Assert.DoesNotContain("rsid", docXml, StringComparison.OrdinalIgnoreCase);
        Assert.True(docXml.IndexOf("a=\"first\"", StringComparison.Ordinal) < docXml.IndexOf("z=\"last\"", StringComparison.Ordinal));
    }

    private static void CreateTestWorkbook(string path, int definedNameCount)
    {
        using var doc = SpreadsheetDocument.Create(path, SpreadsheetDocumentType.Workbook);
        var wbPart = doc.AddWorkbookPart();
        wbPart.Workbook = new Workbook();

        var wsPart = wbPart.AddNewPart<WorksheetPart>();
        wsPart.Worksheet = new Worksheet(new SheetData());

        var sheets = wbPart.Workbook.AppendChild(new Sheets());
        sheets.Append(new Sheet
        {
            Id = wbPart.GetIdOfPart(wsPart),
            SheetId = 1,
            Name = "Sales"
        });

        if (definedNameCount > 0)
        {
            var definedNames = wbPart.Workbook.AppendChild(new DefinedNames());
            for (var i = 1; i <= definedNameCount; i++)
            {
                definedNames.Append(new DefinedName { Name = $"Range_{i}", Text = $"Sales!$A${i}" });
            }
        }

        wbPart.Workbook.Save();
    }

    private static void WriteZipEntry(ZipArchive zip, string entryName, string content)
    {
        var entry = zip.CreateEntry(entryName);
        using var writer = new StreamWriter(entry.Open());
        writer.Write(content);
    }
}

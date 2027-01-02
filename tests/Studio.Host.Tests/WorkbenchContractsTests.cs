using System.Text.Json;
using Studio.Core.GitEngine;
using Studio.Host.Adapters.Excel;
using Studio.Host.Endpoints;
using Xunit;

namespace Studio.Host.Tests;

public sealed class WorkbenchContractsTests
{
    [Fact]
    public async Task CreateBranch_and_ReconstructState_preserves_isolated_Excel_and_Word_branch_snapshots()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"oas-wb-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        try
        {
            var dbPath = Path.Combine(tempRoot, "hot.db");
            var engine = new SqliteHotSnapshotEngine(dbPath);
            await engine.InitializeAsync();

            const string workspaceId = "studio-excel";
            const string docId = "fin-model-01";

            var mainV1 = """{"id":"fin-model-01","name":"Main V1","sheets":{"s1":{"id":"s1","name":"Sheet1","cellData":{"0":{"0":{"v":"MainValue"}}}}}}""";
            var c1 = await engine.CommitAsync(workspaceId, "main", docId, mainV1, "human:studio", "Initial main checkpoint");

            await engine.CreateBranchAsync(workspaceId, "scenario-b", c1.Commit.CommitId);

            var branchBState = """{"id":"fin-model-01","name":"Scenario B","sheets":{"s1":{"id":"s1","name":"Sheet1","cellData":{"0":{"0":{"v":"BranchBValue"}}}}}}""";
            await engine.CommitAsync(workspaceId, "scenario-b", docId, branchBState, "human:studio", "Branch B edit");

            var mainHead = await engine.GetBranchHeadCommitIdAsync(workspaceId, "main", documentId: docId);
            var branchHead = await engine.GetBranchHeadCommitIdAsync(workspaceId, "scenario-b", documentId: docId);

            Assert.NotNull(mainHead);
            Assert.NotNull(branchHead);
            Assert.NotEqual(mainHead, branchHead);

            var mainRestored = await engine.ReconstructStateAsync(workspaceId, mainHead!);
            var branchRestored = await engine.ReconstructStateAsync(workspaceId, branchHead!);

            Assert.Contains("MainValue", mainRestored.SnapshotJson);
            Assert.Contains("BranchBValue", branchRestored.SnapshotJson);
            Assert.DoesNotContain("BranchBValue", mainRestored.SnapshotJson);
        }
        finally
        {
            try { Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }

    [Fact]
    public void ExcelExportHttpRequest_snapshotJson_exports_valid_xlsx_archive()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"oas-wb-xlsx-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        try
        {
            var snapshotJson = """
            {
              "id": "fin-model-01",
              "name": "Q4 Sales",
              "sheetOrder": ["sheet-01"],
              "sheets": {
                "sheet-01": {
                  "id": "sheet-01",
                  "name": "Sales",
                  "cellData": {
                    "0": { "0": { "v": "Region" }, "1": { "v": "Revenue" } },
                    "1": { "0": { "v": "North" }, "1": { "v": 1200 } }
                  }
                }
              }
            }
            """;

            var req = JsonSerializer.Deserialize<ExcelExportHttpRequest>(
                JsonSerializer.Serialize(new { documentId = "fin-model-01", snapshotJson, message = "Export test" }),
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true });

            Assert.NotNull(req);
            Assert.Equal("fin-model-01", req!.DocumentId);
            Assert.False(string.IsNullOrWhiteSpace(req.SnapshotJson));

            var outPath = Path.Combine(tempRoot, "out.xlsx");
            var converter = new OpenXmlUniverConverter();
            converter.ExportUniverJsonToXlsx(req.SnapshotJson, outPath);
            var bytes = File.ReadAllBytes(outPath);
            Assert.True(bytes.Length > 100);
            // XLSX is a ZIP archive starting with 'PK' (0x50, 0x4B)
            Assert.Equal((byte)'P', bytes[0]);
            Assert.Equal((byte)'K', bytes[1]);
        }
        finally
        {
            try { Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }
}

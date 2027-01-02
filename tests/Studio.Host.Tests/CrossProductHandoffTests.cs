using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Studio.Core.GitEngine;
using Studio.Core.Handoff;
using Studio.Host.Products;
using Xunit;

namespace Studio.Host.Tests;

public sealed class CrossProductHandoffTests
{
    [Fact]
    public void HandoffSerializer_ValidatesSerializesAndConvertsToMarkdownForPptAndWord()
    {
        var artifact = new HandoffArtifact(
            SchemaVersion: HandoffSerializer.CurrentSchemaVersion,
            ArtifactKind: "spreadsheet_summary",
            SourceProduct: "excel",
            TargetProducts: ["word", "ppt"],
            SourceDocumentId: "fin-q4",
            CreatedAtUtc: DateTimeOffset.UtcNow,
            Title: "Q4 Revenue Summary",
            Subtitle: "Regional breakdown",
            Summary: "Strong growth in North and South regions.",
            Sections:
            [
                new HandoffSection("Key Takeaways", 2, null, ["North grew 30% QoQ.", "South stabilized above 1,100."])
            ],
            Tables:
            [
                new HandoffTable("Regional Sales", ["Region", "Q3", "Q4"], [["North", "1200", "1560"], ["South", "980", "1120"]])
            ],
            Metrics:
            [
                new HandoffMetric("Total Revenue", "$2.68M", "+24% YoY"),
                new HandoffMetric("Gross Margin", "68.5%", "+3.1 pts")
            ]);

        var validation = HandoffSerializer.Validate(artifact);
        Assert.True(validation.IsValid, string.Join("; ", validation.Errors));

        var json = HandoffSerializer.Serialize(artifact);
        Assert.True(HandoffSerializer.TryParseHandoffJson(json, out var parsed, out var parseErr), parseErr);
        Assert.NotNull(parsed);
        Assert.Equal("Q4 Revenue Summary", parsed!.Title);

        var md = HandoffSerializer.ToMarkdown(parsed);
        Assert.Contains("# Q4 Revenue Summary", md, StringComparison.Ordinal);
        Assert.Contains("- Total Revenue: $2.68M (+24% YoY)", md, StringComparison.Ordinal);
        Assert.Contains("| Region | Q3 | Q4 |", md, StringComparison.Ordinal);
        Assert.Contains("## Key Takeaways", md, StringComparison.Ordinal);

        // Invalid schema version rejected
        var bad = artifact with { SchemaVersion = "9.9" };
        Assert.False(HandoffSerializer.Validate(bad).IsValid);
    }

    [Fact]
    public async Task CrossProductHandoff_EndToEndFlowsAndStrictProductRouteIsolation()
    {
        await using var excel = await RunningProductHost.StartAsync(ProductHostProfile.Excel);
        await using var word = await RunningProductHost.StartAsync(ProductHostProfile.Word);
        await using var pdf = await RunningProductHost.StartAsync(ProductHostProfile.Pdf);
        await using var ppt = await RunningProductHost.StartAsync(ProductHostProfile.Ppt);

        // 1. Strict 4-product route isolation for Handoff endpoints
        Assert.Equal(HttpStatusCode.NotFound, (await excel.Client.GetAsync("/api/word/handoff")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await excel.Client.GetAsync("/api/pdf/handoff")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await word.Client.GetAsync("/api/excel/handoff")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await pdf.Client.GetAsync("/api/word/handoff")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await ppt.Client.GetAsync("/api/excel/handoff")).StatusCode);

        // 2. Seed Excel workbook snapshot, then export Excel -> Word & PPT Handoff
        var seedSnapshot = """
        {
          "id": "fin-model-01",
          "name": "Q4 Financial Sales Summary",
          "sheetOrder": ["sheet-1"],
          "sheets": {
            "sheet-1": {
              "id": "sheet-1",
              "name": "Sales",
              "cellData": {
                "0": { "0": { "v": "Region" }, "1": { "v": "Q3 Sales" }, "2": { "v": "Q4 Sales" } },
                "1": { "0": { "v": "North" }, "1": { "v": 1200 }, "2": { "v": 1560 } },
                "2": { "0": { "v": "South" }, "1": { "v": 980 }, "2": { "v": 1120 } }
              }
            }
          }
        }
        """;
        var hotEngine = excel.App.Services.GetRequiredService<SqliteHotSnapshotEngine>();
        await hotEngine.CommitAsync(
            workspaceId: "excel-main",
            branchId: "main",
            documentId: "fin-model-01",
            nextStateJson: seedSnapshot,
            author: "test:seed",
            message: "Seed Q4 workbook");

        var excelHandoffResp = await excel.Client.GetAsync("/api/excel/handoff?workspaceId=excel-main&branchId=main&documentId=fin-model-01");
        Assert.Equal(HttpStatusCode.OK, excelHandoffResp.StatusCode);
        var excelHandoffJson = JsonNode.Parse(await excelHandoffResp.Content.ReadAsStringAsync())!;
        Assert.Equal("1.0", excelHandoffJson["schemaVersion"]!.GetValue<string>());
        Assert.Equal("excel", excelHandoffJson["sourceProduct"]!.GetValue<string>());
        Assert.False(string.IsNullOrWhiteSpace(excelHandoffJson["markdown"]!.GetValue<string>()));

        var excelArtifact = excelHandoffJson.Deserialize<HandoffArtifact>(
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;

        // 3. Word imports Excel HandoffArtifact and exports Word HandoffArtifact
        var wordImportResp = await word.Client.PostAsJsonAsync("/api/word/handoff/import", new
        {
            workspaceId = "word-main",
            branchId = "main",
            documentId = "report-q4-01",
            handoff = excelArtifact,
            author = "test:handoff"
        });
        Assert.Equal(HttpStatusCode.OK, wordImportResp.StatusCode);
        var wordImportNode = JsonNode.Parse(await wordImportResp.Content.ReadAsStringAsync())!;
        Assert.Equal("excel", wordImportNode["importedFrom"]!.GetValue<string>());
        Assert.True(wordImportNode["sectionsImported"]!.GetValue<int>() >= 1);

        var wordHandoffResp = await word.Client.GetAsync("/api/word/handoff?documentId=report-q4-01");
        Assert.Equal(HttpStatusCode.OK, wordHandoffResp.StatusCode);
        var wordHandoffNode = JsonNode.Parse(await wordHandoffResp.Content.ReadAsStringAsync())!;
        Assert.Equal("word", wordHandoffNode["sourceProduct"]!.GetValue<string>());
        Assert.Equal("1.0", wordHandoffNode["schemaVersion"]!.GetValue<string>());

        // 4. PptAgent Outline-to-Deck auto-detects Handoff JSON in SourceText
        var wordArtifactJson = wordHandoffNode.ToJsonString();
        var pptOutlineResp = await ppt.Client.PostAsJsonAsync("/api/ppt/generate-from-outline", new
        {
            workspaceId = "ppt-main",
            branchId = "main",
            documentId = "deck-q4-01",
            sourceText = wordArtifactJson,
            themePresetId = "executive-blue",
            includeAgenda = true,
            includeSummary = true,
            generateNotes = true,
            replaceExisting = true,
            author = "test:handoff"
        });
        Assert.Equal(HttpStatusCode.OK, pptOutlineResp.StatusCode);
        var pptOutlineNode = JsonNode.Parse(await pptOutlineResp.Content.ReadAsStringAsync())!;
        Assert.True(pptOutlineNode["result"]!["generatedSlideCount"]!.GetValue<int>() >= 2);

        // 5. PptAgent direct POST /api/ppt/handoff/import
        var pptDirectImportResp = await ppt.Client.PostAsJsonAsync("/api/ppt/handoff/import", new
        {
            workspaceId = "ppt-main",
            branchId = "main",
            documentId = "deck-q4-01",
            handoff = excelArtifact,
            themePresetId = "emerald-finance",
            author = "test:handoff"
        });
        Assert.Equal(HttpStatusCode.OK, pptDirectImportResp.StatusCode);
        var pptDirectNode = JsonNode.Parse(await pptDirectImportResp.Content.ReadAsStringAsync())!;
        Assert.Equal("excel", pptDirectNode["importedFrom"]!.GetValue<string>());

        // 6. PdfAgent layout + markdown handoff and compare handoff
        var pdfHandoffResp = await pdf.Client.GetAsync("/api/pdf/handoff?documentId=filing-q4-01");
        Assert.Equal(HttpStatusCode.OK, pdfHandoffResp.StatusCode);
        var pdfHandoffNode = JsonNode.Parse(await pdfHandoffResp.Content.ReadAsStringAsync())!;
        Assert.Equal("pdf", pdfHandoffNode["sourceProduct"]!.GetValue<string>());
        Assert.Equal("1.0", pdfHandoffNode["schemaVersion"]!.GetValue<string>());

        var pdfCompareHandoffResp = await pdf.Client.PostAsJsonAsync("/api/pdf/compare/handoff", new
        {
            baselineDocumentId = "filing-q4-01",
            revisedDocumentId = "filing-q4-01"
        });
        Assert.Equal(HttpStatusCode.OK, pdfCompareHandoffResp.StatusCode);
        var pdfCompareNode = JsonNode.Parse(await pdfCompareHandoffResp.Content.ReadAsStringAsync())!;
        Assert.Equal("pdf", pdfCompareNode["sourceProduct"]!.GetValue<string>());
        Assert.Contains("Diff", pdfCompareNode["title"]!.GetValue<string>(), StringComparison.OrdinalIgnoreCase);
    }

    private sealed class RunningProductHost : IAsyncDisposable
    {
        public HttpClient Client { get; }
        public Microsoft.AspNetCore.Builder.WebApplication App { get; }
        private readonly string _tempDir;

        private RunningProductHost(Microsoft.AspNetCore.Builder.WebApplication app, string baseUrl, string tempDir)
        {
            App = app;
            _tempDir = tempDir;
            Client = new HttpClient { BaseAddress = new Uri(baseUrl) };
        }

        public static async Task<RunningProductHost> StartAsync(ProductHostProfile profile)
        {
            var tempDir = Path.Combine(Path.GetTempPath(), $"oas-handoff-test-{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            var dataDir = Path.Combine(tempDir, profile.DataDirName);

            var app = await ProductHostBootstrapper.BuildProductWebApplicationAsync(
                ["--urls", "http://127.0.0.1:0"],
                profile,
                builder =>
                {
                    builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
                    {
                        ["Studio:DataDir"] = dataDir
                    });
                });

            await app.StartAsync();
            var baseUrl = app.Services.GetRequiredService<IServer>()
                .Features.Get<IServerAddressesFeature>()!.Addresses.First().TrimEnd('/');
            return new RunningProductHost(app, baseUrl, tempDir);
        }

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await App.StopAsync();
            await App.DisposeAsync();
            try
            {
                if (Directory.Exists(_tempDir))
                {
                    Directory.Delete(_tempDir, recursive: true);
                }
            }
            catch
            {
                // ignore
            }
        }
    }
}

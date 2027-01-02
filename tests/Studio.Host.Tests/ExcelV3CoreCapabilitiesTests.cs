using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http;
using Studio.Core.Bridge;
using Studio.Core.GitEngine;
using Studio.Core.Mcp;
using Studio.Core.Security;
using Studio.Core.Skills;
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

public sealed class ExcelV3CoreCapabilitiesTests : IDisposable
{
    private readonly string _tempRoot;

    public ExcelV3CoreCapabilitiesTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"oas-excel-v3-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            try { Directory.Delete(_tempRoot, recursive: true); } catch { /* ignore */ }
        }
    }

    private static string BuildMultiSheetWorkbookJson()
    {
        var wb = new JsonObject
        {
            ["id"] = "wb-v3-test",
            ["name"] = "V3MultiSheet.xlsx",
            ["sheetOrder"] = new JsonArray("s_raw", "s_sales", "s_summary", "s_cycle_a", "s_cycle_b"),
            ["styles"] = new JsonObject(),
            ["sheets"] = new JsonObject
            {
                ["s_raw"] = new JsonObject
                {
                    ["id"] = "s_raw",
                    ["name"] = "RawData",
                    ["rowCount"] = 50,
                    ["columnCount"] = 10,
                    ["cellData"] = new JsonObject
                    {
                        ["0"] = new JsonObject
                        {
                            ["0"] = new JsonObject { ["v"] = "Region" },
                            ["1"] = new JsonObject { ["v"] = "Quarter" },
                            ["2"] = new JsonObject { ["v"] = "Amount" },
                            ["3"] = new JsonObject { ["v"] = "Divisor" }
                        },
                        ["1"] = new JsonObject
                        {
                            ["0"] = new JsonObject { ["v"] = "North" },
                            ["1"] = new JsonObject { ["v"] = "Q1" },
                            ["2"] = new JsonObject { ["v"] = 120 },
                            ["3"] = new JsonObject { ["v"] = 0 }
                        },
                        ["2"] = new JsonObject
                        {
                            ["0"] = new JsonObject { ["v"] = "North" },
                            ["1"] = new JsonObject { ["v"] = "Q2" },
                            ["2"] = new JsonObject { ["v"] = 180 },
                            ["3"] = new JsonObject { ["v"] = 2 }
                        },
                        ["3"] = new JsonObject
                        {
                            ["0"] = new JsonObject { ["v"] = "South" },
                            ["1"] = new JsonObject { ["v"] = "Q1" },
                            ["2"] = new JsonObject { ["v"] = 200 },
                            ["3"] = new JsonObject { ["v"] = 4 }
                        },
                        ["4"] = new JsonObject
                        {
                            ["0"] = new JsonObject { ["v"] = "South" },
                            ["1"] = new JsonObject { ["v"] = "Q2" },
                            ["2"] = new JsonObject { ["v"] = 260 },
                            ["3"] = new JsonObject { ["v"] = 5 }
                        },
                        ["5"] = new JsonObject
                        {
                            ["0"] = new JsonObject { ["v"] = "RootDivZero" },
                            ["2"] = new JsonObject { ["f"] = "=C2/D2", ["v"] = "#DIV/0!" }
                        }
                    }
                },
                ["s_sales"] = new JsonObject
                {
                    ["id"] = "s_sales",
                    ["name"] = "Sales 2026",
                    ["rowCount"] = 50,
                    ["columnCount"] = 10,
                    ["cellData"] = new JsonObject
                    {
                        ["0"] = new JsonObject
                        {
                            ["0"] = new JsonObject { ["v"] = "Metric" },
                            ["1"] = new JsonObject { ["v"] = "Value" }
                        },
                        ["1"] = new JsonObject
                        {
                            ["0"] = new JsonObject { ["v"] = "TotalAmount" },
                            ["1"] = new JsonObject { ["f"] = "=SUM(RawData!C2:C5)", ["v"] = 760 }
                        },
                        ["2"] = new JsonObject
                        {
                            ["0"] = new JsonObject { ["v"] = "Ratio" },
                            ["1"] = new JsonObject { ["f"] = "=RawData!C6*100", ["v"] = "#DIV/0!" }
                        }
                    }
                },
                ["s_summary"] = new JsonObject
                {
                    ["id"] = "s_summary",
                    ["name"] = "Summary",
                    ["rowCount"] = 50,
                    ["columnCount"] = 10,
                    ["cellData"] = new JsonObject
                    {
                        ["0"] = new JsonObject
                        {
                            ["0"] = new JsonObject { ["v"] = "KPI" },
                            ["1"] = new JsonObject { ["v"] = "Result" }
                        },
                        ["1"] = new JsonObject
                        {
                            ["0"] = new JsonObject { ["v"] = "GrandTotal" },
                            ["1"] = new JsonObject { ["f"] = "='Sales 2026'!B2", ["v"] = 760 }
                        },
                        ["2"] = new JsonObject
                        {
                            ["0"] = new JsonObject { ["v"] = "PropagatedErr" },
                            ["1"] = new JsonObject { ["f"] = "='Sales 2026'!B3+1", ["v"] = "#DIV/0!" }
                        },
                        ["3"] = new JsonObject
                        {
                            ["0"] = new JsonObject { ["v"] = "BrokenRef" },
                            ["1"] = new JsonObject { ["f"] = "=MissingSheet!A1+10", ["v"] = "#REF!" }
                        },
                        ["4"] = new JsonObject
                        {
                            ["0"] = new JsonObject { ["v"] = "NameErr" },
                            ["1"] = new JsonObject { ["f"] = "=SUMX(RawData!C2:C5)", ["v"] = "#NAME?" }
                        }
                    }
                },
                ["s_cycle_a"] = new JsonObject
                {
                    ["id"] = "s_cycle_a",
                    ["name"] = "CycleA",
                    ["rowCount"] = 10,
                    ["columnCount"] = 5,
                    ["cellData"] = new JsonObject
                    {
                        ["0"] = new JsonObject
                        {
                            ["0"] = new JsonObject { ["f"] = "=CycleB!A1+1", ["v"] = 0 }
                        }
                    }
                },
                ["s_cycle_b"] = new JsonObject
                {
                    ["id"] = "s_cycle_b",
                    ["name"] = "CycleB",
                    ["rowCount"] = 10,
                    ["columnCount"] = 5,
                    ["cellData"] = new JsonObject
                    {
                        ["0"] = new JsonObject
                        {
                            ["0"] = new JsonObject { ["f"] = "=CycleA!A1+1", ["v"] = 0 }
                        }
                    }
                }
            }
        };

        return wb.ToJsonString();
    }

    [Fact]
    public void AnalyzeCrossSheetReferences_DetectsSheetGraphQuotedNamesBrokenRefsAndCycles()
    {
        var analyzer = new ExcelWorkbookAnalyzer();
        var result = analyzer.AnalyzeCrossSheetReferences(
            BuildMultiSheetWorkbookJson(),
            sheetName: "Summary",
            cellA1: "B2",
            includeCellGraph: true);

        Assert.Equal("ok", result["status"]?.GetValue<string>());
        Assert.True(result["cross_sheet_edge_count"]!.GetValue<int>() >= 4);
        Assert.True(result["cross_sheet_link_count"]!.GetValue<int>() >= 3);

        // Sheet-level dependency graph should contain Summary -> Sales 2026 and Sales 2026 -> RawData
        var sheetEdges = result["sheet_dependency_graph"]!.AsArray();
        Assert.Contains(sheetEdges, e =>
            e?["from_sheet"]?.GetValue<string>() == "Summary" &&
            e?["to_sheet"]?.GetValue<string>() == "Sales 2026");
        Assert.Contains(sheetEdges, e =>
            e?["from_sheet"]?.GetValue<string>() == "Sales 2026" &&
            e?["to_sheet"]?.GetValue<string>() == "RawData");

        // Broken sheet reference detection
        var broken = result["broken_references"]!.AsArray();
        Assert.Contains(broken, b =>
            b?["sheet_name"]?.GetValue<string>() == "Summary" &&
            b?["a1"]?.GetValue<string>() == "B4" &&
            b?["missing_sheet"]?.GetValue<string>() == "MissingSheet");

        // Cross-sheet circular reference detection
        var cycles = result["circular_references"]!.AsArray();
        Assert.NotEmpty(cycles);
        Assert.Contains(cycles, c =>
        {
            var chain = c!["path"]!.AsArray().Select(x => x?.GetValue<string>()).ToList();
            return chain.Contains("CycleA!A1") && chain.Contains("CycleB!A1");
        });

        // Target cell lineage trace (Summary!B2 -> 'Sales 2026'!B2)
        var trace = result["focus_trace"]!.AsObject();
        var directPrecedents = trace["direct_precedents"]!.AsArray().Select(x => x!.GetValue<string>()).ToList();
        Assert.Contains("Sales 2026!B2", directPrecedents);

        Assert.NotEmpty(result["highlight_regions"]!.AsArray());
        Assert.NotEmpty(result["cell_graph_edges"]!.AsArray());
    }

    [Fact]
    public void DebugFormulas_TracesMultiHopRootCauseAndGeneratesFixSuggestions()
    {
        var analyzer = new ExcelWorkbookAnalyzer();
        var result = analyzer.DebugFormulas(
            BuildMultiSheetWorkbookJson(),
            sheetName: "Summary",
            cellA1: "B3",
            maxDepth: 6);

        Assert.Equal("ok", result["status"]?.GetValue<string>());
        Assert.True(result["scanned_error_count"]!.GetValue<int>() >= 1);

        var reports = result["reports"]!.AsArray();
        var propagated = Assert.Single(reports, d => d?["cell"]?.GetValue<string>() == "Summary!B3")!.AsObject();
        Assert.Equal("#DIV/0!", propagated["error_code"]?.GetValue<string>());

        var rootCauses = propagated["root_causes"]!.AsArray();
        Assert.Contains(rootCauses, r =>
            r?["sheet_name"]?.GetValue<string>() == "RawData" &&
            r?["a1"]?.GetValue<string>() == "C6" &&
            r?["error_code"]?.GetValue<string>() == "#DIV/0!");

        var chain = propagated["dependency_chain"]!.AsArray().Select(x => x?["cell"]?.GetValue<string>()).ToList();
        Assert.Contains("Summary!B3", chain);
        Assert.Contains("Sales 2026!B3", chain);
        Assert.Contains("RawData!C6", chain);

        var suggestions = propagated["fix_suggestions"]!.AsArray().Select(x => x!.GetValue<string>()).ToList();
        Assert.NotEmpty(suggestions);
        Assert.Contains(suggestions, s => s.Contains("IFERROR", StringComparison.OrdinalIgnoreCase) || s.Contains("0", StringComparison.OrdinalIgnoreCase));

        // Visual trace should have edges and cross-sheet jumps
        var visualTrace = result["visual_trace"]!.AsObject();
        Assert.NotEmpty(visualTrace["edges"]!.AsArray());
        Assert.NotEmpty(visualTrace["cross_sheet_jumps"]!.AsArray());
        Assert.NotEmpty(result["highlight_regions"]!.AsArray());
    }

    [Fact]
    public void DebugFormulas_WorkbookWideScanFindsBrokenRefNameErrAndCycles()
    {
        var analyzer = new ExcelWorkbookAnalyzer();
        var result = analyzer.DebugFormulas(BuildMultiSheetWorkbookJson());

        Assert.Equal("ok", result["status"]?.GetValue<string>());
        var reports = result["reports"]!.AsArray();
        Assert.Contains(reports, d => d?["error_code"]?.GetValue<string>() == "#DIV/0!");
        Assert.Contains(reports, d => d?["error_code"]?.GetValue<string>() == "#REF!");
        Assert.Contains(reports, d => d?["error_code"]?.GetValue<string>() == "#NAME?");
        Assert.True(result["circular_reference_count"]!.GetValue<int>() >= 1);
    }

    [Theory]
    [InlineData("sum", "SUMIFS")]
    [InlineData("count", "COUNTIFS")]
    [InlineData("average", "AVERAGEIFS")]
    [InlineData("min", "MINIFS")]
    [InlineData("max", "MAXIFS")]
    public void CreatePivotSummary_GeneratesRecalculableNativeFormulasAndRoundtripsOpenXml(
        string aggregation,
        string expectedExcelFunc)
    {
        var analyzer = new ExcelWorkbookAnalyzer();
        var report = analyzer.CreatePivotSummary(
            BuildMultiSheetWorkbookJson(),
            sourceSheetName: "RawData",
            rowField: "Region",
            valueFields: [new ExcelWorkbookAnalyzer.PivotValueFieldSpec("Amount", aggregation)],
            sourceRangeA1: "A1:D5",
            targetSheetName: $"Pivot_{aggregation}",
            targetStartA1: "A1",
            columnField: "Quarter",
            includeGrandTotalRow: true,
            includeGrandTotalColumn: true,
            useDynamicFormulas: true);

        Assert.Equal("ok", report["status"]?.GetValue<string>());
        Assert.Equal($"Pivot_{aggregation}", report["target_sheet_name"]?.GetValue<string>());
        Assert.Equal(2, report["row_keys"]!.AsArray().Count);
        Assert.Equal(2, report["column_keys"]!.AsArray().Count);
        Assert.True(report["formula_count"]!.GetValue<int>() >= 4);

        var updatedJson = report["snapshot_json"]!.GetValue<string>();
        var updatedDoc = JsonNode.Parse(updatedJson)!.AsObject();
        var pivotSheet = updatedDoc["sheets"]!.AsObject()
            .Select(kv => kv.Value!.AsObject())
            .First(s => s["name"]?.GetValue<string>() == $"Pivot_{aggregation}");

        // B2 should contain a native *IFS formula referencing RawData (AVERAGEIFS is wrapped in IFERROR)
        var b2 = pivotSheet["cellData"]!["1"]!["1"]!.AsObject();
        var formula = b2["f"]?.GetValue<string>() ?? "";
        Assert.StartsWith("=", formula, StringComparison.Ordinal);
        Assert.Contains($"{expectedExcelFunc}(", formula, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("RawData!", formula, StringComparison.Ordinal);

        // Grand Total row (row index 3 -> Excel row 4) should exist
        var grandTotalLabel = pivotSheet["cellData"]!["3"]!["0"]!["v"]?.GetValue<string>();
        Assert.Equal("总计", grandTotalLabel);

        // Roundtrip to physical OpenXML .xlsx file without errors
        var outXlsx = Path.Combine(_tempRoot, $"pivot-{aggregation}.xlsx");
        var converter = new OpenXmlUniverConverter();
        converter.ExportUniverJsonToXlsx(updatedJson, outXlsx);
        Assert.True(File.Exists(outXlsx));
        Assert.True(new FileInfo(outXlsx).Length > 1000);
    }

    [Fact]
    public async Task ExcelMcpToolModule_HeadlessExecutionSuiteIsolationAndApprovalGate()
    {
        var dataDir = Path.Combine(_tempRoot, "data");
        Directory.CreateDirectory(dataDir);
        Directory.CreateDirectory(Path.Combine(dataDir, "excel-docs"));
        var hotEngine = new SqliteHotSnapshotEngine(Path.Combine(dataDir, "hot.db"));
        var coldRepo = new NativeGitColdRepository(Path.Combine(dataDir, "cold-repo"));
        var coldExporter = new ColdWorkbookExporter(Path.Combine(dataDir, "cold-repo"));
        await hotEngine.InitializeAsync();
        await coldRepo.EnsureInitializedAsync();

        var workspaceId = "ws-v3-excel";
        var docId = "doc-v3-excel";
        var state = new WorkspaceStateRegistry(workspaceId, docId);
        var catalog = new WorkspaceDocumentCatalog(dataDir, new OpenXmlUniverConverter(), new WorkbookComplexityGuard(), hotEngine, coldRepo);
        var wordStore = new WordDocumentStore(Path.Combine(dataDir, "word-docs"), new OpenXmlWordEngine(), hotEngine, coldRepo);
        var pdfStore = new PdfDocumentStore(Path.Combine(dataDir, "pdf-docs"), new PdfPigInspector(), hotEngine);
        var pptStore = new PptDocumentStore(Path.Combine(dataDir, "ppt-docs"), new OpenXmlPptEngine(), hotEngine, coldRepo);
        var bridge = new CanvasRpcBridge();
        var cursors = new CanvasCursorRegistry();
        var gate = new ApprovalGateService();
        var httpAccessor = new HttpContextAccessor();

        var executor = StudioHostMcpExtensions.CreateFullSuiteExecutor(
            state, catalog, hotEngine, wordStore, pdfStore, pptStore,
            coldExporter, bridge, cursors, gate, httpAccessor);

        var initialSnapshot = BuildMultiSheetWorkbookJson();
        await hotEngine.CommitAsync(
            workspaceId,
            "main",
            docId,
            initialSnapshot,
            "test",
            "initial seed");

        // Verify schemas & suite isolation
        var excelSchemas = StudioHostMcpExtensions.CreateFullSuiteSchemaRegistry().GetToolsForKinds(["excel"]);
        Assert.Equal(19, excelSchemas.Count);
        var names = excelSchemas.Select(t => t!["name"]!.GetValue<string>()).ToHashSet(StringComparer.Ordinal);
        Assert.Contains("excel_analyze_cross_sheet_refs", names);
        Assert.Contains("excel_debug_formula", names);
        Assert.Contains("excel_create_pivot_summary", names);

        Assert.True(StudioMcpToolExecutor.IsToolAllowedForSuite("excel_analyze_cross_sheet_refs", "excel"));
        Assert.True(StudioMcpToolExecutor.IsToolAllowedForSuite("excel_debug_formula", "excel"));
        Assert.True(StudioMcpToolExecutor.IsToolAllowedForSuite("excel_create_pivot_summary", "excel"));
        Assert.False(StudioMcpToolExecutor.IsToolAllowedForSuite("excel_analyze_cross_sheet_refs", "word"));
        Assert.False(StudioMcpToolExecutor.IsToolAllowedForSuite("excel_debug_formula", "pdf"));
        Assert.False(StudioMcpToolExecutor.IsToolAllowedForSuite("excel_create_pivot_summary", "ppt"));

        // 1. Headless cross-sheet analysis
        var refRes = await executor.ExecuteToolDirectAsync("excel_analyze_cross_sheet_refs", new JsonObject
        {
            ["workspace_id"] = workspaceId,
            ["branch_id"] = "main",
            ["document_id"] = docId,
            ["sheet_name"] = "Summary",
            ["cell_a1"] = "B2"
        });
        Assert.NotEqual(true, refRes.IsError);
        Assert.Equal("ok", refRes.StructuredContent?.GetProperty("status").GetString());
        Assert.Equal("backend_snapshot", refRes.StructuredContent?.GetProperty("execution_mode").GetString());

        // 2. Headless formula debugging
        var dbgRes = await executor.ExecuteToolDirectAsync("excel_debug_formula", new JsonObject
        {
            ["workspace_id"] = workspaceId,
            ["branch_id"] = "main",
            ["document_id"] = docId,
            ["sheet_name"] = "Summary",
            ["cell_a1"] = "B3"
        });
        Assert.NotEqual(true, dbgRes.IsError);
        Assert.Equal("ok", dbgRes.StructuredContent?.GetProperty("status").GetString());
        var firstReport = dbgRes.StructuredContent?.GetProperty("reports")[0];
        Assert.Equal("RawData", firstReport?.GetProperty("root_causes")[0].GetProperty("sheet_name").GetString());
        Assert.Equal("C6", firstReport?.GetProperty("root_causes")[0].GetProperty("a1").GetString());

        // 3. Register a read-only locked workbook to test SEP-2322 approval gate on excel_create_pivot_summary
        var dummyXlsx = Path.Combine(dataDir, "excel-docs", $"{docId}.xlsx");
        await File.WriteAllBytesAsync(dummyXlsx, [1, 2, 3]);
        var lockedEntry = new WorkspaceDocumentEntry(
            DocumentId: docId,
            Kind: "excel",
            DisplayName: "Locked.xlsx",
            FilePath: dummyXlsx,
            ReadOnlyLocked: true,
            ComplexityDecision: "Lock",
            ComplexityReasons: ["Locked for test"],
            UpdatedAtUtc: DateTimeOffset.UtcNow);
        await File.WriteAllTextAsync(
            Path.Combine(dataDir, "catalog.json"),
            JsonSerializer.Serialize(new[] { lockedEntry }, new JsonSerializerOptions(JsonSerializerDefaults.Web)));

        var pivotArgs = new JsonObject
        {
            ["workspace_id"] = workspaceId,
            ["branch_id"] = "main",
            ["document_id"] = docId,
            ["source_sheet_name"] = "RawData",
            ["source_range_a1"] = "A1:D5",
            ["row_field"] = "Region",
            ["value_fields"] = new JsonArray(new JsonObject { ["column"] = "Amount", ["func"] = "sum" }),
            ["target_sheet_name"] = "PivotRegion"
        };
        var gatedRes = await executor.ExecuteToolDirectAsync("excel_create_pivot_summary", pivotArgs);
        Assert.Equal("input_required", gatedRes.StructuredContent?.GetProperty("status").GetString());
        var approvalId = gatedRes.StructuredContent?.GetProperty("approval_id").GetString();
        Assert.False(string.IsNullOrWhiteSpace(approvalId));

        // Approve and retry
        gate.Decide(approvalId!, approve: true);
        pivotArgs["approval_id"] = approvalId;
        var pivotRes = await executor.ExecuteToolDirectAsync("excel_create_pivot_summary", pivotArgs);
        Assert.NotEqual(true, pivotRes.IsError);
        Assert.Equal("ok", pivotRes.StructuredContent?.GetProperty("status").GetString());
        Assert.Equal("PivotRegion", pivotRes.StructuredContent?.GetProperty("target_sheet_name").GetString());

        // Confirm hot snapshot was updated with the new pivot sheet
        var headCommitId = await hotEngine.GetBranchHeadCommitIdAsync(workspaceId, "main");
        Assert.False(string.IsNullOrWhiteSpace(headCommitId));
        var latest = await hotEngine.ReconstructStateAsync(workspaceId, headCommitId!);
        Assert.Contains("PivotRegion", latest.SnapshotJson);
        Assert.Contains("SUMIFS(", latest.SnapshotJson);
    }

    [Fact]
    public void BuiltinSkills_IncludesExcelFormulaAndPivotAnalyst()
    {
        var builtinDir = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory, "..", "..", "..", "..", "..",
            "src", "Studio.Core", "Skills", "builtin"));
        if (!Directory.Exists(builtinDir))
        {
            builtinDir = Path.Combine(AppContext.BaseDirectory, "skills", "builtin");
        }

        Assert.True(Directory.Exists(builtinDir), $"Builtin skills dir not found: {builtinDir}");

        var catalog = new SkillCatalogService(
            builtinDir,
            Path.Combine(_tempRoot, "ws"),
            Path.Combine(_tempRoot, "state.json"));

        var excelSkills = catalog.ListSkills(activeKinds: ["excel"], includeDisabled: false);
        Assert.Contains(excelSkills, s => s.Metadata.Name == "excel-sheet-organizer");
        Assert.Contains(excelSkills, s => s.Metadata.Name == "excel-formula-and-pivot-analyst");

        var loaded = catalog.LoadSkill("excel-formula-and-pivot-analyst");
        Assert.Equal("builtin", loaded.Source);
        Assert.Contains("excel_analyze_cross_sheet_refs", loaded.Metadata.RecommendedTools);
        Assert.Contains("excel_debug_formula", loaded.Metadata.RecommendedTools);
        Assert.Contains("excel_create_pivot_summary", loaded.Metadata.RecommendedTools);
    }
}

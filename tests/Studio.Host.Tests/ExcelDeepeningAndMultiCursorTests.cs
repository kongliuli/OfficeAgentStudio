using System.Text.Json.Nodes;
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

public sealed class ExcelDeepeningAndMultiCursorTests : IDisposable
{
    private readonly string _tempRoot;

    public ExcelDeepeningAndMultiCursorTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"oas-excel-mc-{Guid.NewGuid():N}");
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
    public void McpToolRegistry_ExposesDeepenedExcelSchemaAndNewToolsWithIsolation()
    {
        var excelTools = StudioHostMcpExtensions.CreateFullSuiteSchemaRegistry().GetToolsForKinds(["excel"]);
        Assert.Equal(16, excelTools.Count);

        var byName = excelTools.ToDictionary(n => n!["name"]!.GetValue<string>(), n => n!.AsObject(), StringComparer.Ordinal);
        Assert.Contains("excel_write_table", byName.Keys);
        Assert.Contains("excel_transform_range", byName.Keys);

        // workspace_focus_viewport supports multi-cursor clear/color/ttl
        var focusProps = byName["workspace_focus_viewport"]["inputSchema"]!["properties"]!.AsObject();
        Assert.True(focusProps.ContainsKey("cursor_id"));
        Assert.True(focusProps.ContainsKey("agent_name"));
        Assert.True(focusProps.ContainsKey("color"));
        Assert.True(focusProps.ContainsKey("action"));
        Assert.True(focusProps.ContainsKey("ttl_ms"));
        var focusRequired = byName["workspace_focus_viewport"]["inputSchema"]!["required"]!.AsArray()
            .Select(x => x!.GetValue<string>()).ToList();
        Assert.DoesNotContain("anchor", focusRequired);

        // excel_read_range supports page_size
        var readProps = byName["excel_read_range"]["inputSchema"]!["properties"]!.AsObject();
        Assert.True(readProps.ContainsKey("page_size"));
        Assert.True(readProps.ContainsKey("cursor_id"));

        // excel_apply_edits supports range_writes and extended style fields
        var applySchema = byName["excel_apply_edits"]["inputSchema"]!.AsObject();
        var applyProps = applySchema["properties"]!.AsObject();
        Assert.True(applyProps.ContainsKey("range_writes"));
        var applyRequired = applySchema["required"]!.AsArray().Select(x => x!.GetValue<string>()).ToList();
        Assert.DoesNotContain("edits", applyRequired);
        var styleProps = applyProps["edits"]!["items"]!["properties"]!["style"]!["properties"]!.AsObject();
        Assert.True(styleProps.ContainsKey("wrap_text"));
        Assert.True(styleProps.ContainsKey("font_size"));

        // excel_modify_structure supports merge_cells, unmerge_cells, copy_sheet
        var modActions = byName["excel_modify_structure"]["inputSchema"]!["properties"]!["action"]!["enum"]!.AsArray()
            .Select(x => x!.GetValue<string>()).ToHashSet(StringComparer.Ordinal);
        Assert.Contains("merge_cells", modActions);
        Assert.Contains("unmerge_cells", modActions);
        Assert.Contains("copy_sheet", modActions);
        var modProps = byName["excel_modify_structure"]["inputSchema"]!["properties"]!.AsObject();
        Assert.True(modProps.ContainsKey("range_a1"));
        Assert.True(modProps.ContainsKey("target_sheet_name"));

        // excel_search_and_replace supports search_in
        var srProps = byName["excel_search_and_replace"]["inputSchema"]!["properties"]!.AsObject();
        Assert.True(srProps.ContainsKey("search_in"));

        // Suite isolation blocks new Excel tools on non-Excel endpoints
        Assert.False(StudioMcpToolExecutor.IsToolAllowedForSuite("excel_write_table", "word"));
        Assert.False(StudioMcpToolExecutor.IsToolAllowedForSuite("excel_transform_range", "pdf"));
        Assert.False(StudioMcpToolExecutor.IsToolAllowedForSuite("excel_write_table", "ppt"));
        Assert.True(StudioMcpToolExecutor.IsToolAllowedForSuite("excel_write_table", "excel"));
        Assert.True(StudioMcpToolExecutor.IsToolAllowedForSuite("excel_transform_range", "excel"));
    }

    [Fact]
    public async Task CanvasCursorRegistry_SupportsConcurrentMultiCursorsIsolationExpiryAndClear()
    {
        var registry = new CanvasCursorRegistry();

        var c1 = registry.Upsert("ws-a", "agent:analyst", "doc-1", "Analyst", null, "Sales", "A1:D3", "reading", "Scanning", 20_000);
        var c2 = registry.Upsert("ws-a", "agent:modeler", "doc-1", "Modeler", "#059669", "Sales", "A4:D4", "executing", "Writing", 20_000);
        var cOther = registry.Upsert("ws-b", "agent:other", "doc-2", "Other", "#dc2626", "Sheet1", "B2", "staging", "Staging", 20_000);

        Assert.Matches("^#[0-9A-F]{6}$", c1.Color);
        Assert.Equal("#059669", c2.Color);
        Assert.Equal(CanvasCursorRegistry.ResolveColor("agent:analyst"), c1.Color);

        var wsAList = registry.ListActive("ws-a");
        Assert.Equal(2, wsAList.Count);
        Assert.DoesNotContain(wsAList, c => c.CursorId == cOther.CursorId);

        // Remove single cursor
        Assert.True(registry.Remove("ws-a", "agent:analyst"));
        Assert.False(registry.Remove("ws-a", "agent:missing"));
        Assert.Single(registry.ListActive("ws-a"));

        // Clear workspace
        Assert.Equal(1, registry.ClearWorkspace("ws-a"));
        Assert.Empty(registry.ListActive("ws-a"));
        Assert.Single(registry.ListActive("ws-b"));

        // TTL expiry (min clamped to 1000ms)
        registry.Upsert("ws-ttl", "agent:temp", "doc-1", "Temp", null, "Sales", "C1", "reading", "Temp", 1000);
        Assert.Single(registry.ListActive("ws-ttl"));
        await Task.Delay(1100);
        Assert.Empty(registry.ListActive("ws-ttl"));
    }

    [Fact]
    public async Task StudioMcpToolExecutor_ViewportClearAndApprovalGateCoverNewExcelTools()
    {
        var hotEngine = new SqliteHotSnapshotEngine(Path.Combine(_tempRoot, "hot.db"));
        await hotEngine.InitializeAsync();
        var coldRepo = new NativeGitColdRepository(Path.Combine(_tempRoot, "cold"));
        await coldRepo.EnsureInitializedAsync();
        var coldExporter = new ColdWorkbookExporter(Path.Combine(_tempRoot, "cold"));
        var wordStore = new WordDocumentStore(Path.Combine(_tempRoot, "word"), new OpenXmlWordEngine(), hotEngine, coldRepo);
        var pdfStore = new PdfDocumentStore(Path.Combine(_tempRoot, "pdf"), new PdfPigInspector(), hotEngine);
        var pptStore = new PptDocumentStore(Path.Combine(_tempRoot, "ppt"), new OpenXmlPptEngine(), hotEngine, coldRepo);
        var catalog = new WorkspaceDocumentCatalog(
            _tempRoot,
            new OpenXmlUniverConverter(),
            new WorkbookComplexityGuard(),
            hotEngine,
            coldRepo);
        var bridge = new CanvasRpcBridge();
        var cursors = new CanvasCursorRegistry();
        var gate = new ApprovalGateService();
        var state = new WorkspaceStateRegistry("ws-1", "locked-doc");
        var httpAccessor = new HttpContextAccessor();

        var executor = StudioHostMcpExtensions.CreateFullSuiteExecutor(
            state, catalog, hotEngine, wordStore, pdfStore, pptStore,
            coldExporter, bridge, cursors, gate, httpAccessor);

        // 1. workspace_focus_viewport clear & clear_all work without an attached browser canvas
        cursors.Upsert("ws-1", "c1", "locked-doc", "A1", null, "Sheet1", "A1", "reading", "Reading");
        cursors.Upsert("ws-1", "c2", "locked-doc", "A2", null, "Sheet1", "B2", "executing", "Writing");

        var clearOne = await executor.ExecuteToolDirectAsync("workspace_focus_viewport", new JsonObject
        {
            ["workspace_id"] = "ws-1",
            ["branch_id"] = "main",
            ["document_id"] = "locked-doc",
            ["action"] = "clear",
            ["cursor_id"] = "c1"
        });
        Assert.NotEqual(true, clearOne.IsError);
        Assert.Single(cursors.ListActive("ws-1"));

        var clearAll = await executor.ExecuteToolDirectAsync("workspace_focus_viewport", new JsonObject
        {
            ["workspace_id"] = "ws-1",
            ["branch_id"] = "main",
            ["document_id"] = "locked-doc",
            ["action"] = "clear_all"
        });
        Assert.NotEqual(true, clearAll.IsError);
        Assert.Empty(cursors.ListActive("ws-1"));

        // 2. Register a read-only locked workbook in catalog.json
        var dummyXlsx = Path.Combine(_tempRoot, "excel-docs", "locked-doc.xlsx");
        await File.WriteAllBytesAsync(dummyXlsx, [1, 2, 3]);
        var lockedEntry = new WorkspaceDocumentEntry(
            DocumentId: "locked-doc",
            Kind: "excel",
            DisplayName: "Locked.xlsx",
            FilePath: dummyXlsx,
            ReadOnlyLocked: true,
            ComplexityDecision: "Lock",
            ComplexityReasons: ["Too many named ranges"],
            UpdatedAtUtc: DateTimeOffset.UtcNow);
        await File.WriteAllTextAsync(
            Path.Combine(_tempRoot, "catalog.json"),
            System.Text.Json.JsonSerializer.Serialize(new[] { lockedEntry }, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web)));

        // 3. New mutating tools trigger SEP-2322 approval gate on read-only locked workbook
        var writeTableRes = await executor.ExecuteToolDirectAsync("excel_write_table", new JsonObject
        {
            ["workspace_id"] = "ws-1",
            ["branch_id"] = "main",
            ["document_id"] = "locked-doc",
            ["sheet_name"] = "Sheet1",
            ["headers"] = new JsonArray("A", "B"),
            ["rows"] = new JsonArray(new JsonArray(1, 2))
        });
        Assert.Equal("input_required", writeTableRes.StructuredContent?.GetProperty("status").GetString());

        var transformRes = await executor.ExecuteToolDirectAsync("excel_transform_range", new JsonObject
        {
            ["workspace_id"] = "ws-1",
            ["branch_id"] = "main",
            ["document_id"] = "locked-doc",
            ["sheet_name"] = "Sheet1",
            ["range_a1"] = "A1:B2",
            ["operation"] = "sort"
        });
        Assert.Equal("input_required", transformRes.StructuredContent?.GetProperty("status").GetString());

        var replaceMutatingRes = await executor.ExecuteToolDirectAsync("excel_search_and_replace", new JsonObject
        {
            ["workspace_id"] = "ws-1",
            ["branch_id"] = "main",
            ["document_id"] = "locked-doc",
            ["query"] = "foo",
            ["replace_with"] = "bar",
            ["dry_run"] = false
        });
        Assert.Equal("input_required", replaceMutatingRes.StructuredContent?.GetProperty("status").GetString());

        // 4. dry_run=true search does NOT trigger write approval (it proceeds to canvas RPC and fails cleanly since no browser attached)
        var searchDryRes = await executor.ExecuteToolDirectAsync("excel_search_and_replace", new JsonObject
        {
            ["workspace_id"] = "ws-1",
            ["branch_id"] = "main",
            ["document_id"] = "locked-doc",
            ["query"] = "foo",
            ["dry_run"] = true
        });
        Assert.True(searchDryRes.IsError);
        Assert.NotEqual("input_required", searchDryRes.StructuredContent?.GetProperty("status").GetString());
    }
}

using Studio.Host.Adapters.Excel;
using Studio.Host.Adapters.Pdf;
using Studio.Host.Adapters.Ppt;
using Studio.Host.Adapters.Word;
using Studio.Host.Agent;
using Studio.Host.Bridge;
using Studio.Host.Endpoints;
using Studio.Host.GitEngine;
using Studio.Host.Mcp;
using Studio.Host.Observability;
using Studio.Host.Security;
using Studio.Host.Skills;
using Studio.Host.Workspace;

if (args.Contains("--stdio", StringComparer.OrdinalIgnoreCase))
{
    var endpoint = ResolveEndpointArg(args)
        ?? Environment.GetEnvironmentVariable("STUDIO_HOST_URL")
        ?? "http://localhost:5080";

    using var cts = new CancellationTokenSource();
    Console.CancelKeyPress += (_, e) =>
    {
        e.Cancel = true;
        cts.Cancel();
    };

    using var proxy = new StdioMcpProxy(endpoint);
    await proxy.RunAsync(Console.OpenStandardInput(), Console.OpenStandardOutput(), cts.Token);
    return;
}

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.ConfigureKestrel(options =>
{
    options.Limits.MaxRequestBodySize = 100L * 1024 * 1024;
});
builder.Services.Configure<Microsoft.AspNetCore.Http.Features.FormOptions>(options =>
{
    options.MultipartBodyLengthLimit = 100L * 1024 * 1024;
});

var dataDir = builder.Configuration["Studio:DataDir"]
    ?? Path.Combine(builder.Environment.ContentRootPath, ".officegit");
Directory.CreateDirectory(dataDir);

var defaultWorkspaceId = builder.Configuration["Studio:DefaultWorkspaceId"] ?? "studio-main";
var defaultDocumentId = builder.Configuration["Studio:DefaultDocumentId"] ?? "fin-model-01";

var hotEngine = new SqliteHotSnapshotEngine(Path.Combine(dataDir, "hot.db"));
var coldRepo = new NativeGitColdRepository(Path.Combine(dataDir, "cold-repo"));
var coldExporter = new ColdWorkbookExporter(Path.Combine(dataDir, "cold-repo"));
var wordEngine = new OpenXmlWordEngine();
var wordDeepEngine = new WordDeepEngine();
var wordStore = new WordDocumentStore(Path.Combine(dataDir, "word-docs"), wordEngine, hotEngine, coldRepo, deepEngine: wordDeepEngine);
var pdfInspector = new PdfPigInspector();
var pdfWriter = new PdfPhysicalWriter();
var pdfStore = new PdfDocumentStore(
    Path.Combine(dataDir, "pdf-docs"),
    pdfInspector,
    hotEngine,
    coldRepo: coldRepo,
    physicalWriter: pdfWriter);
var pptEngine = new OpenXmlPptEngine();
var pptStore = new PptDocumentStore(Path.Combine(dataDir, "ppt-docs"), pptEngine, hotEngine, coldRepo);
var excelConverter = new OpenXmlUniverConverter();
var complexityGuard = new WorkbookComplexityGuard();
var catalog = new WorkspaceDocumentCatalog(dataDir, excelConverter, complexityGuard, hotEngine, coldRepo);
var approvalGate = new ApprovalGateService();
var workspaceState = new WorkspaceStateRegistry(defaultWorkspaceId, defaultDocumentId);
var externalSkillDirs = builder.Configuration.GetSection("Studio:ExternalSkillDirs").Get<string[]>()
    ?.Where(p => !string.IsNullOrWhiteSpace(p))
    .Select(p =>
    {
        if (Path.IsPathRooted(p)) return p;
        var underBase = Path.Combine(AppContext.BaseDirectory, p);
        return Directory.Exists(underBase)
            ? underBase
            : Path.Combine(builder.Environment.ContentRootPath, p);
    })
    .ToArray();
var skillCatalog = new SkillCatalogService(
    SkillCatalogService.ResolveDefaultBuiltinDir(),
    Path.Combine(dataDir, "skills"),
    Path.Combine(dataDir, "skills-state.json"),
    externalSkillDirs);

builder.Services.AddSingleton<CanvasRpcBridge>();
builder.Services.AddSingleton<CanvasCursorRegistry>();
builder.Services.AddSingleton(hotEngine);
builder.Services.AddSingleton(coldRepo);
builder.Services.AddSingleton(coldExporter);
builder.Services.AddSingleton(wordEngine);
builder.Services.AddSingleton(wordDeepEngine);
builder.Services.AddSingleton(wordStore);
builder.Services.AddSingleton(pdfInspector);
builder.Services.AddSingleton(pdfWriter);
builder.Services.AddSingleton(pdfStore);
builder.Services.AddSingleton(pptEngine);
builder.Services.AddSingleton(pptStore);
builder.Services.AddSingleton(excelConverter);
builder.Services.AddSingleton(complexityGuard);
builder.Services.AddSingleton(catalog);
builder.Services.AddSingleton(approvalGate);
builder.Services.AddSingleton(workspaceState);
builder.Services.AddSingleton(skillCatalog);

builder.Services.AddStudioTelemetry(builder.Configuration);
builder.Services.AddStudioMcpServer();
builder.Services.AddSingleton<OpenAiAgentService>();

var app = builder.Build();

await app.Services.GetRequiredService<SqliteHotSnapshotEngine>().InitializeAsync();
await app.Services.GetRequiredService<NativeGitColdRepository>().EnsureInitializedAsync();

app.Use(async (ctx, next) =>
{
    ctx.Response.Headers["X-Frame-Options"] = "DENY";
    ctx.Response.Headers["X-Content-Type-Options"] = "nosniff";
    ctx.Response.Headers["Referrer-Policy"] = "no-referrer";
    await next();
});

app.UseDefaultFiles();
app.UseStaticFiles();
app.MapGet("/excel", (IWebHostEnvironment env) =>
    Results.File(Path.Combine(env.WebRootPath, "excel.html"), "text/html; charset=utf-8"));
app.MapGet("/word", (IWebHostEnvironment env) =>
    Results.File(Path.Combine(env.WebRootPath, "word.html"), "text/html; charset=utf-8"));
app.MapFallbackToFile("index.html");
app.UseWebSockets();

app.MapMcp("/mcp");
app.MapMcp("/mcp/excel");
app.MapMcp("/mcp/word");
app.MapMcp("/mcp/pdf");
app.MapMcp("/mcp/ppt");
app.MapWorkspaceAndGitEndpoints();
app.MapOfficeFormatEndpoints();
app.MapWordDeepEndpoints();
app.MapSkillEndpoints();
app.MapPptDeepEndpoints();
app.MapPdfDeepEndpoints();

app.Run();

static string? ResolveEndpointArg(string[] cliArgs)
{
    for (var i = 0; i < cliArgs.Length - 1; i++)
    {
        if (cliArgs[i].Equals("--endpoint", StringComparison.OrdinalIgnoreCase))
        {
            return cliArgs[i + 1];
        }
    }
    return null;
}

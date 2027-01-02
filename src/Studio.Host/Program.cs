using Microsoft.Extensions.FileProviders;
using Studio.Core.GitEngine;
using Studio.Core.Mcp;
using Studio.Core.Observability;
using Studio.Host.Endpoints;
using Studio.Host.Mcp;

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
    .ToArray() ?? [];

builder.Services.AddStudioCore(options =>
{
    options.DataDir = dataDir;
    options.DefaultWorkspaceId = defaultWorkspaceId;
    options.DefaultDocumentId = defaultDocumentId;
    options.ExternalSkillDirs = externalSkillDirs;
});
builder.Services.AddStudioHostOfficeAdapters(dataDir);
builder.Services.AddStudioHostMcpModules();
builder.Services.AddStudioTelemetry(builder.Configuration);
builder.Services.AddStudioMcpServer();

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
var webCoreInWwwRoot = Path.Combine(app.Environment.WebRootPath ?? string.Empty, "web-core");
if (!Directory.Exists(webCoreInWwwRoot))
{
    var repoWebCore = Path.GetFullPath(Path.Combine(app.Environment.ContentRootPath, "..", "Studio.Web.Core"));
    if (Directory.Exists(repoWebCore))
    {
        app.UseStaticFiles(new StaticFileOptions
        {
            FileProvider = new PhysicalFileProvider(repoWebCore),
            RequestPath = "/web-core"
        });
    }
}
app.MapGet("/excel", (IWebHostEnvironment env) =>
    Results.File(Path.Combine(env.WebRootPath, "excel.html"), "text/html; charset=utf-8"));
app.MapGet("/word", (IWebHostEnvironment env) =>
    Results.File(Path.Combine(env.WebRootPath, "word.html"), "text/html; charset=utf-8"));
app.MapGet("/pdf", (IWebHostEnvironment env) =>
    Results.File(Path.Combine(env.WebRootPath, "pdf.html"), "text/html; charset=utf-8"));
app.MapGet("/ppt", (IWebHostEnvironment env) =>
    Results.File(Path.Combine(env.WebRootPath, "ppt.html"), "text/html; charset=utf-8"));
app.MapFallbackToFile("index.html");
app.UseWebSockets();

app.MapStudioMcpEndpoints();
app.MapWorkspaceAndGitEndpoints();
app.MapOfficeFormatEndpoints();
app.MapWordDeepEndpoints();
app.MapSkillEndpoints();
app.MapPptDeepEndpoints();
app.MapPdfDeepEndpoints();
app.MapExcelHandoffEndpoints();
app.MapWordHandoffEndpoints();
app.MapPdfHandoffEndpoints();
app.MapPptHandoffEndpoints();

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

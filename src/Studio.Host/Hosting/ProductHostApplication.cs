using Microsoft.AspNetCore.Http.Features;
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

namespace Studio.Host.Hosting;

/// <summary>
/// Shared bootstrapper for standalone single-product backend hosts (ExcelAgent, WordAgent, PdfAgent, PptAgent).
/// Enforces strict per-product DI, HTTP route, MCP endpoint, and --stdio isolation.
/// </summary>
public static class ProductHostApplication
{
    public static async Task RunAsync(ProductHostProfile profile, string[] args)
    {
        ArgumentNullException.ThrowIfNull(profile);

        if (await TryRunStdioModeAsync(profile, args))
        {
            return;
        }

        var app = CreateWebApplication(profile, args);
        await InitializeAsync(app);
        await app.RunAsync();
    }

    public static async Task<bool> TryRunStdioModeAsync(ProductHostProfile profile, string[] args)
    {
        if (!args.Contains("--stdio", StringComparer.OrdinalIgnoreCase))
        {
            return false;
        }

        var endpoint = ResolveEndpointArg(args)
            ?? Environment.GetEnvironmentVariable(profile.EndpointEnvVar)
            ?? Environment.GetEnvironmentVariable("STUDIO_HOST_URL")
            ?? profile.DefaultUrl;

        using var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            cts.Cancel();
        };

        using var proxy = new StdioMcpProxy(endpoint, mcpPath: profile.McpRoute);
        await proxy.RunAsync(Console.OpenStandardInput(), Console.OpenStandardOutput(), cts.Token);
        return true;
    }

    public static WebApplication CreateWebApplication(
        ProductHostProfile profile,
        string[] args,
        Action<WebApplicationBuilder>? configureBuilder = null)
    {
        ArgumentNullException.ThrowIfNull(profile);

        var builder = WebApplication.CreateBuilder(args);
        configureBuilder?.Invoke(builder);

        if (!HasExplicitUrlsConfigured(builder, args))
        {
            builder.WebHost.UseUrls(profile.DefaultUrl);
        }

        builder.WebHost.ConfigureKestrel(options =>
        {
            options.Limits.MaxRequestBodySize = 100L * 1024 * 1024;
        });
        builder.Services.Configure<FormOptions>(options =>
        {
            options.MultipartBodyLengthLimit = 100L * 1024 * 1024;
        });

        var dataDir = builder.Configuration["Studio:DataDir"]
            ?? Path.Combine(builder.Environment.ContentRootPath, ".officegit", profile.Kind);
        Directory.CreateDirectory(dataDir);

        var defaultWorkspaceId = builder.Configuration["Studio:DefaultWorkspaceId"] ?? profile.DefaultWorkspaceId;
        var defaultDocumentId = builder.Configuration["Studio:DefaultDocumentId"] ?? profile.DefaultDocumentId;

        var hotEngine = new SqliteHotSnapshotEngine(Path.Combine(dataDir, "hot.db"));
        var coldRepo = new NativeGitColdRepository(Path.Combine(dataDir, "cold-repo"));
        var coldExporter = new ColdWorkbookExporter(Path.Combine(dataDir, "cold-repo"));
        var approvalGate = new ApprovalGateService();
        var workspaceState = new WorkspaceStateRegistry(defaultWorkspaceId, defaultDocumentId);
        workspaceState.SetActiveKinds(defaultWorkspaceId, [profile.Kind]);

        var externalSkillDirs = builder.Configuration.GetSection("Studio:ExternalSkillDirs").Get<string[]>();
        var skillCatalog = new SkillCatalogService(
            SkillCatalogService.ResolveDefaultBuiltinDir(),
            Path.Combine(dataDir, "skills"),
            Path.Combine(dataDir, "skills-state.json"),
            externalSkillDirs);

        OpenXmlUniverConverter? excelConverter = null;
        WorkbookComplexityGuard? complexityGuard = null;

        builder.Services.AddSingleton(profile);
        builder.Services.AddSingleton<CanvasRpcBridge>();
        builder.Services.AddSingleton<CanvasCursorRegistry>();
        builder.Services.AddSingleton(hotEngine);
        builder.Services.AddSingleton(coldRepo);
        builder.Services.AddSingleton(coldExporter);
        builder.Services.AddSingleton(approvalGate);
        builder.Services.AddSingleton(workspaceState);
        builder.Services.AddSingleton(skillCatalog);

        switch (profile.Kind)
        {
            case "excel":
                excelConverter = new OpenXmlUniverConverter();
                complexityGuard = new WorkbookComplexityGuard();
                builder.Services.AddSingleton(excelConverter);
                builder.Services.AddSingleton(complexityGuard);
                break;

            case "word":
                var wordEngine = new OpenXmlWordEngine();
                var wordStore = new WordDocumentStore(Path.Combine(dataDir, "word-docs"), wordEngine, hotEngine, coldRepo);
                builder.Services.AddSingleton(wordEngine);
                builder.Services.AddSingleton(wordStore);
                break;

            case "pdf":
                var pdfInspector = new PdfPigInspector();
                var pdfWriter = new PdfPhysicalWriter();
                var pdfStore = new PdfDocumentStore(
                    Path.Combine(dataDir, "pdf-docs"),
                    pdfInspector,
                    hotEngine,
                    coldRepo: coldRepo,
                    physicalWriter: pdfWriter);
                builder.Services.AddSingleton(pdfInspector);
                builder.Services.AddSingleton(pdfWriter);
                builder.Services.AddSingleton(pdfStore);
                break;

            case "ppt":
                var pptEngine = new OpenXmlPptEngine();
                var pptStore = new PptDocumentStore(Path.Combine(dataDir, "ppt-docs"), pptEngine, hotEngine, coldRepo);
                builder.Services.AddSingleton(pptEngine);
                builder.Services.AddSingleton(pptStore);
                break;

            default:
                throw new ArgumentException($"Unsupported product kind '{profile.Kind}'.", nameof(profile));
        }

        var catalog = new WorkspaceDocumentCatalog(
            dataDir,
            excelConverter,
            complexityGuard,
            hotEngine,
            coldRepo,
            allowedKind: profile.Kind);
        builder.Services.AddSingleton(catalog);

        builder.Services.AddStudioTelemetry(builder.Configuration, profile.ServiceName);
        builder.Services.AddStudioMcpServer(
            serverName: profile.ServiceName,
            serverTitle: profile.DisplayTitle,
            serverDescription: profile.Description);
        builder.Services.AddSingleton<OpenAiAgentService>();

        var app = builder.Build();

        app.Use(async (ctx, next) =>
        {
            ctx.Response.Headers["X-Frame-Options"] = "DENY";
            ctx.Response.Headers["X-Content-Type-Options"] = "nosniff";
            ctx.Response.Headers["Referrer-Policy"] = "no-referrer";
            await next();
        });

        app.UseDefaultFiles();
        app.UseStaticFiles();
        app.UseWebSockets();

        app.MapGet("/api/product/info", () => Results.Ok(new
        {
            kind = profile.Kind,
            productName = profile.ProductName,
            serviceName = profile.ServiceName,
            displayTitle = profile.DisplayTitle,
            mcpEndpoint = profile.McpRoute,
            defaultPort = profile.DefaultPort,
            defaultUrl = profile.DefaultUrl,
            version = StudioTelemetry.ServiceVersion
        }));

        // Expose ONLY this product's dedicated MCP endpoint (no /mcp root, no other /mcp/{other}).
        app.MapMcp(profile.McpRoute);

        // Shared workspace, Office-Git, approvals, chat, and skills endpoints.
        app.MapWorkspaceAndGitEndpoints();
        app.MapSkillEndpoints();

        // Expose ONLY this product's format-specific HTTP routes.
        switch (profile.Kind)
        {
            case "excel":
                app.MapExcelEndpoints();
                break;
            case "word":
                app.MapWordEndpoints();
                break;
            case "pdf":
                app.MapPdfEndpoints();
                app.MapPdfDeepEndpoints();
                break;
            case "ppt":
                app.MapPptEndpoints();
                app.MapPptDeepEndpoints();
                break;
        }

        // Explicitly return 404 for any unregistered /api/* or /mcp* path (including other products' routes).
        app.Map("/api/{**rest}", () => Results.NotFound(new
        {
            error = $"API endpoint is not enabled in {profile.ProductName} (kind='{profile.Kind}')."
        }));
        app.Map("/mcp", () => Results.NotFound(new
        {
            error = $"Root /mcp is not exposed in {profile.ProductName}. Use '{profile.McpRoute}'."
        }));
        app.Map("/mcp/{**rest}", () => Results.NotFound(new
        {
            error = $"MCP endpoint is not enabled in {profile.ProductName}. Use '{profile.McpRoute}'."
        }));

        return app;
    }

    public static async Task InitializeAsync(WebApplication app, CancellationToken ct = default)
    {
        await app.Services.GetRequiredService<SqliteHotSnapshotEngine>().InitializeAsync(ct);
        await app.Services.GetRequiredService<NativeGitColdRepository>().EnsureInitializedAsync(ct);
    }

    private static bool HasExplicitUrlsConfigured(WebApplicationBuilder builder, string[] args)
    {
        if (!string.IsNullOrWhiteSpace(builder.Configuration["urls"]) ||
            !string.IsNullOrWhiteSpace(builder.Configuration[WebHostDefaults.ServerUrlsKey]) ||
            !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("ASPNETCORE_URLS")) ||
            !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DOTNET_URLS")))
        {
            return true;
        }

        foreach (var arg in args)
        {
            if (arg.Equals("--urls", StringComparison.OrdinalIgnoreCase) ||
                arg.StartsWith("--urls=", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static string? ResolveEndpointArg(string[] cliArgs)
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
}

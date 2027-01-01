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

namespace Studio.Host.Products;

public static class ProductHostBootstrapper
{
    public static async Task RunProductHostAsync(
        string[] args,
        ProductHostProfile profile,
        Action<WebApplicationBuilder>? configureBuilder = null)
    {
        if (await RunStdioProxyIfRequestedAsync(args, profile))
        {
            return;
        }

        var app = await BuildProductWebApplicationAsync(args, profile, configureBuilder);
        await app.RunAsync();
    }

    public static async Task<bool> RunStdioProxyIfRequestedAsync(string[] args, ProductHostProfile profile)
    {
        if (!args.Contains("--stdio", StringComparer.OrdinalIgnoreCase))
        {
            return false;
        }

        var endpoint = ResolveEndpointArg(args)
            ?? Environment.GetEnvironmentVariable(profile.EnvUrlKey)
            ?? Environment.GetEnvironmentVariable("STUDIO_HOST_URL")
            ?? profile.DefaultUrl;

        using var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            cts.Cancel();
        };

        using var proxy = new StdioMcpProxy(endpoint, defaultMcpPath: profile.McpRoute);
        await proxy.RunAsync(Console.OpenStandardInput(), Console.OpenStandardOutput(), cts.Token);
        return true;
    }

    public static async Task<WebApplication> BuildProductWebApplicationAsync(
        string[] args,
        ProductHostProfile profile,
        Action<WebApplicationBuilder>? configureBuilder = null)
    {
        ArgumentNullException.ThrowIfNull(profile);

        var builder = WebApplication.CreateBuilder(args);

        var hasExplicitUrls = HasExplicitUrls(args, builder.Configuration);
        if (!hasExplicitUrls)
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

        configureBuilder?.Invoke(builder);

        var dataDir = builder.Configuration["Studio:DataDir"]
            ?? Path.Combine(builder.Environment.ContentRootPath, profile.DataDirName);
        Directory.CreateDirectory(dataDir);

        var defaultWorkspaceId = builder.Configuration["Studio:DefaultWorkspaceId"] ?? profile.DefaultWorkspaceId;
        var defaultDocumentId = builder.Configuration["Studio:DefaultDocumentId"] ?? profile.DefaultDocumentId;

        var hotEngine = new SqliteHotSnapshotEngine(Path.Combine(dataDir, "hot.db"));
        var coldRepo = new NativeGitColdRepository(Path.Combine(dataDir, "cold-repo"));
        var coldExporter = new ColdWorkbookExporter(Path.Combine(dataDir, "cold-repo"));
        var approvalGate = new ApprovalGateService();
        var workspaceState = new WorkspaceStateRegistry(defaultWorkspaceId, defaultDocumentId);
        workspaceState.SetActiveKinds(defaultWorkspaceId, [profile.Kind]);

        OpenXmlUniverConverter? excelConverter = null;
        WorkbookComplexityGuard? complexityGuard = null;

        switch (profile.Kind)
        {
            case "excel":
            {
                excelConverter = new OpenXmlUniverConverter();
                complexityGuard = new WorkbookComplexityGuard();
                builder.Services.AddSingleton(excelConverter);
                builder.Services.AddSingleton(complexityGuard);
                break;
            }
            case "word":
            {
                var wordEngine = new OpenXmlWordEngine();
                var wordDeepEngine = new WordDeepEngine();
                var wordStore = new WordDocumentStore(
                    Path.Combine(dataDir, "word-docs"),
                    wordEngine,
                    hotEngine,
                    coldRepo,
                    deepEngine: wordDeepEngine);
                builder.Services.AddSingleton(wordEngine);
                builder.Services.AddSingleton(wordDeepEngine);
                builder.Services.AddSingleton(wordStore);
                break;
            }
            case "pdf":
            {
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
            }
            case "ppt":
            {
                var pptEngine = new OpenXmlPptEngine();
                var pptStore = new PptDocumentStore(
                    Path.Combine(dataDir, "ppt-docs"),
                    pptEngine,
                    hotEngine,
                    coldRepo);
                builder.Services.AddSingleton(pptEngine);
                builder.Services.AddSingleton(pptStore);
                break;
            }
            default:
                throw new InvalidOperationException($"Unsupported product kind '{profile.Kind}'.");
        }

        var catalog = new WorkspaceDocumentCatalog(
            dataDir,
            excelConverter,
            complexityGuard,
            hotEngine,
            coldRepo,
            allowedKinds: [profile.Kind]);

        var builtinSkillDir = builder.Configuration["Studio:BuiltinSkillDir"]
            ?? SkillCatalogService.ResolveDefaultBuiltinDir();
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
            builtinSkillDir,
            Path.Combine(dataDir, "skills"),
            Path.Combine(dataDir, "skills-state.json"),
            externalSkillDirs);

        builder.Services.AddSingleton(new ProductHostScope(profile.Kind));
        builder.Services.AddSingleton(profile);
        builder.Services.AddSingleton<CanvasRpcBridge>();
        builder.Services.AddSingleton<CanvasCursorRegistry>();
        builder.Services.AddSingleton(hotEngine);
        builder.Services.AddSingleton(coldRepo);
        builder.Services.AddSingleton(coldExporter);
        builder.Services.AddSingleton(catalog);
        builder.Services.AddSingleton(approvalGate);
        builder.Services.AddSingleton(workspaceState);
        builder.Services.AddSingleton(skillCatalog);

        builder.Services.AddStudioTelemetry(builder.Configuration);
        builder.Services.AddStudioMcpServer(profile);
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

        app.UseWebSockets();

        // Product-scoped MCP endpoint ONLY (no /mcp and no foreign /mcp/{other})
        app.MapMcp(profile.McpRoute);

        // Shared workspace/git/skills endpoints (product-scoped via ProductHostScope + WorkspaceDocumentCatalog)
        app.MapWorkspaceAndGitEndpoints();
        app.MapSkillEndpoints();

        // Product-specific HTTP routes ONLY
        switch (profile.Kind)
        {
            case "excel":
                app.MapExcelEndpoints();
                break;
            case "word":
                app.MapWordEndpoints();
                app.MapWordDeepEndpoints();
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

        return app;
    }

    public static string? ResolveEndpointArg(string[] cliArgs)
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

    private static bool HasExplicitUrls(string[] args, IConfiguration configuration)
    {
        if (args.Any(a => a.Equals("--urls", StringComparison.OrdinalIgnoreCase) ||
                          a.StartsWith("--urls=", StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        return !string.IsNullOrWhiteSpace(configuration["urls"]) ||
               !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("ASPNETCORE_URLS"));
    }
}

using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.FileProviders;
using Studio.Core.Bridge;
using Studio.Core.GitEngine;
using Studio.Core.Mcp;
using Studio.Core.Observability;
using Studio.Core.Security;
using Studio.Core.Skills;
using Studio.Core.Workspace;
using Studio.Host.Adapters.Excel;
using Studio.Host.Adapters.Pdf;
using Studio.Host.Adapters.Ppt;
using Studio.Host.Adapters.Word;
using Studio.Host.Endpoints;
using Studio.Host.Mcp;
using Studio.Host.Security;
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
            .ToArray() ?? [];

        builder.Services.AddStudioCore(options =>
        {
            options.DataDir = dataDir;
            options.DefaultWorkspaceId = defaultWorkspaceId;
            options.DefaultDocumentId = defaultDocumentId;
            options.BuiltinSkillsDir = builtinSkillDir;
            options.ExternalSkillDirs = externalSkillDirs;
        });

        builder.Services.AddSingleton(new ProductHostScope(profile.Kind));
        builder.Services.AddSingleton(profile);
        builder.Services.AddMcpToolModule<WorkspaceGitMcpToolModule>();
        builder.Services.AddAgentPromptContributor<OfficeSuitePromptContributor>();

        switch (profile.Kind)
        {
            case "excel":
                builder.Services.AddSingleton<OpenXmlUniverConverter>();
                builder.Services.AddSingleton<ExcelWorkbookAnalyzer>();
                builder.Services.AddSingleton<WorkbookComplexityGuard>();
                builder.Services.AddSingleton<IDocumentComplexityGuard>(sp => sp.GetRequiredService<WorkbookComplexityGuard>());
                builder.Services.AddSingleton(sp => new WorkspaceDocumentCatalog(
                    dataDir,
                    sp.GetRequiredService<OpenXmlUniverConverter>(),
                    sp.GetRequiredService<IDocumentComplexityGuard>(),
                    sp.GetRequiredService<SqliteHotSnapshotEngine>(),
                    sp.GetRequiredService<NativeGitColdRepository>(),
                    allowedKinds: [profile.Kind]));
                builder.Services.AddMcpToolModule<ExcelMcpToolModule>();
                break;

            case "word":
                builder.Services.AddSingleton<OpenXmlWordEngine>();
                builder.Services.AddSingleton<WordDeepEngine>();
                builder.Services.AddSingleton(sp => new WordDocumentStore(
                    Path.Combine(dataDir, "word-docs"),
                    sp.GetRequiredService<OpenXmlWordEngine>(),
                    sp.GetRequiredService<SqliteHotSnapshotEngine>(),
                    sp.GetRequiredService<NativeGitColdRepository>(),
                    deepEngine: sp.GetRequiredService<WordDeepEngine>()));
                builder.Services.AddSingleton(sp => new WorkspaceDocumentCatalog(
                    dataDir,
                    excelConverter: null,
                    complexityGuard: null,
                    sp.GetRequiredService<SqliteHotSnapshotEngine>(),
                    sp.GetRequiredService<NativeGitColdRepository>(),
                    allowedKinds: [profile.Kind]));
                builder.Services.AddMcpToolModule<WordMcpToolModule>();
                break;

            case "pdf":
                builder.Services.AddSingleton<PdfPigInspector>();
                builder.Services.AddSingleton<PdfPhysicalWriter>();
                builder.Services.AddSingleton(sp => new PdfDocumentStore(
                    Path.Combine(dataDir, "pdf-docs"),
                    sp.GetRequiredService<PdfPigInspector>(),
                    sp.GetRequiredService<SqliteHotSnapshotEngine>(),
                    coldRepo: sp.GetRequiredService<NativeGitColdRepository>(),
                    physicalWriter: sp.GetRequiredService<PdfPhysicalWriter>()));
                builder.Services.AddSingleton(sp => new WorkspaceDocumentCatalog(
                    dataDir,
                    excelConverter: null,
                    complexityGuard: null,
                    sp.GetRequiredService<SqliteHotSnapshotEngine>(),
                    sp.GetRequiredService<NativeGitColdRepository>(),
                    allowedKinds: [profile.Kind]));
                builder.Services.AddMcpToolModule<PdfMcpToolModule>();
                break;

            case "ppt":
                builder.Services.AddSingleton<OpenXmlPptEngine>();
                builder.Services.AddSingleton(sp => new PptDocumentStore(
                    Path.Combine(dataDir, "ppt-docs"),
                    sp.GetRequiredService<OpenXmlPptEngine>(),
                    sp.GetRequiredService<SqliteHotSnapshotEngine>(),
                    sp.GetRequiredService<NativeGitColdRepository>()));
                builder.Services.AddSingleton(sp => new WorkspaceDocumentCatalog(
                    dataDir,
                    excelConverter: null,
                    complexityGuard: null,
                    sp.GetRequiredService<SqliteHotSnapshotEngine>(),
                    sp.GetRequiredService<NativeGitColdRepository>(),
                    allowedKinds: [profile.Kind]));
                builder.Services.AddMcpToolModule<PptMcpToolModule>();
                break;

            default:
                throw new InvalidOperationException($"Unsupported product kind '{profile.Kind}'.");
        }

        builder.Services.AddStudioTelemetry(builder.Configuration);
        builder.Services.AddStudioMcpServer(
            serverTitle: profile.ServerTitle,
            serverDescription: profile.ServerDescription,
            serverName: profile.ServerName);

        var app = builder.Build();

        app.Services.GetRequiredService<WorkspaceStateRegistry>()
            .SetActiveKinds(defaultWorkspaceId, [profile.Kind]);

        await app.Services.GetRequiredService<SqliteHotSnapshotEngine>().InitializeAsync();
        await app.Services.GetRequiredService<NativeGitColdRepository>().EnsureInitializedAsync();

        app.Use(async (ctx, next) =>
        {
            ctx.Response.Headers["X-Frame-Options"] = "DENY";
            ctx.Response.Headers["X-Content-Type-Options"] = "nosniff";
            ctx.Response.Headers["Referrer-Policy"] = "no-referrer";
            await next();
        });

        var wwwrootDir = ResolveWwwRootDir(app.Environment);
        if (wwwrootDir is not null)
        {
            app.UseStaticFiles(new StaticFileOptions
            {
                FileProvider = new PhysicalFileProvider(wwwrootDir)
            });

            var entryFile = Path.Combine(wwwrootDir, $"{profile.Kind}.html");
            var fallbackFile = Path.Combine(wwwrootDir, "index.html");
            string ResolveEntryHtml() => File.Exists(entryFile) ? entryFile : fallbackFile;

            app.MapGet("/", () => Results.File(ResolveEntryHtml(), "text/html; charset=utf-8"));
            app.MapGet($"/{profile.Kind}", () => Results.File(ResolveEntryHtml(), "text/html; charset=utf-8"));
        }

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
                app.MapExcelHandoffEndpoints();
                break;
            case "word":
                app.MapWordEndpoints();
                app.MapWordDeepEndpoints();
                app.MapWordHandoffEndpoints();
                break;
            case "pdf":
                app.MapPdfEndpoints();
                app.MapPdfDeepEndpoints();
                app.MapPdfHandoffEndpoints();
                break;
            case "ppt":
                app.MapPptEndpoints();
                app.MapPptDeepEndpoints();
                app.MapPptHandoffEndpoints();
                break;
        }

        return app;
    }

    private static string? ResolveWwwRootDir(IWebHostEnvironment env)
    {
        var underBase = Path.Combine(AppContext.BaseDirectory, "wwwroot");
        if (Directory.Exists(underBase)) return underBase;

        if (!string.IsNullOrWhiteSpace(env.WebRootPath) && Directory.Exists(env.WebRootPath))
        {
            return env.WebRootPath;
        }

        var underContentRoot = Path.Combine(env.ContentRootPath, "wwwroot");
        if (Directory.Exists(underContentRoot)) return underContentRoot;

        return null;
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

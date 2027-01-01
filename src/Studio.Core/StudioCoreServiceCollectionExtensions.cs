using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Studio.Core.Agent;
using Studio.Core.Bridge;
using Studio.Core.GitEngine;
using Studio.Core.Mcp;
using Studio.Core.Mcp.Modules;
using Studio.Core.Observability;
using Studio.Core.Security;
using Studio.Core.Skills;
using Studio.Core.Workspace;

namespace Studio.Core;

public sealed record StudioCoreOptions(
    string DataDir,
    string DefaultWorkspaceId,
    string DefaultDocumentId);

public static class StudioCoreServiceCollectionExtensions
{
    /// <summary>
    /// Registers the product-agnostic Studio.Core backend services, telemetry, OpenAI agent,
    /// core MCP tool modules, and pluggable MCP server infrastructure.
    /// </summary>
    public static IServiceCollection AddStudioCore(
        this IServiceCollection services,
        IConfiguration configuration,
        string contentRootPath)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        var dataDir = configuration["Studio:DataDir"]
            ?? Path.Combine(contentRootPath, ".officegit");
        Directory.CreateDirectory(dataDir);

        var defaultWorkspaceId = configuration["Studio:DefaultWorkspaceId"] ?? "studio-main";
        var defaultDocumentId = configuration["Studio:DefaultDocumentId"] ?? "fin-model-01";
        var externalSkillDirs = configuration.GetSection("Studio:ExternalSkillDirs").Get<string[]>();

        var options = new StudioCoreOptions(dataDir, defaultWorkspaceId, defaultDocumentId);
        services.AddSingleton(options);

        services.AddSingleton<CanvasRpcBridge>();
        services.AddSingleton<CanvasCursorRegistry>();
        services.AddSingleton(_ => new SqliteHotSnapshotEngine(Path.Combine(dataDir, "hot.db")));
        services.AddSingleton(_ => new NativeGitColdRepository(Path.Combine(dataDir, "cold-repo")));
        services.AddSingleton(_ => new ColdWorkbookExporter(Path.Combine(dataDir, "cold-repo")));
        services.AddSingleton<WorkbookComplexityGuard>();
        services.AddSingleton<ApprovalGateService>();
        services.AddSingleton(_ => new WorkspaceStateRegistry(defaultWorkspaceId, defaultDocumentId));
        services.AddSingleton(_ => new SkillCatalogService(
            SkillCatalogService.ResolveDefaultBuiltinDir(),
            Path.Combine(dataDir, "skills"),
            Path.Combine(dataDir, "skills-state.json"),
            externalSkillDirs));

        // Core shared MCP modules
        services.AddMcpToolModule<CanvasViewportMcpToolModule>();
        services.AddMcpToolModule<SkillsMcpToolModule>();

        services.AddStudioTelemetry(configuration);
        services.AddStudioMcpServer();
        services.AddSingleton<OpenAiAgentService>();

        return services;
    }

    /// <summary>
    /// Registers an <see cref="IMcpToolModule"/> plugin for discovery by <see cref="McpToolRegistry"/>.
    /// </summary>
    public static IServiceCollection AddMcpToolModule<TModule>(this IServiceCollection services)
        where TModule : class, IMcpToolModule
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IMcpToolModule, TModule>());
        return services;
    }

    /// <summary>
    /// Initializes SQLite hot snapshot storage and native Git cold repository storage.
    /// </summary>
    public static async Task InitializeStudioCoreAsync(this IServiceProvider services, CancellationToken ct = default)
    {
        await services.GetRequiredService<SqliteHotSnapshotEngine>().InitializeAsync(ct);
        await services.GetRequiredService<NativeGitColdRepository>().EnsureInitializedAsync(ct);
    }

    /// <summary>
    /// Maps the unified <c>/mcp</c> endpoint and a dedicated <c>/mcp/{suite}</c> endpoint
    /// for each product suite registered via <see cref="IMcpToolModule"/>.
    /// </summary>
    public static IEndpointRouteBuilder MapStudioMcpEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapMcp("/mcp");

        var registry = app.ServiceProvider.GetRequiredService<McpToolRegistry>();
        foreach (var suite in registry.RegisteredSuiteKinds)
        {
            app.MapMcp($"/mcp/{suite}");
        }

        return app;
    }
}

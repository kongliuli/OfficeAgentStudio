using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using ModelContextProtocol.AspNetCore;
using ModelContextProtocol.Protocol;
using Studio.Core.Agent;
using Studio.Core.Bridge;
using Studio.Core.GitEngine;
using Studio.Core.Observability;
using Studio.Core.Security;
using Studio.Core.Skills;
using Studio.Core.Workspace;

namespace Studio.Core.Mcp;

public sealed class StudioCoreOptions
{
    public string DataDir { get; set; } = Path.Combine(AppContext.BaseDirectory, ".officegit");
    public string DefaultWorkspaceId { get; set; } = "studio-main";
    public string DefaultDocumentId { get; set; } = "fin-model-01";
    public string? BuiltinSkillsDir { get; set; }
    public IReadOnlyList<string> ExternalSkillDirs { get; set; } = [];
    public TimeSpan? ApprovalTicketTtl { get; set; }
}

public static class StudioCoreServiceCollectionExtensions
{
    public static IServiceCollection AddStudioCore(
        this IServiceCollection services,
        Action<StudioCoreOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        var options = new StudioCoreOptions();
        configure?.Invoke(options);

        Directory.CreateDirectory(options.DataDir);
        var hotDbPath = Path.Combine(options.DataDir, "hot.db");
        var coldRepoDir = Path.Combine(options.DataDir, "cold-repo");
        var builtinDir = string.IsNullOrWhiteSpace(options.BuiltinSkillsDir)
            ? SkillCatalogService.ResolveDefaultBuiltinDir()
            : options.BuiltinSkillsDir;

        services.AddHttpContextAccessor();

        services.TryAddSingleton<CanvasRpcBridge>();
        services.TryAddSingleton<CanvasCursorRegistry>();
        services.TryAddSingleton(_ => new SqliteHotSnapshotEngine(hotDbPath));
        services.TryAddSingleton(_ => new NativeGitColdRepository(coldRepoDir));
        services.TryAddSingleton(_ => new ColdWorkbookExporter(coldRepoDir));
        services.TryAddSingleton(_ => new ApprovalGateService(options.ApprovalTicketTtl));
        services.TryAddSingleton(_ => new WorkspaceStateRegistry(options.DefaultWorkspaceId, options.DefaultDocumentId));
        services.TryAddSingleton(_ => new SkillCatalogService(
            builtinDir,
            Path.Combine(options.DataDir, "skills"),
            Path.Combine(options.DataDir, "skills-state.json"),
            options.ExternalSkillDirs));

        services.TryAddSingleton<McpToolRegistry>();
        services.TryAddSingleton<StudioMcpToolExecutor>();
        services.TryAddSingleton<LlmResilienceOptions>();
        services.TryAddSingleton(sp => new LlmDiagnosticsService(sp.GetRequiredService<LlmResilienceOptions>()));
        services.TryAddSingleton<OpenAiAgentService>();

        services.AddMcpToolModule<CanvasViewportMcpToolModule>();
        services.AddMcpToolModule<SkillMcpToolModule>();

        return services;
    }

    public static IServiceCollection AddMcpToolModule<TModule>(this IServiceCollection services)
        where TModule : class, IMcpToolModule
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IMcpToolModule, TModule>());
        return services;
    }

    public static IServiceCollection AddMcpToolModule(this IServiceCollection services, IMcpToolModule moduleInstance)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(moduleInstance);
        services.AddSingleton<IMcpToolModule>(moduleInstance);
        return services;
    }

    public static IServiceCollection AddAgentPromptContributor<TContributor>(this IServiceCollection services)
        where TContributor : class, IAgentPromptContributor
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IAgentPromptContributor, TContributor>());
        return services;
    }

    public static IServiceCollection AddStudioMcpServer(
        this IServiceCollection services,
        string? serverTitle = null,
        string? serverDescription = null,
        string? serverName = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddHttpContextAccessor();
        services.TryAddSingleton<McpToolRegistry>();
        services.TryAddSingleton<StudioMcpToolExecutor>();

        services
            .AddMcpServer(options =>
            {
                options.ServerInfo = new Implementation
                {
                    Name = string.IsNullOrWhiteSpace(serverName) ? StudioTelemetry.ServiceName : serverName,
                    Title = serverTitle ?? "Office Agent Studio",
                    Version = StudioTelemetry.ServiceVersion,
                    Description = serverDescription ?? "Local-first multi-format Office Agent workbench (Excel, Word, PDF, PPT) with Office-Git time machine and SEP-2322 approvals."
                };
            })
            .WithHttpTransport(options =>
            {
                // Serve MCP 2026-07-28 clients statelessly while remaining compatible with 2025-11-25 initialize-handshake clients.
                options.SessionMode = HttpServerSessionMode.StatefulForInitializeClients;
            })
            .WithListToolsHandler((ctx, ct) =>
            {
                var executor = ctx.Services!.GetRequiredService<StudioMcpToolExecutor>();
                return executor.ListToolsAsync(ctx, ct);
            })
            .WithCallToolHandler((ctx, ct) =>
            {
                var executor = ctx.Services!.GetRequiredService<StudioMcpToolExecutor>();
                return executor.CallToolAsync(ctx, ct);
            })
            .WithSkillPromptsAndResources();

        return services;
    }

    /// <summary>
    /// Maps the unified <c>/mcp</c> endpoint and a dedicated <c>/mcp/{suite}</c> endpoint
    /// for every product suite registered via <see cref="IMcpToolModule"/>.
    /// </summary>
    public static IEndpointRouteBuilder MapStudioMcpEndpoints(this IEndpointRouteBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);

        app.MapMcp("/mcp");

        var registry = app.ServiceProvider.GetService<McpToolRegistry>();
        if (registry is not null)
        {
            foreach (var suite in registry.GetRegisteredSuiteKinds().OrderBy(s => s, StringComparer.Ordinal))
            {
                app.MapMcp($"/mcp/{suite}");
            }
        }

        return app;
    }
}

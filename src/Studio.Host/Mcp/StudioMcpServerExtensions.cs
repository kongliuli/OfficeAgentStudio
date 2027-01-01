using ModelContextProtocol.AspNetCore;
using ModelContextProtocol.Protocol;
using Studio.Host.Adapters.Pdf;
using Studio.Host.Adapters.Ppt;
using Studio.Host.Adapters.Word;
using Studio.Host.Bridge;
using Studio.Host.GitEngine;
using Studio.Host.Hosting;
using Studio.Host.Observability;
using Studio.Host.Security;
using Studio.Host.Skills;
using Studio.Host.Workspace;

namespace Studio.Host.Mcp;

public static class StudioMcpServerExtensions
{
    public static IServiceCollection AddStudioMcpServer(
        this IServiceCollection services,
        string? serverName = null,
        string? serverTitle = null,
        string? serverDescription = null)
    {
        services.AddHttpContextAccessor();
        services.AddSingleton(sp => new StudioMcpToolExecutor(
            sp.GetRequiredService<WorkspaceStateRegistry>(),
            sp.GetRequiredService<WorkspaceDocumentCatalog>(),
            sp.GetRequiredService<SqliteHotSnapshotEngine>(),
            sp.GetService<WordDocumentStore>(),
            sp.GetService<PdfDocumentStore>(),
            sp.GetService<PptDocumentStore>(),
            sp.GetRequiredService<ColdWorkbookExporter>(),
            sp.GetRequiredService<CanvasRpcBridge>(),
            sp.GetRequiredService<CanvasCursorRegistry>(),
            sp.GetRequiredService<ApprovalGateService>(),
            sp.GetRequiredService<IHttpContextAccessor>(),
            sp.GetService<SkillCatalogService>(),
            sp.GetService<ProductHostProfile>()));

        services
            .AddMcpServer(options =>
            {
                options.ServerInfo = new Implementation
                {
                    Name = string.IsNullOrWhiteSpace(serverName) ? StudioTelemetry.ServiceName : serverName,
                    Title = string.IsNullOrWhiteSpace(serverTitle) ? "Office Agent Studio" : serverTitle,
                    Version = StudioTelemetry.ServiceVersion,
                    Description = string.IsNullOrWhiteSpace(serverDescription)
                        ? "Local-first multi-format Office Agent workbench (Excel, Word, PDF, PPT) with Office-Git time machine and SEP-2322 approvals."
                        : serverDescription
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
}

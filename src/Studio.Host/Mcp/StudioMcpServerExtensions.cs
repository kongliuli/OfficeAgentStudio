using ModelContextProtocol.AspNetCore;
using ModelContextProtocol.Protocol;
using Studio.Host.Adapters.Pdf;
using Studio.Host.Adapters.Ppt;
using Studio.Host.Adapters.Word;
using Studio.Host.Bridge;
using Studio.Host.GitEngine;
using Studio.Host.Observability;
using Studio.Host.Products;
using Studio.Host.Security;
using Studio.Host.Skills;
using Studio.Host.Workspace;

namespace Studio.Host.Mcp;

public static class StudioMcpServerExtensions
{
    public static IServiceCollection AddStudioMcpServer(
        this IServiceCollection services,
        ProductHostProfile? productProfile = null)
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
            sp.GetService<ProductHostScope>()));

        services
            .AddMcpServer(options =>
            {
                options.ServerInfo = new Implementation
                {
                    Name = productProfile?.ServerName ?? StudioTelemetry.ServiceName,
                    Title = productProfile?.ServerTitle ?? "Office Agent Studio",
                    Version = StudioTelemetry.ServiceVersion,
                    Description = productProfile?.ServerDescription ??
                        "Local-first multi-format Office Agent workbench (Excel, Word, PDF, PPT) with Office-Git time machine and SEP-2322 approvals."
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

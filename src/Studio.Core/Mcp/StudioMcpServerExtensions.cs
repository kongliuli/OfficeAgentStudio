using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.AspNetCore;
using ModelContextProtocol.Protocol;
using Studio.Core.Observability;

namespace Studio.Core.Mcp;

public static class StudioMcpServerExtensions
{
    public static IServiceCollection AddStudioMcpServer(this IServiceCollection services)
    {
        services.AddHttpContextAccessor();
        services.AddSingleton<McpToolRegistry>();
        services.AddSingleton<StudioMcpToolExecutor>();

        services
            .AddMcpServer(options =>
            {
                options.ServerInfo = new Implementation
                {
                    Name = StudioTelemetry.ServiceName,
                    Title = "Office Agent Studio",
                    Version = StudioTelemetry.ServiceVersion,
                    Description = "Local-first multi-format Office Agent workbench (Excel, Word, PDF, PPT) with Office-Git time machine and SEP-2322 approvals."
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

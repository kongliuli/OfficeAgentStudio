using System.Diagnostics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace Studio.Host.Observability;

public static class StudioTelemetry
{
    public const string ServiceName = "office-agent-studio";
    public const string ServiceVersion = "0.5.0";

    public static readonly ActivitySource ActivitySource = new(ServiceName, ServiceVersion);

    public static IServiceCollection AddStudioTelemetry(
        this IServiceCollection services,
        IConfiguration configuration,
        string? serviceName = null)
    {
        var resolvedServiceName = string.IsNullOrWhiteSpace(serviceName) ? ServiceName : serviceName;
        var otlpEndpoint = configuration["OTEL_EXPORTER_OTLP_ENDPOINT"]
            ?? Environment.GetEnvironmentVariable("OTEL_EXPORTER_OTLP_ENDPOINT");

        services.AddOpenTelemetry()
            .ConfigureResource(resource => resource.AddService(
                serviceName: resolvedServiceName,
                serviceVersion: ServiceVersion))
            .WithTracing(tracing =>
            {
                tracing
                    .AddSource(ServiceName)
                    .AddSource("ModelContextProtocol.*")
                    .AddAspNetCoreInstrumentation(options =>
                    {
                        options.RecordException = true;
                    });

                if (!string.IsNullOrWhiteSpace(otlpEndpoint))
                {
                    tracing.AddOtlpExporter();
                }
            });

        return services;
    }

    public static Activity? StartMcpToolActivity(
        string toolName,
        string workspaceId,
        string documentId,
        string? traceParent = null,
        string? traceState = null)
    {
        Activity? activity;
        if (!string.IsNullOrWhiteSpace(traceParent) &&
            ActivityContext.TryParse(traceParent, traceState, out var parentContext))
        {
            activity = ActivitySource.StartActivity(
                $"mcp.tool.{toolName}",
                ActivityKind.Server,
                parentContext);
        }
        else
        {
            activity = ActivitySource.StartActivity($"mcp.tool.{toolName}", ActivityKind.Server);
        }

        if (activity is not null)
        {
            activity.SetTag("mcp.tool.name", toolName);
            activity.SetTag("studio.workspace_id", workspaceId);
            activity.SetTag("studio.document_id", documentId);
        }

        return activity;
    }
}

using System.Collections.Concurrent;
using Microsoft.AspNetCore.Http;

namespace Studio.Core.Workspace;

public sealed class WorkspaceStateRegistry
{
    private readonly ConcurrentDictionary<string, string[]> _activeKinds = new(StringComparer.OrdinalIgnoreCase);

    public string DefaultWorkspaceId { get; }
    public string DefaultDocumentId { get; }

    public WorkspaceStateRegistry(string defaultWorkspaceId, string defaultDocumentId)
    {
        DefaultWorkspaceId = string.IsNullOrWhiteSpace(defaultWorkspaceId) ? "studio-main" : defaultWorkspaceId.Trim();
        DefaultDocumentId = string.IsNullOrWhiteSpace(defaultDocumentId) ? "fin-model-01" : defaultDocumentId.Trim();
    }

    public string[] SetActiveKinds(string? workspaceId, IEnumerable<string>? documentKinds)
    {
        var wsId = string.IsNullOrWhiteSpace(workspaceId) ? DefaultWorkspaceId : workspaceId.Trim();
        var kinds = (documentKinds ?? [])
            .Where(k => !string.IsNullOrWhiteSpace(k))
            .Select(k => k.Trim().ToLowerInvariant())
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        if (kinds.Length == 0)
        {
            _activeKinds.TryRemove(wsId, out _);
        }
        else
        {
            _activeKinds[wsId] = kinds;
        }

        return kinds;
    }

    public IReadOnlyCollection<string>? ResolveActiveKinds(HttpContext? httpContext, string? workspaceId = null)
    {
        if (httpContext is not null)
        {
            var headerKinds = httpContext.Request.Headers["X-Studio-Document-Kinds"].ToString();
            if (!string.IsNullOrWhiteSpace(headerKinds))
            {
                return headerKinds.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            }

            if (string.IsNullOrWhiteSpace(workspaceId))
            {
                workspaceId = httpContext.Request.Headers["X-Studio-Workspace-Id"].ToString();
            }
        }

        var resolvedWs = string.IsNullOrWhiteSpace(workspaceId) ? DefaultWorkspaceId : workspaceId.Trim();
        return _activeKinds.TryGetValue(resolvedWs, out var registeredKinds) ? registeredKinds : null;
    }
}

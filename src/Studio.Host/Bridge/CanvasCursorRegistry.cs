using System.Collections.Concurrent;
using System.Text.RegularExpressions;

namespace Studio.Host.Bridge;

public sealed record CanvasCursorState(
    string CursorId,
    string WorkspaceId,
    string? DocumentId,
    string AgentName,
    string Color,
    string? SheetName,
    string Anchor,
    string Phase,
    string StatusLabel,
    DateTimeOffset UpdatedAtUtc,
    DateTimeOffset ExpiresAtUtc);

public sealed partial class CanvasCursorRegistry
{
    public const int DefaultTtlMs = 25_000;
    public const int MinTtlMs = 1_000;
    public const int MaxTtlMs = 120_000;

    private static readonly string[] Palette =
    [
        "#4F46E5", // Indigo
        "#059669", // Emerald
        "#D97706", // Amber
        "#DC2626", // Red
        "#0284C7", // Sky
        "#7C3AED", // Violet
        "#DB2777", // Pink
        "#0D9488"  // Teal
    ];

    private readonly ConcurrentDictionary<string, ConcurrentDictionary<string, CanvasCursorState>> _workspaces =
        new(StringComparer.Ordinal);

    [GeneratedRegex("^#[0-9A-Fa-f]{6}$")]
    private static partial Regex HexColorRegex();

    public static string ResolveColor(string cursorId, string? preferredColor = null)
    {
        if (!string.IsNullOrWhiteSpace(preferredColor))
        {
            var trimmed = preferredColor.Trim();
            if (HexColorRegex().IsMatch(trimmed))
            {
                return trimmed.ToUpperInvariant();
            }
        }

        if (string.IsNullOrWhiteSpace(cursorId))
        {
            return Palette[0];
        }

        // Deterministic FNV-1a hash so the same cursorId always keeps the same color across restarts.
        unchecked
        {
            uint hash = 2166136261;
            foreach (var ch in cursorId.Trim())
            {
                hash ^= char.ToLowerInvariant(ch);
                hash *= 16777619;
            }
            return Palette[hash % (uint)Palette.Length];
        }
    }

    public CanvasCursorState Upsert(
        string workspaceId,
        string cursorId,
        string? documentId,
        string? agentName,
        string? color,
        string? sheetName,
        string anchor,
        string phase,
        string statusLabel,
        int ttlMs = DefaultTtlMs)
    {
        var wsKey = NormalizeRequired(workspaceId, "default");
        var idKey = NormalizeRequired(cursorId, "agent:mcp");
        var now = DateTimeOffset.UtcNow;
        var clampedTtl = Math.Clamp(ttlMs <= 0 ? DefaultTtlMs : ttlMs, MinTtlMs, MaxTtlMs);

        var resolvedAgent = string.IsNullOrWhiteSpace(agentName)
            ? FormatDefaultAgentName(idKey)
            : agentName.Trim();
        var resolvedColor = ResolveColor(idKey, color);
        var resolvedPhase = NormalizePhase(phase);
        var resolvedAnchor = string.IsNullOrWhiteSpace(anchor) ? "A1" : anchor.Trim();
        var resolvedLabel = string.IsNullOrWhiteSpace(statusLabel) ? resolvedAgent : statusLabel.Trim();

        var state = new CanvasCursorState(
            CursorId: idKey,
            WorkspaceId: wsKey,
            DocumentId: string.IsNullOrWhiteSpace(documentId) ? null : documentId.Trim(),
            AgentName: resolvedAgent,
            Color: resolvedColor,
            SheetName: string.IsNullOrWhiteSpace(sheetName) ? null : sheetName.Trim(),
            Anchor: resolvedAnchor,
            Phase: resolvedPhase,
            StatusLabel: resolvedLabel,
            UpdatedAtUtc: now,
            ExpiresAtUtc: now.AddMilliseconds(clampedTtl));

        var map = _workspaces.GetOrAdd(wsKey, _ => new ConcurrentDictionary<string, CanvasCursorState>(StringComparer.Ordinal));
        PruneExpired(map, now);
        map[idKey] = state;
        return state;
    }

    public bool Remove(string workspaceId, string cursorId)
    {
        if (string.IsNullOrWhiteSpace(workspaceId) || string.IsNullOrWhiteSpace(cursorId))
        {
            return false;
        }

        if (!_workspaces.TryGetValue(workspaceId.Trim(), out var map))
        {
            return false;
        }

        var removed = map.TryRemove(cursorId.Trim(), out _);
        PruneExpired(map, DateTimeOffset.UtcNow);
        return removed;
    }

    public int ClearWorkspace(string workspaceId)
    {
        if (string.IsNullOrWhiteSpace(workspaceId))
        {
            return 0;
        }

        if (!_workspaces.TryRemove(workspaceId.Trim(), out var map))
        {
            return 0;
        }

        return map.Count;
    }

    public IReadOnlyList<CanvasCursorState> ListActive(string workspaceId)
    {
        if (string.IsNullOrWhiteSpace(workspaceId))
        {
            return [];
        }

        if (!_workspaces.TryGetValue(workspaceId.Trim(), out var map))
        {
            return [];
        }

        var now = DateTimeOffset.UtcNow;
        PruneExpired(map, now);

        return map.Values
            .Where(c => c.ExpiresAtUtc > now)
            .OrderByDescending(c => c.UpdatedAtUtc)
            .ToList();
    }

    private static void PruneExpired(ConcurrentDictionary<string, CanvasCursorState> map, DateTimeOffset now)
    {
        foreach (var kv in map)
        {
            if (kv.Value.ExpiresAtUtc <= now)
            {
                map.TryRemove(kv.Key, out _);
            }
        }
    }

    private static string NormalizeRequired(string? value, string fallback) =>
        string.IsNullOrWhiteSpace(value) ? fallback : value.Trim();

    private static string NormalizePhase(string? phase) =>
        phase?.Trim().ToLowerInvariant() switch
        {
            "reading" => "reading",
            "staging" => "staging",
            "executing" => "executing",
            "error" => "error",
            _ => "reading"
        };

    private static string FormatDefaultAgentName(string cursorId)
    {
        if (string.Equals(cursorId, "agent:mcp", StringComparison.OrdinalIgnoreCase))
        {
            return "MCP Agent";
        }
        return cursorId.Length <= 24 ? cursorId : cursorId[..24];
    }
}

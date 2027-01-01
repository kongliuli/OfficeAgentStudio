using System.Text.Json.Nodes;

namespace Studio.Core.Mcp;

/// <summary>
/// Dynamic, DI-composed MCP tool registry backed by registered <see cref="IMcpToolModule"/> plugins.
/// </summary>
public sealed class McpToolRegistry
{
    private readonly IReadOnlyList<ModuleEntry> _entries;
    private readonly Dictionary<string, ModuleEntry> _toolIndex;
    private readonly IReadOnlyList<string> _registeredSuiteKinds;

    public McpToolRegistry(IEnumerable<IMcpToolModule> modules)
    {
        ArgumentNullException.ThrowIfNull(modules);

        var ordered = modules
            .OrderBy(m => m.Order)
            .ThenBy(m => m.ModuleId, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var entries = new List<ModuleEntry>(ordered.Count);
        var toolIndex = new Dictionary<string, ModuleEntry>(StringComparer.Ordinal);
        var canonicalSuites = new List<string>();
        var canonicalSeen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var module in ordered)
        {
            var normalizedKinds = new HashSet<string>(
                (module.SuiteKinds ?? [])
                    .Where(k => !string.IsNullOrWhiteSpace(k))
                    .Select(k => k.Trim().ToLowerInvariant()),
                StringComparer.Ordinal);

            var isShared = normalizedKinds.Count == 0 || normalizedKinds.Contains("*");
            var definitions = module.GetToolDefinitions();

            var entry = new ModuleEntry(module, normalizedKinds, isShared, definitions);
            entries.Add(entry);

            if (!isShared && !string.IsNullOrWhiteSpace(module.ModuleId))
            {
                var primarySuite = (module.SuiteKinds ?? [])
                    .FirstOrDefault(k => !string.IsNullOrWhiteSpace(k) && k.Trim() != "*")
                    ?.Trim()
                    .ToLowerInvariant();
                if (!string.IsNullOrWhiteSpace(primarySuite) && canonicalSeen.Add(primarySuite))
                {
                    canonicalSuites.Add(primarySuite);
                }
            }

            foreach (var def in definitions)
            {
                var toolName = def["name"]?.GetValue<string>();
                if (string.IsNullOrWhiteSpace(toolName))
                {
                    throw new InvalidOperationException(
                        $"MCP tool module '{module.ModuleId}' returned a tool definition without a valid 'name'.");
                }

                if (!toolIndex.TryAdd(toolName, entry))
                {
                    throw new InvalidOperationException(
                        $"Duplicate MCP tool name '{toolName}' registered by module '{module.ModuleId}' (already registered by '{toolIndex[toolName].Module.ModuleId}').");
                }
            }
        }

        _entries = entries;
        _toolIndex = toolIndex;
        _registeredSuiteKinds = canonicalSuites;
    }

    public IReadOnlyList<IMcpToolModule> Modules => _entries.Select(e => e.Module).ToList();

    public IReadOnlyList<string> RegisteredSuiteKinds => _registeredSuiteKinds;

    public IMcpToolModule? ResolveModule(string toolName)
    {
        if (string.IsNullOrWhiteSpace(toolName)) return null;
        if (_toolIndex.TryGetValue(toolName, out var entry))
        {
            return entry.Module;
        }

        // Fallback to CanHandle in case a module handles dynamic tool names
        return _entries.FirstOrDefault(e => e.Module.CanHandle(toolName))?.Module;
    }

    public bool IsToolAllowedForSuite(string toolName, string suiteKind)
    {
        if (string.IsNullOrWhiteSpace(toolName) || string.IsNullOrWhiteSpace(suiteKind))
        {
            return false;
        }

        var normalizedSuite = suiteKind.Trim().ToLowerInvariant();
        if (_toolIndex.TryGetValue(toolName, out var entry))
        {
            return entry.IsShared || entry.NormalizedSuiteKinds.Contains(normalizedSuite);
        }

        var fallback = _entries.FirstOrDefault(e => e.Module.CanHandle(toolName));
        if (fallback is not null)
        {
            return fallback.IsShared || fallback.NormalizedSuiteKinds.Contains(normalizedSuite);
        }

        return false;
    }

    /// <summary>
    /// Dynamically assembles MCP tool schemas for the active document kinds (e.g. excel / word / pdf / ppt).
    /// Passing null, empty, or ["all"] returns all tools from every registered module.
    /// </summary>
    public JsonArray GetToolsForKinds(IEnumerable<string>? activeDocumentKinds)
    {
        var includeAll = activeDocumentKinds is null;
        HashSet<string>? normalized = null;

        if (!includeAll)
        {
            normalized = new HashSet<string>(
                activeDocumentKinds!
                    .Where(k => !string.IsNullOrWhiteSpace(k))
                    .Select(k => k.Trim().ToLowerInvariant()),
                StringComparer.Ordinal);

            if (normalized.Count == 0 || normalized.Contains("all"))
            {
                includeAll = true;
            }
        }

        var result = new JsonArray();
        foreach (var entry in _entries)
        {
            var shouldInclude = includeAll ||
                                entry.IsShared ||
                                entry.NormalizedSuiteKinds.Overlaps(normalized!);
            if (!shouldInclude) continue;

            foreach (var def in entry.Definitions)
            {
                result.Add(def.DeepClone());
            }
        }

        return result;
    }

    private sealed record ModuleEntry(
        IMcpToolModule Module,
        HashSet<string> NormalizedSuiteKinds,
        bool IsShared,
        IReadOnlyList<JsonObject> Definitions);
}

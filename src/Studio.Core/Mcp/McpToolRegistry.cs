using System.Text.Json.Nodes;

namespace Studio.Core.Mcp;

/// <summary>
/// DI-driven MCP tool registry backed by registered <see cref="IMcpToolModule"/> plugins.
/// </summary>
public sealed class McpToolRegistry
{
    private readonly IReadOnlyList<IMcpToolModule> _modules;
    private readonly Dictionary<string, IMcpToolModule> _toolToModule;
    private readonly HashSet<string> _registeredSuites;

    public McpToolRegistry(IEnumerable<IMcpToolModule> modules)
    {
        ArgumentNullException.ThrowIfNull(modules);

        _modules = modules
            .OrderBy(m => m.Order)
            .ThenBy(m => m.ModuleName, StringComparer.OrdinalIgnoreCase)
            .ToList();

        _toolToModule = new Dictionary<string, IMcpToolModule>(StringComparer.Ordinal);
        _registeredSuites = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var module in _modules)
        {
            foreach (var suite in module.SuiteKinds)
            {
                if (!string.IsNullOrWhiteSpace(suite))
                {
                    _registeredSuites.Add(suite.Trim().ToLowerInvariant());
                }
            }

            foreach (var node in module.GetToolDefinitions())
            {
                var name = node?["name"]?.GetValue<string>();
                if (!string.IsNullOrWhiteSpace(name))
                {
                    _toolToModule[name] = module;
                }
            }
        }
    }

    public IReadOnlyList<IMcpToolModule> GetRegisteredModules() => _modules;

    public IReadOnlyCollection<string> GetRegisteredSuiteKinds() => _registeredSuites;

    public IMcpToolModule? FindModule(string toolName)
    {
        if (string.IsNullOrWhiteSpace(toolName)) return null;
        if (_toolToModule.TryGetValue(toolName, out var module))
        {
            return module;
        }
        return _modules.FirstOrDefault(m => m.CanHandle(toolName));
    }

    public bool IsToolAllowedForSuite(string toolName, string suiteKind)
    {
        if (string.IsNullOrWhiteSpace(toolName) || string.IsNullOrWhiteSpace(suiteKind))
        {
            return false;
        }

        var normalizedSuite = suiteKind.Trim().ToLowerInvariant();
        var module = FindModule(toolName);
        if (module is null)
        {
            return false;
        }

        if (module.IsCore)
        {
            return true;
        }

        return ModuleMatchesKind(module, normalizedSuite);
    }

    public JsonArray GetAllTools() => GetToolsForKinds(null);

    public JsonArray GetTools(
        bool includeExcel = true,
        bool includeWord = true,
        bool includePdf = false,
        bool includePpt = false)
    {
        var kinds = new List<string>(4);
        if (includeExcel) kinds.Add("excel");
        if (includeWord) kinds.Add("word");
        if (includePdf) kinds.Add("pdf");
        if (includePpt) kinds.Add("ppt");

        var result = new JsonArray();
        foreach (var module in _modules)
        {
            if (module.IsCore || kinds.Any(k => ModuleMatchesKind(module, k)))
            {
                AppendClonedTools(result, module.GetToolDefinitions());
            }
        }

        return result;
    }

    /// <summary>
    /// Dynamically assembles tools for the active document kinds (e.g. excel, word, pdf, ppt),
    /// or all registered modules when activeDocumentKinds is null, empty, or contains "all".
    /// </summary>
    public JsonArray GetToolsForKinds(IEnumerable<string>? activeDocumentKinds)
    {
        if (activeDocumentKinds is null)
        {
            return CollectAllModules();
        }

        var normalized = new HashSet<string>(
            activeDocumentKinds
                .Where(k => !string.IsNullOrWhiteSpace(k))
                .Select(k => k.Trim().ToLowerInvariant()),
            StringComparer.Ordinal);

        if (normalized.Count == 0 || normalized.Contains("all"))
        {
            return CollectAllModules();
        }

        var result = new JsonArray();
        foreach (var module in _modules)
        {
            if (module.IsCore || normalized.Any(k => ModuleMatchesKind(module, k)))
            {
                AppendClonedTools(result, module.GetToolDefinitions());
            }
        }

        return result;
    }

    private JsonArray CollectAllModules()
    {
        var result = new JsonArray();
        foreach (var module in _modules)
        {
            AppendClonedTools(result, module.GetToolDefinitions());
        }
        return result;
    }

    private static bool ModuleMatchesKind(IMcpToolModule module, string normalizedKind)
    {
        foreach (var suite in module.SuiteKinds)
        {
            if (string.Equals(suite, normalizedKind, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        foreach (var alias in module.KindAliases)
        {
            if (string.Equals(alias, normalizedKind, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static void AppendClonedTools(JsonArray target, JsonArray source)
    {
        foreach (var node in source)
        {
            if (node is not null)
            {
                target.Add(node.DeepClone());
            }
        }
    }
}

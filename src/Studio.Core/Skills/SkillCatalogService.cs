using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Studio.Core.Security;

namespace Studio.Core.Skills;

public sealed partial class SkillCatalogService
{
    public const int MaxReadBytes = 65_536;
    private const int MaxImportBytes = 524_288;
    private const string SkillFileName = "SKILL.md";

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true
    };

    private static readonly HashSet<string> WindowsReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    };

    private readonly string _builtinRootDir;
    private readonly string _workspaceSkillsDir;
    private readonly string _stateFilePath;
    private readonly IReadOnlyList<string> _externalDirs;
    private readonly object _sync = new();

    private sealed record SkillRuntimeState(bool Enabled = true, bool QuickTrigger = false, bool McpExposed = true);

    private Dictionary<string, SkillRuntimeState> _skillStates = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, SkillEntry> _catalog = new(StringComparer.OrdinalIgnoreCase);

    [GeneratedRegex(@"^[a-zA-Z0-9][a-zA-Z0-9_-]{0,63}$", RegexOptions.CultureInvariant)]
    private static partial Regex ValidSkillNameRegex();

    public SkillCatalogService(
        string builtinRootDir,
        string workspaceSkillsDir,
        string stateFilePath,
        IEnumerable<string>? externalDirs = null)
    {
        _builtinRootDir = builtinRootDir ?? string.Empty;
        _workspaceSkillsDir = workspaceSkillsDir ?? string.Empty;
        _stateFilePath = stateFilePath ?? throw new ArgumentNullException(nameof(stateFilePath));
        _externalDirs = externalDirs?
            .Where(d => !string.IsNullOrWhiteSpace(d))
            .Select(d => d.Trim())
            .ToArray() ?? [];

        Reload();
    }

    public static string ResolveDefaultBuiltinDir() =>
        Path.Combine(AppContext.BaseDirectory, "skills", "builtin");

    public void Reload()
    {
        lock (_sync)
        {
            _skillStates = LoadSkillStatesLocked();
            var discovered = new Dictionary<string, SkillEntry>(StringComparer.OrdinalIgnoreCase);

            // Precedence: builtin < workspace < external
            ScanSourceDirectory(_builtinRootDir, "builtin", discovered);
            ScanSourceDirectory(_workspaceSkillsDir, "workspace", discovered);
            foreach (var extDir in _externalDirs)
            {
                ScanSourceDirectory(extDir, "external", discovered);
            }

            _catalog = discovered;
        }
    }

    public IReadOnlyList<SkillEntry> ListSkills(
        IEnumerable<string>? activeKinds = null,
        bool includeDisabled = true,
        bool mcpOnly = false,
        bool quickTriggerOnly = false)
    {
        var normalizedKinds = NormalizeActiveKinds(activeKinds);
        lock (_sync)
        {
            return _catalog.Values
                .Where(entry => includeDisabled || entry.Enabled)
                .Where(entry => !mcpOnly || entry.McpExposed)
                .Where(entry => !quickTriggerOnly || entry.QuickTrigger)
                .Where(entry => MatchesKinds(entry.Metadata.Apps, normalizedKinds))
                .OrderBy(entry => entry.Metadata.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
    }

    public SkillLoadResult LoadSkill(string name, string? referencePath = null)
    {
        ValidateSkillName(name);

        SkillEntry entry;
        lock (_sync)
        {
            if (!_catalog.TryGetValue(name.Trim(), out entry!))
            {
                throw new KeyNotFoundException($"Skill '{name}' was not found.");
            }
        }

        string targetPath;
        string? normalizedReference = null;
        if (string.IsNullOrWhiteSpace(referencePath))
        {
            targetPath = ResolveSafePathWithinRoot(entry.RootDirectory, SkillFileName);
        }
        else
        {
            normalizedReference = NormalizeAndValidateRelativeReference(referencePath);
            targetPath = ResolveSafePathWithinRoot(entry.RootDirectory, normalizedReference);
        }

        if (!File.Exists(targetPath))
        {
            throw new FileNotFoundException(
                normalizedReference is null
                    ? $"SKILL.md not found for skill '{entry.Metadata.Name}'."
                    : $"Reference '{normalizedReference}' not found for skill '{entry.Metadata.Name}'.",
                targetPath);
        }

        var (content, truncated, totalBytes) = ReadTextWithLimit(targetPath, MaxReadBytes);
        string? body = null;
        if (normalizedReference is null)
        {
            (_, body) = SkillFrontmatterParser.Parse(content, entry.Metadata.Name);
        }

        return new SkillLoadResult(
            Name: entry.Metadata.Name,
            Source: entry.Source,
            ReferencePath: normalizedReference,
            Content: content,
            Truncated: truncated,
            TotalBytes: totalBytes,
            Metadata: entry.Metadata,
            Body: body,
            Editable: entry.Editable,
            Enabled: entry.Enabled,
            QuickTrigger: entry.QuickTrigger,
            McpExposed: entry.McpExposed);
    }

    public SkillEntry SetEnabled(string name, bool enabled) =>
        UpdateSkillConfig(name, enabled: enabled);

    public SkillEntry UpdateSkillConfig(
        string name,
        bool? enabled = null,
        bool? quickTrigger = null,
        bool? mcpExposed = null)
    {
        ValidateSkillName(name);
        var key = name.Trim();

        lock (_sync)
        {
            if (!_catalog.TryGetValue(key, out var existing))
            {
                throw new KeyNotFoundException($"Skill '{key}' was not found.");
            }

            var currentState = _skillStates.TryGetValue(existing.Metadata.Name, out var st)
                ? st
                : new SkillRuntimeState(existing.Enabled, existing.QuickTrigger, existing.McpExposed);

            var nextState = new SkillRuntimeState(
                Enabled: enabled ?? currentState.Enabled,
                QuickTrigger: quickTrigger ?? currentState.QuickTrigger,
                McpExposed: mcpExposed ?? currentState.McpExposed);

            _skillStates[existing.Metadata.Name] = nextState;
            SaveSkillStatesLocked();

            var updated = existing with
            {
                Enabled = nextState.Enabled,
                QuickTrigger = nextState.QuickTrigger,
                McpExposed = nextState.McpExposed
            };
            _catalog[existing.Metadata.Name] = updated;
            return updated;
        }
    }

    public SkillEntry CreateLocalSkill(SkillSaveRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        ValidateSkillName(request.Name);
        var cleanName = request.Name.Trim();

        if (string.IsNullOrWhiteSpace(_workspaceSkillsDir))
        {
            throw new InvalidOperationException("Workspace skills directory is not configured.");
        }

        var markdown = BuildMarkdownForSave(cleanName, request);
        var bytes = Utf8NoBom.GetBytes(markdown);
        if (bytes.Length > MaxImportBytes)
        {
            throw new ArgumentException($"Skill content exceeds maximum allowed size ({MaxImportBytes} bytes).", nameof(request));
        }

        lock (_sync)
        {
            if (_catalog.TryGetValue(cleanName, out var existing))
            {
                if (!existing.Editable)
                {
                    throw new UnauthorizedAccessException($"Skill '{cleanName}' is a read-only {existing.Source} skill and cannot be overwritten.");
                }
                throw new InvalidOperationException($"Local skill '{cleanName}' already exists.");
            }

            var targetDir = ResolveSafePathWithinRoot(_workspaceSkillsDir, cleanName);
            Directory.CreateDirectory(targetDir);
            var targetFile = ResolveSafePathWithinRoot(targetDir, SkillFileName);
            DocumentIdGuard.WriteBytesAtomically(targetFile, bytes);

            _skillStates[cleanName] = new SkillRuntimeState(
                Enabled: request.Enabled ?? true,
                QuickTrigger: request.QuickTrigger ?? false,
                McpExposed: request.McpExposed ?? true);
            SaveSkillStatesLocked();
            Reload();

            return _catalog[cleanName];
        }
    }

    public SkillEntry UpdateLocalSkill(string name, SkillSaveRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        ValidateSkillName(name);
        var cleanName = name.Trim();

        if (string.IsNullOrWhiteSpace(_workspaceSkillsDir))
        {
            throw new InvalidOperationException("Workspace skills directory is not configured.");
        }

        var markdown = BuildMarkdownForSave(cleanName, request);
        var bytes = Utf8NoBom.GetBytes(markdown);
        if (bytes.Length > MaxImportBytes)
        {
            throw new ArgumentException($"Skill content exceeds maximum allowed size ({MaxImportBytes} bytes).", nameof(request));
        }

        lock (_sync)
        {
            if (!_catalog.TryGetValue(cleanName, out var existing))
            {
                throw new KeyNotFoundException($"Skill '{cleanName}' was not found.");
            }

            if (!existing.Editable)
            {
                throw new UnauthorizedAccessException($"Skill '{cleanName}' is a read-only {existing.Source} skill and cannot be edited.");
            }

            var targetDir = ResolveSafePathWithinRoot(_workspaceSkillsDir, cleanName);
            Directory.CreateDirectory(targetDir);
            var targetFile = ResolveSafePathWithinRoot(targetDir, SkillFileName);
            DocumentIdGuard.WriteBytesAtomically(targetFile, bytes);

            var currentState = _skillStates.TryGetValue(cleanName, out var st)
                ? st
                : new SkillRuntimeState(existing.Enabled, existing.QuickTrigger, existing.McpExposed);
            _skillStates[cleanName] = new SkillRuntimeState(
                Enabled: request.Enabled ?? currentState.Enabled,
                QuickTrigger: request.QuickTrigger ?? currentState.QuickTrigger,
                McpExposed: request.McpExposed ?? currentState.McpExposed);
            SaveSkillStatesLocked();
            Reload();

            return _catalog[cleanName];
        }
    }

    public void DeleteLocalSkill(string name)
    {
        ValidateSkillName(name);
        var cleanName = name.Trim();

        if (string.IsNullOrWhiteSpace(_workspaceSkillsDir))
        {
            throw new InvalidOperationException("Workspace skills directory is not configured.");
        }

        lock (_sync)
        {
            if (!_catalog.TryGetValue(cleanName, out var existing))
            {
                throw new KeyNotFoundException($"Skill '{cleanName}' was not found.");
            }

            if (!existing.Editable)
            {
                throw new UnauthorizedAccessException($"Skill '{cleanName}' is a read-only {existing.Source} skill and cannot be deleted.");
            }

            var targetDir = ResolveSafePathWithinRoot(_workspaceSkillsDir, cleanName);
            if (Directory.Exists(targetDir))
            {
                Directory.Delete(targetDir, recursive: true);
            }

            _skillStates.Remove(cleanName);
            SaveSkillStatesLocked();
            Reload();
        }
    }

    public SkillEntry ImportSkill(string name, string markdownContent)
    {
        ValidateSkillName(name);
        if (string.IsNullOrWhiteSpace(markdownContent))
        {
            throw new ArgumentException("Skill markdown content cannot be empty.", nameof(markdownContent));
        }

        var bytes = Utf8NoBom.GetBytes(markdownContent);
        if (bytes.Length > MaxImportBytes)
        {
            throw new ArgumentException($"Skill content exceeds maximum allowed size ({MaxImportBytes} bytes).", nameof(markdownContent));
        }

        if (string.IsNullOrWhiteSpace(_workspaceSkillsDir))
        {
            throw new InvalidOperationException("Workspace skills directory is not configured.");
        }

        var cleanName = name.Trim();
        _ = SkillFrontmatterParser.Parse(markdownContent, cleanName);

        var targetDir = ResolveSafePathWithinRoot(_workspaceSkillsDir, cleanName);
        Directory.CreateDirectory(targetDir);
        var targetFile = ResolveSafePathWithinRoot(targetDir, SkillFileName);
        DocumentIdGuard.WriteBytesAtomically(targetFile, bytes);

        lock (_sync)
        {
            _skillStates.TryAdd(cleanName, new SkillRuntimeState(Enabled: true, QuickTrigger: false, McpExposed: true));
            SaveSkillStatesLocked();
            Reload();

            if (_catalog.TryGetValue(cleanName, out var entry))
            {
                return entry;
            }

            var (meta, _) = SkillFrontmatterParser.Parse(markdownContent, cleanName);
            return new SkillEntry(meta, "workspace", targetDir, Enabled: true, References: [], SizeBytes: bytes.LongLength, QuickTrigger: false, McpExposed: true, Editable: true);
        }
    }

    private static string BuildMarkdownForSave(string cleanName, SkillSaveRequest request)
    {
        if (!string.IsNullOrWhiteSpace(request.MarkdownContent))
        {
            var (parsedMeta, parsedBody) = SkillFrontmatterParser.Parse(request.MarkdownContent, cleanName);
            var normalizedMeta = parsedMeta with { Name = cleanName };
            return SkillFrontmatterParser.ComposeMarkdown(normalizedMeta, parsedBody);
        }

        var body = request.Body?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(body))
        {
            throw new ArgumentException("Skill instructions body cannot be empty.", nameof(request));
        }

        var apps = request.Apps?
            .Where(a => !string.IsNullOrWhiteSpace(a))
            .Select(NormalizeKindToken)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray() ?? [];
        var triggers = request.Triggers?
            .Where(t => !string.IsNullOrWhiteSpace(t))
            .Select(t => t.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray() ?? [];
        var tools = request.RecommendedTools?
            .Where(t => !string.IsNullOrWhiteSpace(t))
            .Select(t => t.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray() ?? [];
        var maxRounds = Math.Clamp(
            request.MaxRounds ?? SkillFrontmatterParser.DefaultMaxRounds,
            SkillFrontmatterParser.MinMaxRounds,
            SkillFrontmatterParser.MaxAllowedRounds);

        var metadata = new SkillMetadata(
            Name: cleanName,
            Description: request.Description?.Trim() ?? string.Empty,
            Apps: apps,
            Triggers: triggers,
            MaxRounds: maxRounds,
            RecommendedTools: tools);

        return SkillFrontmatterParser.ComposeMarkdown(metadata, body);
    }

    public static void ValidateSkillName(string name)
    {
        if (string.IsNullOrWhiteSpace(name) ||
            name.Contains("..", StringComparison.Ordinal) ||
            name.Contains('/') ||
            name.Contains('\\') ||
            !ValidSkillNameRegex().IsMatch(name.Trim()))
        {
            throw new ArgumentException($"Invalid skill name '{name}'. Use 1-64 ASCII letters, digits, '-' or '_'.", nameof(name));
        }

        if (WindowsReservedNames.Contains(name.Trim()))
        {
            throw new ArgumentException($"Reserved skill name '{name}' is not allowed.", nameof(name));
        }
    }

    private void ScanSourceDirectory(string sourceRoot, string sourceLabel, Dictionary<string, SkillEntry> target)
    {
        if (string.IsNullOrWhiteSpace(sourceRoot) || !Directory.Exists(sourceRoot))
        {
            return;
        }

        var fullSourceRoot = Path.GetFullPath(sourceRoot);
        IEnumerable<string> subDirs;
        try
        {
            subDirs = Directory.EnumerateDirectories(fullSourceRoot);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return;
        }

        foreach (var rawSubDir in subDirs.OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
        {
            var dirName = Path.GetFileName(rawSubDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            if (string.IsNullOrWhiteSpace(dirName) || !IsValidSkillNameSilently(dirName))
            {
                continue;
            }

            string skillDir;
            string skillFile;
            try
            {
                skillDir = ResolveSafePathWithinRoot(fullSourceRoot, dirName);
                skillFile = ResolveSafePathWithinRoot(skillDir, SkillFileName);
            }
            catch (ArgumentException)
            {
                continue;
            }

            if (!File.Exists(skillFile))
            {
                continue;
            }

            string rawText;
            long sizeBytes;
            try
            {
                var info = new FileInfo(skillFile);
                sizeBytes = info.Length;
                (rawText, _, _) = ReadTextWithLimit(skillFile, MaxReadBytes);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            var (metadata, _) = SkillFrontmatterParser.Parse(rawText, dirName);
            var effectiveName = IsValidSkillNameSilently(metadata.Name) ? metadata.Name.Trim() : dirName;
            if (!string.Equals(metadata.Name, effectiveName, StringComparison.Ordinal))
            {
                metadata = metadata with { Name = effectiveName };
            }
            if (metadata.Apps.Count == 0)
            {
                var inferredApps = InferDefaultAppsFromName(effectiveName);
                if (inferredApps.Length > 0)
                {
                    metadata = metadata with { Apps = inferredApps };
                }
            }

            var runtimeState = _skillStates.TryGetValue(effectiveName, out var stateValue)
                ? stateValue
                : new SkillRuntimeState(Enabled: true, QuickTrigger: false, McpExposed: true);
            var references = DiscoverReferences(skillDir);

            target[effectiveName] = new SkillEntry(
                Metadata: metadata,
                Source: sourceLabel,
                RootDirectory: skillDir,
                Enabled: runtimeState.Enabled,
                References: references,
                SizeBytes: sizeBytes,
                QuickTrigger: runtimeState.QuickTrigger,
                McpExposed: runtimeState.McpExposed,
                Editable: string.Equals(sourceLabel, "workspace", StringComparison.OrdinalIgnoreCase));
        }
    }

    private static IReadOnlyList<string> DiscoverReferences(string skillDir)
    {
        var refsDir = Path.Combine(skillDir, "references");
        if (!Directory.Exists(refsDir))
        {
            return [];
        }

        try
        {
            // Ensure references directory itself doesn't escape skillDir via symlink/junction
            _ = ResolveSafePathWithinRoot(skillDir, "references");
        }
        catch (ArgumentException)
        {
            return [];
        }

        var list = new List<string>();
        try
        {
            foreach (var file in Directory.EnumerateFiles(refsDir, "*", SearchOption.AllDirectories))
            {
                var relative = Path.GetRelativePath(skillDir, file).Replace('\\', '/');
                try
                {
                    _ = ResolveSafePathWithinRoot(skillDir, relative);
                    list.Add(relative);
                }
                catch (ArgumentException)
                {
                    // Skip reparse points escaping skill root
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }

        list.Sort(StringComparer.OrdinalIgnoreCase);
        return list;
    }

    private Dictionary<string, SkillRuntimeState> LoadSkillStatesLocked()
    {
        var state = new Dictionary<string, SkillRuntimeState>(StringComparer.OrdinalIgnoreCase);
        if (!File.Exists(_stateFilePath))
        {
            return state;
        }

        try
        {
            var json = File.ReadAllText(_stateFilePath, Utf8NoBom);
            if (JsonNode.Parse(json) is JsonObject rootObj)
            {
                foreach (var kv in rootObj)
                {
                    if (string.IsNullOrWhiteSpace(kv.Key) || kv.Value is null) continue;
                    var key = kv.Key.Trim();
                    if (kv.Value is JsonValue val && val.TryGetValue<bool>(out var legacyEnabled))
                    {
                        state[key] = new SkillRuntimeState(Enabled: legacyEnabled, QuickTrigger: false, McpExposed: true);
                    }
                    else if (kv.Value is JsonObject stateObj)
                    {
                        var enabled = stateObj["enabled"]?.GetValue<bool>() ?? true;
                        var quickTrigger = stateObj["quickTrigger"]?.GetValue<bool>() ?? false;
                        var mcpExposed = stateObj["mcpExposed"]?.GetValue<bool>() ?? true;
                        state[key] = new SkillRuntimeState(enabled, quickTrigger, mcpExposed);
                    }
                }
            }
        }
        catch (JsonException)
        {
            // Recover cleanly to empty state if persisted JSON is corrupted
        }

        return state;
    }

    private void SaveSkillStatesLocked()
    {
        var ordered = _skillStates
            .OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(ordered, JsonOptions);
        DocumentIdGuard.WriteBytesAtomically(_stateFilePath, bytes);
    }

    private static string NormalizeAndValidateRelativeReference(string referencePath)
    {
        if (string.IsNullOrWhiteSpace(referencePath) || referencePath.Contains('\0'))
        {
            throw new ArgumentException("Reference path cannot be empty.", nameof(referencePath));
        }

        var trimmed = referencePath.Trim();
        if (Path.IsPathRooted(trimmed) ||
            trimmed.StartsWith('/') ||
            trimmed.StartsWith('\\') ||
            trimmed.Contains(':'))
        {
            throw new ArgumentException($"Reference path '{referencePath}' must be relative.", nameof(referencePath));
        }

        var segments = trimmed.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0)
        {
            throw new ArgumentException($"Reference path '{referencePath}' is invalid.", nameof(referencePath));
        }

        foreach (var seg in segments)
        {
            if (seg == "..")
            {
                throw new ArgumentException($"Reference path '{referencePath}' cannot contain '..'.", nameof(referencePath));
            }
        }

        return string.Join('/', segments);
    }

    private static string ResolveSafePathWithinRoot(string rootDir, string relativePath)
    {
        var fullRoot = Path.GetFullPath(rootDir);
        var fullTarget = Path.GetFullPath(Path.Combine(fullRoot, relativePath));
        EnsureStartsWithRoot(fullTarget, fullRoot, relativePath);

        // Guard against symlinks/junctions escaping the root directory
        var current = fullTarget;
        while (!string.IsNullOrEmpty(current) && !PathsEqual(current, fullRoot))
        {
            if (File.Exists(current) || Directory.Exists(current))
            {
                var info = File.Exists(current) ? (FileSystemInfo)new FileInfo(current) : new DirectoryInfo(current);
                if (info.Attributes.HasFlag(FileAttributes.ReparsePoint))
                {
                    var resolved = info.ResolveLinkTarget(returnFinalTarget: true);
                    if (resolved is null)
                    {
                        throw new ArgumentException($"Path '{relativePath}' contains an unresolved link.");
                    }
                    var resolvedFull = Path.GetFullPath(resolved.FullName);
                    EnsureStartsWithRoot(resolvedFull, fullRoot, relativePath);
                }
            }

            var parent = Path.GetDirectoryName(current);
            if (string.IsNullOrEmpty(parent) || PathsEqual(parent, current))
            {
                break;
            }
            current = parent;
        }

        return fullTarget;
    }

    private static void EnsureStartsWithRoot(string candidatePath, string fullRoot, string originalInput)
    {
        var rootWithSep = fullRoot.EndsWith(Path.DirectorySeparatorChar)
            ? fullRoot
            : fullRoot + Path.DirectorySeparatorChar;

        if (!candidatePath.StartsWith(rootWithSep, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException($"Path '{originalInput}' escapes root directory.");
        }
    }

    private static bool PathsEqual(string a, string b) =>
        string.Equals(
            a.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
            b.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
            StringComparison.OrdinalIgnoreCase);

    private static (string Content, bool Truncated, long TotalBytes) ReadTextWithLimit(string filePath, int maxBytes)
    {
        using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        var totalBytes = fs.Length;
        var bytesToRead = (int)Math.Min(totalBytes, maxBytes);
        var buffer = new byte[bytesToRead];
        var totalRead = 0;
        while (totalRead < bytesToRead)
        {
            var read = fs.Read(buffer, totalRead, bytesToRead - totalRead);
            if (read == 0) break;
            totalRead += read;
        }

        var truncated = totalBytes > maxBytes;
        var sliceLength = truncated ? TrimIncompleteUtf8Suffix(buffer, totalRead) : totalRead;
        var content = Utf8NoBom.GetString(buffer, 0, sliceLength);
        return (content, truncated, totalBytes);
    }

    private static int TrimIncompleteUtf8Suffix(byte[] buffer, int length)
    {
        if (length == 0) return 0;
        var i = length - 1;
        var continuationCount = 0;
        while (i >= 0 && (buffer[i] & 0b1100_0000) == 0b1000_0000 && continuationCount < 3)
        {
            i--;
            continuationCount++;
        }

        if (i < 0) return length;
        var lead = buffer[i];
        var expectedBytes = lead switch
        {
            < 0b1000_0000 => 1,
            >= 0b1111_0000 => 4,
            >= 0b1110_0000 => 3,
            >= 0b1100_0000 => 2,
            _ => 1
        };

        var available = length - i;
        return available < expectedBytes ? i : length;
    }

    private static bool IsValidSkillNameSilently(string name) =>
        !string.IsNullOrWhiteSpace(name) &&
        !name.Contains("..", StringComparison.Ordinal) &&
        !name.Contains('/') &&
        !name.Contains('\\') &&
        ValidSkillNameRegex().IsMatch(name.Trim()) &&
        !WindowsReservedNames.Contains(name.Trim());

    private static HashSet<string>? NormalizeActiveKinds(IEnumerable<string>? activeKinds)
    {
        if (activeKinds is null) return null;
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in activeKinds)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            var k = NormalizeKindToken(raw);
            if (k == "all") return null;
            set.Add(k);
        }
        return set.Count == 0 ? null : set;
    }

    private static string NormalizeKindToken(string raw) =>
        raw.Trim().ToLowerInvariant() switch
        {
            "xlsx" or "sheets" => "excel",
            "docx" => "word",
            "pptx" or "slides" => "ppt",
            var other => other
        };

    private static string[] InferDefaultAppsFromName(string skillName) =>
        skillName.Trim().ToLowerInvariant() switch
        {
            "xlsx" => ["excel"],
            "docx" or "doc-coauthoring" => ["word"],
            "pptx" => ["ppt"],
            "pdf" => ["pdf"],
            _ => []
        };

    private static bool MatchesKinds(IReadOnlyList<string> skillApps, HashSet<string>? activeKinds)
    {
        if (activeKinds is null || skillApps.Count == 0)
        {
            return true;
        }

        foreach (var app in skillApps)
        {
            var normalized = NormalizeKindToken(app);
            if (normalized == "all" || activeKinds.Contains(normalized))
            {
                return true;
            }
        }
        return false;
    }
}

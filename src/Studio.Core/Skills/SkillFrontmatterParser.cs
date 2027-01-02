using System.Text;

namespace Studio.Core.Skills;

public static class SkillFrontmatterParser
{
    public const int DefaultMaxRounds = 8;
    public const int MinMaxRounds = 1;
    public const int MaxAllowedRounds = 20;

    public static (SkillMetadata Metadata, string Body) Parse(string markdown, string fallbackName)
    {
        var normalized = (markdown ?? string.Empty).TrimStart('\uFEFF').Replace("\r\n", "\n").Replace('\r', '\n');
        if (!normalized.StartsWith("---\n", StringComparison.Ordinal))
        {
            return (CreateDefaultMetadata(fallbackName), normalized);
        }

        var lines = normalized.Split('\n');
        var endIndex = -1;
        for (var i = 1; i < lines.Length; i++)
        {
            var trimmed = lines[i].Trim();
            if (trimmed is "---" or "...")
            {
                endIndex = i;
                break;
            }
        }

        if (endIndex < 0)
        {
            return (CreateDefaultMetadata(fallbackName), normalized);
        }

        var name = fallbackName;
        var description = string.Empty;
        var apps = new List<string>();
        var triggers = new List<string>();
        var maxRounds = DefaultMaxRounds;
        var recommendedTools = new List<string>();

        string? currentListKey = null;

        for (var i = 1; i < endIndex; i++)
        {
            var rawLine = lines[i];
            var strippedLine = StripInlineComment(rawLine);
            if (string.IsNullOrWhiteSpace(strippedLine))
            {
                continue;
            }

            var trimmed = strippedLine.Trim();
            if (currentListKey is not null && trimmed.StartsWith("-", StringComparison.Ordinal) &&
                (trimmed.Length == 1 || char.IsWhiteSpace(trimmed[1])))
            {
                var itemText = trimmed.Length > 1 ? Unquote(trimmed[1..].Trim()) : string.Empty;
                if (!string.IsNullOrWhiteSpace(itemText))
                {
                    AddListItem(currentListKey, itemText, apps, triggers, recommendedTools);
                }
                continue;
            }

            var colonIndex = strippedLine.IndexOf(':');
            if (colonIndex <= 0)
            {
                currentListKey = null;
                continue;
            }

            var key = strippedLine[..colonIndex].Trim().ToLowerInvariant();
            var valuePart = strippedLine[(colonIndex + 1)..].Trim();
            currentListKey = null;

            switch (key)
            {
                case "name":
                    var parsedName = Unquote(valuePart);
                    if (!string.IsNullOrWhiteSpace(parsedName))
                    {
                        name = parsedName;
                    }
                    break;
                case "description":
                    description = Unquote(valuePart);
                    break;
                case "apps":
                    AssignListValue(valuePart, apps, out currentListKey, "apps");
                    break;
                case "triggers":
                    AssignListValue(valuePart, triggers, out currentListKey, "triggers");
                    break;
                case "recommended_tools":
                    AssignListValue(valuePart, recommendedTools, out currentListKey, "recommended_tools");
                    break;
                case "max_rounds":
                    var rawRounds = Unquote(valuePart);
                    if (int.TryParse(rawRounds, out var parsedRounds))
                    {
                        maxRounds = Math.Clamp(parsedRounds, MinMaxRounds, MaxAllowedRounds);
                    }
                    break;
            }
        }

        var body = endIndex + 1 < lines.Length
            ? string.Join('\n', lines[(endIndex + 1)..]).TrimStart('\n')
            : string.Empty;

        var metadata = new SkillMetadata(
            Name: name,
            Description: description,
            Apps: apps,
            Triggers: triggers,
            MaxRounds: maxRounds,
            RecommendedTools: recommendedTools);

        return (metadata, body);
    }

    public static string ComposeMarkdown(SkillMetadata metadata, string? body)
    {
        ArgumentNullException.ThrowIfNull(metadata);

        var sb = new StringBuilder();
        sb.AppendLine("---");
        sb.Append("name: ").AppendLine(QuoteYamlScalar(metadata.Name));
        if (!string.IsNullOrWhiteSpace(metadata.Description))
        {
            sb.Append("description: ").AppendLine(QuoteYamlScalar(metadata.Description.Trim()));
        }

        if (metadata.Apps is { Count: > 0 })
        {
            var cleanApps = metadata.Apps
                .Where(a => !string.IsNullOrWhiteSpace(a))
                .Select(a => QuoteYamlScalar(a.Trim()))
                .ToArray();
            if (cleanApps.Length > 0)
            {
                sb.Append("apps: [").Append(string.Join(", ", cleanApps)).AppendLine("]");
            }
        }

        if (metadata.Triggers is { Count: > 0 })
        {
            var cleanTriggers = metadata.Triggers
                .Where(t => !string.IsNullOrWhiteSpace(t))
                .Select(t => t.Trim())
                .ToArray();
            if (cleanTriggers.Length > 0)
            {
                sb.AppendLine("triggers:");
                foreach (var trigger in cleanTriggers)
                {
                    sb.Append("  - ").AppendLine(QuoteYamlScalar(trigger));
                }
            }
        }

        var clampedRounds = Math.Clamp(metadata.MaxRounds, MinMaxRounds, MaxAllowedRounds);
        sb.Append("max_rounds: ").AppendLine(clampedRounds.ToString(System.Globalization.CultureInfo.InvariantCulture));

        if (metadata.RecommendedTools is { Count: > 0 })
        {
            var cleanTools = metadata.RecommendedTools
                .Where(t => !string.IsNullOrWhiteSpace(t))
                .Select(t => t.Trim())
                .ToArray();
            if (cleanTools.Length > 0)
            {
                sb.AppendLine("recommended_tools:");
                foreach (var tool in cleanTools)
                {
                    sb.Append("  - ").AppendLine(QuoteYamlScalar(tool));
                }
            }
        }

        sb.AppendLine("---");
        var normalizedBody = (body ?? string.Empty).Replace("\r\n", "\n").Replace('\r', '\n').TrimStart('\n');
        if (!string.IsNullOrEmpty(normalizedBody))
        {
            sb.AppendLine();
            sb.Append(normalizedBody);
            if (!normalizedBody.EndsWith('\n'))
            {
                sb.AppendLine();
            }
        }

        return sb.ToString();
    }

    private static string QuoteYamlScalar(string value)
    {
        var escaped = value
            .Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("\"", "\\\"", StringComparison.Ordinal)
            .Replace("\r", "\\r", StringComparison.Ordinal)
            .Replace("\n", "\\n", StringComparison.Ordinal)
            .Replace("\t", "\\t", StringComparison.Ordinal);
        return $"\"{escaped}\"";
    }

    private static SkillMetadata CreateDefaultMetadata(string fallbackName) =>
        new(
            Name: fallbackName,
            Description: string.Empty,
            Apps: [],
            Triggers: [],
            MaxRounds: DefaultMaxRounds,
            RecommendedTools: []);

    private static void AssignListValue(
        string valuePart,
        List<string> target,
        out string? pendingListKey,
        string keyName)
    {
        target.Clear();
        if (string.IsNullOrWhiteSpace(valuePart))
        {
            pendingListKey = keyName;
            return;
        }

        pendingListKey = null;
        if (valuePart.StartsWith('[') && valuePart.EndsWith(']'))
        {
            foreach (var item in ParseInlineArray(valuePart[1..^1]))
            {
                if (!string.IsNullOrWhiteSpace(item))
                {
                    target.Add(item);
                }
            }
            return;
        }

        var scalar = Unquote(valuePart);
        if (!string.IsNullOrWhiteSpace(scalar))
        {
            target.Add(scalar);
        }
    }

    private static void AddListItem(
        string key,
        string item,
        List<string> apps,
        List<string> triggers,
        List<string> recommendedTools)
    {
        switch (key)
        {
            case "apps":
                apps.Add(item);
                break;
            case "triggers":
                triggers.Add(item);
                break;
            case "recommended_tools":
                recommendedTools.Add(item);
                break;
        }
    }

    private static List<string> ParseInlineArray(string content)
    {
        var items = new List<string>();
        var current = new StringBuilder();
        char quote = '\0';
        var escaped = false;

        for (var i = 0; i < content.Length; i++)
        {
            var ch = content[i];
            if (escaped)
            {
                current.Append(ch);
                escaped = false;
                continue;
            }

            if (quote == '"' && ch == '\\')
            {
                current.Append(ch);
                escaped = true;
                continue;
            }

            if (quote != '\0')
            {
                if (ch == quote)
                {
                    if (quote == '\'' && i + 1 < content.Length && content[i + 1] == '\'')
                    {
                        current.Append(ch);
                        current.Append(ch);
                        i++;
                        continue;
                    }
                    quote = '\0';
                }
                current.Append(ch);
                continue;
            }

            if (ch is '"' or '\'')
            {
                quote = ch;
                current.Append(ch);
                continue;
            }

            if (ch == ',')
            {
                var token = Unquote(current.ToString().Trim());
                if (!string.IsNullOrWhiteSpace(token))
                {
                    items.Add(token);
                }
                current.Clear();
                continue;
            }

            current.Append(ch);
        }

        var last = Unquote(current.ToString().Trim());
        if (!string.IsNullOrWhiteSpace(last))
        {
            items.Add(last);
        }

        return items;
    }

    private static string StripInlineComment(string line)
    {
        char quote = '\0';
        var escaped = false;

        for (var i = 0; i < line.Length; i++)
        {
            var ch = line[i];
            if (escaped)
            {
                escaped = false;
                continue;
            }

            if (quote == '"' && ch == '\\')
            {
                escaped = true;
                continue;
            }

            if (quote != '\0')
            {
                if (ch == quote)
                {
                    if (quote == '\'' && i + 1 < line.Length && line[i + 1] == '\'')
                    {
                        i++;
                        continue;
                    }
                    quote = '\0';
                }
                continue;
            }

            if (ch is '"' or '\'')
            {
                quote = ch;
                continue;
            }

            if (ch == '#' && (i == 0 || char.IsWhiteSpace(line[i - 1])))
            {
                return line[..i].TrimEnd();
            }
        }

        return line;
    }

    private static string Unquote(string value)
    {
        if (value.Length < 2)
        {
            return value;
        }

        if (value[0] == '"' && value[^1] == '"')
        {
            var inner = value[1..^1];
            var sb = new StringBuilder(inner.Length);
            for (var i = 0; i < inner.Length; i++)
            {
                if (inner[i] == '\\' && i + 1 < inner.Length)
                {
                    var next = inner[++i];
                    sb.Append(next switch
                    {
                        'n' => '\n',
                        'r' => '\r',
                        't' => '\t',
                        '"' => '"',
                        '\\' => '\\',
                        _ => next
                    });
                }
                else
                {
                    sb.Append(inner[i]);
                }
            }
            return sb.ToString().Trim();
        }

        if (value[0] == '\'' && value[^1] == '\'')
        {
            return value[1..^1].Replace("''", "'", StringComparison.Ordinal).Trim();
        }

        return value;
    }
}

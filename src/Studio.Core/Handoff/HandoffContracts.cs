using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Studio.Core.Handoff;

public sealed record HandoffMetric(
    string Label,
    string Value,
    string? Caption = null);

public sealed record HandoffTable(
    string Title,
    IReadOnlyList<string> Headers,
    IReadOnlyList<IReadOnlyList<string>> Rows,
    string? SourceSheet = null);

public sealed record HandoffSection(
    string Heading,
    int Level = 2,
    string? Summary = null,
    IReadOnlyList<string>? Bullets = null,
    IReadOnlyList<HandoffMetric>? Metrics = null,
    IReadOnlyList<HandoffTable>? Tables = null,
    string? SpeakerNotes = null,
    string? SourceAnchor = null);

public sealed record HandoffSlide(
    string Title,
    string LayoutHint = "bullets",
    IReadOnlyList<string>? Bullets = null,
    IReadOnlyList<HandoffMetric>? Metrics = null,
    HandoffTable? Table = null,
    string? SpeakerNotes = null);

public sealed record HandoffArtifact(
    string SchemaVersion,
    string ArtifactKind,
    string SourceProduct,
    IReadOnlyList<string> TargetProducts,
    string SourceDocumentId,
    DateTimeOffset CreatedAtUtc,
    string Title,
    string? Subtitle = null,
    string? Summary = null,
    IReadOnlyList<HandoffSection>? Sections = null,
    IReadOnlyList<HandoffSlide>? Slides = null,
    IReadOnlyList<HandoffTable>? Tables = null,
    IReadOnlyList<HandoffMetric>? Metrics = null,
    string? Markdown = null,
    IReadOnlyDictionary<string, string>? Metadata = null);

public sealed record HandoffValidationResult(
    bool IsValid,
    IReadOnlyList<string> Errors);

public static class HandoffSerializer
{
    public const string CurrentSchemaVersion = "1.0";

    public static readonly HashSet<string> SupportedProducts = new(StringComparer.OrdinalIgnoreCase)
    {
        "excel", "word", "pdf", "ppt"
    };

    public static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public static HandoffValidationResult Validate(HandoffArtifact? artifact)
    {
        var errors = new List<string>();
        if (artifact is null)
        {
            errors.Add("Handoff artifact payload cannot be null.");
            return new HandoffValidationResult(false, errors);
        }

        if (string.IsNullOrWhiteSpace(artifact.SchemaVersion))
        {
            errors.Add("schemaVersion is required (expected '1.0').");
        }
        else if (!artifact.SchemaVersion.Trim().StartsWith("1.", StringComparison.Ordinal))
        {
            errors.Add($"Unsupported schemaVersion '{artifact.SchemaVersion}'. Expected '1.x'.");
        }

        if (string.IsNullOrWhiteSpace(artifact.SourceProduct) || !SupportedProducts.Contains(artifact.SourceProduct.Trim()))
        {
            errors.Add($"sourceProduct must be one of: {string.Join(", ", SupportedProducts)}.");
        }

        if (string.IsNullOrWhiteSpace(artifact.Title))
        {
            errors.Add("title is required.");
        }

        var hasContent = (artifact.Sections is { Count: > 0 }) ||
                         (artifact.Slides is { Count: > 0 }) ||
                         (artifact.Tables is { Count: > 0 }) ||
                         (artifact.Metrics is { Count: > 0 }) ||
                         !string.IsNullOrWhiteSpace(artifact.Summary) ||
                         !string.IsNullOrWhiteSpace(artifact.Markdown);
        if (!hasContent)
        {
            errors.Add("Handoff artifact must contain at least one section, slide, table, metric, summary, or markdown body.");
        }

        return new HandoffValidationResult(errors.Count == 0, errors);
    }

    public static string Serialize(HandoffArtifact artifact) =>
        JsonSerializer.Serialize(artifact, JsonOptions);

    /// <summary>
    /// Attempts to detect and parse a HandoffArtifact JSON string.
    /// Returns false without error if input is plain Markdown/text (does not start with '{').
    /// </summary>
    public static bool TryParseHandoffJson(string? raw, out HandoffArtifact? artifact, out string? error)
    {
        artifact = null;
        error = null;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        var trimmed = raw.Trim();
        if (!trimmed.StartsWith('{') || !trimmed.EndsWith('}'))
        {
            return false;
        }

        try
        {
            using var doc = JsonDocument.Parse(trimmed);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            // Must look like a HandoffArtifact envelope
            var root = doc.RootElement;
            if (!root.TryGetProperty("schemaVersion", out _) &&
                !root.TryGetProperty("sourceProduct", out _))
            {
                return false;
            }

            var parsed = JsonSerializer.Deserialize<HandoffArtifact>(trimmed, JsonOptions);
            var validation = Validate(parsed);
            if (!validation.IsValid)
            {
                error = string.Join("; ", validation.Errors);
                return false;
            }

            artifact = parsed;
            return true;
        }
        catch (JsonException ex)
        {
            error = $"Invalid Handoff JSON: {ex.Message}";
            return false;
        }
    }

    /// <summary>
    /// Converts a HandoffArtifact into deterministic Markdown directly consumable by PptAgent Outline-to-Deck and WordAgent.
    /// </summary>
    public static string ToMarkdown(HandoffArtifact artifact)
    {
        ArgumentNullException.ThrowIfNull(artifact);

        var sb = new StringBuilder();
        sb.Append("# ").AppendLine(artifact.Title.Trim());
        if (!string.IsNullOrWhiteSpace(artifact.Subtitle))
        {
            sb.AppendLine(artifact.Subtitle.Trim());
        }
        else if (!string.IsNullOrWhiteSpace(artifact.Summary))
        {
            sb.AppendLine(artifact.Summary.Trim());
        }
        sb.AppendLine();

        if (artifact.Metrics is { Count: > 0 })
        {
            sb.AppendLine("## Key Metrics");
            foreach (var m in artifact.Metrics)
            {
                sb.Append("- ").Append(m.Label).Append(": ").Append(m.Value);
                if (!string.IsNullOrWhiteSpace(m.Caption))
                {
                    sb.Append(" (").Append(m.Caption).Append(')');
                }
                sb.AppendLine();
            }
            sb.AppendLine();
        }

        if (artifact.Sections is { Count: > 0 })
        {
            foreach (var sec in artifact.Sections)
            {
                var level = Math.Clamp(sec.Level <= 0 ? 2 : sec.Level, 2, 4);
                sb.Append(new string('#', level)).Append(' ').AppendLine(sec.Heading.Trim());

                if (!string.IsNullOrWhiteSpace(sec.Summary))
                {
                    sb.AppendLine(sec.Summary.Trim());
                }

                if (sec.Metrics is { Count: > 0 })
                {
                    foreach (var m in sec.Metrics)
                    {
                        sb.Append("- ").Append(m.Label).Append(": ").Append(m.Value);
                        if (!string.IsNullOrWhiteSpace(m.Caption))
                        {
                            sb.Append(" (").Append(m.Caption).Append(')');
                        }
                        sb.AppendLine();
                    }
                }

                if (sec.Bullets is { Count: > 0 })
                {
                    foreach (var bullet in sec.Bullets)
                    {
                        if (string.IsNullOrWhiteSpace(bullet)) continue;
                        sb.Append("- ").AppendLine(bullet.Trim());
                    }
                }

                if (sec.Tables is { Count: > 0 })
                {
                    foreach (var tbl in sec.Tables)
                    {
                        AppendMarkdownTable(sb, tbl);
                    }
                }

                if (!string.IsNullOrWhiteSpace(sec.SpeakerNotes))
                {
                    sb.Append("> Notes: ").AppendLine(sec.SpeakerNotes.Trim());
                }

                sb.AppendLine();
            }
        }
        else if (artifact.Slides is { Count: > 0 })
        {
            foreach (var slide in artifact.Slides)
            {
                sb.Append("## ").AppendLine(slide.Title.Trim());
                if (slide.Metrics is { Count: > 0 })
                {
                    foreach (var m in slide.Metrics)
                    {
                        sb.Append("- ").Append(m.Label).Append(": ").Append(m.Value);
                        if (!string.IsNullOrWhiteSpace(m.Caption))
                        {
                            sb.Append(" (").Append(m.Caption).Append(')');
                        }
                        sb.AppendLine();
                    }
                }
                if (slide.Bullets is { Count: > 0 })
                {
                    foreach (var bullet in slide.Bullets)
                    {
                        if (string.IsNullOrWhiteSpace(bullet)) continue;
                        sb.Append("- ").AppendLine(bullet.Trim());
                    }
                }
                if (slide.Table is not null)
                {
                    AppendMarkdownTable(sb, slide.Table);
                }
                if (!string.IsNullOrWhiteSpace(slide.SpeakerNotes))
                {
                    sb.Append("> Notes: ").AppendLine(slide.SpeakerNotes.Trim());
                }
                sb.AppendLine();
            }
        }
        else if (!string.IsNullOrWhiteSpace(artifact.Markdown))
        {
            sb.AppendLine(artifact.Markdown.Trim());
        }

        if (artifact.Tables is { Count: > 0 })
        {
            foreach (var tbl in artifact.Tables)
            {
                if (!string.IsNullOrWhiteSpace(tbl.Title))
                {
                    sb.Append("## ").AppendLine(tbl.Title.Trim());
                }
                AppendMarkdownTable(sb, tbl);
                sb.AppendLine();
            }
        }

        return sb.ToString().TrimEnd();
    }

    private static void AppendMarkdownTable(StringBuilder sb, HandoffTable tbl)
    {
        if (tbl.Headers.Count == 0) return;
        sb.AppendLine();
        sb.Append("| ").Append(string.Join(" | ", tbl.Headers.Select(EscapePipe))).AppendLine(" |");
        sb.Append("| ").Append(string.Join(" | ", tbl.Headers.Select(_ => "---"))).AppendLine(" |");
        foreach (var row in tbl.Rows.Take(20))
        {
            var padded = new List<string>(tbl.Headers.Count);
            for (var i = 0; i < tbl.Headers.Count; i++)
            {
                padded.Add(i < row.Count ? EscapePipe(row[i]) : string.Empty);
            }
            sb.Append("| ").Append(string.Join(" | ", padded)).AppendLine(" |");
        }
    }

    private static string EscapePipe(string? cell) =>
        string.IsNullOrWhiteSpace(cell)
            ? string.Empty
            : cell.Replace("|", "\\|", StringComparison.Ordinal).Replace("\r", " ", StringComparison.Ordinal).Replace("\n", " ", StringComparison.Ordinal).Trim();
}

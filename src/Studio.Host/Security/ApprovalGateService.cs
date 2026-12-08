using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Studio.Host.Security;

public sealed record ApprovalTicket(
    string ApprovalId,
    string WorkspaceId,
    string DocumentId,
    string ToolName,
    string Reason,
    string Summary,
    string ArgumentsJson,
    string ArgumentsSha256,
    string Status,
    string? DecisionNote,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset ExpiresAtUtc,
    DateTimeOffset? DecidedAtUtc);

/// <summary>
/// MCP SEP-2322 人机协同审批闸门：拦截高危操作并返回 input-required 凭据，
/// 绑定参数 SHA-256 哈希，采用原子 CAS 单次消费与 TTL 过期清理。
/// </summary>
public sealed class ApprovalGateService
{
    private static readonly TimeSpan DefaultTtl = TimeSpan.FromMinutes(15);

    private readonly ConcurrentDictionary<string, ApprovalTicket> _tickets = new(StringComparer.Ordinal);
    private readonly TimeSpan _ttl;

    public ApprovalGateService(TimeSpan? ticketTtl = null)
    {
        _ttl = ticketTtl ?? DefaultTtl;
    }

    public ApprovalTicket CreatePending(
        string workspaceId,
        string documentId,
        string toolName,
        string reason,
        string summary,
        string argumentsJson)
    {
        PruneExpired();

        var now = DateTimeOffset.UtcNow;
        var id = $"apr_{Guid.NewGuid():N}"[..14];
        var canonicalArgs = CanonicalizeArgumentsJson(argumentsJson);
        var ticket = new ApprovalTicket(
            ApprovalId: id,
            WorkspaceId: workspaceId,
            DocumentId: documentId,
            ToolName: toolName,
            Reason: reason,
            Summary: summary,
            ArgumentsJson: canonicalArgs,
            ArgumentsSha256: ComputeSha256(canonicalArgs),
            Status: "pending",
            DecisionNote: null,
            CreatedAtUtc: now,
            ExpiresAtUtc: now.Add(_ttl),
            DecidedAtUtc: null);

        _tickets[id] = ticket;
        return ticket;
    }

    public IReadOnlyList<ApprovalTicket> ListTickets(string? workspaceId = null, string? status = null)
    {
        PruneExpired();

        return _tickets.Values
            .Where(t => string.IsNullOrWhiteSpace(workspaceId) ||
                        t.WorkspaceId.Equals(workspaceId, StringComparison.OrdinalIgnoreCase))
            .Where(t => string.IsNullOrWhiteSpace(status) ||
                        t.Status.Equals(status, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(t => t.CreatedAtUtc)
            .ToList();
    }

    public ApprovalTicket? Get(string approvalId)
    {
        PruneExpired();
        return _tickets.TryGetValue(approvalId, out var ticket) ? ticket : null;
    }

    public bool TryConsumeApproved(
        string approvalId,
        string expectedToolName,
        out ApprovalTicket? ticket) =>
        TryConsumeApproved(approvalId, expectedToolName, expectedArgumentsJson: null, out ticket);

    public bool TryConsumeApproved(
        string approvalId,
        string expectedToolName,
        string? expectedArgumentsJson,
        out ApprovalTicket? ticket)
    {
        ticket = null;
        PruneExpired();

        if (string.IsNullOrWhiteSpace(approvalId)) return false;
        if (!_tickets.TryGetValue(approvalId, out var found)) return false;
        if (found.ExpiresAtUtc <= DateTimeOffset.UtcNow) return false;
        if (!found.Status.Equals("approved", StringComparison.OrdinalIgnoreCase)) return false;
        if (!found.ToolName.Equals(expectedToolName, StringComparison.Ordinal)) return false;

        if (expectedArgumentsJson is not null)
        {
            var actualHash = ComputeSha256(CanonicalizeArgumentsJson(expectedArgumentsJson));
            if (!found.ArgumentsSha256.Equals(actualHash, StringComparison.Ordinal))
            {
                return false;
            }
        }

        var consumed = found with { Status = "consumed", DecidedAtUtc = DateTimeOffset.UtcNow };
        if (!_tickets.TryUpdate(approvalId, consumed, found))
        {
            return false;
        }

        ticket = consumed;
        return true;
    }

    public ApprovalTicket Decide(string approvalId, bool approve, string? note = null)
    {
        PruneExpired();

        if (!_tickets.TryGetValue(approvalId, out var existing))
        {
            throw new KeyNotFoundException($"Approval ticket '{approvalId}' not found.");
        }

        if (existing.ExpiresAtUtc <= DateTimeOffset.UtcNow)
        {
            var expired = existing with { Status = "expired", DecidedAtUtc = DateTimeOffset.UtcNow };
            _tickets.TryUpdate(approvalId, expired, existing);
            throw new InvalidOperationException($"Approval ticket '{approvalId}' has expired.");
        }

        if (!existing.Status.Equals("pending", StringComparison.OrdinalIgnoreCase))
        {
            return existing;
        }

        var updated = existing with
        {
            Status = approve ? "approved" : "rejected",
            DecisionNote = note,
            DecidedAtUtc = DateTimeOffset.UtcNow
        };

        if (!_tickets.TryUpdate(approvalId, updated, existing))
        {
            return _tickets.TryGetValue(approvalId, out var latest) ? latest : updated;
        }

        return updated;
    }

    private void PruneExpired()
    {
        var now = DateTimeOffset.UtcNow;
        foreach (var kv in _tickets)
        {
            if (kv.Value.ExpiresAtUtc <= now &&
                kv.Value.Status.Equals("pending", StringComparison.OrdinalIgnoreCase))
            {
                var expired = kv.Value with { Status = "expired", DecidedAtUtc = now };
                _tickets.TryUpdate(kv.Key, expired, kv.Value);
            }
            else if (kv.Value.ExpiresAtUtc.AddHours(1) <= now)
            {
                _tickets.TryRemove(kv.Key, out _);
            }
        }
    }

    public static string ComputeSha256(string input)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(input ?? string.Empty));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    /// <summary>
    /// 剥离 approval_id 并按键名递归排序规范化 JSON，确保重试携带 arguments.approval_id 不破坏哈希校验。
    /// </summary>
    public static string CanonicalizeArgumentsJson(string? input)
    {
        if (string.IsNullOrWhiteSpace(input)) return string.Empty;
        try
        {
            var node = JsonNode.Parse(input);
            if (node is null) return string.Empty;

            using var ms = new MemoryStream();
            using (var writer = new Utf8JsonWriter(ms))
            {
                WriteCanonicalNode(writer, node, stripApprovalId: true);
            }
            return Encoding.UTF8.GetString(ms.ToArray());
        }
        catch (JsonException)
        {
            return input;
        }
    }

    private static void WriteCanonicalNode(Utf8JsonWriter writer, JsonNode? node, bool stripApprovalId)
    {
        switch (node)
        {
            case null:
                writer.WriteNullValue();
                break;
            case JsonObject obj:
                writer.WriteStartObject();
                foreach (var kv in obj.OrderBy(k => k.Key, StringComparer.Ordinal))
                {
                    if (stripApprovalId && kv.Key.Equals("approval_id", StringComparison.Ordinal))
                    {
                        continue;
                    }
                    writer.WritePropertyName(kv.Key);
                    WriteCanonicalNode(writer, kv.Value, stripApprovalId: false);
                }
                writer.WriteEndObject();
                break;
            case JsonArray arr:
                writer.WriteStartArray();
                foreach (var item in arr)
                {
                    WriteCanonicalNode(writer, item, stripApprovalId: false);
                }
                writer.WriteEndArray();
                break;
            default:
                node.WriteTo(writer);
                break;
        }
    }
}

using System.Text.RegularExpressions;

namespace Studio.Core.Agent;

public sealed class LlmResilienceOptions
{
    public int TimeoutSeconds { get; set; } = 90;
    public int ConnectTimeoutSeconds { get; set; } = 20;
    public int ProbeTimeoutSeconds { get; set; } = 12;
    public int MaxRetries { get; set; } = 3;
    public int BaseBackoffMs { get; set; } = 400;
    public int MaxBackoffMs { get; set; } = 8000;
    public int[] RetryableStatusCodes { get; set; } = [408, 429, 500, 502, 503, 504];

    public bool IsRetryableStatusCode(int statusCode) =>
        RetryableStatusCodes.Contains(statusCode);
}

public sealed record LlmResiliencePolicyDto(
    int TimeoutSeconds,
    int ConnectTimeoutSeconds,
    int MaxRetries,
    int BaseBackoffMs,
    int MaxBackoffMs,
    int[] RetryableStatusCodes);

public sealed record LlmModelStatusDto(
    bool Configured,
    bool HasEndpoint,
    bool HasModel,
    bool HasApiKey,
    string? Model,
    string? BaseUrlSummary,
    bool SupportsSse,
    string Source,
    bool Degraded,
    string? DegradedReason,
    string? DegradedReasonZh,
    string? DegradedReasonEn);

public sealed record LlmVisionStatusDto(
    bool Configured,
    bool HasEndpoint,
    bool HasModel,
    bool HasApiKey,
    string? Model,
    string? BaseUrlSummary,
    bool SupportsVision,
    string Source,
    bool Degraded,
    string? DegradedReason,
    string? DegradedReasonZh,
    string? DegradedReasonEn);

public sealed record LlmProbeRequest(
    string? BaseUrl = null,
    string? ApiKey = null,
    string? Model = null,
    string? VisionModel = null,
    bool CheckVision = false,
    string? Locale = null);

public sealed record LlmProbeResult(
    bool Attempted,
    bool Reachable,
    int? StatusCode,
    long LatencyMs,
    int? ModelsAvailable,
    string? EndpointSummary,
    string? Model,
    bool? VisionCapable,
    string? ErrorCode,
    string Message,
    string MessageZh,
    string MessageEn);

public sealed record LlmStatusResponse(
    string Status,
    bool Degraded,
    DateTimeOffset CheckedAtUtc,
    LlmModelStatusDto Chat,
    LlmVisionStatusDto Vision,
    LlmResiliencePolicyDto Resilience,
    LlmProbeResult? Probe = null);

public sealed record VisionAnalysisRequest(
    string Prompt,
    string? ImageBase64 = null,
    string? ImageDataUrl = null,
    string? MimeType = "image/png",
    string? DocumentKind = null,
    string? Detail = "auto",
    ChatModelConfig? ModelConfig = null,
    string? Locale = null);

public sealed record VisionAnalysisResponse(
    string Reply,
    string Model,
    string? DocumentKind,
    bool Degraded = false,
    string? ErrorCode = null,
    string? MessageZh = null,
    string? MessageEn = null);

public sealed class LlmCallException : Exception
{
    public string ErrorCode { get; }
    public int? StatusCode { get; }
    public bool Retryable { get; }
    public bool Degraded { get; }
    public string MessageZh { get; }
    public string MessageEn { get; }
    public int Attempts { get; }

    public LlmCallException(
        string errorCode,
        string messageZh,
        string messageEn,
        bool isEnglish = false,
        int? statusCode = null,
        bool retryable = false,
        bool degraded = true,
        int attempts = 1,
        Exception? innerException = null)
        : base(isEnglish ? messageEn : messageZh, innerException)
    {
        ErrorCode = errorCode;
        StatusCode = statusCode;
        Retryable = retryable;
        Degraded = degraded;
        MessageZh = messageZh;
        MessageEn = messageEn;
        Attempts = Math.Max(1, attempts);
    }

    public object ToStructuredPayload() => new
    {
        error = Message,
        errorCode = ErrorCode,
        statusCode = StatusCode,
        retryable = Retryable,
        degraded = Degraded,
        attempts = Attempts,
        messageZh = MessageZh,
        messageEn = MessageEn
    };
}

public static partial class LlmSecretSanitizer
{
    [GeneratedRegex(@"\b(sk|rk|pk)-[A-Za-z0-9_\-]{8,}\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PrefixKeyRegex();

    [GeneratedRegex(@"(?i)(Bearer\s+)[A-Za-z0-9._\-+/=]{8,}", RegexOptions.CultureInvariant)]
    private static partial Regex BearerTokenRegex();

    [GeneratedRegex(@"(?i)([?&](?:api[_-]?key|key|token|secret)=)[^&\s]+", RegexOptions.CultureInvariant)]
    private static partial Regex QuerySecretRegex();

    /// <summary>
    /// Returns a safe scheme + host + optional port + path summary with userinfo, query string, and fragment stripped.
    /// Never exposes embedded credentials or query API keys.
    /// </summary>
    public static string? SanitizeBaseUrlSummary(string? rawBaseUrl)
    {
        if (string.IsNullOrWhiteSpace(rawBaseUrl))
        {
            return null;
        }

        var trimmed = rawBaseUrl.Trim();
        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri) ||
            uri.Scheme is not ("http" or "https"))
        {
            return "(invalid-url)";
        }

        var portPart = uri.IsDefaultPort ? string.Empty : $":{uri.Port}";
        var pathPart = uri.AbsolutePath.TrimEnd('/');
        return $"{uri.Scheme}://{uri.Host}{portPart}{pathPart}";
    }

    /// <summary>
    /// Redacts known secret patterns and any explicit secret value from error text before surfacing to clients.
    /// </summary>
    public static string RedactSecrets(string? text, string? explicitSecret = null)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        var result = text;
        if (!string.IsNullOrWhiteSpace(explicitSecret) && explicitSecret.Trim().Length >= 4)
        {
            result = result.Replace(explicitSecret.Trim(), "[REDACTED]", StringComparison.Ordinal);
        }

        result = PrefixKeyRegex().Replace(result, "[REDACTED]");
        result = BearerTokenRegex().Replace(result, "$1[REDACTED]");
        result = QuerySecretRegex().Replace(result, "$1[REDACTED]");
        return result;
    }

    public static bool IsLocalLoopbackEndpoint(string? rawBaseUrl)
    {
        if (string.IsNullOrWhiteSpace(rawBaseUrl)) return false;
        if (!Uri.TryCreate(rawBaseUrl.Trim(), UriKind.Absolute, out var uri)) return false;
        return uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
               uri.Host.Equals("127.0.0.1", StringComparison.Ordinal) ||
               uri.Host.Equals("::1", StringComparison.Ordinal) ||
               uri.Host.Equals("[::1]", StringComparison.Ordinal);
    }

    public static bool IsLikelyVisionCapableModel(string? modelName)
    {
        if (string.IsNullOrWhiteSpace(modelName)) return false;
        var m = modelName.Trim().ToLowerInvariant();
        return m.Contains("gpt-4o", StringComparison.Ordinal) ||
               m.Contains("gpt-4.1", StringComparison.Ordinal) ||
               m.Contains("gpt-4-vision", StringComparison.Ordinal) ||
               m.Contains("gpt-5", StringComparison.Ordinal) ||
               m.Contains("o1", StringComparison.Ordinal) ||
               m.Contains("o3", StringComparison.Ordinal) ||
               m.Contains("o4", StringComparison.Ordinal) ||
               m.Contains("claude-3", StringComparison.Ordinal) ||
               m.Contains("claude-4", StringComparison.Ordinal) ||
               m.Contains("gemini-", StringComparison.Ordinal) ||
               m.Contains("-vl", StringComparison.Ordinal) ||
               m.Contains("vl-", StringComparison.Ordinal) ||
               m.Contains("vision", StringComparison.Ordinal) ||
               m.Contains("4v", StringComparison.Ordinal) ||
               m.Contains("pixtral", StringComparison.Ordinal) ||
               m.Contains("llava", StringComparison.Ordinal) ||
               m.Contains("minicpm-v", StringComparison.Ordinal) ||
               m.Contains("internvl", StringComparison.Ordinal) ||
               m.Contains("qvq", StringComparison.Ordinal);
    }
}

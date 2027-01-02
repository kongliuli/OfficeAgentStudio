using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Authentication;
using System.Text.Json.Nodes;

namespace Studio.Core.Agent;

public sealed record ResolvedLlmConfig(
    string? BaseUrl,
    string? ApiKey,
    string? Model,
    string Source);

public sealed class LlmDiagnosticsService : IDisposable
{
    private const string DefaultOpenAiBaseUrl = "https://api.openai.com/v1";
    private const string DefaultOpenAiModel = "gpt-4o-mini";

    private readonly Func<string, string?> _envReader;
    private readonly LlmResilienceOptions _resilienceOptions;
    private readonly HttpClient _http;
    private readonly bool _ownsHttpClient;

    public LlmDiagnosticsService(
        LlmResilienceOptions? resilienceOptions = null,
        Func<string, string?>? envReader = null,
        HttpClient? httpClient = null)
    {
        _resilienceOptions = resilienceOptions ?? new LlmResilienceOptions();
        _envReader = envReader ?? Environment.GetEnvironmentVariable;
        if (httpClient is not null)
        {
            _http = httpClient;
            _ownsHttpClient = false;
        }
        else
        {
            var handler = new SocketsHttpHandler
            {
                UseProxy = true,
                PooledConnectionLifetime = TimeSpan.FromMinutes(2),
                ConnectTimeout = TimeSpan.FromSeconds(Math.Clamp(_resilienceOptions.ConnectTimeoutSeconds, 3, 60)),
                AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
                SslOptions = new System.Net.Security.SslClientAuthenticationOptions
                {
                    EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13
                }
            };
            _http = new HttpClient(handler)
            {
                Timeout = TimeSpan.FromSeconds(Math.Clamp(_resilienceOptions.ProbeTimeoutSeconds, 3, 60))
            };
            _ownsHttpClient = true;
        }
    }

    public LlmResilienceOptions ResilienceOptions => _resilienceOptions;

    public ResolvedLlmConfig ResolveChatConfig(ChatModelConfig? requestOverride = null)
    {
        if (requestOverride is not null &&
            (!string.IsNullOrWhiteSpace(requestOverride.BaseUrl) || !string.IsNullOrWhiteSpace(requestOverride.Model)))
        {
            var envKey = FirstNonEmpty("OPENAI_API_KEY", "STUDIO_LLM_API_KEY");
            var apiKey = !string.IsNullOrWhiteSpace(requestOverride.ApiKey)
                ? requestOverride.ApiKey.Trim()
                : (LlmSecretSanitizer.IsLocalLoopbackEndpoint(requestOverride.BaseUrl) ? null : envKey);
            return new ResolvedLlmConfig(
                BaseUrl: string.IsNullOrWhiteSpace(requestOverride.BaseUrl) ? null : requestOverride.BaseUrl.Trim(),
                ApiKey: apiKey,
                Model: string.IsNullOrWhiteSpace(requestOverride.Model) ? null : requestOverride.Model.Trim(),
                Source: "request");
        }

        var key = FirstNonEmpty("OPENAI_API_KEY", "STUDIO_LLM_API_KEY");
        var explicitBase = FirstNonEmpty("OPENAI_BASE_URL", "STUDIO_LLM_BASE_URL");
        var explicitModel = FirstNonEmpty("OPENAI_MODEL", "STUDIO_LLM_MODEL");

        var baseUrl = explicitBase ?? (!string.IsNullOrWhiteSpace(key) ? DefaultOpenAiBaseUrl : null);
        var model = explicitModel ?? (!string.IsNullOrWhiteSpace(key) ? DefaultOpenAiModel : null);
        var source = !string.IsNullOrWhiteSpace(key) || !string.IsNullOrWhiteSpace(explicitBase) || !string.IsNullOrWhiteSpace(explicitModel)
            ? "environment"
            : "none";

        return new ResolvedLlmConfig(baseUrl, key, model, source);
    }

    public ResolvedLlmConfig ResolveVisionConfig(ChatModelConfig? requestOverride = null, string? explicitVisionModel = null)
    {
        var chatCfg = ResolveChatConfig(requestOverride);
        var envVisionBase = FirstNonEmpty("OPENAI_VISION_BASE_URL", "STUDIO_VISION_BASE_URL");
        var envVisionKey = FirstNonEmpty("OPENAI_VISION_API_KEY", "STUDIO_VISION_API_KEY");
        var envVisionModel = FirstNonEmpty("OPENAI_VISION_MODEL", "STUDIO_VISION_MODEL");

        var model = !string.IsNullOrWhiteSpace(explicitVisionModel)
            ? explicitVisionModel.Trim()
            : (!string.IsNullOrWhiteSpace(requestOverride?.Model)
                ? requestOverride.Model.Trim()
                : (envVisionModel ?? (LlmSecretSanitizer.IsLikelyVisionCapableModel(chatCfg.Model) ? chatCfg.Model : null)));

        var baseUrl = !string.IsNullOrWhiteSpace(requestOverride?.BaseUrl)
            ? requestOverride.BaseUrl.Trim()
            : (envVisionBase ?? chatCfg.BaseUrl);

        var apiKey = !string.IsNullOrWhiteSpace(requestOverride?.ApiKey)
            ? requestOverride.ApiKey.Trim()
            : (envVisionKey ?? chatCfg.ApiKey);

        var source = !string.IsNullOrWhiteSpace(requestOverride?.BaseUrl) || !string.IsNullOrWhiteSpace(explicitVisionModel)
            ? "request"
            : (!string.IsNullOrWhiteSpace(envVisionModel) || !string.IsNullOrWhiteSpace(envVisionBase)
                ? "environment_vision"
                : chatCfg.Source);

        return new ResolvedLlmConfig(baseUrl, apiKey, model, source);
    }

    public LlmStatusResponse GetStatus(LlmProbeResult? probe = null, LlmProbeRequest? requestOverride = null)
    {
        var overrideModelCfg = requestOverride is not null &&
                               (!string.IsNullOrWhiteSpace(requestOverride.BaseUrl) ||
                                !string.IsNullOrWhiteSpace(requestOverride.Model) ||
                                !string.IsNullOrWhiteSpace(requestOverride.ApiKey))
            ? new ChatModelConfig(
                requestOverride.BaseUrl ?? string.Empty,
                requestOverride.ApiKey,
                requestOverride.Model ?? string.Empty)
            : null;

        var chatCfg = ResolveChatConfig(overrideModelCfg);
        var visionCfg = ResolveVisionConfig(overrideModelCfg, requestOverride?.VisionModel);

        var chatStatus = BuildChatStatus(chatCfg);
        var visionStatus = BuildVisionStatus(visionCfg);

        var probeFailed = probe is { Attempted: true, Reachable: false };
        var overallDegraded = chatStatus.Degraded || probeFailed;
        var status = !chatStatus.Configured
            ? "unconfigured"
            : (overallDegraded ? "degraded" : "ready");

        return new LlmStatusResponse(
            Status: status,
            Degraded: overallDegraded,
            CheckedAtUtc: DateTimeOffset.UtcNow,
            Chat: chatStatus,
            Vision: visionStatus,
            Resilience: new LlmResiliencePolicyDto(
                TimeoutSeconds: _resilienceOptions.TimeoutSeconds,
                ConnectTimeoutSeconds: _resilienceOptions.ConnectTimeoutSeconds,
                MaxRetries: _resilienceOptions.MaxRetries,
                BaseBackoffMs: _resilienceOptions.BaseBackoffMs,
                MaxBackoffMs: _resilienceOptions.MaxBackoffMs,
                RetryableStatusCodes: [.. _resilienceOptions.RetryableStatusCodes]),
            Probe: probe);
    }

    public async Task<LlmProbeResult> ProbeAsync(LlmProbeRequest? request = null, CancellationToken ct = default)
    {
        var isEnglish = !string.IsNullOrWhiteSpace(request?.Locale) &&
                        request.Locale.Trim().StartsWith("en", StringComparison.OrdinalIgnoreCase);

        var overrideCfg = request is not null &&
                          (!string.IsNullOrWhiteSpace(request.BaseUrl) ||
                           !string.IsNullOrWhiteSpace(request.Model) ||
                           !string.IsNullOrWhiteSpace(request.ApiKey))
            ? new ChatModelConfig(
                request.BaseUrl ?? string.Empty,
                request.ApiKey,
                request.Model ?? string.Empty)
            : null;

        var cfg = request?.CheckVision == true
            ? ResolveVisionConfig(overrideCfg, request.VisionModel)
            : ResolveChatConfig(overrideCfg);

        var summary = LlmSecretSanitizer.SanitizeBaseUrlSummary(cfg.BaseUrl);
        var visionCapable = LlmSecretSanitizer.IsLikelyVisionCapableModel(cfg.Model);

        if (string.IsNullOrWhiteSpace(cfg.BaseUrl))
        {
            const string zh = "未配置模型接口地址（Base URL），已跳过连通性探测。请配置 OPENAI_BASE_URL / OPENAI_API_KEY 或在模型设置中填写。";
            const string en = "Model Base URL is not configured; skipped connectivity probe. Configure OPENAI_BASE_URL / OPENAI_API_KEY or set it in Model Settings.";
            return new LlmProbeResult(
                Attempted: false,
                Reachable: false,
                StatusCode: null,
                LatencyMs: 0,
                ModelsAvailable: null,
                EndpointSummary: null,
                Model: cfg.Model,
                VisionCapable: visionCapable,
                ErrorCode: "unconfigured",
                Message: isEnglish ? en : zh,
                MessageZh: zh,
                MessageEn: en);
        }

        if (!Uri.TryCreate(cfg.BaseUrl.Trim().TrimEnd('/'), UriKind.Absolute, out var baseUri) ||
            baseUri.Scheme is not ("http" or "https"))
        {
            const string zh = "模型接口地址格式无效，必须以 http:// 或 https:// 开头。";
            const string en = "Invalid Base URL format; it must start with http:// or https://.";
            return new LlmProbeResult(
                Attempted: false,
                Reachable: false,
                StatusCode: null,
                LatencyMs: 0,
                ModelsAvailable: null,
                EndpointSummary: summary,
                Model: cfg.Model,
                VisionCapable: visionCapable,
                ErrorCode: "invalid_endpoint",
                Message: isEnglish ? en : zh,
                MessageZh: zh,
                MessageEn: en);
        }

        var modelsUri = BuildModelsUri(baseUri);
        var sw = Stopwatch.StartNew();
        try
        {
            using var reqMsg = new HttpRequestMessage(HttpMethod.Get, modelsUri);
            if (!string.IsNullOrWhiteSpace(cfg.ApiKey))
            {
                reqMsg.Headers.Authorization = new AuthenticationHeaderValue("Bearer", cfg.ApiKey.Trim());
            }

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(_resilienceOptions.ProbeTimeoutSeconds, 3, 60)));

            using var resp = await _http.SendAsync(reqMsg, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token);
            sw.Stop();
            var statusCode = (int)resp.StatusCode;
            var body = await resp.Content.ReadAsStringAsync(timeoutCts.Token);

            if (resp.IsSuccessStatusCode)
            {
                int? modelsCount = null;
                try
                {
                    var node = JsonNode.Parse(body)?.AsObject();
                    if (node?["data"] is JsonArray arr)
                    {
                        modelsCount = arr.Count;
                    }
                }
                catch
                {
                    // Non-standard /models response is still reachable
                }

                var zh = modelsCount.HasValue
                    ? $"连通性正常（HTTP {statusCode}，耗时 {sw.ElapsedMilliseconds} ms，发现 {modelsCount.Value} 个可用模型）。"
                    : $"连通性正常（HTTP {statusCode}，耗时 {sw.ElapsedMilliseconds} ms）。";
                var en = modelsCount.HasValue
                    ? $"Endpoint reachable (HTTP {statusCode}, {sw.ElapsedMilliseconds} ms, {modelsCount.Value} models listed)."
                    : $"Endpoint reachable (HTTP {statusCode}, {sw.ElapsedMilliseconds} ms).";

                return new LlmProbeResult(
                    Attempted: true,
                    Reachable: true,
                    StatusCode: statusCode,
                    LatencyMs: sw.ElapsedMilliseconds,
                    ModelsAvailable: modelsCount,
                    EndpointSummary: summary,
                    Model: cfg.Model,
                    VisionCapable: visionCapable,
                    ErrorCode: null,
                    Message: isEnglish ? en : zh,
                    MessageZh: zh,
                    MessageEn: en);
            }

            var safeBody = LlmSecretSanitizer.RedactSecrets(body, cfg.ApiKey);
            var snippet = safeBody.Length > 160 ? safeBody[..160] + "..." : safeBody;

            if (statusCode is 401 or 403)
            {
                var zh = $"鉴权失败（HTTP {statusCode}）：请检查 API Key 是否有效或具备对应权限。";
                var en = $"Authentication failed (HTTP {statusCode}): please verify your API key and permissions.";
                return new LlmProbeResult(
                    Attempted: true,
                    Reachable: false,
                    StatusCode: statusCode,
                    LatencyMs: sw.ElapsedMilliseconds,
                    ModelsAvailable: null,
                    EndpointSummary: summary,
                    Model: cfg.Model,
                    VisionCapable: visionCapable,
                    ErrorCode: "auth_failed",
                    Message: isEnglish ? en : zh,
                    MessageZh: zh,
                    MessageEn: en);
            }

            var errCode = statusCode == 429 ? "rate_limited" : (statusCode >= 500 ? "upstream_unavailable" : "upstream_error");
            var errZh = $"上游模型服务返回异常（HTTP {statusCode}，耗时 {sw.ElapsedMilliseconds} ms）：{snippet}";
            var errEn = $"Upstream model endpoint returned HTTP {statusCode} ({sw.ElapsedMilliseconds} ms): {snippet}";
            return new LlmProbeResult(
                Attempted: true,
                Reachable: false,
                StatusCode: statusCode,
                LatencyMs: sw.ElapsedMilliseconds,
                ModelsAvailable: null,
                EndpointSummary: summary,
                Model: cfg.Model,
                VisionCapable: visionCapable,
                ErrorCode: errCode,
                Message: isEnglish ? errEn : errZh,
                MessageZh: errZh,
                MessageEn: errEn);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            sw.Stop();
            var zh = $"模型连通性探测超时（>{_resilienceOptions.ProbeTimeoutSeconds}s），请检查网络或代理配置。";
            var en = $"Model connectivity probe timed out (>{_resilienceOptions.ProbeTimeoutSeconds}s). Check network or proxy settings.";
            return new LlmProbeResult(
                Attempted: true,
                Reachable: false,
                StatusCode: null,
                LatencyMs: sw.ElapsedMilliseconds,
                ModelsAvailable: null,
                EndpointSummary: summary,
                Model: cfg.Model,
                VisionCapable: visionCapable,
                ErrorCode: "timeout",
                Message: isEnglish ? en : zh,
                MessageZh: zh,
                MessageEn: en);
        }
        catch (HttpRequestException ex)
        {
            sw.Stop();
            var safeMsg = LlmSecretSanitizer.RedactSecrets(ex.InnerException?.Message ?? ex.Message, cfg.ApiKey);
            var zh = $"无法连接到模型服务（{summary ?? baseUri.Host}）：{safeMsg}";
            var en = $"Unable to reach model endpoint ({summary ?? baseUri.Host}): {safeMsg}";
            return new LlmProbeResult(
                Attempted: true,
                Reachable: false,
                StatusCode: null,
                LatencyMs: sw.ElapsedMilliseconds,
                ModelsAvailable: null,
                EndpointSummary: summary,
                Model: cfg.Model,
                VisionCapable: visionCapable,
                ErrorCode: "network_error",
                Message: isEnglish ? en : zh,
                MessageZh: zh,
                MessageEn: en);
        }
    }

    private static LlmModelStatusDto BuildChatStatus(ResolvedLlmConfig cfg)
    {
        var hasEndpoint = !string.IsNullOrWhiteSpace(cfg.BaseUrl) &&
                          Uri.TryCreate(cfg.BaseUrl, UriKind.Absolute, out var uri) &&
                          uri.Scheme is ("http" or "https");
        var hasModel = !string.IsNullOrWhiteSpace(cfg.Model);
        var hasApiKey = !string.IsNullOrWhiteSpace(cfg.ApiKey);
        var isLocal = LlmSecretSanitizer.IsLocalLoopbackEndpoint(cfg.BaseUrl);
        var configured = hasEndpoint && hasModel && (hasApiKey || isLocal);

        string? reason = null;
        string? reasonZh = null;
        string? reasonEn = null;

        if (!hasEndpoint && !hasModel && !hasApiKey)
        {
            reason = "unconfigured";
            reasonZh = "服务端尚未配置默认大模型环境变量，可在前端「模型设置」中配置或设置 OPENAI_API_KEY。";
            reasonEn = "No server-side LLM environment variables configured. Configure in Model Settings or set OPENAI_API_KEY.";
        }
        else if (!hasEndpoint)
        {
            reason = "missing_endpoint";
            reasonZh = "缺少有效的模型接口地址（Base URL）。";
            reasonEn = "Missing valid model Base URL.";
        }
        else if (!hasModel)
        {
            reason = "missing_model";
            reasonZh = "缺少模型名称（Model）。";
            reasonEn = "Missing model name.";
        }
        else if (!hasApiKey && !isLocal)
        {
            reason = "missing_api_key";
            reasonZh = "远程模型接口未配置 API Key，已处于降级状态。";
            reasonEn = "Remote model endpoint is missing an API key (degraded mode).";
        }

        return new LlmModelStatusDto(
            Configured: configured,
            HasEndpoint: hasEndpoint,
            HasModel: hasModel,
            HasApiKey: hasApiKey,
            Model: cfg.Model,
            BaseUrlSummary: LlmSecretSanitizer.SanitizeBaseUrlSummary(cfg.BaseUrl),
            SupportsSse: true,
            Source: cfg.Source,
            Degraded: !configured,
            DegradedReason: reason,
            DegradedReasonZh: reasonZh,
            DegradedReasonEn: reasonEn);
    }

    private static LlmVisionStatusDto BuildVisionStatus(ResolvedLlmConfig cfg)
    {
        var hasEndpoint = !string.IsNullOrWhiteSpace(cfg.BaseUrl) &&
                          Uri.TryCreate(cfg.BaseUrl, UriKind.Absolute, out var uri) &&
                          uri.Scheme is ("http" or "https");
        var hasModel = !string.IsNullOrWhiteSpace(cfg.Model);
        var hasApiKey = !string.IsNullOrWhiteSpace(cfg.ApiKey);
        var isLocal = LlmSecretSanitizer.IsLocalLoopbackEndpoint(cfg.BaseUrl);
        var supportsVision = hasModel && (cfg.Source == "environment_vision" || LlmSecretSanitizer.IsLikelyVisionCapableModel(cfg.Model));
        var configured = hasEndpoint && hasModel && supportsVision && (hasApiKey || isLocal);

        string? reason = null;
        string? reasonZh = null;
        string? reasonEn = null;

        if (!hasEndpoint || (!hasApiKey && !isLocal))
        {
            reason = "unconfigured";
            reasonZh = "视觉多模态模型未配置，PDF/PPT 扫描页将降级为纯版面启发式分析。";
            reasonEn = "Vision model is not configured; PDF/PPT scanned pages will fall back to heuristic layout analysis.";
        }
        else if (!hasModel || !supportsVision)
        {
            reason = "vision_unsupported";
            reasonZh = $"当前模型（{cfg.Model ?? "未指定"}）不支持多模态视觉能力，请配置 OPENAI_VISION_MODEL（如 gpt-4o-mini）。";
            reasonEn = $"Current model ({cfg.Model ?? "unspecified"}) does not appear to support Vision; configure OPENAI_VISION_MODEL (e.g. gpt-4o-mini).";
        }

        return new LlmVisionStatusDto(
            Configured: configured,
            HasEndpoint: hasEndpoint,
            HasModel: hasModel,
            HasApiKey: hasApiKey,
            Model: cfg.Model,
            BaseUrlSummary: LlmSecretSanitizer.SanitizeBaseUrlSummary(cfg.BaseUrl),
            SupportsVision: supportsVision,
            Source: cfg.Source,
            Degraded: !configured,
            DegradedReason: reason,
            DegradedReasonZh: reasonZh,
            DegradedReasonEn: reasonEn);
    }

    private static Uri BuildModelsUri(Uri baseUri)
    {
        var raw = baseUri.AbsoluteUri.TrimEnd('/');
        if (raw.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase))
        {
            raw = raw[..^"/chat/completions".Length];
        }
        if (raw.EndsWith("/models", StringComparison.OrdinalIgnoreCase))
        {
            return new Uri(raw);
        }
        return new Uri($"{raw}/models");
    }

    private string? FirstNonEmpty(params string[] envKeys)
    {
        foreach (var k in envKeys)
        {
            var val = _envReader(k);
            if (!string.IsNullOrWhiteSpace(val))
            {
                return val.Trim();
            }
        }
        return null;
    }

    public void Dispose()
    {
        if (_ownsHttpClient)
        {
            _http.Dispose();
        }
    }
}

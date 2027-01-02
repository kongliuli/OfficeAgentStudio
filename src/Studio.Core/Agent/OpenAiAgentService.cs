using System.Net;
using System.Net.Http.Headers;
using System.Security.Authentication;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol.Protocol;
using Studio.Core.GitEngine;
using Studio.Core.Mcp;
using Studio.Core.Skills;
using Studio.Core.Workspace;

namespace Studio.Core.Agent;

public sealed record ChatModelConfig(
    string BaseUrl,
    string? ApiKey,
    string Model);

public sealed record ChatMessageDto(
    string Role,
    string Content);

public sealed record ChatRequest(
    string WorkspaceId,
    string BranchId,
    string DocumentId,
    string[]? ActiveKinds,
    List<ChatMessageDto> Messages,
    ChatModelConfig ModelConfig,
    string? ResumeApprovalId = null,
    string? ResumeToolName = null,
    string? ResumeArgumentsJson = null,
    string? Locale = null,
    string? ActiveSkill = null,
    bool Stream = false);

public sealed record ChatStepDto(
    string ToolName,
    string FriendlyLabel,
    string Status,
    string? Summary = null,
    string? TargetAnchor = null,
    string? Phase = null,
    string? CommitId = null,
    string? SheetName = null,
    string? SnapshotJson = null);

public sealed record PendingApprovalPromptDto(
    string ApprovalId,
    string ToolName,
    string Reason,
    string Summary,
    string ArgumentsJson);

public sealed record ChatResponse(
    string Reply,
    List<ChatStepDto> Steps,
    PendingApprovalPromptDto? PendingApproval = null,
    string? BeforeCommitId = null,
    string? FinalCommitId = null);

public sealed class OpenAiAgentService : IDisposable
{
    private const int MaxToolRounds = 8;
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly StudioMcpToolExecutor _toolExecutor;
    private readonly McpToolRegistry _toolRegistry;
    private readonly SqliteHotSnapshotEngine _hotEngine;
    private readonly SkillCatalogService? _skillCatalog;
    private readonly IReadOnlyList<IAgentPromptContributor> _promptContributors;
    private readonly ProductHostScope? _productScope;
    private readonly HttpClient _http;
    private readonly HttpClient _directHttp;

    public OpenAiAgentService(
        StudioMcpToolExecutor toolExecutor,
        SqliteHotSnapshotEngine hotEngine,
        SkillCatalogService? skillCatalog = null,
        IEnumerable<IAgentPromptContributor>? promptContributors = null,
        ProductHostScope? productScope = null)
    {
        _toolExecutor = toolExecutor;
        _toolRegistry = toolExecutor.Registry;
        _hotEngine = hotEngine;
        _skillCatalog = skillCatalog;
        _promptContributors = promptContributors?
            .OrderBy(c => c.Order)
            .ToList() ?? [];
        _productScope = productScope;
        _http = CreateResilientClient(useProxy: true);
        _directHttp = CreateResilientClient(useProxy: false);
    }

    private static HttpClient CreateResilientClient(bool useProxy)
    {
        var handler = new SocketsHttpHandler
        {
            UseProxy = useProxy,
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            PooledConnectionIdleTimeout = TimeSpan.FromSeconds(30),
            ConnectTimeout = TimeSpan.FromSeconds(20),
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
            SslOptions = new System.Net.Security.SslClientAuthenticationOptions
            {
                EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13
            }
        };

        return new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(90),
            DefaultRequestVersion = HttpVersion.Version11,
            DefaultVersionPolicy = HttpVersionPolicy.RequestVersionOrLower
        };
    }

    public async Task<ChatResponse> RunChatAsync(ChatRequest request, CancellationToken ct = default)
    {
        var steps = new List<ChatStepDto>();

        // Case 1: Resume a previously approved high-risk tool directly
        if (!string.IsNullOrWhiteSpace(request.ResumeApprovalId) &&
            !string.IsNullOrWhiteSpace(request.ResumeToolName))
        {
            var resumeArgs = ParseArgsObject(request.ResumeArgumentsJson);
            var res = await _toolExecutor.ExecuteToolDirectAsync(
                request.ResumeToolName,
                resumeArgs,
                request.ResumeApprovalId,
                ct);

            var text = ExtractCallToolText(res);
            steps.Add(new ChatStepDto(
                request.ResumeToolName,
                DescribeToolFriendly(request.ResumeToolName),
                res.IsError == true ? "error" : "done",
                res.IsError == true ? text : "已按您的确认完成操作"));

            if (res.IsError == true)
            {
                return new ChatResponse($"操作未能完成：{text}", steps);
            }

            return new ChatResponse($"已为您完成「{DescribeToolFriendly(request.ResumeToolName)}」，文档内容已更新并自动保存版本。", steps);
        }

        if (request.ModelConfig is null ||
            string.IsNullOrWhiteSpace(request.ModelConfig.BaseUrl) ||
            string.IsNullOrWhiteSpace(request.ModelConfig.Model))
        {
            throw new ArgumentException("请先点击右上角「模型设置」，填写接口地址（Base URL）与模型名称。");
        }

        var beforeCommitId = await _hotEngine.GetBranchHeadCommitIdAsync(
            request.WorkspaceId,
            request.BranchId,
            ct,
            request.DocumentId);

        var endpoint = BuildChatCompletionsUri(request.ModelConfig.BaseUrl);
        var activeKinds = _productScope is not null
            ? [_productScope.Kind]
            : (request.ActiveKinds is { Length: > 0 } ? request.ActiveKinds : ["excel"]);
        var mcpTools = _toolRegistry.GetToolsForKinds(activeKinds);
        var openAiTools = ConvertMcpToolsToOpenAiTools(mcpTools);

        var lastUserPrompt = request.Messages
            .LastOrDefault(m => string.Equals(m.Role, "user", StringComparison.OrdinalIgnoreCase))
            ?.Content?.Trim() ?? string.Empty;

        var activeSkill = TryLoadActivatedSkill(request.ActiveSkill, lastUserPrompt);
        var maxRounds = activeSkill is not null
            ? Math.Clamp(activeSkill.Metadata.MaxRounds, MaxToolRounds, 20)
            : MaxToolRounds;

        var conversation = new JsonArray
        {
            new JsonObject
            {
                ["role"] = "system",
                ["content"] = BuildSystemPrompt(request.WorkspaceId, request.BranchId, request.DocumentId, activeKinds, request.Locale)
            }
        };

        if (activeSkill is not null)
        {
            var isEnglish = !string.IsNullOrWhiteSpace(request.Locale) &&
                request.Locale.Trim().StartsWith("en", StringComparison.OrdinalIgnoreCase);
            var skillHeader = isEnglish
                ? $"Activated skill '{activeSkill.Name}' (max_rounds={maxRounds}). Follow the workflow below carefully:"
                : $"已激活技能「{activeSkill.Name}」（本轮最多可执行 {maxRounds} 轮工具调用）。请遵循以下操作流程：";
            var truncatedNote = activeSkill.Truncated
                ? (isEnglish ? "\n\n[Note: skill content was truncated at the 64 KB limit.]" : "\n\n[提示：技能内容超过 64 KB 上限已截断。]")
                : string.Empty;
            conversation.Add(new JsonObject
            {
                ["role"] = "system",
                ["content"] = $"{skillHeader}\n\n{activeSkill.Content}{truncatedNote}"
            });
        }

        foreach (var msg in request.Messages.TakeLast(20))
        {
            if (string.IsNullOrWhiteSpace(msg.Role) || string.IsNullOrWhiteSpace(msg.Content)) continue;
            var role = msg.Role.Trim().ToLowerInvariant();
            if (role is not ("user" or "assistant")) continue;
            conversation.Add(new JsonObject
            {
                ["role"] = role,
                ["content"] = msg.Content
            });
        }

        string? lastDeferredSnapshotJson = null;
        string? lastDeferredCommitSummary = null;

        for (var round = 0; round < maxRounds; round++)
        {
            var payload = new JsonObject
            {
                ["model"] = request.ModelConfig.Model.Trim(),
                ["messages"] = conversation.DeepClone(),
                ["tools"] = openAiTools.DeepClone(),
                ["tool_choice"] = "auto",
                ["temperature"] = 0.2
            };

            var payloadJson = payload.ToJsonString();
            using var httpResp = await SendChatRequestResilientAsync(
                endpoint,
                request.ModelConfig.ApiKey,
                payloadJson,
                request.Locale,
                ct);
            var rawBody = await httpResp.Content.ReadAsStringAsync(ct);

            if (!httpResp.IsSuccessStatusCode)
            {
                var snippet = rawBody.Length > 260 ? rawBody[..260] + "..." : rawBody;
                throw new InvalidOperationException($"模型服务返回异常（HTTP {(int)httpResp.StatusCode}）：{snippet}");
            }

            var root = JsonNode.Parse(rawBody)?.AsObject()
                ?? throw new InvalidOperationException("模型服务返回了空响应。");

            var messageNode = root["choices"]?[0]?["message"]?.AsObject()
                ?? throw new InvalidOperationException("模型响应缺少 choices[0].message。");

            var assistantContent = messageNode["content"]?.GetValue<string>() ?? string.Empty;
            var toolCalls = messageNode["tool_calls"]?.AsArray();

            if (toolCalls is null || toolCalls.Count == 0)
            {
                var finalCommitId = await FlushDeferredCommitIfAnyAsync(
                    request,
                    lastDeferredSnapshotJson,
                    lastUserPrompt,
                    lastDeferredCommitSummary,
                    steps,
                    ct);

                var finalReply = string.IsNullOrWhiteSpace(assistantContent)
                    ? "已完成您的请求，请在画布中查看结果。"
                    : assistantContent.Trim();
                return new ChatResponse(finalReply, steps, BeforeCommitId: beforeCommitId, FinalCommitId: finalCommitId);
            }

            conversation.Add(messageNode.DeepClone());

            foreach (var tcNode in toolCalls)
            {
                if (tcNode is not JsonObject tc) continue;
                var callId = tc["id"]?.GetValue<string>() ?? Guid.NewGuid().ToString("N")[..10];
                var fnObj = tc["function"]?.AsObject();
                var toolName = fnObj?["name"]?.GetValue<string>() ?? string.Empty;
                var rawArgsStr = fnObj?["arguments"]?.GetValue<string>() ?? "{}";

                var argsObj = ParseArgsObject(rawArgsStr);
                EnsureDefaultScopeArgs(argsObj, request.WorkspaceId, request.BranchId, request.DocumentId);

                var toolResult = await _toolExecutor.ExecuteToolDirectAsync(
                    toolName,
                    argsObj,
                    approvalId: null,
                    ct: ct,
                    deferCommit: true);

                var stepSnapshotJson = ExtractSnapshotJson(toolResult);
                if (!string.IsNullOrWhiteSpace(stepSnapshotJson))
                {
                    lastDeferredSnapshotJson = stepSnapshotJson;
                    if (argsObj["commit_message"]?.GetValue<string>() is { Length: > 0 } cm)
                    {
                        lastDeferredCommitSummary = cm.Trim();
                    }
                }

                var resultText = StripSnapshotFromToolText(ExtractCallToolText(toolResult));

                // Check SEP-2322 approval gate pause
                var pendingApproval = TryExtractPendingApproval(toolResult, toolName, argsObj.ToJsonString());
                if (pendingApproval is not null)
                {
                    var partialCommitId = await FlushDeferredCommitIfAnyAsync(
                        request,
                        lastDeferredSnapshotJson,
                        lastUserPrompt,
                        lastDeferredCommitSummary,
                        steps,
                        ct);

                    steps.Add(new ChatStepDto(
                        toolName,
                        DescribeToolFriendlyWithArgs(toolName, argsObj),
                        "pending_approval",
                        pendingApproval.Summary));

                    return new ChatResponse(
                        $"这项操作影响较大，需要您的确认后才能继续：{pendingApproval.Summary}",
                        steps,
                        pendingApproval,
                        BeforeCommitId: beforeCommitId,
                        FinalCommitId: partialCommitId);
                }

                steps.Add(new ChatStepDto(
                    toolName,
                    DescribeToolFriendlyWithArgs(toolName, argsObj),
                    toolResult.IsError == true ? "error" : "done",
                    toolResult.IsError == true ? Truncate(resultText, 120) : null,
                    TargetAnchor: ExtractTargetAnchor(toolName, argsObj),
                    Phase: InferToolPhase(toolName),
                    CommitId: ExtractCommitId(toolResult),
                    SheetName: ExtractSheetName(argsObj),
                    SnapshotJson: stepSnapshotJson));

                conversation.Add(new JsonObject
                {
                    ["role"] = "tool",
                    ["tool_call_id"] = callId,
                    ["content"] = Truncate(resultText, 16_000)
                });
            }
        }

        var endCommitId = await FlushDeferredCommitIfAnyAsync(
            request,
            lastDeferredSnapshotJson,
            lastUserPrompt,
            lastDeferredCommitSummary,
            steps,
            ct);

        return new ChatResponse("已完成多步处理，请在文档中查看当前结果。", steps, BeforeCommitId: beforeCommitId, FinalCommitId: endCommitId);
    }

    public async Task<ChatResponse> RunChatStreamAsync(
        ChatRequest request,
        Func<ChatStreamEvent, ValueTask> onEvent,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(onEvent);

        var isEnglish = !string.IsNullOrWhiteSpace(request.Locale) &&
            request.Locale.Trim().StartsWith("en", StringComparison.OrdinalIgnoreCase);
        var steps = new List<ChatStepDto>();

        // Case 1: Resume a previously approved high-risk tool directly
        if (!string.IsNullOrWhiteSpace(request.ResumeApprovalId) &&
            !string.IsNullOrWhiteSpace(request.ResumeToolName))
        {
            var resumeArgs = ParseArgsObject(request.ResumeArgumentsJson);
            var friendlyLabel = DescribeToolFriendlyWithArgs(request.ResumeToolName, resumeArgs);
            var anchor = ExtractTargetAnchor(request.ResumeToolName, resumeArgs);
            var phase = InferToolPhase(request.ResumeToolName);
            var sheetName = ExtractSheetName(resumeArgs);
            var callId = $"resume-{request.ResumeApprovalId}";

            await onEvent(ChatStreamEvent.Thinking(
                1,
                isEnglish ? "Executing approved operation..." : "正在按您的确认执行操作..."));
            await onEvent(ChatStreamEvent.ToolStart(
                callId,
                request.ResumeToolName,
                friendlyLabel,
                SummarizeToolArgs(resumeArgs),
                anchor,
                phase,
                sheetName));
            await onEvent(ChatStreamEvent.CanvasMotion(
                request.ResumeToolName,
                friendlyLabel,
                phase,
                "running",
                anchor,
                sheetName));

            var res = await _toolExecutor.ExecuteToolDirectAsync(
                request.ResumeToolName,
                resumeArgs,
                request.ResumeApprovalId,
                ct);

            var text = ExtractCallToolText(res);
            var step = new ChatStepDto(
                request.ResumeToolName,
                DescribeToolFriendly(request.ResumeToolName),
                res.IsError == true ? "error" : "done",
                res.IsError == true ? text : (isEnglish ? "Completed after approval" : "已按您的确认完成操作"),
                TargetAnchor: anchor,
                Phase: phase,
                CommitId: ExtractCommitId(res),
                SheetName: sheetName,
                SnapshotJson: ExtractSnapshotJson(res));
            steps.Add(step);

            await onEvent(ChatStreamEvent.ToolComplete(callId, step));
            await onEvent(ChatStreamEvent.CanvasMotion(
                step.ToolName,
                step.FriendlyLabel,
                step.Phase ?? phase,
                step.Status,
                step.TargetAnchor,
                step.SheetName,
                step.SnapshotJson,
                step.CommitId));

            var resumeReply = res.IsError == true
                ? (isEnglish ? $"Operation could not complete: {text}" : $"操作未能完成：{text}")
                : (isEnglish
                    ? $"Completed \"{DescribeToolFriendly(request.ResumeToolName)}\". The document has been updated and saved as a new version."
                    : $"已为您完成「{DescribeToolFriendly(request.ResumeToolName)}」，文档内容已更新并自动保存版本。");

            await onEvent(ChatStreamEvent.TextDelta(resumeReply));
            var resumeResp = new ChatResponse(resumeReply, steps);
            await onEvent(ChatStreamEvent.Done(resumeResp));
            return resumeResp;
        }

        if (request.ModelConfig is null ||
            string.IsNullOrWhiteSpace(request.ModelConfig.BaseUrl) ||
            string.IsNullOrWhiteSpace(request.ModelConfig.Model))
        {
            throw new ArgumentException("请先点击右上角「模型设置」，填写接口地址（Base URL）与模型名称。");
        }

        var beforeCommitId = await _hotEngine.GetBranchHeadCommitIdAsync(
            request.WorkspaceId,
            request.BranchId,
            ct,
            request.DocumentId);

        var endpoint = BuildChatCompletionsUri(request.ModelConfig.BaseUrl);
        var activeKinds = _productScope is not null
            ? [_productScope.Kind]
            : (request.ActiveKinds is { Length: > 0 } ? request.ActiveKinds : ["excel"]);
        var mcpTools = _toolRegistry.GetToolsForKinds(activeKinds);
        var openAiTools = ConvertMcpToolsToOpenAiTools(mcpTools);

        var lastUserPrompt = request.Messages
            .LastOrDefault(m => string.Equals(m.Role, "user", StringComparison.OrdinalIgnoreCase))
            ?.Content?.Trim() ?? string.Empty;

        var activeSkill = TryLoadActivatedSkill(request.ActiveSkill, lastUserPrompt);
        var maxRounds = activeSkill is not null
            ? Math.Clamp(activeSkill.Metadata.MaxRounds, MaxToolRounds, 20)
            : MaxToolRounds;

        var conversation = new JsonArray
        {
            new JsonObject
            {
                ["role"] = "system",
                ["content"] = BuildSystemPrompt(request.WorkspaceId, request.BranchId, request.DocumentId, activeKinds, request.Locale)
            }
        };

        if (activeSkill is not null)
        {
            var skillHeader = isEnglish
                ? $"Activated skill '{activeSkill.Name}' (max_rounds={maxRounds}). Follow the workflow below carefully:"
                : $"已激活技能「{activeSkill.Name}」（本轮最多可执行 {maxRounds} 轮工具调用）。请遵循以下操作流程：";
            var truncatedNote = activeSkill.Truncated
                ? (isEnglish ? "\n\n[Note: skill content was truncated at the 64 KB limit.]" : "\n\n[提示：技能内容超过 64 KB 上限已截断。]")
                : string.Empty;
            conversation.Add(new JsonObject
            {
                ["role"] = "system",
                ["content"] = $"{skillHeader}\n\n{activeSkill.Content}{truncatedNote}"
            });
        }

        foreach (var msg in request.Messages.TakeLast(20))
        {
            if (string.IsNullOrWhiteSpace(msg.Role) || string.IsNullOrWhiteSpace(msg.Content)) continue;
            var role = msg.Role.Trim().ToLowerInvariant();
            if (role is not ("user" or "assistant")) continue;
            conversation.Add(new JsonObject
            {
                ["role"] = role,
                ["content"] = msg.Content
            });
        }

        string? lastDeferredSnapshotJson = null;
        string? lastDeferredCommitSummary = null;

        for (var round = 0; round < maxRounds; round++)
        {
            ct.ThrowIfCancellationRequested();

            var thinkingMsg = round == 0
                ? (isEnglish ? "Understanding your request and planning actions..." : "正在理解需求并规划操作步骤...")
                : (isEnglish ? $"Reviewing tool results (step {round + 1})..." : $"正在根据工具结果继续分析（第 {round + 1} 轮）...");
            await onEvent(ChatStreamEvent.Thinking(round + 1, thinkingMsg));

            var payload = new JsonObject
            {
                ["model"] = request.ModelConfig.Model.Trim(),
                ["messages"] = conversation.DeepClone(),
                ["tools"] = openAiTools.DeepClone(),
                ["tool_choice"] = "auto",
                ["temperature"] = 0.2,
                ["stream"] = true
            };

            var payloadJson = payload.ToJsonString();
            using var httpResp = await SendChatRequestResilientAsync(
                endpoint,
                request.ModelConfig.ApiKey,
                payloadJson,
                request.Locale,
                ct,
                HttpCompletionOption.ResponseHeadersRead);

            if (!httpResp.IsSuccessStatusCode)
            {
                var errBody = await httpResp.Content.ReadAsStringAsync(ct);
                var snippet = errBody.Length > 260 ? errBody[..260] + "..." : errBody;
                throw new InvalidOperationException($"模型服务返回异常（HTTP {(int)httpResp.StatusCode}）：{snippet}");
            }

            var (assistantContent, toolCalls, emittedAnyDelta) = await ReadUpstreamRoundAsync(httpResp, onEvent, ct);

            if (toolCalls.Count == 0)
            {
                var finalCommitId = await FlushDeferredCommitIfAnyAsync(
                    request,
                    lastDeferredSnapshotJson,
                    lastUserPrompt,
                    lastDeferredCommitSummary,
                    steps,
                    ct);

                var finalReply = string.IsNullOrWhiteSpace(assistantContent)
                    ? (isEnglish ? "Completed your request. Please check the canvas." : "已完成您的请求，请在画布中查看结果。")
                    : assistantContent.Trim();

                if (!emittedAnyDelta && !string.IsNullOrEmpty(finalReply))
                {
                    await onEvent(ChatStreamEvent.TextDelta(finalReply));
                }

                var finalResp = new ChatResponse(finalReply, steps, BeforeCommitId: beforeCommitId, FinalCommitId: finalCommitId);
                await onEvent(ChatStreamEvent.Done(finalResp));
                return finalResp;
            }

            var assistantMsgNode = new JsonObject
            {
                ["role"] = "assistant",
                ["content"] = string.IsNullOrEmpty(assistantContent) ? null : assistantContent,
                ["tool_calls"] = toolCalls.DeepClone()
            };
            conversation.Add(assistantMsgNode);

            foreach (var tcNode in toolCalls)
            {
                ct.ThrowIfCancellationRequested();
                if (tcNode is not JsonObject tc) continue;

                var callId = tc["id"]?.GetValue<string>() ?? Guid.NewGuid().ToString("N")[..10];
                var fnObj = tc["function"]?.AsObject();
                var toolName = fnObj?["name"]?.GetValue<string>() ?? string.Empty;
                var rawArgsStr = fnObj?["arguments"]?.GetValue<string>() ?? "{}";

                var argsObj = ParseArgsObject(rawArgsStr);
                EnsureDefaultScopeArgs(argsObj, request.WorkspaceId, request.BranchId, request.DocumentId);

                var friendlyLabel = DescribeToolFriendlyWithArgs(toolName, argsObj);
                var targetAnchor = ExtractTargetAnchor(toolName, argsObj);
                var phase = InferToolPhase(toolName);
                var sheetName = ExtractSheetName(argsObj);
                var argsSummary = SummarizeToolArgs(argsObj);

                await onEvent(ChatStreamEvent.ToolStart(
                    callId,
                    toolName,
                    friendlyLabel,
                    argsSummary,
                    targetAnchor,
                    phase,
                    sheetName));
                await onEvent(ChatStreamEvent.CanvasMotion(
                    toolName,
                    friendlyLabel,
                    phase,
                    "running",
                    targetAnchor,
                    sheetName));

                var toolResult = await _toolExecutor.ExecuteToolDirectAsync(
                    toolName,
                    argsObj,
                    approvalId: null,
                    ct: ct,
                    deferCommit: true);

                var stepSnapshotJson = ExtractSnapshotJson(toolResult);
                if (!string.IsNullOrWhiteSpace(stepSnapshotJson))
                {
                    lastDeferredSnapshotJson = stepSnapshotJson;
                    if (argsObj["commit_message"]?.GetValue<string>() is { Length: > 0 } cm)
                    {
                        lastDeferredCommitSummary = cm.Trim();
                    }
                }

                var resultText = StripSnapshotFromToolText(ExtractCallToolText(toolResult));

                // Check SEP-2322 approval gate pause
                var pendingApproval = TryExtractPendingApproval(toolResult, toolName, argsObj.ToJsonString());
                if (pendingApproval is not null)
                {
                    var partialCommitId = await FlushDeferredCommitIfAnyAsync(
                        request,
                        lastDeferredSnapshotJson,
                        lastUserPrompt,
                        lastDeferredCommitSummary,
                        steps,
                        ct);

                    var pendingStep = new ChatStepDto(
                        toolName,
                        friendlyLabel,
                        "pending_approval",
                        pendingApproval.Summary,
                        TargetAnchor: targetAnchor,
                        Phase: phase,
                        SheetName: sheetName);
                    steps.Add(pendingStep);

                    await onEvent(ChatStreamEvent.ToolComplete(callId, pendingStep));
                    await onEvent(ChatStreamEvent.CanvasMotion(
                        toolName,
                        friendlyLabel,
                        phase,
                        "pending_approval",
                        targetAnchor,
                        sheetName));

                    var approvalReply = isEnglish
                        ? $"This high-impact operation requires your confirmation before continuing: {pendingApproval.Summary}"
                        : $"这项操作影响较大，需要您的确认后才能继续：{pendingApproval.Summary}";
                    await onEvent(ChatStreamEvent.TextDelta(approvalReply));

                    var approvalResp = new ChatResponse(
                        approvalReply,
                        steps,
                        pendingApproval,
                        BeforeCommitId: beforeCommitId,
                        FinalCommitId: partialCommitId);
                    await onEvent(ChatStreamEvent.ApprovalRequired(approvalResp));
                    await onEvent(ChatStreamEvent.Done(approvalResp));
                    return approvalResp;
                }

                var completedStep = new ChatStepDto(
                    toolName,
                    friendlyLabel,
                    toolResult.IsError == true ? "error" : "done",
                    toolResult.IsError == true ? Truncate(resultText, 120) : null,
                    TargetAnchor: targetAnchor,
                    Phase: phase,
                    CommitId: ExtractCommitId(toolResult),
                    SheetName: sheetName,
                    SnapshotJson: stepSnapshotJson);
                steps.Add(completedStep);

                await onEvent(ChatStreamEvent.ToolComplete(callId, completedStep));
                await onEvent(ChatStreamEvent.CanvasMotion(
                    completedStep.ToolName,
                    completedStep.FriendlyLabel,
                    completedStep.Phase ?? phase,
                    completedStep.Status,
                    completedStep.TargetAnchor,
                    completedStep.SheetName,
                    completedStep.SnapshotJson,
                    completedStep.CommitId));

                conversation.Add(new JsonObject
                {
                    ["role"] = "tool",
                    ["tool_call_id"] = callId,
                    ["content"] = Truncate(resultText, 16_000)
                });
            }
        }

        var endCommitId = await FlushDeferredCommitIfAnyAsync(
            request,
            lastDeferredSnapshotJson,
            lastUserPrompt,
            lastDeferredCommitSummary,
            steps,
            ct);

        var maxRoundsReply = isEnglish
            ? "Completed multi-step processing. Please inspect the updated document."
            : "已完成多步处理，请在文档中查看当前结果。";
        await onEvent(ChatStreamEvent.TextDelta(maxRoundsReply));
        var endResp = new ChatResponse(maxRoundsReply, steps, BeforeCommitId: beforeCommitId, FinalCommitId: endCommitId);
        await onEvent(ChatStreamEvent.Done(endResp));
        return endResp;
    }

    private static async Task<(string Content, JsonArray ToolCalls, bool EmittedAnyDelta)> ReadUpstreamRoundAsync(
        HttpResponseMessage httpResp,
        Func<ChatStreamEvent, ValueTask> onEvent,
        CancellationToken ct)
    {
        var mediaType = httpResp.Content.Headers.ContentType?.MediaType ?? string.Empty;
        if (!mediaType.Contains("text/event-stream", StringComparison.OrdinalIgnoreCase))
        {
            var rawBody = await httpResp.Content.ReadAsStringAsync(ct);
            var root = JsonNode.Parse(rawBody)?.AsObject()
                ?? throw new InvalidOperationException("模型服务返回了空响应。");
            var messageNode = root["choices"]?[0]?["message"]?.AsObject()
                ?? throw new InvalidOperationException("模型响应缺少 choices[0].message。");

            var content = messageNode["content"]?.GetValue<string>() ?? string.Empty;
            var toolCalls = messageNode["tool_calls"]?.AsArray() is { } tcArr
                ? tcArr.DeepClone().AsArray()
                : new JsonArray();

            var emitted = false;
            if (toolCalls.Count == 0 && !string.IsNullOrEmpty(content))
            {
                await onEvent(ChatStreamEvent.TextDelta(content));
                emitted = true;
            }

            return (content, toolCalls, emitted);
        }

        var contentBuilder = new StringBuilder();
        var toolCallBuilders = new SortedDictionary<int, (string Id, StringBuilder Name, StringBuilder Args)>();
        var emittedAnyDelta = false;

        await using var stream = await httpResp.Content.ReadAsStreamAsync(ct);
        using var reader = new StreamReader(stream, Utf8NoBom, detectEncodingFromByteOrderMarks: true, bufferSize: 4096, leaveOpen: false);

        while (!ct.IsCancellationRequested)
        {
            var line = await reader.ReadLineAsync(ct);
            if (line is null) break;
            if (string.IsNullOrWhiteSpace(line) || line.StartsWith(':')) continue;
            if (!line.StartsWith("data:", StringComparison.OrdinalIgnoreCase)) continue;

            var data = line["data:".Length..].Trim();
            if (string.IsNullOrEmpty(data) || data == "[DONE]")
            {
                if (data == "[DONE]") break;
                continue;
            }

            JsonObject? chunk;
            try
            {
                chunk = JsonNode.Parse(data)?.AsObject();
            }
            catch (JsonException)
            {
                continue;
            }

            var delta = chunk?["choices"]?[0]?["delta"]?.AsObject();
            if (delta is null) continue;

            if (delta["content"]?.GetValue<string>() is { Length: > 0 } textChunk)
            {
                contentBuilder.Append(textChunk);
                await onEvent(ChatStreamEvent.TextDelta(textChunk));
                emittedAnyDelta = true;
            }

            if (delta["tool_calls"] is JsonArray deltaCalls)
            {
                foreach (var item in deltaCalls)
                {
                    if (item is not JsonObject tcDelta) continue;
                    var idx = tcDelta["index"]?.GetValue<int>() ?? toolCallBuilders.Count;
                    if (!toolCallBuilders.TryGetValue(idx, out var acc))
                    {
                        acc = (string.Empty, new StringBuilder(), new StringBuilder());
                    }

                    if (tcDelta["id"]?.GetValue<string>() is { Length: > 0 } id)
                    {
                        acc.Id = id;
                    }
                    var fn = tcDelta["function"]?.AsObject();
                    if (fn?["name"]?.GetValue<string>() is { Length: > 0 } fnName)
                    {
                        acc.Name.Append(fnName);
                    }
                    if (fn?["arguments"]?.GetValue<string>() is { Length: > 0 } fnArgs)
                    {
                        acc.Args.Append(fnArgs);
                    }
                    toolCallBuilders[idx] = acc;
                }
            }
        }

        var assembledCalls = new JsonArray();
        foreach (var (_, acc) in toolCallBuilders)
        {
            var fnName = acc.Name.ToString();
            if (string.IsNullOrWhiteSpace(fnName)) continue;
            assembledCalls.Add(new JsonObject
            {
                ["id"] = string.IsNullOrWhiteSpace(acc.Id) ? Guid.NewGuid().ToString("N")[..10] : acc.Id,
                ["type"] = "function",
                ["function"] = new JsonObject
                {
                    ["name"] = fnName,
                    ["arguments"] = acc.Args.Length > 0 ? acc.Args.ToString() : "{}"
                }
            });
        }

        return (contentBuilder.ToString(), assembledCalls, emittedAnyDelta);
    }

    private static string? SummarizeToolArgs(JsonObject argsObj)
    {
        var parts = new List<string>();
        foreach (var kv in argsObj)
        {
            if (kv.Key is "workspace_id" or "branch_id" or "document_id" or "snapshot_json" or "markdown_content")
            {
                continue;
            }
            if (kv.Value is null) continue;
            var raw = kv.Value is JsonValue ? kv.Value.ToString() : kv.Value.ToJsonString();
            if (string.IsNullOrWhiteSpace(raw)) continue;
            parts.Add($"{kv.Key}={Truncate(raw.Trim(), 36)}");
            if (parts.Count >= 3) break;
        }
        return parts.Count > 0 ? string.Join(", ", parts) : null;
    }

    private async Task<string?> FlushDeferredCommitIfAnyAsync(
        ChatRequest request,
        string? finalSnapshotJson,
        string userPrompt,
        string? lastCommitSummary,
        List<ChatStepDto> steps,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(finalSnapshotJson)) return null;

        var mutatingSteps = steps.Where(s => s.Phase == "executing" && s.Status == "done").ToList();
        var summary = BuildWholeTurnSummary(userPrompt, lastCommitSummary, mutatingSteps);

        var traceJson = JsonSerializer.Serialize(new
        {
            tool = "chat_turn",
            stepCount = mutatingSteps.Count,
            steps = mutatingSteps.Select(s => s.FriendlyLabel).ToList()
        }, JsonOptions);

        var commit = await _hotEngine.CommitAsync(
            request.WorkspaceId,
            request.BranchId,
            request.DocumentId,
            finalSnapshotJson,
            author: "agent:chat",
            message: summary,
            toolTraceJson: traceJson,
            ct: ct);

        return commit.Commit.CommitId;
    }

    private static string BuildWholeTurnSummary(string userPrompt, string? lastCommitSummary, List<ChatStepDto> mutatingSteps)
    {
        if (mutatingSteps.Count == 1 && !string.IsNullOrWhiteSpace(lastCommitSummary))
        {
            return Truncate(lastCommitSummary, 36);
        }

        if (!string.IsNullOrWhiteSpace(userPrompt))
        {
            var cleanPrompt = userPrompt
                .Replace("\r", " ")
                .Replace("\n", " ")
                .Trim()
                .TrimEnd('吗', '呢', '吧', '？', '?', '。', '!');
            if (cleanPrompt.StartsWith("帮我", StringComparison.Ordinal) ||
                cleanPrompt.StartsWith("请帮我", StringComparison.Ordinal) ||
                cleanPrompt.StartsWith("给我", StringComparison.Ordinal))
            {
                cleanPrompt = cleanPrompt.Replace("请帮我", "").Replace("帮我", "").Replace("给我", "").Trim();
            }
            if (cleanPrompt.Length >= 4)
            {
                return Truncate(cleanPrompt, 32);
            }
        }

        if (!string.IsNullOrWhiteSpace(lastCommitSummary))
        {
            return Truncate(lastCommitSummary, 36);
        }

        return mutatingSteps.Count > 0
            ? Truncate(string.Join("；", mutatingSteps.Take(2).Select(s => s.FriendlyLabel)), 36)
            : "完成文档更新";
    }

    private static string? ExtractSnapshotJson(CallToolResult result)
    {
        if (!result.StructuredContent.HasValue) return null;
        var root = result.StructuredContent.Value;
        if (root.ValueKind != JsonValueKind.Object) return null;
        if (root.TryGetProperty("snapshot_json", out var prop) && prop.ValueKind == JsonValueKind.String)
        {
            return prop.GetString();
        }
        return null;
    }

    private static string StripSnapshotFromToolText(string rawText)
    {
        if (string.IsNullOrWhiteSpace(rawText) || !rawText.Contains("snapshot_json", StringComparison.Ordinal))
        {
            return rawText;
        }
        try
        {
            if (JsonNode.Parse(rawText) is JsonObject obj && obj.ContainsKey("snapshot_json"))
            {
                obj.Remove("snapshot_json");
                return obj.ToJsonString();
            }
        }
        catch
        {
            // Keep original text if not JSON object
        }
        return rawText;
    }

    private static Uri BuildChatCompletionsUri(string rawBaseUrl)
    {
        var trimmed = rawBaseUrl.Trim().TrimEnd('/');
        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri) ||
            uri.Scheme is not ("http" or "https"))
        {
            throw new ArgumentException("模型接口地址（Base URL）必须以 http:// 或 https:// 开头。");
        }

        if (trimmed.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase))
        {
            return new Uri(trimmed);
        }

        return new Uri($"{trimmed}/chat/completions");
    }

    private static JsonArray ConvertMcpToolsToOpenAiTools(JsonArray mcpTools)
    {
        var list = new JsonArray();
        foreach (var item in mcpTools)
        {
            if (item is not JsonObject obj) continue;
            var name = obj["name"]?.GetValue<string>();
            if (string.IsNullOrWhiteSpace(name)) continue;

            list.Add(new JsonObject
            {
                ["type"] = "function",
                ["function"] = new JsonObject
                {
                    ["name"] = name,
                    ["description"] = obj["description"]?.GetValue<string>() ?? string.Empty,
                    ["parameters"] = obj["inputSchema"]?.DeepClone() ?? new JsonObject { ["type"] = "object" }
                }
            });
        }
        return list;
    }

    private SkillLoadResult? TryLoadActivatedSkill(string? explicitSkill, string lastUserPrompt)
    {
        if (_skillCatalog is null) return null;

        var candidate = !string.IsNullOrWhiteSpace(explicitSkill)
            ? explicitSkill.Trim()
            : ExtractLeadingSlashSkill(lastUserPrompt);
        if (string.IsNullOrWhiteSpace(candidate)) return null;

        try
        {
            var enabled = _skillCatalog.ListSkills(includeDisabled: false);
            if (!enabled.Any(s => string.Equals(s.Metadata.Name, candidate, StringComparison.OrdinalIgnoreCase)))
            {
                return null;
            }
            return _skillCatalog.LoadSkill(candidate);
        }
        catch (Exception ex) when (ex is ArgumentException or KeyNotFoundException or FileNotFoundException)
        {
            return null;
        }
    }

    private static string? ExtractLeadingSlashSkill(string prompt)
    {
        if (string.IsNullOrWhiteSpace(prompt) || prompt[0] != '/') return null;
        var span = prompt.AsSpan(1);
        var len = 0;
        while (len < span.Length && !char.IsWhiteSpace(span[len]))
        {
            len++;
        }
        return len > 0 ? span[..len].ToString() : null;
    }

    public string BuildSystemPrompt(string workspaceId, string branchId, string documentId, string[] activeKinds, string? locale = null)
    {
        var isEnglish = !string.IsNullOrWhiteSpace(locale) &&
            locale.Trim().StartsWith("en", StringComparison.OrdinalIgnoreCase);

        var skillSummaryBlock = BuildSkillCatalogSummary(activeKinds, isEnglish);
        var contributorBlock = BuildContributedPromptBlock(
            new AgentPromptContext(workspaceId, branchId, documentId, activeKinds, isEnglish));

        if (isEnglish)
        {
            var enKindLabel = string.Join(", ", activeKinds.Select(k => k switch
            {
                "excel" => "Spreadsheet",
                "word" => "Document",
                "pdf" => "PDF",
                "ppt" => "Presentation",
                _ => k
            }));

            return $"""
                You are a friendly, capable Office AI Assistant helping non-technical users work with spreadsheets, documents, PDFs, and presentations.
                Current context (pass these arguments when calling tools):
                - workspace_id: "{workspaceId}"
                - branch_id: "{branchId}"
                - document_id: "{documentId}"
                - Active document type: {enKindLabel}

                Communication guidelines:
                1. Respond in clear, natural English. Never expose raw JSON, internal tool names, protocol jargon, or commit hashes.
                2. Actively call the appropriate tools whenever the user asks to inspect, analyze, edit, highlight, or review the document; never fabricate data.
                3. Whenever calling a mutating tool, always provide commit_message with a concise 4–12 word English summary of what changed (e.g. "Add Total row with Q3/Q4 SUM formulas", "Revise paragraph 2 growth rate to 20%").
                4. After editing, summarize what you changed clearly and reassure the user that a version layer has been saved and can be restored anytime.{contributorBlock}{skillSummaryBlock}
                """;
        }

        var kindLabel = string.Join("、", activeKinds.Select(k => k switch
        {
            "excel" => "表格",
            "word" => "文档",
            "pdf" => "PDF",
            "ppt" => "演示文稿",
            _ => k
        }));

        return $"""
            你是一位专业、温和、高效的中文智能办公助手，直接帮助非专业用户处理表格、文档、PDF 与演示文稿。
            当前上下文（调用工具时请使用这些参数）：
            - workspace_id: "{workspaceId}"
            - branch_id: "{branchId}"
            - document_id: "{documentId}"
            - 当前打开类型: {kindLabel}

            沟通原则：
            1. 面向普通办公用户，用简洁自然的中文回答；不要向用户展示 JSON、工具名、技术协议名或提交哈希。
            2. 当用户让你查看、分析、修改、高亮或审阅当前文档时，主动调用合适的工具，不要凭空编造数据。
            3. 每次调用会修改文档的工具时，必须填写 commit_message 参数，用一句 8～24 字的中文小总结清晰概括本次改了什么（例如“新增合计行并计算 Q3/Q4 总额”、“将第 2 段增长率修订为 20%”、“在第 1 页高亮标出云算力风险”），严禁留空或只写“AI 自动更新”。
            4. 修改文档后，清晰概括你改了哪些内容，并告知已自动保存历史版本，随时可以撤销恢复。{contributorBlock}{skillSummaryBlock}
            """;
    }

    private string BuildContributedPromptBlock(AgentPromptContext context)
    {
        if (_promptContributors.Count == 0) return string.Empty;

        var fragments = new List<string>();
        foreach (var contributor in _promptContributors)
        {
            var fragment = contributor.GetPromptFragment(context);
            if (!string.IsNullOrWhiteSpace(fragment))
            {
                fragments.Add(fragment.Trim());
            }
        }

        return fragments.Count == 0
            ? string.Empty
            : "\n\n" + string.Join("\n\n", fragments);
    }

    private string BuildSkillCatalogSummary(string[] activeKinds, bool isEnglish)
    {
        if (_skillCatalog is null) return string.Empty;
        var matching = _skillCatalog.ListSkills(activeKinds, includeDisabled: false);
        if (matching.Count == 0) return string.Empty;

        var sb = new StringBuilder();
        sb.AppendLine();
        sb.AppendLine();
        if (isEnglish)
        {
            sb.AppendLine("Available domain skills (call skill_load with the skill name when a task matches):");
            foreach (var skill in matching)
            {
                sb.Append("- ").Append(skill.Metadata.Name).Append(": ").AppendLine(skill.Metadata.Description);
            }
        }
        else
        {
            sb.AppendLine("可用领域技能（遇到对应任务时，请先调用 skill_load 加载完整流程）：");
            foreach (var skill in matching)
            {
                sb.Append("- ").Append(skill.Metadata.Name).Append("：").AppendLine(skill.Metadata.Description);
            }
        }

        return sb.ToString().TrimEnd();
    }

    private static JsonObject ParseArgsObject(string? rawJson)
    {
        if (string.IsNullOrWhiteSpace(rawJson)) return new JsonObject();
        try
        {
            return JsonNode.Parse(rawJson)?.AsObject() ?? new JsonObject();
        }
        catch
        {
            return new JsonObject();
        }
    }

    private static void EnsureDefaultScopeArgs(JsonObject argsObj, string workspaceId, string branchId, string documentId)
    {
        if (!argsObj.ContainsKey("workspace_id") || string.IsNullOrWhiteSpace(argsObj["workspace_id"]?.GetValue<string>()))
        {
            argsObj["workspace_id"] = workspaceId;
        }
        if (!argsObj.ContainsKey("branch_id") || string.IsNullOrWhiteSpace(argsObj["branch_id"]?.GetValue<string>()))
        {
            argsObj["branch_id"] = branchId;
        }
        if (!argsObj.ContainsKey("document_id") || string.IsNullOrWhiteSpace(argsObj["document_id"]?.GetValue<string>()))
        {
            argsObj["document_id"] = documentId;
        }
    }

    private static string ExtractCallToolText(CallToolResult result)
    {
        if (result.Content is null || result.Content.Count == 0) return "{}";
        var parts = result.Content
            .OfType<TextContentBlock>()
            .Select(b => b.Text)
            .Where(t => !string.IsNullOrEmpty(t));
        return string.Join("\n", parts);
    }

    private static PendingApprovalPromptDto? TryExtractPendingApproval(
        CallToolResult result,
        string toolName,
        string argumentsJson)
    {
        if (!result.StructuredContent.HasValue) return null;
        var root = result.StructuredContent.Value;
        if (root.ValueKind != JsonValueKind.Object) return null;
        if (!root.TryGetProperty("status", out var statusProp) ||
            !string.Equals(statusProp.GetString(), "input_required", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var approvalId = root.TryGetProperty("approval_id", out var idProp) ? idProp.GetString() ?? string.Empty : string.Empty;
        var reason = root.TryGetProperty("reason", out var rProp) ? rProp.GetString() ?? string.Empty : string.Empty;
        var summary = root.TryGetProperty("summary", out var sProp) ? sProp.GetString() ?? "高危操作确认" : "高危操作确认";
        if (string.IsNullOrWhiteSpace(approvalId)) return null;

        return new PendingApprovalPromptDto(approvalId, toolName, reason, summary, argumentsJson);
    }

    private static string? ExtractSheetName(JsonObject argsObj)
    {
        if (argsObj["new_sheet_name"]?.GetValue<string>() is { Length: > 0 } newName) return newName;
        if (argsObj["sheet_name"]?.GetValue<string>() is { Length: > 0 } sheetName) return sheetName;
        return null;
    }

    private static string DescribeToolFriendlyWithArgs(string toolName, JsonObject argsObj)
    {
        if (argsObj["commit_message"]?.GetValue<string>() is { Length: > 0 } cm)
        {
            return Truncate(cm.Trim(), 32);
        }

        var sheet = argsObj["sheet_name"]?.GetValue<string>();
        if (toolName == "excel_modify_structure")
        {
            var action = argsObj["action"]?.GetValue<string>()?.ToLowerInvariant();
            var newName = argsObj["new_sheet_name"]?.GetValue<string>();
            var targetName = argsObj["target_sheet_name"]?.GetValue<string>();
            var range = argsObj["range_a1"]?.GetValue<string>();
            return action switch
            {
                "add_sheet" => $"新建工作表「{newName ?? sheet ?? "新工作表"}」",
                "copy_sheet" => $"复制工作表「{sheet ?? "当前表"}」为「{targetName ?? newName ?? "副本"}」",
                "delete_sheet" => $"删除工作表「{sheet ?? "当前表"}」",
                "rename_sheet" => $"重命名工作表为「{newName ?? sheet ?? ""}」",
                "merge_cells" => $"合并「{sheet ?? "当前表"}」{range ?? ""} 单元格",
                "unmerge_cells" => $"拆分「{sheet ?? "当前表"}」{range ?? ""} 合并单元格",
                "insert_rows" => $"在「{sheet ?? "当前表"}」插入行",
                "delete_rows" => $"在「{sheet ?? "当前表"}」删除行",
                "insert_columns" => $"在「{sheet ?? "当前表"}」插入列",
                "delete_columns" => $"在「{sheet ?? "当前表"}」删除列",
                "freeze_panes" => $"冻结「{sheet ?? "当前表"}」窗格",
                _ => DescribeToolFriendly(toolName)
            };
        }

        if (toolName == "excel_write_table")
        {
            var rowCount = argsObj["rows"] is JsonArray arr ? arr.Count : 0;
            return $"向「{sheet ?? "当前表"}」写入结构化数据表（{rowCount} 行）";
        }

        if (toolName == "excel_transform_range")
        {
            var op = argsObj["operation"]?.GetValue<string>()?.ToLowerInvariant();
            var range = argsObj["range_a1"]?.GetValue<string>() ?? "";
            return op switch
            {
                "sort" => $"对「{sheet ?? "当前表"}」{range} 排序",
                "deduplicate" => $"对「{sheet ?? "当前表"}」{range} 去重",
                "fill_down" => $"对「{sheet ?? "当前表"}」{range} 向下填充",
                "clear_contents" => $"清空「{sheet ?? "当前表"}」{range} 内容",
                "auto_fit_columns" => $"自适应「{sheet ?? "当前表"}」{range} 列宽",
                _ => DescribeToolFriendly(toolName)
            };
        }

        if (toolName == "excel_apply_edits")
        {
            var count = argsObj["edits"] is JsonArray arr ? arr.Count : 0;
            var anchor = ExtractTargetAnchor(toolName, argsObj);
            if (!string.IsNullOrWhiteSpace(sheet))
            {
                return count > 0
                    ? $"更新「{sheet}」{count} 处单元格{(string.IsNullOrWhiteSpace(anchor) ? "" : $"（{anchor}）")}"
                    : $"更新「{sheet}」内容";
            }
        }

        if (toolName == "excel_read_range" && !string.IsNullOrWhiteSpace(sheet))
        {
            var range = argsObj["range_a1"]?.GetValue<string>();
            return $"读取「{sheet}」{range ?? ""}";
        }

        return DescribeToolFriendly(toolName);
    }

    private static string DescribeToolFriendly(string toolName) => toolName switch
    {
        "workspace_list_documents" => "查看工作区文档列表",
        "workspace_focus_viewport" => "定位到目标区域",
        "git_checkpoint_or_branch" => "保存历史版本 / 管理方案",
        "git_diff_and_rollback" => "对比或恢复历史版本",
        "excel_inspect_workbook" => "了解表格结构",
        "excel_read_range" => "读取表格数据",
        "excel_apply_edits" => "更新表格内容与格式",
        "excel_modify_structure" => "调整表格行列结构",
        "excel_manage_visuals" => "设置条件格式与数据校验",
        "excel_audit_formulas" => "检查表格公式",
        "word_inspect_outline" => "阅读文档大纲",
        "word_read_blocks" => "阅读文档段落",
        "word_propose_edit" => "提出文档修订建议",
        "word_manage_comments" => "添加审阅批注",
        "word_resolve_revisions" => "处理修订记录",
        "pdf_inspect_structure" => "分析 PDF 目录与安全状态",
        "pdf_read_pages" => "阅读 PDF 页面内容",
        "pdf_annotate_and_highlight" => "在 PDF 上添加高亮批注",
        "pdf_fill_form_or_organize" => "填写表单或整理页面",
        "ppt_inspect_deck" => "了解演示文稿结构",
        "ppt_read_slide" => "阅读幻灯片内容",
        "ppt_edit_slide_content" => "编辑幻灯片与备注",
        "ppt_manage_slides" => "调整幻灯片页面",
        "ppt_audit_layout" => "检查幻灯片排版",
        "excel_query_and_aggregate" => "筛选与聚合统计表格数据",
        "excel_search_and_replace" => "批量查找替换表格内容",
        "excel_write_table" => "写入结构化数据表与汇总行",
        "excel_transform_range" => "执行区域排序/去重/填充/列宽优化",
        "word_search_and_replace" => "修订模式批量查找替换",
        "word_insert_structure" => "插入文档章节与表格",
        "word_format_blocks" => "排版与样式调整",
        "word_manage_table" => "编辑文档表格",
        "word_manage_sections" => "文档版面与批注管理",
        "word_insert_media" => "插入文档图片",
        "pdf_search_text" => "全文检索 PDF 内容",
        "pdf_extract_tables" => "提取 PDF 结构化表格",
        "pdf_export_baked" => "烘焙导出实体 PDF",
        "pdf_manage_pages" => "执行 PDF 页面工程操作",
        "pdf_inspect_forms" => "读取 PDF 表单字段",
        "pdf_render_page_image" => "渲染 PDF 页面图像",
        "ppt_read_slides_batch" => "批量读取多页幻灯片",
        "ppt_search_and_replace" => "全稿批量查找替换",
        "ppt_create_slide" => "基于母版新建幻灯片",
        "ppt_manage_shapes" => "编辑幻灯片形状与布局",
        "ppt_manage_media" => "插入或替换幻灯片图片",
        "ppt_manage_tables_and_charts" => "编辑幻灯片表格与图表",
        "skill_list" => "浏览可用技能列表",
        "skill_load" => "加载领域技能流程",
        _ => "执行文档操作"
    };

    private static string? ExtractTargetAnchor(string toolName, JsonObject argsObj)
    {
        if (argsObj["range_a1"]?.GetValue<string>() is { Length: > 0 } rangeA1) return rangeA1;
        if (argsObj["trace_cell_a1"]?.GetValue<string>() is { Length: > 0 } traceCellA1) return traceCellA1;
        if (argsObj["start_a1"]?.GetValue<string>() is { Length: > 0 } startA1) return startA1;
        if (argsObj["anchor"]?.GetValue<string>() is { Length: > 0 } anchor) return anchor;
        if (argsObj["block_id"]?.GetValue<string>() is { Length: > 0 } blockId) return blockId;
        if (argsObj["shape_id"]?.GetValue<string>() is { Length: > 0 } shapeId) return shapeId;
        if (argsObj["edits"] is JsonArray edits && edits.Count > 0 && edits[0]?["a1"]?.GetValue<string>() is { Length: > 0 } firstA1)
        {
            var lastA1 = edits[^1]?["a1"]?.GetValue<string>();
            return string.IsNullOrWhiteSpace(lastA1) || lastA1 == firstA1 ? firstA1 : $"{firstA1}:{lastA1}";
        }
        if (argsObj["page_number"] is not null) return $"第 {argsObj["page_number"]} 页";
        if (argsObj["slide_number"] is not null) return $"第 {argsObj["slide_number"]} 页幻灯片";
        return toolName.StartsWith("excel_", StringComparison.Ordinal) ? "A1:D6" : null;
    }

    private static string InferToolPhase(string toolName) =>
        toolName.Contains("inspect", StringComparison.Ordinal) ||
        toolName.Contains("read", StringComparison.Ordinal) ||
        toolName.Contains("audit", StringComparison.Ordinal) ||
        toolName.Contains("list", StringComparison.Ordinal)
            ? "reading"
            : "executing";

    private static string? ExtractCommitId(CallToolResult result)
    {
        if (!result.StructuredContent.HasValue) return null;
        var root = result.StructuredContent.Value;
        if (root.ValueKind != JsonValueKind.Object) return null;
        if (root.TryGetProperty("commit_id", out var cid) && cid.ValueKind == JsonValueKind.String)
        {
            return cid.GetString();
        }
        return null;
    }

    private static string Truncate(string s, int maxLen) =>
        s.Length <= maxLen ? s : s[..maxLen] + "...";

    private async Task<HttpResponseMessage> SendChatRequestResilientAsync(
        Uri endpoint,
        string? apiKey,
        string payloadJson,
        string? locale,
        CancellationToken ct,
        HttpCompletionOption completionOption = HttpCompletionOption.ResponseContentRead)
    {
        HttpRequestMessage BuildRequest()
        {
            var req = new HttpRequestMessage(HttpMethod.Post, endpoint)
            {
                Version = HttpVersion.Version11,
                VersionPolicy = HttpVersionPolicy.RequestVersionOrLower
            };
            if (!string.IsNullOrWhiteSpace(apiKey))
            {
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey.Trim());
            }
            req.Content = new StringContent(payloadJson, Utf8NoBom, "application/json");
            return req;
        }

        Exception? lastEx = null;

        // 1. Default route (respects system proxy) with 1 quick retry for transient proxy/TLS reset
        for (var attempt = 0; attempt < 2; attempt++)
        {
            try
            {
                using var req = BuildRequest();
                return await _http.SendAsync(req, completionOption, ct);
            }
            catch (HttpRequestException ex) when (!ct.IsCancellationRequested)
            {
                lastEx = ex;
                if (attempt == 0)
                {
                    await Task.Delay(250, ct);
                }
            }
        }

        // 2. Fallback to direct connection (bypassing local proxy while still enforcing strict TLS validation)
        try
        {
            using var directReq = BuildRequest();
            return await _directHttp.SendAsync(directReq, completionOption, ct);
        }
        catch (HttpRequestException ex) when (!ct.IsCancellationRequested)
        {
            lastEx = ex;
        }

        var innerMsg = lastEx?.InnerException?.Message ?? lastEx?.Message ?? "Unknown network error";
        var isEnglish = !string.IsNullOrWhiteSpace(locale) &&
            locale.Trim().StartsWith("en", StringComparison.OrdinalIgnoreCase);

        var friendly = isEnglish
            ? $"Unable to connect to model API ({endpoint.Host}): {innerMsg}. Please check your network/proxy settings or Base URL."
            : $"无法安全连接到模型接口（{endpoint.Host}）：{innerMsg}。请检查本机代理（如 7890 端口规则）或接口地址配置。";

        throw new InvalidOperationException(friendly, lastEx);
    }

    public void Dispose()
    {
        _http.Dispose();
        _directHttp.Dispose();
    }
}

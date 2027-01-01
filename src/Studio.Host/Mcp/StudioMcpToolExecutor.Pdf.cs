using System.Text.Json;
using ModelContextProtocol.Protocol;
using Studio.Host.Adapters.Pdf;

namespace Studio.Host.Mcp;

public sealed partial class StudioMcpToolExecutor
{
    private async Task<CallToolResult?> TryExecutePdfDeepToolAsync(
        string toolName,
        string workspaceId,
        string branchId,
        string documentId,
        JsonElement args,
        string approvalId,
        CancellationToken ct)
    {
        switch (toolName)
        {
            case "pdf_export_baked":
            {
                var baked = await RequirePdfStore().ExportBakedAsync(documentId, ct);
                return OkResult(baked);
            }

            case "pdf_inspect_forms":
            {
                var forms = await RequirePdfStore().InspectFormsAsync(documentId, ct);
                return OkResult(forms);
            }

            case "pdf_manage_pages":
            {
                var action = GetRequiredString(args, "action").Trim().ToLowerInvariant();
                var overwrite = args.TryGetProperty("overwrite", out var owProp) && owProp.ValueKind == JsonValueKind.True;

                if (action == "redact" || overwrite)
                {
                    var rawArgs = args.GetRawText();
                    var approved = !string.IsNullOrWhiteSpace(approvalId) &&
                                   _approvalGate.TryConsumeApproved(approvalId, toolName, rawArgs, out _);
                    if (!approved)
                    {
                        var reason = action == "redact" ? "destructive_pdf_redaction" : "destructive_pdf_overwrite";
                        var summary = action == "redact"
                            ? $"Apply physical redaction masks on PDF '{documentId}'"
                            : $"Overwrite PDF '{documentId}' with action '{action}'";
                        var ticket = _approvalGate.CreatePending(
                            workspaceId,
                            documentId,
                            toolName,
                            reason,
                            summary,
                            rawArgs);

                        await _bridge.TryPushEventAsync(workspaceId, "approval_requested", ticket, ct);
                        return ApprovalRequiredResult(ticket);
                    }
                }

                List<string>? sourceIds = null;
                if (args.TryGetProperty("source_document_ids", out var srcProp) && srcProp.ValueKind == JsonValueKind.Array)
                {
                    sourceIds = srcProp.EnumerateArray()
                        .Where(e => e.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(e.GetString()))
                        .Select(e => e.GetString()!.Trim())
                        .ToList();
                }

                List<int>? pages = null;
                if (args.TryGetProperty("pages", out var pProp) && pProp.ValueKind == JsonValueKind.Array)
                {
                    pages = pProp.EnumerateArray()
                        .Where(e => e.ValueKind == JsonValueKind.Number && e.TryGetInt32(out _))
                        .Select(e => e.GetInt32())
                        .ToList();
                }

                List<PdfRedactRegion>? redactRegions = null;
                if (args.TryGetProperty("redact_regions", out var rrProp) && rrProp.ValueKind == JsonValueKind.Array)
                {
                    redactRegions = [];
                    foreach (var item in rrProp.EnumerateArray())
                    {
                        if (item.ValueKind != JsonValueKind.Object) continue;
                        if (!item.TryGetProperty("page_number", out var pnProp) || !pnProp.TryGetInt32(out var pn)) continue;
                        if (!item.TryGetProperty("bbox", out var bbProp) || bbProp.ValueKind != JsonValueKind.Object) continue;

                        var bbox = new NormalizedBBox(
                            bbProp.GetProperty("x0").GetDouble(),
                            bbProp.GetProperty("y0").GetDouble(),
                            bbProp.GetProperty("x1").GetDouble(),
                            bbProp.GetProperty("y1").GetDouble());
                        redactRegions.Add(new PdfRedactRegion(pn, bbox, GetNullableString(item, "label")));
                    }
                }

                var req = new PdfManagePagesRequest(
                    Action: action,
                    SourceDocumentIds: sourceIds,
                    Pages: pages,
                    SplitRanges: GetNullableString(args, "split_ranges"),
                    RotateDegrees: args.TryGetProperty("rotate_degrees", out var rdProp) && rdProp.TryGetInt32(out var rdVal) ? rdVal : 90,
                    WatermarkText: GetNullableString(args, "watermark_text"),
                    WatermarkOpacity: args.TryGetProperty("watermark_opacity", out var woProp) && woProp.TryGetDouble(out var woVal) ? woVal : 0.2,
                    RedactRegions: redactRegions,
                    OutputDocumentId: GetNullableString(args, "output_document_id"),
                    Overwrite: overwrite,
                    Author: GetOptionalString(args, "author", "agent:mcp"));

                var commitMessage = GetNullableString(args, "commit_message");
                var managed = await RequirePdfStore().ManagePagesAsync(workspaceId, branchId, documentId, req, commitMessage, ct);

                if (action != "split")
                {
                    var nextOverlay = await RequirePdfStore().GetOverlayStateAsync(managed.DocumentId, ct);
                    await _bridge.TryPushEventAsync(
                        workspaceId,
                        "pdf_render_overlay",
                        new { documentId = managed.DocumentId, overlay = nextOverlay },
                        ct);
                }

                return OkResult(managed);
            }

            case "pdf_render_page_image":
            {
                var pageNumber = args.TryGetProperty("page_number", out var pProp) && pProp.TryGetInt32(out var pv)
                    ? Math.Max(1, pv)
                    : 1;

                try
                {
                    var rpcRes = await _bridge.InvokeAsync(
                        workspaceId,
                        "pdf_render_page_image",
                        args,
                        TimeSpan.FromSeconds(15),
                        ct);

                    if (!rpcRes.Ok || !rpcRes.Result.HasValue)
                    {
                        return OkResult(new PdfRenderPageImageResult(
                            Status: "canvas_unavailable",
                            PageNumber: pageNumber,
                            ImageBase64: null,
                            MimeType: null,
                            WidthPx: null,
                            HeightPx: null,
                            FallbackHint: rpcRes.Error ?? "Open the PDF in Studio browser UI or use pdf_read_pages / pdf_extract_tables instead."));
                    }

                    var el = rpcRes.Result.Value;
                    var status = el.TryGetProperty("status", out var stProp) && stProp.ValueKind == JsonValueKind.String
                        ? stProp.GetString() ?? "ok"
                        : "ok";

                    return OkResult(new PdfRenderPageImageResult(
                        Status: status,
                        PageNumber: el.TryGetProperty("page_number", out var pn) && pn.TryGetInt32(out var pnv) ? pnv : pageNumber,
                        ImageBase64: el.TryGetProperty("image_base64", out var ib) && ib.ValueKind == JsonValueKind.String ? ib.GetString() : null,
                        MimeType: el.TryGetProperty("mime_type", out var mt) && mt.ValueKind == JsonValueKind.String ? mt.GetString() : "image/png",
                        WidthPx: el.TryGetProperty("width_px", out var wp) && wp.TryGetInt32(out var wpv) ? wpv : null,
                        HeightPx: el.TryGetProperty("height_px", out var hp) && hp.TryGetInt32(out var hpv) ? hpv : null,
                        FallbackHint: el.TryGetProperty("fallback_hint", out var fh) && fh.ValueKind == JsonValueKind.String ? fh.GetString() : null));
                }
                catch (InvalidOperationException)
                {
                    return OkResult(new PdfRenderPageImageResult(
                        Status: "canvas_unavailable",
                        PageNumber: pageNumber,
                        ImageBase64: null,
                        MimeType: null,
                        WidthPx: null,
                        HeightPx: null,
                        FallbackHint: "Open the PDF in Studio browser UI or use pdf_read_pages / pdf_extract_tables instead."));
                }
            }

            default:
                return null;
        }
    }
}

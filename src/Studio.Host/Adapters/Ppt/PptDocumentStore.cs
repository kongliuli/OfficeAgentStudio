using System.Collections.Concurrent;
using System.IO.Compression;
using System.Text.Json;
using Studio.Core.GitEngine;
using Studio.Core.Security;

namespace Studio.Host.Adapters.Ppt;

public sealed class PptDocumentStore
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly string _docsRoot;
    private readonly string _mediaCacheRoot;
    private readonly OpenXmlPptEngine _engine;
    private readonly SqliteHotSnapshotEngine _hotEngine;
    private readonly NativeGitColdRepository _coldRepo;
    private readonly DocumentLockRegistry _locks;
    private readonly ConcurrentDictionary<string, (long Ticks, long Length, PptDeckProjection Projection)> _projectionCache = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _mediaExtractLocks = new(StringComparer.Ordinal);

    public PptDocumentStore(
        string docsRoot,
        OpenXmlPptEngine engine,
        SqliteHotSnapshotEngine hotEngine,
        NativeGitColdRepository coldRepo,
        DocumentLockRegistry? locks = null)
    {
        _docsRoot = Path.GetFullPath(docsRoot);
        _mediaCacheRoot = Path.Combine(_docsRoot, ".media-cache");
        Directory.CreateDirectory(_docsRoot);
        Directory.CreateDirectory(_mediaCacheRoot);
        _engine = engine;
        _hotEngine = hotEngine;
        _coldRepo = coldRepo;
        _locks = locks ?? DocumentLockRegistry.Shared;
    }

    private Task<IDisposable> AcquireDocLockAsync(string documentId, CancellationToken ct) =>
        _locks.AcquireAsync($"ppt:{documentId}", ct);

    public string ResolvePptxPath(string documentId, bool createSampleIfMissing = true)
    {
        ValidateDocumentId(documentId);
        var path = DocumentIdGuard.ResolveSafePath(_docsRoot, $"{documentId}.pptx");
        if (createSampleIfMissing && !File.Exists(path))
        {
            var tmp = $"{path}.{Guid.NewGuid():N}.tmp";
            try
            {
                OpenXmlPptEngine.CreateDefaultSampleDeck(tmp);
                File.Move(tmp, path, overwrite: true);
            }
            catch
            {
                DocumentIdGuard.TryDeleteFile(tmp);
                throw;
            }
        }
        return path;
    }

    public async Task<byte[]> ReadBytesAsync(string documentId, bool createSampleIfMissing = true, CancellationToken ct = default)
    {
        ValidateDocumentId(documentId);
        using var _ = await AcquireDocLockAsync(documentId, ct);
        var path = ResolvePptxPath(documentId, createSampleIfMissing);
        return await File.ReadAllBytesAsync(path, ct);
    }

    public async Task<(string FilePath, string ContentType)?> TryResolveCachedMediaFileAsync(
        string documentId,
        string partPath,
        CancellationToken ct = default)
    {
        ValidateDocumentId(documentId);
        var normalized = (partPath ?? string.Empty).Replace('\\', '/').TrimStart('/');
        if (!normalized.StartsWith("ppt/media/", StringComparison.OrdinalIgnoreCase) ||
            normalized.Contains("..", StringComparison.Ordinal))
        {
            throw new ArgumentException($"Invalid PPT media part path '{partPath}'.", nameof(partPath));
        }

        var fileName = normalized["ppt/media/".Length..];
        if (string.IsNullOrWhiteSpace(fileName) || fileName.Contains('/') || fileName.Contains('\\'))
        {
            throw new ArgumentException($"Invalid PPT media file name '{partPath}'.", nameof(partPath));
        }

        var pptxPath = ResolvePptxPath(documentId, createSampleIfMissing: false);
        if (!File.Exists(pptxPath)) return null;

        var info = new FileInfo(pptxPath);
        var versionKey = $"{documentId}_{info.LastWriteTimeUtc.Ticks}_{info.Length}";
        var cacheDir = Path.Combine(_mediaCacheRoot, versionKey);
        var doneMarker = Path.Combine(cacheDir, ".ready");
        var targetFile = DocumentIdGuard.ResolveSafePath(cacheDir, fileName);

        if (!File.Exists(doneMarker))
        {
            var extractLock = _mediaExtractLocks.GetOrAdd(documentId, static _ => new SemaphoreSlim(1, 1));
            await extractLock.WaitAsync(ct);
            try
            {
                if (!File.Exists(doneMarker))
                {
                    Directory.CreateDirectory(cacheDir);
                    await using var fs = new FileStream(pptxPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 131_072, useAsync: true);
                    using var zip = new ZipArchive(fs, ZipArchiveMode.Read);
                    foreach (var entry in zip.Entries)
                    {
                        var norm = entry.FullName.Replace('\\', '/');
                        if (!norm.StartsWith("ppt/media/", StringComparison.OrdinalIgnoreCase) || string.IsNullOrEmpty(entry.Name))
                        {
                            continue;
                        }
                        var safeDest = DocumentIdGuard.ResolveSafePath(cacheDir, Path.GetFileName(norm));
                        await using var entryStream = entry.Open();
                        await using var outStream = new FileStream(safeDest, FileMode.Create, FileAccess.Write, FileShare.Read, 65_536, useAsync: true);
                        await ArchiveSafetyGuard.CopyToBoundedAsync(entryStream, outStream, maxBytes: 30L * 1024 * 1024, ct: ct);
                    }
                    await File.WriteAllTextAsync(doneMarker, "ok", ct);

                    // Cleanup stale cache directories for this document
                    foreach (var dir in Directory.GetDirectories(_mediaCacheRoot, $"{documentId}_*"))
                    {
                        if (!string.Equals(Path.GetFullPath(dir), Path.GetFullPath(cacheDir), StringComparison.OrdinalIgnoreCase))
                        {
                            try { Directory.Delete(dir, recursive: true); } catch { /* ignore cleanup race */ }
                        }
                    }
                }
            }
            finally
            {
                extractLock.Release();
            }
        }

        if (!File.Exists(targetFile)) return null;
        return (targetFile, GetMediaContentType(fileName));
    }

    public async Task<(byte[] Bytes, string ContentType)?> ReadMediaPartAsync(
        string documentId,
        string partPath,
        CancellationToken ct = default)
    {
        var cached = await TryResolveCachedMediaFileAsync(documentId, partPath, ct);
        if (cached is null) return null;
        var bytes = await File.ReadAllBytesAsync(cached.Value.FilePath, ct);
        return (bytes, cached.Value.ContentType);
    }

    private static string GetMediaContentType(string fileName) =>
        Path.GetExtension(fileName).ToLowerInvariant() switch
        {
            ".jpg" or ".jpeg" => "image/jpeg",
            ".png" => "image/png",
            ".gif" => "image/gif",
            ".webp" => "image/webp",
            ".svg" => "image/svg+xml",
            ".bmp" => "image/bmp",
            _ => "application/octet-stream"
        };

    public async Task<PptDeckOutlineResult> InspectDeckAsync(string documentId, CancellationToken ct = default)
    {
        ValidateDocumentId(documentId);
        using var _ = await AcquireDocLockAsync(documentId, ct);
        var path = ResolvePptxPath(documentId);
        return _engine.InspectDeck(path);
    }

    public async Task<PptSlideDetail> ReadSlideAsync(string documentId, int slideNumber, CancellationToken ct = default)
    {
        ValidateDocumentId(documentId);
        using var _ = await AcquireDocLockAsync(documentId, ct);
        var path = ResolvePptxPath(documentId);
        return _engine.ReadSlide(path, slideNumber);
    }

    public async Task<PptDeckProjection> GetProjectionAsync(string documentId, CancellationToken ct = default)
    {
        ValidateDocumentId(documentId);
        var path = ResolvePptxPath(documentId);
        var info = new FileInfo(path);
        if (_projectionCache.TryGetValue(documentId, out var cached) &&
            cached.Ticks == info.LastWriteTimeUtc.Ticks &&
            cached.Length == info.Length)
        {
            return cached.Projection;
        }

        using var _ = await AcquireDocLockAsync(documentId, ct);
        info.Refresh();
        if (_projectionCache.TryGetValue(documentId, out cached) &&
            cached.Ticks == info.LastWriteTimeUtc.Ticks &&
            cached.Length == info.Length)
        {
            return cached.Projection;
        }

        var projection = _engine.BuildProjection(path, documentId);
        _projectionCache[documentId] = (info.LastWriteTimeUtc.Ticks, info.Length, projection);
        return projection;
    }

    public async Task<PptAuditLayoutResult> AuditLayoutAsync(string documentId, CancellationToken ct = default)
    {
        ValidateDocumentId(documentId);
        using var _ = await AcquireDocLockAsync(documentId, ct);
        var path = ResolvePptxPath(documentId);
        return _engine.AuditLayout(path);
    }

    public async Task<PptReadSlidesBatchResult> ReadSlidesBatchAsync(
        string documentId,
        IReadOnlyList<int>? slideNumbers = null,
        int startSlide = 1,
        int? endSlide = null,
        bool includeNotes = true,
        CancellationToken ct = default)
    {
        ValidateDocumentId(documentId);
        using var _ = await AcquireDocLockAsync(documentId, ct);
        var path = ResolvePptxPath(documentId);
        return _engine.ReadSlidesBatch(path, slideNumbers, startSlide, endSlide, includeNotes);
    }

    public async Task<(PptSearchReplaceResult Result, PptMutationTrackReceipt? Track)> SearchAndReplaceAndTrackAsync(
        string workspaceId,
        string branchId,
        string documentId,
        string query,
        string? replaceWith,
        bool caseSensitive,
        bool dryRun,
        string author,
        string? commitMessage = null,
        CancellationToken ct = default)
    {
        ValidateDocumentId(documentId);
        using var _ = await AcquireDocLockAsync(documentId, ct);
        var path = ResolvePptxPath(documentId);

        if (dryRun)
        {
            var found = _engine.SearchAndReplace(path, query, replaceWith, caseSensitive, dryRun: true);
            return (found, null);
        }

        var staging = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.Copy(path, staging, overwrite: true);
            var result = _engine.SearchAndReplace(staging, query, replaceWith ?? string.Empty, caseSensitive, dryRun: false);
            if (result.TotalMatches == 0)
            {
                DocumentIdGuard.TryDeleteFile(staging);
                return (result, null);
            }

            var message = string.IsNullOrWhiteSpace(commitMessage)
                ? $"批量将「{query}」替换为「{replaceWith ?? ""}」（共 {result.TotalMatches} 处）"
                : commitMessage;

            var track = await RecordTracksLockedAsync(
                workspaceId,
                branchId,
                documentId,
                staging,
                string.IsNullOrWhiteSpace(author) ? "agent:mcp" : author,
                message,
                new { tool = "ppt_search_and_replace", query, replaceWith, result.TotalMatches, result.SlidesAffected },
                forceKeyframe: false,
                ct);

            File.Move(staging, path, overwrite: true);
            _projectionCache.TryRemove(documentId, out var _);
            return (result, track);
        }
        catch
        {
            DocumentIdGuard.TryDeleteFile(staging);
            throw;
        }
    }

    public async Task<PptMutationTrackReceipt> CheckpointAndTrackAsync(
        string workspaceId,
        string branchId,
        string documentId,
        string author,
        string message,
        CancellationToken ct = default)
    {
        ValidateDocumentId(documentId);
        using var _ = await AcquireDocLockAsync(documentId, ct);
        var path = ResolvePptxPath(documentId);
        return await RecordTracksLockedAsync(
            workspaceId,
            branchId,
            documentId,
            path,
            author,
            message,
            new { tool = "git_checkpoint_or_branch", action = "checkpoint" },
            forceKeyframe: true,
            ct);
    }

    public async Task<(PptEditSlideResult Edit, PptMutationTrackReceipt Track)> EditSlideAndTrackAsync(
        string workspaceId,
        string branchId,
        string documentId,
        PptEditSlideRequest request,
        string? commitMessage = null,
        CancellationToken ct = default)
    {
        ValidateDocumentId(documentId);
        using var _ = await AcquireDocLockAsync(documentId, ct);
        var path = ResolvePptxPath(documentId);
        var staging = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.Copy(path, staging, overwrite: true);
            var edit = _engine.EditSlideContent(staging, request);
            var message = string.IsNullOrWhiteSpace(commitMessage)
                ? edit.Action switch
                {
                    "update_notes" => $"更新第 {edit.SlideNumber} 页演讲者备注",
                    "insert_textbox" => $"在第 {edit.SlideNumber} 页新增文本框",
                    "update_table_cell" => $"更新第 {edit.SlideNumber} 页表格数据",
                    _ => $"更新第 {edit.SlideNumber} 页幻灯片内容"
                }
                : commitMessage;

            var track = await RecordTracksLockedAsync(
                workspaceId,
                branchId,
                documentId,
                staging,
                request.Author,
                message,
                new { tool = "ppt_edit_slide_content", edit.SlideNumber, edit.TargetId, edit.Action, warnings = edit.LayoutWarnings.Count },
                forceKeyframe: false,
                ct);

            File.Move(staging, path, overwrite: true);
            InvalidateCachesForDocument(documentId);
            return (edit, track);
        }
        catch
        {
            DocumentIdGuard.TryDeleteFile(staging);
            throw;
        }
    }

    public async Task<(PptManageSlidesResult Result, PptMutationTrackReceipt Track)> ManageSlidesAndTrackAsync(
        string workspaceId,
        string branchId,
        string documentId,
        PptManageSlidesRequest request,
        string? commitMessage = null,
        CancellationToken ct = default)
    {
        ValidateDocumentId(documentId);
        using var _ = await AcquireDocLockAsync(documentId, ct);
        var path = ResolvePptxPath(documentId);
        var staging = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.Copy(path, staging, overwrite: true);
            var result = _engine.ManageSlides(staging, request);
            var message = string.IsNullOrWhiteSpace(commitMessage)
                ? result.Action switch
                {
                    "clone_slide" => $"克隆模板页（共 {result.SlideCount} 页）",
                    "reorder_slides" => $"调整幻灯片顺序（共 {result.SlideCount} 页）",
                    "delete_slide" => $"删除幻灯片（剩余 {result.SlideCount} 页）",
                    _ => $"调整幻灯片结构（共 {result.SlideCount} 页）"
                }
                : commitMessage;

            var track = await RecordTracksLockedAsync(
                workspaceId,
                branchId,
                documentId,
                staging,
                request.Author,
                message,
                new { tool = "ppt_manage_slides", result.Action, result.SlideCount },
                forceKeyframe: false,
                ct);

            File.Move(staging, path, overwrite: true);
            InvalidateCachesForDocument(documentId);
            return (result, track);
        }
        catch
        {
            DocumentIdGuard.TryDeleteFile(staging);
            throw;
        }
    }

    public async Task<(PptCreateSlideResult Result, PptMutationTrackReceipt Track)> CreateSlideFromLayoutAndTrackAsync(
        string workspaceId,
        string branchId,
        string documentId,
        PptCreateSlideRequest request,
        string? commitMessage = null,
        CancellationToken ct = default)
    {
        ValidateDocumentId(documentId);
        using var _ = await AcquireDocLockAsync(documentId, ct);
        var path = ResolvePptxPath(documentId);
        var staging = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.Copy(path, staging, overwrite: true);
            var result = _engine.CreateSlideFromLayout(staging, request);
            var message = string.IsNullOrWhiteSpace(commitMessage)
                ? $"新建第 {result.SlideNumber} 页幻灯片（版式：{result.LayoutName}）"
                : commitMessage;

            var track = await RecordTracksLockedAsync(
                workspaceId,
                branchId,
                documentId,
                staging,
                request.Author,
                message,
                new { tool = "ppt_create_slide", result.SlideNumber, result.LayoutName, result.SlideCount },
                forceKeyframe: false,
                ct);

            File.Move(staging, path, overwrite: true);
            InvalidateCachesForDocument(documentId);
            return (result, track);
        }
        catch
        {
            DocumentIdGuard.TryDeleteFile(staging);
            throw;
        }
    }

    public async Task<(PptManageShapesResult Result, PptMutationTrackReceipt Track)> ManageShapesAndTrackAsync(
        string workspaceId,
        string branchId,
        string documentId,
        PptManageShapesRequest request,
        string? commitMessage = null,
        CancellationToken ct = default)
    {
        ValidateDocumentId(documentId);
        using var _ = await AcquireDocLockAsync(documentId, ct);
        var path = ResolvePptxPath(documentId);
        var staging = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.Copy(path, staging, overwrite: true);
            var result = _engine.ManageShapes(staging, request);
            var message = string.IsNullOrWhiteSpace(commitMessage)
                ? $"第 {result.SlideNumber} 页元素操作：{result.Action}"
                : commitMessage;

            var track = await RecordTracksLockedAsync(
                workspaceId,
                branchId,
                documentId,
                staging,
                request.Author,
                message,
                new { tool = "ppt_manage_shapes", result.SlideNumber, result.Action, result.TargetShapeId },
                forceKeyframe: false,
                ct);

            File.Move(staging, path, overwrite: true);
            InvalidateCachesForDocument(documentId);
            return (result, track);
        }
        catch
        {
            DocumentIdGuard.TryDeleteFile(staging);
            throw;
        }
    }

    public async Task<(PptManageMediaResult Result, PptMutationTrackReceipt Track)> ManageMediaAndTrackAsync(
        string workspaceId,
        string branchId,
        string documentId,
        PptManageMediaRequest request,
        string? commitMessage = null,
        CancellationToken ct = default)
    {
        ValidateDocumentId(documentId);
        using var _ = await AcquireDocLockAsync(documentId, ct);
        var path = ResolvePptxPath(documentId);
        var staging = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.Copy(path, staging, overwrite: true);
            var result = _engine.ManageMedia(staging, request);
            var message = string.IsNullOrWhiteSpace(commitMessage)
                ? $"第 {result.SlideNumber} 页媒体操作：{result.Action}（{result.ContentType}）"
                : commitMessage;

            var track = await RecordTracksLockedAsync(
                workspaceId,
                branchId,
                documentId,
                staging,
                request.Author,
                message,
                new { tool = "ppt_manage_media", result.SlideNumber, result.Action, result.ShapeId, result.MediaPartPath },
                forceKeyframe: false,
                ct);

            File.Move(staging, path, overwrite: true);
            InvalidateCachesForDocument(documentId);
            return (result, track);
        }
        catch
        {
            DocumentIdGuard.TryDeleteFile(staging);
            throw;
        }
    }

    public async Task<(PptManageTableOrChartResult Result, PptMutationTrackReceipt? Track)> ManageTableOrChartAndTrackAsync(
        string workspaceId,
        string branchId,
        string documentId,
        PptManageTableOrChartRequest request,
        string? commitMessage = null,
        CancellationToken ct = default)
    {
        ValidateDocumentId(documentId);
        using var _ = await AcquireDocLockAsync(documentId, ct);
        var path = ResolvePptxPath(documentId);

        if (string.Equals(request.Action, "read_chart", StringComparison.OrdinalIgnoreCase))
        {
            var readOnly = _engine.ManageTableOrChart(path, request);
            return (readOnly, null);
        }

        var staging = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.Copy(path, staging, overwrite: true);
            var result = _engine.ManageTableOrChart(staging, request);
            var message = string.IsNullOrWhiteSpace(commitMessage)
                ? $"第 {result.SlideNumber} 页表格/图表操作：{result.Action}"
                : commitMessage;

            var track = await RecordTracksLockedAsync(
                workspaceId,
                branchId,
                documentId,
                staging,
                request.Author,
                message,
                new { tool = "ppt_manage_tables_and_charts", result.SlideNumber, result.Action, result.TargetId },
                forceKeyframe: false,
                ct);

            File.Move(staging, path, overwrite: true);
            InvalidateCachesForDocument(documentId);
            return (result, track);
        }
        catch
        {
            DocumentIdGuard.TryDeleteFile(staging);
            throw;
        }
    }

    public async Task<PptManageThemeResult> GetThemeAsync(string documentId, CancellationToken ct = default)
    {
        ValidateDocumentId(documentId);
        using var _ = await AcquireDocLockAsync(documentId, ct);
        var path = ResolvePptxPath(documentId);
        return _engine.GetTheme(path);
    }

    public async Task<(PptManageThemeResult Result, PptMutationTrackReceipt? Track)> ManageThemeAndTrackAsync(
        string workspaceId,
        string branchId,
        string documentId,
        PptManageThemeRequest request,
        string? commitMessage = null,
        CancellationToken ct = default)
    {
        ValidateDocumentId(documentId);
        using var _ = await AcquireDocLockAsync(documentId, ct);
        var path = ResolvePptxPath(documentId);

        if (string.Equals(request.Action, "get", StringComparison.OrdinalIgnoreCase))
        {
            return (_engine.GetTheme(path), null);
        }

        var staging = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.Copy(path, staging, overwrite: true);
            var result = _engine.ManageTheme(staging, request);
            var themeLabel = result.AppliedPresetId ?? result.Theme.ThemeName ?? "Custom";
            var message = string.IsNullOrWhiteSpace(commitMessage)
                ? $"切换母版主题为「{themeLabel}」（更新 {result.SlidesUpdated} 页）"
                : commitMessage;

            var track = await RecordTracksLockedAsync(
                workspaceId,
                branchId,
                documentId,
                staging,
                string.IsNullOrWhiteSpace(request.Author) ? "agent:mcp" : request.Author,
                message,
                new
                {
                    tool = "ppt_manage_theme",
                    result.Action,
                    result.AppliedPresetId,
                    majorFont = result.Theme.MajorFont,
                    minorFont = result.Theme.MinorFont,
                    result.SlidesUpdated
                },
                forceKeyframe: false,
                ct);

            File.Move(staging, path, overwrite: true);
            InvalidateCachesForDocument(documentId);
            return (result, track);
        }
        catch
        {
            DocumentIdGuard.TryDeleteFile(staging);
            throw;
        }
    }

    public async Task<(PptGenerateDeckFromOutlineResult Result, PptMutationTrackReceipt Track)> GenerateDeckFromOutlineAndTrackAsync(
        string workspaceId,
        string branchId,
        string documentId,
        PptGenerateDeckFromOutlineRequest request,
        string? commitMessage = null,
        CancellationToken ct = default)
    {
        ValidateDocumentId(documentId);
        using var _ = await AcquireDocLockAsync(documentId, ct);
        var path = ResolvePptxPath(documentId);
        var staging = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.Copy(path, staging, overwrite: true);
            var result = _engine.GenerateDeckFromOutline(staging, request);
            var message = string.IsNullOrWhiteSpace(commitMessage)
                ? $"基于大纲一键生成《{result.DeckTitle}》（共 {result.GeneratedSlideCount} 页 · 主题 {result.AppliedThemeId}）"
                : commitMessage;

            var track = await RecordTracksLockedAsync(
                workspaceId,
                branchId,
                documentId,
                staging,
                string.IsNullOrWhiteSpace(request.Author) ? "agent:mcp" : request.Author,
                message,
                new
                {
                    tool = "ppt_generate_deck_from_outline",
                    result.DeckTitle,
                    result.AppliedThemeId,
                    result.GeneratedSlideCount,
                    result.SlideCount,
                    result.LayoutWarningCount
                },
                forceKeyframe: true,
                ct);

            File.Move(staging, path, overwrite: true);
            InvalidateCachesForDocument(documentId);
            return (result, track);
        }
        catch
        {
            DocumentIdGuard.TryDeleteFile(staging);
            throw;
        }
    }

    private void InvalidateCachesForDocument(string documentId)
    {
        _projectionCache.TryRemove(documentId, out _);
        try
        {
            foreach (var dir in Directory.GetDirectories(_mediaCacheRoot, $"{documentId}_*"))
            {
                try { Directory.Delete(dir, recursive: true); } catch { /* ignore cleanup race */ }
            }
        }
        catch
        {
            // Ignore cache cleanup errors
        }
    }

    public async Task<PptDeckProjection> RestoreFromColdCommitAsync(
        string documentId,
        string coldCommitHash,
        ColdWorkbookExporter exporter,
        CancellationToken ct = default)
    {
        ValidateDocumentId(documentId);
        using var _ = await AcquireDocLockAsync(documentId, ct);
        var path = ResolvePptxPath(documentId, createSampleIfMissing: false);
        var bytes = await exporter.ExportOoxmlAsync(documentId, coldCommitHash, ct);
        await DocumentIdGuard.WriteBytesAtomicallyAsync(path, bytes, ct);
        return _engine.BuildProjection(path, documentId);
    }

    private async Task<PptMutationTrackReceipt> RecordTracksLockedAsync(
        string workspaceId,
        string branchId,
        string documentId,
        string pptxPath,
        string author,
        string message,
        object toolTrace,
        bool forceKeyframe,
        CancellationToken ct)
    {
        var coldCommit = await _coldRepo.CommitDocumentAsync(
            documentId,
            pptxPath,
            message,
            authorName: author,
            authorEmail: "studio@local.officegit",
            ct: ct);

        var projection = _engine.BuildProjection(pptxPath, documentId);
        var projectionJson = JsonSerializer.Serialize(projection, JsonOptions);
        var enrichedTrace = new
        {
            kind = "ppt",
            coldCommitHash = coldCommit.CommitHash,
            coldCommitted = coldCommit.Committed,
            detail = toolTrace
        };
        var traceJson = JsonSerializer.Serialize(enrichedTrace, JsonOptions);

        var hotCommit = await _hotEngine.CommitAsync(
            workspaceId,
            branchId,
            documentId,
            projectionJson,
            author: author,
            message: message,
            toolTraceJson: traceJson,
            forceKeyframe: forceKeyframe,
            ct: ct);

        return new PptMutationTrackReceipt(
            documentId,
            hotCommit.Commit.CommitId,
            coldCommit.CommitHash,
            coldCommit.Committed,
            projection);
    }

    private static void ValidateDocumentId(string documentId) =>
        DocumentIdGuard.Validate(documentId, nameof(documentId));
}

using System.Text.Json;
using System.Threading.Channels;
using Studio.Host.Adapters.Excel;
using Studio.Host.GitEngine;
using Studio.Host.Security;

namespace Studio.Host.Workspace;

public sealed record WorkspaceDocumentEntry(
    string DocumentId,
    string Kind,
    string DisplayName,
    string FilePath,
    bool ReadOnlyLocked,
    string? ComplexityDecision,
    IReadOnlyList<string> ComplexityReasons,
    DateTimeOffset UpdatedAtUtc);

public sealed record DocumentImportReceipt(
    WorkspaceDocumentEntry Document,
    string? HotCommitId,
    string? ColdCommitHash,
    string? UniverSnapshotJson);

public sealed class WorkspaceDocumentCatalog
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true
    };

    private readonly string _dataDir;
    private readonly string _catalogPath;
    private readonly string _excelDocsDir;
    private readonly string _wordDocsDir;
    private readonly string _pdfDocsDir;
    private readonly string _pptDocsDir;
    private readonly OpenXmlUniverConverter? _excelConverter;
    private readonly WorkbookComplexityGuard? _complexityGuard;
    private readonly SqliteHotSnapshotEngine _hotEngine;
    private readonly NativeGitColdRepository _coldRepo;
    private readonly DocumentLockRegistry _docLocks;
    private readonly string? _allowedKind;
    private readonly SemaphoreSlim _lock = new(1, 1);
    private readonly Channel<(string DocumentId, string SourcePath, string Message)> _coldCommitQueue =
        Channel.CreateUnbounded<(string, string, string)>(new UnboundedChannelOptions { SingleReader = true });
    private int _coldWorkerStarted;

    public WorkspaceDocumentCatalog(
        string dataDir,
        OpenXmlUniverConverter? excelConverter,
        WorkbookComplexityGuard? complexityGuard,
        SqliteHotSnapshotEngine hotEngine,
        NativeGitColdRepository coldRepo,
        DocumentLockRegistry? docLocks = null,
        string? allowedKind = null)
    {
        _dataDir = Path.GetFullPath(dataDir);
        _catalogPath = Path.Combine(_dataDir, "catalog.json");
        _excelDocsDir = Path.Combine(_dataDir, "excel-docs");
        _wordDocsDir = Path.Combine(_dataDir, "word-docs");
        _pdfDocsDir = Path.Combine(_dataDir, "pdf-docs");
        _pptDocsDir = Path.Combine(_dataDir, "ppt-docs");
        _allowedKind = string.IsNullOrWhiteSpace(allowedKind) ? null : allowedKind.Trim().ToLowerInvariant();

        if (_allowedKind is null or "excel") Directory.CreateDirectory(_excelDocsDir);
        if (_allowedKind is null or "word") Directory.CreateDirectory(_wordDocsDir);
        if (_allowedKind is null or "pdf") Directory.CreateDirectory(_pdfDocsDir);
        if (_allowedKind is null or "ppt") Directory.CreateDirectory(_pptDocsDir);

        _excelConverter = excelConverter;
        _complexityGuard = complexityGuard;
        _hotEngine = hotEngine;
        _coldRepo = coldRepo;
        _docLocks = docLocks ?? DocumentLockRegistry.Shared;
    }

    public async Task<IReadOnlyList<WorkspaceDocumentEntry>> ListDocumentsAsync(CancellationToken ct = default)
    {
        await _lock.WaitAsync(ct);
        try
        {
            var map = await LoadCatalogLockedAsync(ct);
            SyncExistingFilesLocked(map);
            await SaveCatalogLockedAsync(map, ct);
            return map.Values
                .Where(d => _allowedKind is null || string.Equals(d.Kind, _allowedKind, StringComparison.OrdinalIgnoreCase))
                .OrderBy(d => d.Kind, StringComparer.Ordinal)
                .ThenBy(d => d.DocumentId, StringComparer.Ordinal)
                .ToList();
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task<WorkspaceDocumentEntry?> GetDocumentAsync(string documentId, CancellationToken ct = default)
    {
        await _lock.WaitAsync(ct);
        try
        {
            var map = await LoadCatalogLockedAsync(ct);
            SyncExistingFilesLocked(map);
            return map.TryGetValue(documentId, out var entry) ? entry : null;
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task<string?> GetExcelUniverJsonAsync(string documentId, CancellationToken ct = default)
    {
        ValidateDocumentId(documentId);
        using var _ = await _docLocks.AcquireAsync($"excel:{documentId}", ct);
        var jsonPath = DocumentIdGuard.ResolveSafePath(_excelDocsDir, $"{documentId}.univer.json");
        if (File.Exists(jsonPath))
        {
            return await File.ReadAllTextAsync(jsonPath, ct);
        }

        var xlsxPath = DocumentIdGuard.ResolveSafePath(_excelDocsDir, $"{documentId}.xlsx");
        var xlsmPath = DocumentIdGuard.ResolveSafePath(_excelDocsDir, $"{documentId}.xlsm");
        var sourcePath = File.Exists(xlsxPath) ? xlsxPath : File.Exists(xlsmPath) ? xlsmPath : null;
        if (sourcePath is not null)
        {
            var converter = _excelConverter
                ?? throw new InvalidOperationException("Excel engine is not enabled in this product host.");
            var univerJson = converter.ImportXlsxToUniverJson(sourcePath, documentId);
            await DocumentIdGuard.WriteTextAtomicallyAsync(jsonPath, univerJson, ct);
            return univerJson;
        }

        return null;
    }

    public Task<DocumentImportReceipt> ImportFileAsync(
        string workspaceId,
        string branchId,
        string fileName,
        byte[] fileBytes,
        string? requestedDocumentId = null,
        CancellationToken ct = default)
    {
        if (fileBytes.Length == 0)
        {
            throw new ArgumentException("Uploaded file is empty.", nameof(fileBytes));
        }

        return ImportFileStreamAsync(
            workspaceId,
            branchId,
            fileName,
            new MemoryStream(fileBytes, writable: false),
            requestedDocumentId,
            deferColdCommit: false,
            ct);
    }

    public async Task<DocumentImportReceipt> ImportFileStreamAsync(
        string workspaceId,
        string branchId,
        string fileName,
        Stream fileStream,
        string? requestedDocumentId = null,
        bool deferColdCommit = false,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(fileStream);

        var ext = Path.GetExtension(fileName).ToLowerInvariant();
        var kind = ext switch
        {
            ".xlsx" or ".xlsm" => "excel",
            ".docx" => "word",
            ".pdf" => "pdf",
            ".pptx" => "ppt",
            _ => throw new ArgumentException($"Unsupported file extension '{ext}'. Supported: .xlsx, .xlsm, .docx, .pdf, .pptx.")
        };

        if (_allowedKind is not null && !string.Equals(kind, _allowedKind, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException($"This product host only supports '{_allowedKind}' documents; file extension '{ext}' is not allowed.");
        }

        var documentId = string.IsNullOrWhiteSpace(requestedDocumentId)
            ? SanitizeDocumentId(Path.GetFileNameWithoutExtension(fileName))
            : SanitizeDocumentId(requestedDocumentId);

        using var docLock = await _docLocks.AcquireAsync($"{kind}:{documentId}", ct);
        await _lock.WaitAsync(ct);
        try
        {
            string targetPath;
            bool readOnlyLocked = false;
            string? complexityDecision = null;
            IReadOnlyList<string> complexityReasons = [];
            string? univerJson = null;
            string? hotCommitId = null;
            string? coldCommitHash = null;

            if (kind == "excel")
            {
                targetPath = DocumentIdGuard.ResolveSafePath(_excelDocsDir, $"{documentId}{ext}");
                var stagingPath = DocumentIdGuard.ResolveSafePath(_excelDocsDir, $".staging-{Guid.NewGuid():N}-{documentId}{ext}");
                try
                {
                    await WriteStreamToFileAsync(fileStream, stagingPath, ct);

                    var complexityGuard = _complexityGuard
                        ?? throw new InvalidOperationException("Excel complexity guard is not enabled in this product host.");
                    var excelConverter = _excelConverter
                        ?? throw new InvalidOperationException("Excel engine is not enabled in this product host.");
                    var assessment = complexityGuard.Inspect(stagingPath);
                    complexityDecision = assessment.Decision.ToString();
                    complexityReasons = assessment.Reasons;
                    readOnlyLocked = assessment.Decision == CircuitBreakerDecision.LockReadOnly;

                    univerJson = excelConverter.ImportXlsxToUniverJson(
                        stagingPath,
                        documentId,
                        Path.GetFileNameWithoutExtension(fileName));

                    if (!deferColdCommit)
                    {
                        var coldCommit = await _coldRepo.CommitDocumentAsync(
                            documentId,
                            stagingPath,
                            $"导入表格 {fileName}",
                            "Office Agent Studio",
                            "studio@local.officegit",
                            ct);
                        coldCommitHash = coldCommit.CommitHash;
                    }

                    var hotCommit = await _hotEngine.CommitAsync(
                        workspaceId,
                        branchId,
                        documentId,
                        univerJson,
                        author: "human:upload",
                        message: $"导入表格 {fileName}",
                        forceKeyframe: true,
                        ct: ct);
                    hotCommitId = hotCommit.Commit.CommitId;

                    File.Move(stagingPath, targetPath, overwrite: true);
                    await DocumentIdGuard.WriteTextAtomicallyAsync(
                        DocumentIdGuard.ResolveSafePath(_excelDocsDir, $"{documentId}.univer.json"),
                        univerJson,
                        ct);

                    if (deferColdCommit)
                    {
                        EnqueueBackgroundColdCommit(documentId, targetPath, $"导入表格 {fileName}");
                    }
                }
                catch
                {
                    DocumentIdGuard.TryDeleteFile(stagingPath);
                    throw;
                }
            }
            else if (kind == "word")
            {
                targetPath = DocumentIdGuard.ResolveSafePath(_wordDocsDir, $"{documentId}.docx");
                var stagingPath = $"{targetPath}.{Guid.NewGuid():N}.tmp";
                try
                {
                    await WriteStreamToFileAsync(fileStream, stagingPath, ct);
                    if (!deferColdCommit)
                    {
                        var coldCommit = await _coldRepo.CommitDocumentAsync(
                            documentId,
                            stagingPath,
                            $"导入文档 {fileName}",
                            "Office Agent Studio",
                            "studio@local.officegit",
                            ct);
                        coldCommitHash = coldCommit.CommitHash;
                    }
                    File.Move(stagingPath, targetPath, overwrite: true);
                    if (deferColdCommit)
                    {
                        EnqueueBackgroundColdCommit(documentId, targetPath, $"导入文档 {fileName}");
                    }
                }
                catch
                {
                    DocumentIdGuard.TryDeleteFile(stagingPath);
                    throw;
                }
            }
            else if (kind == "ppt")
            {
                targetPath = DocumentIdGuard.ResolveSafePath(_pptDocsDir, $"{documentId}.pptx");
                var stagingPath = $"{targetPath}.{Guid.NewGuid():N}.tmp";
                try
                {
                    await WriteStreamToFileAsync(fileStream, stagingPath, ct);
                    if (!deferColdCommit)
                    {
                        var coldCommit = await _coldRepo.CommitDocumentAsync(
                            documentId,
                            stagingPath,
                            $"导入演示文稿 {fileName}",
                            "Office Agent Studio",
                            "studio@local.officegit",
                            ct);
                        coldCommitHash = coldCommit.CommitHash;
                    }
                    File.Move(stagingPath, targetPath, overwrite: true);
                    if (deferColdCommit)
                    {
                        EnqueueBackgroundColdCommit(documentId, targetPath, $"导入演示文稿 {fileName}");
                    }
                }
                catch
                {
                    DocumentIdGuard.TryDeleteFile(stagingPath);
                    throw;
                }
            }
            else
            {
                targetPath = DocumentIdGuard.ResolveSafePath(_pdfDocsDir, $"{documentId}.pdf");
                var stagingPath = $"{targetPath}.{Guid.NewGuid():N}.tmp";
                try
                {
                    await WriteStreamToFileAsync(fileStream, stagingPath, ct);
                    File.Move(stagingPath, targetPath, overwrite: true);
                }
                catch
                {
                    DocumentIdGuard.TryDeleteFile(stagingPath);
                    throw;
                }
            }

            var entry = new WorkspaceDocumentEntry(
                documentId,
                kind,
                Path.GetFileName(fileName),
                targetPath,
                readOnlyLocked,
                complexityDecision,
                complexityReasons,
                DateTimeOffset.UtcNow);

            var map = await LoadCatalogLockedAsync(ct);
            map[documentId] = entry;
            await SaveCatalogLockedAsync(map, ct);

            return new DocumentImportReceipt(entry, hotCommitId, coldCommitHash, univerJson);
        }
        finally
        {
            _lock.Release();
        }
    }

    private static async Task WriteStreamToFileAsync(Stream source, string destinationPath, CancellationToken ct)
    {
        await using var fs = new FileStream(
            destinationPath,
            FileMode.Create,
            FileAccess.Write,
            FileShare.None,
            bufferSize: 131_072,
            useAsync: true);
        await source.CopyToAsync(fs, 131_072, ct);
        await fs.FlushAsync(ct);
        if (fs.Length == 0)
        {
            throw new ArgumentException("Uploaded file is empty.", nameof(source));
        }
    }

    private void EnqueueBackgroundColdCommit(string documentId, string sourcePath, string message)
    {
        _coldCommitQueue.Writer.TryWrite((documentId, sourcePath, message));
        if (Interlocked.CompareExchange(ref _coldWorkerStarted, 1, 0) == 0)
        {
            _ = Task.Run(ProcessColdCommitQueueAsync);
        }
    }

    private async Task ProcessColdCommitQueueAsync()
    {
        await foreach (var item in _coldCommitQueue.Reader.ReadAllAsync())
        {
            try
            {
                if (!File.Exists(item.SourcePath)) continue;
                await _coldRepo.CommitDocumentAsync(
                    item.DocumentId,
                    item.SourcePath,
                    item.Message,
                    "Office Agent Studio",
                    "studio@local.officegit",
                    CancellationToken.None);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"[ColdCommitQueue] Background archive skipped for '{item.DocumentId}': {ex.Message}");
            }
        }
    }

    public async Task<(byte[] Bytes, string FileName)?> ReadExcelBytesAsync(string documentId, CancellationToken ct = default)
    {
        ValidateDocumentId(documentId);
        using var _ = await _docLocks.AcquireAsync($"excel:{documentId}", ct);
        var doc = await GetDocumentAsync(documentId, ct);
        if (doc is null || !string.Equals(doc.Kind, "excel", StringComparison.OrdinalIgnoreCase) || !File.Exists(doc.FilePath))
        {
            return null;
        }
        var bytes = await File.ReadAllBytesAsync(doc.FilePath, ct);
        return (bytes, Path.GetFileName(doc.FilePath));
    }

    public async Task<(string OutputPath, string ColdCommitHash, bool ColdCommitted)> ExportExcelAndCommitColdAsync(
        string documentId,
        string univerJson,
        string message,
        CancellationToken ct = default)
    {
        ValidateDocumentId(documentId);
        using var docLock = await _docLocks.AcquireAsync($"excel:{documentId}", ct);
        await _lock.WaitAsync(ct);
        try
        {
            var map = await LoadCatalogLockedAsync(ct);
            if (map.TryGetValue(documentId, out var lockedEntry) && lockedEntry.ReadOnlyLocked)
            {
                throw new InvalidOperationException(
                    $"Workbook '{documentId}' is read-only locked by complexity guard and cannot be overwritten.");
            }

            var outputPath = DocumentIdGuard.ResolveSafePath(_excelDocsDir, $"{documentId}.xlsx");
            var converter = _excelConverter
                ?? throw new InvalidOperationException("Excel engine is not enabled in this product host.");
            converter.ExportUniverJsonToXlsx(univerJson, outputPath);
            await DocumentIdGuard.WriteTextAtomicallyAsync(
                DocumentIdGuard.ResolveSafePath(_excelDocsDir, $"{documentId}.univer.json"),
                univerJson,
                ct);

            var cold = await _coldRepo.CommitDocumentAsync(
                documentId,
                outputPath,
                string.IsNullOrWhiteSpace(message) ? $"Export Excel {documentId}" : message,
                "Office Agent Studio",
                "studio@local.officegit",
                ct);

            if (!map.TryGetValue(documentId, out var existing))
            {
                map[documentId] = new WorkspaceDocumentEntry(
                    documentId,
                    "excel",
                    $"{documentId}.xlsx",
                    outputPath,
                    false,
                    "Allow",
                    [],
                    DateTimeOffset.UtcNow);
            }
            else
            {
                map[documentId] = existing with
                {
                    FilePath = outputPath,
                    UpdatedAtUtc = DateTimeOffset.UtcNow
                };
            }
            await SaveCatalogLockedAsync(map, ct);

            return (outputPath, cold.CommitHash, cold.Committed);
        }
        finally
        {
            _lock.Release();
        }
    }

    private void SyncExistingFilesLocked(Dictionary<string, WorkspaceDocumentEntry> map)
    {
        if (_allowedKind is null or "excel") RegisterFilesFromDir(map, _excelDocsDir, "excel", ["*.xlsx", "*.xlsm"]);
        if (_allowedKind is null or "word") RegisterFilesFromDir(map, _wordDocsDir, "word", ["*.docx"]);
        if (_allowedKind is null or "pdf") RegisterFilesFromDir(map, _pdfDocsDir, "pdf", ["*.pdf"]);
        if (_allowedKind is null or "ppt") RegisterFilesFromDir(map, _pptDocsDir, "ppt", ["*.pptx"]);
    }

    private static void RegisterFilesFromDir(
        Dictionary<string, WorkspaceDocumentEntry> map,
        string dir,
        string kind,
        string[] patterns)
    {
        if (!Directory.Exists(dir)) return;
        foreach (var pattern in patterns)
        {
            foreach (var file in Directory.GetFiles(dir, pattern))
            {
                var docId = Path.GetFileNameWithoutExtension(file);
                if (!map.ContainsKey(docId))
                {
                    map[docId] = new WorkspaceDocumentEntry(
                        docId,
                        kind,
                        Path.GetFileName(file),
                        file,
                        false,
                        null,
                        [],
                        File.GetLastWriteTimeUtc(file));
                }
            }
        }
    }

    private async Task<Dictionary<string, WorkspaceDocumentEntry>> LoadCatalogLockedAsync(CancellationToken ct)
    {
        if (!File.Exists(_catalogPath))
        {
            return new Dictionary<string, WorkspaceDocumentEntry>(StringComparer.Ordinal);
        }

        var raw = await File.ReadAllTextAsync(_catalogPath, ct);
        var list = JsonSerializer.Deserialize<List<WorkspaceDocumentEntry>>(raw, JsonOptions) ?? [];
        var map = new Dictionary<string, WorkspaceDocumentEntry>(StringComparer.Ordinal);
        foreach (var item in list)
        {
            if (!string.IsNullOrWhiteSpace(item.DocumentId))
            {
                map[item.DocumentId] = item;
            }
        }
        return map;
    }

    private async Task SaveCatalogLockedAsync(Dictionary<string, WorkspaceDocumentEntry> map, CancellationToken ct)
    {
        var json = JsonSerializer.Serialize(map.Values.ToList(), JsonOptions);
        await DocumentIdGuard.WriteTextAtomicallyAsync(_catalogPath, json, ct);
    }

    public static string SanitizeDocumentId(string raw) => DocumentIdGuard.Sanitize(raw);

    private static void ValidateDocumentId(string documentId) =>
        DocumentIdGuard.Validate(documentId, nameof(documentId));
}

using System.Text.Json;
using System.Threading.Channels;
using Studio.Core.GitEngine;
using Studio.Core.Security;
using Studio.Host.Adapters.Excel;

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
    private readonly IDocumentComplexityGuard? _complexityGuard;
    private readonly SqliteHotSnapshotEngine _hotEngine;
    private readonly NativeGitColdRepository _coldRepo;
    private readonly DocumentLockRegistry _docLocks;
    private readonly HashSet<string>? _allowedKinds;
    private readonly SemaphoreSlim _lock = new(1, 1);
    private readonly Channel<(string DocumentId, string SourcePath, string Message)> _coldCommitQueue =
        Channel.CreateUnbounded<(string, string, string)>(new UnboundedChannelOptions { SingleReader = true });
    private int _coldWorkerStarted;

    public WorkspaceDocumentCatalog(
        string dataDir,
        OpenXmlUniverConverter? excelConverter,
        IDocumentComplexityGuard? complexityGuard,
        SqliteHotSnapshotEngine hotEngine,
        NativeGitColdRepository coldRepo,
        DocumentLockRegistry? docLocks = null,
        IEnumerable<string>? allowedKinds = null)
    {
        _dataDir = Path.GetFullPath(dataDir);
        _catalogPath = Path.Combine(_dataDir, "catalog.json");
        _excelDocsDir = Path.Combine(_dataDir, "excel-docs");
        _wordDocsDir = Path.Combine(_dataDir, "word-docs");
        _pdfDocsDir = Path.Combine(_dataDir, "pdf-docs");
        _pptDocsDir = Path.Combine(_dataDir, "ppt-docs");

        _allowedKinds = NormalizeAllowedKinds(allowedKinds);
        Directory.CreateDirectory(_dataDir);
        if (IsKindAllowed("excel")) Directory.CreateDirectory(_excelDocsDir);
        if (IsKindAllowed("word")) Directory.CreateDirectory(_wordDocsDir);
        if (IsKindAllowed("pdf")) Directory.CreateDirectory(_pdfDocsDir);
        if (IsKindAllowed("ppt")) Directory.CreateDirectory(_pptDocsDir);

        _excelConverter = excelConverter;
        _complexityGuard = complexityGuard;
        _hotEngine = hotEngine;
        _coldRepo = coldRepo;
        _docLocks = docLocks ?? DocumentLockRegistry.Shared;
    }

    private static HashSet<string>? NormalizeAllowedKinds(IEnumerable<string>? allowedKinds)
    {
        if (allowedKinds is null) return null;
        var set = new HashSet<string>(
            allowedKinds
                .Where(k => !string.IsNullOrWhiteSpace(k))
                .Select(k => k.Trim().ToLowerInvariant()),
            StringComparer.Ordinal);
        return set.Count == 0 ? null : set;
    }

    private bool IsKindAllowed(string kind) =>
        _allowedKinds is null || _allowedKinds.Contains(kind);

    public async Task<IReadOnlyList<WorkspaceDocumentEntry>> ListDocumentsAsync(CancellationToken ct = default)
    {
        await _lock.WaitAsync(ct);
        try
        {
            var map = await LoadCatalogLockedAsync(ct);
            SyncExistingFilesLocked(map);
            await SaveCatalogLockedAsync(map, ct);
            return map.Values
                .Where(d => IsKindAllowed(d.Kind))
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
            return map.TryGetValue(documentId, out var entry) && IsKindAllowed(entry.Kind) ? entry : null;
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
            if (_excelConverter is null)
            {
                throw new InvalidOperationException("Excel converter is not configured on this host.");
            }
            var univerJson = _excelConverter.ImportXlsxToUniverJson(sourcePath, documentId);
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

        if (!IsKindAllowed(kind))
        {
            throw new ArgumentException($"File type '{ext}' ({kind}) is not enabled on this host. Allowed kinds: {string.Join(", ", _allowedKinds!)}.");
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

                    if (_excelConverter is null || _complexityGuard is null)
                    {
                        throw new InvalidOperationException("Excel import dependencies are not configured on this host.");
                    }

                    var assessment = _complexityGuard.InspectDocument(stagingPath);
                    complexityDecision = assessment.Decision.ToString();
                    complexityReasons = assessment.Reasons;
                    readOnlyLocked = assessment.Decision == CircuitBreakerDecision.LockReadOnly;

                    univerJson = _excelConverter.ImportXlsxToUniverJson(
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

            if (_excelConverter is null)
            {
                throw new InvalidOperationException("Excel converter is not configured on this host.");
            }
            var outputPath = DocumentIdGuard.ResolveSafePath(_excelDocsDir, $"{documentId}.xlsx");
            _excelConverter.ExportUniverJsonToXlsx(univerJson, outputPath);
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
        if (IsKindAllowed("excel")) RegisterFilesFromDir(map, _excelDocsDir, "excel", ["*.xlsx", "*.xlsm"]);
        if (IsKindAllowed("word")) RegisterFilesFromDir(map, _wordDocsDir, "word", ["*.docx"]);
        if (IsKindAllowed("pdf")) RegisterFilesFromDir(map, _pdfDocsDir, "pdf", ["*.pdf"]);
        if (IsKindAllowed("ppt")) RegisterFilesFromDir(map, _pptDocsDir, "ppt", ["*.pptx"]);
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

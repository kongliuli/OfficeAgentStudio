using System.Collections.Concurrent;
using System.Text;
using System.Text.RegularExpressions;

namespace Studio.Host.Security;

/// <summary>
/// 统一文档 ID 白名单校验、路径边界防护、原子写盘与跨 Store 文档级锁协调。
/// </summary>
public static partial class DocumentIdGuard
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private static readonly HashSet<string> WindowsReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    };

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._-]{0,63}$", RegexOptions.CultureInvariant)]
    private static partial Regex ValidIdRegex();

    public static void Validate(string documentId, string paramName = "documentId")
    {
        if (string.IsNullOrWhiteSpace(documentId) ||
            documentId.EndsWith('.') ||
            documentId.Contains("..", StringComparison.Ordinal) ||
            documentId.Equals(".git", StringComparison.OrdinalIgnoreCase) ||
            !ValidIdRegex().IsMatch(documentId))
        {
            throw new ArgumentException($"Invalid documentId '{documentId}'.", paramName);
        }

        var stem = documentId.Split('.')[0];
        if (WindowsReservedNames.Contains(stem))
        {
            throw new ArgumentException($"Reserved documentId '{documentId}' is not allowed.", paramName);
        }
    }

    public static string Sanitize(string raw)
    {
        var chars = (raw ?? string.Empty).Trim()
            .Select(ch => char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_' or '.' ? ch : '-')
            .ToArray();
        var cleaned = new string(chars);
        while (cleaned.Contains("..", StringComparison.Ordinal))
        {
            cleaned = cleaned.Replace("..", ".", StringComparison.Ordinal);
        }
        cleaned = cleaned.Trim('-', '.', '_');
        if (cleaned.Length == 0 || !char.IsAsciiLetterOrDigit(cleaned[0]))
        {
            cleaned = $"doc-{Guid.NewGuid():N}"[..12];
        }
        if (cleaned.Length > 64)
        {
            cleaned = cleaned[..64].TrimEnd('.');
        }
        var stem = cleaned.Split('.')[0];
        if (WindowsReservedNames.Contains(stem) || cleaned.Equals(".git", StringComparison.OrdinalIgnoreCase))
        {
            cleaned = $"doc-{cleaned}";
            if (cleaned.Length > 64) cleaned = cleaned[..64].TrimEnd('.');
        }
        return cleaned;
    }

    public static string ResolveSafePath(string rootDir, string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
        {
            throw new ArgumentException("File name must not be empty.", nameof(fileName));
        }

        var normalizedFileName = fileName
            .Replace('\\', Path.DirectorySeparatorChar)
            .Replace('/', Path.DirectorySeparatorChar);
        var fullRoot = Path.GetFullPath(rootDir);
        var fullPath = Path.GetFullPath(Path.Combine(fullRoot, normalizedFileName));
        var rootWithSep = fullRoot.EndsWith(Path.DirectorySeparatorChar)
            ? fullRoot
            : fullRoot + Path.DirectorySeparatorChar;

        if (!fullPath.StartsWith(rootWithSep, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException($"Path '{fileName}' escapes root directory.");
        }

        return fullPath;
    }

    public static async Task WriteBytesAtomicallyAsync(string targetPath, byte[] bytes, CancellationToken ct = default)
    {
        var fullTarget = Path.GetFullPath(targetPath);
        var dir = Path.GetDirectoryName(fullTarget);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        var tempPath = $"{fullTarget}.{Guid.NewGuid():N}.tmp";
        try
        {
            await File.WriteAllBytesAsync(tempPath, bytes, ct);
            File.Move(tempPath, fullTarget, overwrite: true);
        }
        catch
        {
            TryDeleteFile(tempPath);
            throw;
        }
    }

    public static void WriteBytesAtomically(string targetPath, byte[] bytes)
    {
        var fullTarget = Path.GetFullPath(targetPath);
        var dir = Path.GetDirectoryName(fullTarget);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        var tempPath = $"{fullTarget}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllBytes(tempPath, bytes);
            File.Move(tempPath, fullTarget, overwrite: true);
        }
        catch
        {
            TryDeleteFile(tempPath);
            throw;
        }
    }

    public static async Task WriteTextAtomicallyAsync(string targetPath, string content, CancellationToken ct = default)
    {
        var bytes = Utf8NoBom.GetBytes(content);
        await WriteBytesAtomicallyAsync(targetPath, bytes, ct);
    }

    public static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch
        {
            // Ignore temp cleanup race
        }
    }
}

/// <summary>
/// 进程级文档锁协调器：确保 WorkspaceDocumentCatalog 与各格式 Store 对同一文档的文件 I/O 互斥。
/// </summary>
public sealed class DocumentLockRegistry
{
    public static DocumentLockRegistry Shared { get; } = new();

    private readonly ConcurrentDictionary<string, SemaphoreSlim> _locks = new(StringComparer.OrdinalIgnoreCase);

    public async Task<IDisposable> AcquireAsync(string key, CancellationToken ct = default)
    {
        var sem = _locks.GetOrAdd(key, static _ => new SemaphoreSlim(1, 1));
        await sem.WaitAsync(ct);
        return new Releaser(sem);
    }

    private sealed class Releaser(SemaphoreSlim sem) : IDisposable
    {
        private int _released;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0)
            {
                sem.Release();
            }
        }
    }
}

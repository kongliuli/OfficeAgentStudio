using System.IO.Compression;
using System.Xml;
using System.Xml.Linq;

namespace Studio.Host.Security;

/// <summary>
/// OOXML / ZIP 安全边界守卫：拦截 XXE 外部实体注入、DTD 扩展炸弹与 ZIP 压缩炸弹。
/// </summary>
public static class ArchiveSafetyGuard
{
    public const int DefaultMaxEntries = 2_000;
    public const long DefaultMaxEntryBytes = 50L * 1024 * 1024;   // 50 MB per entry
    public const long DefaultMaxTotalBytes = 100L * 1024 * 1024;  // 100 MB total uncompressed
    public const double DefaultMaxCompressionRatio = 100.0;
    private const long RatioCheckMinUncompressedBytes = 1024 * 1024; // Only enforce ratio above 1 MB

    public static XmlReaderSettings CreateSafeXmlReaderSettings(bool async = true) => new()
    {
        DtdProcessing = DtdProcessing.Prohibit,
        XmlResolver = null,
        MaxCharactersFromEntities = 1024,
        MaxCharactersInDocument = 50_000_000,
        IgnoreComments = false,
        Async = async
    };

    public static void ValidateArchiveLimits(
        ZipArchive archive,
        int maxEntries = DefaultMaxEntries,
        long maxEntryBytes = DefaultMaxEntryBytes,
        long maxTotalBytes = DefaultMaxTotalBytes,
        double maxCompressionRatio = DefaultMaxCompressionRatio)
    {
        if (archive.Entries.Count > maxEntries)
        {
            throw new InvalidDataException(
                $"Archive rejected: entry count ({archive.Entries.Count}) exceeds limit ({maxEntries}).");
        }

        long totalUncompressed = 0;
        foreach (var entry in archive.Entries)
        {
            if (entry.Length < 0 || (entry.Length > 0 && entry.CompressedLength <= 0))
            {
                throw new InvalidDataException(
                    $"Archive rejected: entry '{entry.FullName}' has invalid size metadata (length={entry.Length}, compressed={entry.CompressedLength}).");
            }

            if (entry.Length > maxEntryBytes)
            {
                throw new InvalidDataException(
                    $"Archive rejected: entry '{entry.FullName}' size ({entry.Length} bytes) exceeds limit ({maxEntryBytes} bytes).");
            }

            if (entry.Length >= RatioCheckMinUncompressedBytes && entry.CompressedLength > 0)
            {
                var ratio = (double)entry.Length / entry.CompressedLength;
                if (ratio > maxCompressionRatio)
                {
                    throw new InvalidDataException(
                        $"Archive rejected: suspected ZIP bomb on '{entry.FullName}' (compression ratio {ratio:F1}x exceeds {maxCompressionRatio:F0}x).");
                }
            }

            totalUncompressed += entry.Length;
            if (totalUncompressed > maxTotalBytes)
            {
                throw new InvalidDataException(
                    $"Archive rejected: total uncompressed size ({totalUncompressed} bytes) exceeds limit ({maxTotalBytes} bytes).");
            }
        }
    }

    public sealed class ArchiveBudget(long maxTotalBytes = DefaultMaxTotalBytes)
    {
        private long _consumed;

        public void Consume(int bytesRead)
        {
            if (bytesRead <= 0) return;
            var next = Interlocked.Add(ref _consumed, bytesRead);
            if (next > maxTotalBytes)
            {
                throw new InvalidDataException(
                    $"Archive rejected: cumulative uncompressed bytes exceeded limit ({maxTotalBytes} bytes).");
            }
        }
    }

    public static async Task<XDocument> LoadSafeXDocumentAsync(
        Stream stream,
        long maxBytes = DefaultMaxEntryBytes,
        ArchiveBudget? totalBudget = null,
        CancellationToken ct = default)
    {
        using var bounded = new BoundedReadStream(stream, maxBytes, totalBudget);
        using var reader = XmlReader.Create(bounded, CreateSafeXmlReaderSettings(async: true));
        return await XDocument.LoadAsync(reader, LoadOptions.None, ct);
    }

    public static async Task CopyToBoundedAsync(
        Stream source,
        Stream destination,
        long maxBytes = DefaultMaxEntryBytes,
        ArchiveBudget? totalBudget = null,
        CancellationToken ct = default)
    {
        using var bounded = new BoundedReadStream(source, maxBytes, totalBudget);
        await bounded.CopyToAsync(destination, ct);
    }

    private sealed class BoundedReadStream(Stream inner, long maxBytes, ArchiveBudget? totalBudget) : Stream
    {
        private long _totalRead;

        public override bool CanRead => inner.CanRead;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => _totalRead;
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            var n = inner.Read(buffer, offset, count);
            Account(n);
            return n;
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var n = await inner.ReadAsync(buffer, cancellationToken);
            Account(n);
            return n;
        }

        private void Account(int bytesRead)
        {
            if (bytesRead <= 0) return;
            _totalRead += bytesRead;
            if (_totalRead > maxBytes)
            {
                throw new InvalidDataException(
                    $"Archive rejected: actual uncompressed stream exceeded limit ({maxBytes} bytes).");
            }
            totalBudget?.Consume(bytesRead);
        }

        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}

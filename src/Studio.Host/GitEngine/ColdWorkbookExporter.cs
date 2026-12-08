using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using Studio.Host.Security;

namespace Studio.Host.GitEngine;

public sealed class ColdWorkbookExporter
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private readonly string _repoRoot;
    private readonly SemaphoreSlim _lock;

    public ColdWorkbookExporter(string repoRoot)
    {
        _repoRoot = Path.GetFullPath(repoRoot);
        _lock = NativeGitColdRepository.GetRepoLock(_repoRoot);
    }

    public async Task<byte[]> ExportOoxmlAsync(
        string documentId,
        string? gitRef,
        CancellationToken ct = default)
    {
        ValidateSegment(documentId, nameof(documentId));
        var resolvedRef = string.IsNullOrWhiteSpace(gitRef) ? "HEAD" : gitRef.Trim();
        ValidateGitRef(resolvedRef);

        var tempDir = Path.Combine(Path.GetTempPath(), "officegit-export", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);

        try
        {
            await _lock.WaitAsync(ct);
            try
            {
                await RunGitCheckedAsync(["worktree", "add", "--detach", tempDir, resolvedRef], ct);
            }
            finally
            {
                _lock.Release();
            }

            try
            {
                var docDir = Path.Combine(tempDir, documentId);
                if (!Directory.Exists(docDir))
                {
                    throw new DirectoryNotFoundException(
                        $"Document '{documentId}' does not exist in cold repository at ref '{resolvedRef}'.");
                }

                return PackDirectoryToZipBytes(docDir, ct);
            }
            finally
            {
                await _lock.WaitAsync(CancellationToken.None);
                try
                {
                    await RunGitRawAsync(["worktree", "remove", "--force", tempDir], CancellationToken.None);
                }
                finally
                {
                    _lock.Release();
                }
            }
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                try { Directory.Delete(tempDir, recursive: true); } catch { /* ignore cleanup race */ }
            }
        }
    }

    private static byte[] PackDirectoryToZipBytes(string sourceDir, CancellationToken ct)
    {
        var rootFull = Path.GetFullPath(sourceDir);
        var files = Directory.GetFiles(rootFull, "*", SearchOption.AllDirectories)
            .OrderBy(p => p, StringComparer.Ordinal)
            .ToList();

        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var file in files)
            {
                ct.ThrowIfCancellationRequested();
                var relPath = Path.GetRelativePath(rootFull, file).Replace('\\', '/');
                var entry = zip.CreateEntry(relPath, CompressionLevel.Optimal);
                using var outStream = entry.Open();

                if (IsXmlPart(relPath))
                {
                    var compactBytes = ReadCompactXmlBytes(file);
                    outStream.Write(compactBytes, 0, compactBytes.Length);
                }
                else
                {
                    using var inStream = File.OpenRead(file);
                    inStream.CopyTo(outStream);
                }
            }
        }

        return ms.ToArray();
    }

    private static byte[] ReadCompactXmlBytes(string xmlFilePath)
    {
        using var inStream = File.OpenRead(xmlFilePath);
        using var reader = XmlReader.Create(inStream, ArchiveSafetyGuard.CreateSafeXmlReaderSettings(async: false));
        var doc = XDocument.Load(reader, LoadOptions.None);
        using var ms = new MemoryStream();
        var settings = new XmlWriterSettings
        {
            Encoding = Utf8NoBom,
            Indent = false,
            OmitXmlDeclaration = false
        };
        using var writer = XmlWriter.Create(ms, settings);
        doc.Save(writer);
        writer.Flush();
        return ms.ToArray();
    }

    private static bool IsXmlPart(string relPath) =>
        relPath.EndsWith(".xml", StringComparison.OrdinalIgnoreCase) ||
        relPath.EndsWith(".rels", StringComparison.OrdinalIgnoreCase);

    private async Task<string> RunGitCheckedAsync(IReadOnlyList<string> args, CancellationToken ct)
    {
        var result = await RunGitRawAsync(args, ct);
        if (result.ExitCode != 0)
        {
            throw new InvalidOperationException(
                $"git {string.Join(' ', args)} failed (exit {result.ExitCode}): {result.StdErr.Trim()}");
        }
        return result.StdOut;
    }

    private async Task<(int ExitCode, string StdOut, string StdErr)> RunGitRawAsync(
        IReadOnlyList<string> args,
        CancellationToken ct)
    {
        var psi = new ProcessStartInfo
        {
            FileName = NativeGitColdRepository.ResolveGitExecutable(),
            WorkingDirectory = _repoRoot,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        foreach (var arg in args)
        {
            psi.ArgumentList.Add(arg);
        }

        using var process = Process.Start(psi)
            ?? throw new InvalidOperationException("Failed to start native git process.");

        var stdoutTask = process.StandardOutput.ReadToEndAsync(ct);
        var stderrTask = process.StandardError.ReadToEndAsync(ct);
        try
        {
            await process.WaitForExitAsync(ct);
        }
        catch
        {
            try
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                }
            }
            catch
            {
                // Ignore kill race
            }
            throw;
        }

        return (process.ExitCode, await stdoutTask, await stderrTask);
    }

    private static void ValidateSegment(string value, string paramName) =>
        DocumentIdGuard.Validate(value, paramName);

    private static void ValidateGitRef(string gitRef)
    {
        if (gitRef.StartsWith('-') || gitRef.Contains("..", StringComparison.Ordinal))
        {
            throw new ArgumentException($"Invalid git ref '{gitRef}'.", nameof(gitRef));
        }
    }
}

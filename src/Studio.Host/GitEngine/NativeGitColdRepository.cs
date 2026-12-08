using System.Collections.Concurrent;
using System.Diagnostics;
using Studio.Host.Security;

namespace Studio.Host.GitEngine;

public sealed record ColdCommitResult(
    bool Committed,
    string CommitHash,
    CanonicalizeResult Canonicalize);

public sealed class NativeGitColdRepository
{
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> RepoLocks = new(StringComparer.OrdinalIgnoreCase);

    private readonly string _repoRoot;
    private readonly OoxmlCanonicalizer _canonicalizer;
    private readonly SemaphoreSlim _gitLock;

    internal static SemaphoreSlim GetRepoLock(string repoRoot) =>
        RepoLocks.GetOrAdd(Path.GetFullPath(repoRoot), static _ => new SemaphoreSlim(1, 1));

    public NativeGitColdRepository(string repoRoot, OoxmlCanonicalizer? canonicalizer = null)
    {
        _repoRoot = Path.GetFullPath(repoRoot);
        _canonicalizer = canonicalizer ?? new OoxmlCanonicalizer();
        _gitLock = GetRepoLock(_repoRoot);
    }

    public async Task EnsureInitializedAsync(CancellationToken ct = default)
    {
        await _gitLock.WaitAsync(ct);
        try
        {
            Directory.CreateDirectory(_repoRoot);
            if (!Directory.Exists(Path.Combine(_repoRoot, ".git")))
            {
                await RunGitCheckedAsync(["init", "-b", "main"], ct);
                await RunGitCheckedAsync(["config", "user.name", "Office Agent Studio"], ct);
                await RunGitCheckedAsync(["config", "user.email", "studio@local.officegit"], ct);
                await RunGitCheckedAsync(["config", "core.autocrlf", "false"], ct);
                await RunGitCheckedAsync(["config", "core.quotepath", "false"], ct);
                await RunGitCheckedAsync(["config", "core.compression", "0"], ct);
                await RunGitCheckedAsync(["config", "pack.compression", "0"], ct);
            }
        }
        finally
        {
            _gitLock.Release();
        }
    }

    public async Task<ColdCommitResult> CommitDocumentAsync(
        string documentId,
        string sourceOoxmlPath,
        string message,
        string authorName,
        string authorEmail,
        CancellationToken ct = default)
    {
        ValidateDocumentId(documentId);
        await EnsureInitializedAsync(ct);

        await _gitLock.WaitAsync(ct);
        try
        {
            var docWorkDir = Path.Combine(_repoRoot, documentId);
            var canonicalize = await _canonicalizer.UnpackCanonicalAsync(sourceOoxmlPath, docWorkDir, ct);

            await RunGitCheckedAsync(["add", "-A", "--", documentId], ct);

            var diffCheck = await RunGitRawAsync(["diff", "--cached", "--quiet", "--", documentId], ct);
            if (diffCheck.ExitCode == 0)
            {
                var head = await TryGetHeadHashAsync(ct);
                return new ColdCommitResult(false, head ?? string.Empty, canonicalize);
            }

            var safeAuthorName = SanitizeGitAuthorField(authorName, "Office Agent Studio");
            var safeAuthorEmail = SanitizeGitAuthorField(authorEmail, "studio@local.officegit");
            var authorArg = $"{safeAuthorName} <{safeAuthorEmail}>";
            await RunGitCheckedAsync(["commit", "--only", "-m", message, "--author", authorArg, "--", documentId], ct);
            var commitHash = (await RunGitCheckedAsync(["rev-parse", "HEAD"], ct)).Trim();

            return new ColdCommitResult(true, commitHash, canonicalize);
        }
        finally
        {
            _gitLock.Release();
        }
    }

    private async Task<string?> TryGetHeadHashAsync(CancellationToken ct)
    {
        var result = await RunGitRawAsync(["rev-parse", "--verify", "HEAD"], ct);
        return result.ExitCode == 0 ? result.StdOut.Trim() : null;
    }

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
            FileName = ResolveGitExecutable(),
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

    private static readonly Lazy<string> ResolvedGitExecutable = new(DetectGitExecutable);

    internal static string ResolveGitExecutable() => ResolvedGitExecutable.Value;

    private static string DetectGitExecutable()
    {
        var configured = Environment.GetEnvironmentVariable("STUDIO_GIT_PATH");
        if (!string.IsNullOrWhiteSpace(configured) && File.Exists(configured))
        {
            return configured;
        }

        var pathEnv = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        var exeName = OperatingSystem.IsWindows() ? "git.exe" : "git";
        foreach (var segment in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            try
            {
                var candidate = Path.Combine(segment, exeName);
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
            catch
            {
                // Ignore malformed PATH entries
            }
        }

        if (OperatingSystem.IsWindows())
        {
            string[] commonPaths =
            [
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Git", "cmd", "git.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Git", "bin", "git.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Git", "cmd", "git.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Git", "cmd", "git.exe")
            ];

            foreach (var candidate in commonPaths)
            {
                if (!string.IsNullOrWhiteSpace(candidate) && File.Exists(candidate))
                {
                    return candidate;
                }
            }
        }

        return "git";
    }

    private static string SanitizeGitAuthorField(string? value, string fallback)
    {
        if (string.IsNullOrWhiteSpace(value)) return fallback;
        var cleaned = new string(value.Where(c => c is not ('<' or '>' or '\r' or '\n')).ToArray()).Trim();
        return cleaned.Length == 0 ? fallback : cleaned;
    }

    private static void ValidateDocumentId(string documentId) =>
        DocumentIdGuard.Validate(documentId, nameof(documentId));
}

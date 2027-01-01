using System.IO.Compression;
using System.Text;
using System.Xml;
using Studio.Core.GitEngine;
using Studio.Core.Security;
using Xunit;

namespace Studio.Host.Tests;

public sealed class V05SecurityTests
{
    [Fact]
    public void DocumentIds_and_paths_reject_traversal_and_reserved_names()
    {
        Assert.Throws<ArgumentException>(() => DocumentIdGuard.Validate("../escape"));
        Assert.Throws<ArgumentException>(() => DocumentIdGuard.Validate("CON"));
        using var temp = new TemporaryDirectory();
        Assert.Throws<ArgumentException>(() => DocumentIdGuard.ResolveSafePath(temp.Path, "..\\outside.txt"));
    }

    [Fact]
    public void Xml_reader_disables_external_entities_and_archive_limits_apply()
    {
        var settings = ArchiveSafetyGuard.CreateSafeXmlReaderSettings();
        Assert.Equal(DtdProcessing.Prohibit, settings.DtdProcessing);

        using var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            var entry = archive.CreateEntry("payload.txt");
            using var writer = new StreamWriter(entry.Open(), Encoding.UTF8, leaveOpen: false);
            writer.Write("safe");
        }
        stream.Position = 0;
        using var readArchive = new ZipArchive(stream, ZipArchiveMode.Read);
        ArchiveSafetyGuard.ValidateArchiveLimits(readArchive, maxEntries: 2, maxEntryBytes: 100, maxTotalBytes: 100);
    }

    [Fact]
    public void Approval_ticket_binds_arguments_and_is_single_use()
    {
        var gate = new ApprovalGateService(TimeSpan.FromMinutes(1));
        var ticket = gate.CreatePending("ws", "doc", "delete_sheet", "test", "summary", "{\"sheet\":1}");
        gate.Decide(ticket.ApprovalId, approve: true);
        Assert.False(gate.TryConsumeApproved(ticket.ApprovalId, "delete_sheet", "{\"sheet\":2}", out _));
        Assert.True(gate.TryConsumeApproved(ticket.ApprovalId, "delete_sheet", "{\"sheet\":1}", out var consumed));
        Assert.Equal("consumed", consumed!.Status);
        Assert.False(gate.TryConsumeApproved(ticket.ApprovalId, "delete_sheet", "{\"sheet\":1}", out _));
    }

    [Fact]
    public async Task Canonicalizer_rejects_zip_entry_escape()
    {
        using var temp = new TemporaryDirectory();
        var source = Path.Combine(temp.Path, "bad.docx");
        using (var stream = File.Create(source))
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create))
        {
            var entry = archive.CreateEntry("../escape.xml");
            using var writer = new StreamWriter(entry.Open());
            writer.Write("<root />");
        }

        var canonicalizer = new OoxmlCanonicalizer();
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            canonicalizer.UnpackCanonicalAsync(source, Path.Combine(temp.Path, "out")));
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "office-studio-v05-" + Guid.NewGuid().ToString("N"));
        public TemporaryDirectory() => Directory.CreateDirectory(Path);
        public void Dispose()
        {
            try { Directory.Delete(Path, recursive: true); } catch { }
        }
    }
}

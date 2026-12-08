using System.IO.Compression;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using Studio.Host.Security;

namespace Studio.Host.GitEngine;

public sealed record CanonicalizeResult(
    int FilesWritten,
    int XmlFilesNormalized,
    int StrippedParts);

public sealed class OoxmlCanonicalizer
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private static readonly XmlWriterSettings CanonicalXmlSettings = new()
    {
        Encoding = Utf8NoBom,
        Indent = true,
        IndentChars = "  ",
        NewLineChars = "\n",
        NewLineHandling = NewLineHandling.Replace,
        OmitXmlDeclaration = false,
        Async = true
    };

    public async Task<CanonicalizeResult> UnpackCanonicalAsync(
        string sourceOoxmlPath,
        string targetDirectory,
        CancellationToken ct = default)
    {
        if (!File.Exists(sourceOoxmlPath))
        {
            throw new FileNotFoundException("Source OOXML file not found.", sourceOoxmlPath);
        }

        var fullTargetRoot = Path.GetFullPath(targetDirectory);
        var parentDir = Path.GetDirectoryName(fullTargetRoot)
            ?? throw new ArgumentException($"Invalid target directory '{targetDirectory}'.", nameof(targetDirectory));
        Directory.CreateDirectory(parentDir);

        var stagingRoot = Path.Combine(parentDir, $".staging-{Guid.NewGuid():N}");
        Directory.CreateDirectory(stagingRoot);

        var filesWritten = 0;
        var xmlNormalized = 0;
        var strippedParts = 0;

        try
        {
            await using var fileStream = File.OpenRead(sourceOoxmlPath);
            using var archive = new ZipArchive(fileStream, ZipArchiveMode.Read);
            ArchiveSafetyGuard.ValidateArchiveLimits(archive);
            var totalBudget = new ArchiveSafetyGuard.ArchiveBudget();

            foreach (var entry in archive.Entries.OrderBy(e => e.FullName, StringComparer.Ordinal))
            {
                ct.ThrowIfCancellationRequested();

                if (string.IsNullOrEmpty(entry.Name)) continue;

                var normalizedEntryName = entry.FullName.Replace('\\', '/');
                if (IsNoisePart(normalizedEntryName))
                {
                    strippedParts++;
                    continue;
                }

                var destinationPath = ResolveSafePath(stagingRoot, normalizedEntryName);
                Directory.CreateDirectory(Path.GetDirectoryName(destinationPath)!);

                if (IsXmlPart(normalizedEntryName))
                {
                    await WriteCanonicalXmlAsync(entry, normalizedEntryName, destinationPath, totalBudget, ct);
                    xmlNormalized++;
                }
                else
                {
                    await using var entryStream = entry.Open();
                    await using var outStream = File.Create(destinationPath);
                    await ArchiveSafetyGuard.CopyToBoundedAsync(entryStream, outStream, totalBudget: totalBudget, ct: ct);
                }

                filesWritten++;
            }

            if (Directory.Exists(fullTargetRoot))
            {
                Directory.Delete(fullTargetRoot, recursive: true);
            }
            Directory.Move(stagingRoot, fullTargetRoot);
        }
        catch
        {
            if (Directory.Exists(stagingRoot))
            {
                try { Directory.Delete(stagingRoot, recursive: true); } catch { /* ignore cleanup race */ }
            }
            throw;
        }

        return new CanonicalizeResult(filesWritten, xmlNormalized, strippedParts);
    }

    private static async Task WriteCanonicalXmlAsync(
        ZipArchiveEntry entry,
        string normalizedEntryName,
        string destinationPath,
        ArchiveSafetyGuard.ArchiveBudget totalBudget,
        CancellationToken ct)
    {
        await using var entryStream = entry.Open();
        var doc = await ArchiveSafetyGuard.LoadSafeXDocumentAsync(entryStream, totalBudget: totalBudget, ct: ct);

        if (doc.Root is not null)
        {
            if (normalizedEntryName.Equals("[Content_Types].xml", StringComparison.OrdinalIgnoreCase))
            {
                RemoveCalcChainContentType(doc.Root);
            }
            else if (normalizedEntryName.Equals("xl/_rels/workbook.xml.rels", StringComparison.OrdinalIgnoreCase))
            {
                RemoveCalcChainRelationship(doc.Root);
            }

            StripRsidNoise(doc.Root);
            SortAttributesRecursively(doc.Root);
        }

        await using var outStream = File.Create(destinationPath);
        await using var writer = XmlWriter.Create(outStream, CanonicalXmlSettings);
        await doc.SaveAsync(writer, ct);
        await writer.FlushAsync();
    }

    private static bool IsNoisePart(string entryName) =>
        entryName.Equals("xl/calcChain.xml", StringComparison.OrdinalIgnoreCase);

    private static bool IsXmlPart(string entryName) =>
        entryName.EndsWith(".xml", StringComparison.OrdinalIgnoreCase) ||
        entryName.EndsWith(".rels", StringComparison.OrdinalIgnoreCase);

    private static void RemoveCalcChainContentType(XElement root)
    {
        var targets = root.Elements()
            .Where(e => e.Name.LocalName == "Override" &&
                        string.Equals(e.Attribute("PartName")?.Value, "/xl/calcChain.xml", StringComparison.OrdinalIgnoreCase))
            .ToList();

        foreach (var node in targets) node.Remove();
    }

    private static void RemoveCalcChainRelationship(XElement root)
    {
        var targets = root.Elements()
            .Where(e => e.Name.LocalName == "Relationship" &&
                        (e.Attribute("Target")?.Value.EndsWith("calcChain.xml", StringComparison.OrdinalIgnoreCase) ?? false))
            .ToList();

        foreach (var node in targets) node.Remove();
    }

    private static void StripRsidNoise(XElement root)
    {
        var rsidsContainers = root.Descendants()
            .Where(e => e.Name.LocalName.Equals("rsids", StringComparison.Ordinal))
            .ToList();

        foreach (var container in rsidsContainers) container.Remove();

        foreach (var element in root.DescendantsAndSelf())
        {
            var rsidAttrs = element.Attributes()
                .Where(a => !a.IsNamespaceDeclaration &&
                            a.Name.LocalName.StartsWith("rsid", StringComparison.Ordinal))
                .ToList();

            foreach (var attr in rsidAttrs) attr.Remove();
        }
    }

    private const int MaxXmlDepth = 512;

    private static void SortAttributesRecursively(XElement root)
    {
        var stack = new Stack<(XElement Element, int Depth)>();
        stack.Push((root, 0));

        while (stack.Count > 0)
        {
            var (element, depth) = stack.Pop();
            if (depth > MaxXmlDepth)
            {
                throw new InvalidDataException($"XML nesting depth exceeded safety limit ({MaxXmlDepth}).");
            }

            if (element.HasAttributes)
            {
                var sorted = element.Attributes()
                    .OrderBy(a => a.IsNamespaceDeclaration ? 0 : 1)
                    .ThenBy(a => a.Name.NamespaceName, StringComparer.Ordinal)
                    .ThenBy(a => a.Name.LocalName, StringComparer.Ordinal)
                    .ToList();

                element.ReplaceAttributes(sorted);
            }

            foreach (var child in element.Elements())
            {
                stack.Push((child, depth + 1));
            }
        }
    }

    private static string ResolveSafePath(string rootDir, string relativeEntryName)
    {
        var combined = Path.GetFullPath(Path.Combine(rootDir, relativeEntryName));
        var rootWithSep = rootDir.EndsWith(Path.DirectorySeparatorChar)
            ? rootDir
            : rootDir + Path.DirectorySeparatorChar;

        if (!combined.StartsWith(rootWithSep, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException($"Zip entry escapes target directory: '{relativeEntryName}'.");
        }

        return combined;
    }
}

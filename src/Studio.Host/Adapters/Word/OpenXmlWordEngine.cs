using System.Security.Cryptography;
using System.Text;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;

namespace Studio.Host.Adapters.Word;

public sealed class OpenXmlWordEngine
{
    public WordOutlineResult InspectOutline(string docxPath)
    {
        EnsureFileExists(docxPath);
        using var doc = WordprocessingDocument.Open(docxPath, isEditable: false);
        var body = GetRequiredBody(doc);

        var blocks = ExtractAllBlocks(body, out var tableCount, doc);
        var headings = blocks.Where(b => b.HeadingLevel.HasValue).ToList();
        var revisions = ExtractRevisions(body);
        var comments = ExtractComments(doc, body);

        return new WordOutlineResult(
            blocks.Count,
            tableCount,
            revisions.Count,
            comments.Count,
            headings,
            revisions,
            comments);
    }

    public IReadOnlyList<WordBlockRecord> ReadBlocks(
        string docxPath,
        string? startBlockId = null,
        int maxBlocks = 50)
    {
        EnsureFileExists(docxPath);
        using var doc = WordprocessingDocument.Open(docxPath, isEditable: false);
        var body = GetRequiredBody(doc);

        var blocks = ExtractAllBlocks(body, out _, doc);
        var startIndex = 0;

        if (!string.IsNullOrWhiteSpace(startBlockId))
        {
            startIndex = blocks.FindIndex(b => b.BlockId.Equals(startBlockId, StringComparison.Ordinal));
            if (startIndex < 0)
            {
                throw new KeyNotFoundException($"Block '{startBlockId}' not found.");
            }
        }

        return blocks.Skip(startIndex).Take(Math.Clamp(maxBlocks, 1, 200)).ToList();
    }

    public WordProjectionResult BuildProjection(string docxPath)
    {
        EnsureFileExists(docxPath);
        using var doc = WordprocessingDocument.Open(docxPath, isEditable: false);
        var body = GetRequiredBody(doc);

        var blocks = ExtractAllBlocks(body, out _, doc);
        var revisions = ExtractRevisions(body);
        var comments = ExtractComments(doc, body);
        var pageSetup = WordDeepEngine.InspectPageSetup(doc);
        var headerFooter = WordDeepEngine.InspectHeaderFooter(doc);
        var properties = WordDeepEngine.InspectDocumentProperties(doc);

        return new WordProjectionResult(blocks, revisions, comments, pageSetup, headerFooter, properties);
    }

    public WordSearchReplaceResult SearchAndReplace(
        string docxPath,
        string query,
        string? replaceWith = null,
        bool caseSensitive = false,
        bool dryRun = true,
        string author = "agent:mcp")
    {
        if (string.IsNullOrEmpty(query))
        {
            throw new ArgumentException("Query cannot be empty.", nameof(query));
        }

        EnsureFileExists(docxPath);
        var comparison = caseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        var matches = new List<WordSearchMatch>();
        var totalHits = 0;

        // Pass 1: find all matching block IDs and exact case-matched substrings
        var pendingOps = new List<(string BlockId, string ExactHit)>();
        using (var readDoc = WordprocessingDocument.Open(docxPath, isEditable: false))
        {
            var body = GetRequiredBody(readDoc);
            var blocks = ExtractAllBlocks(body, out _);
            foreach (var blk in blocks)
            {
                var idx = 0;
                var blockHits = 0;
                while ((idx = blk.PlainText.IndexOf(query, idx, comparison)) >= 0)
                {
                    blockHits++;
                    var exact = blk.PlainText.Substring(idx, query.Length);
                    pendingOps.Add((blk.BlockId, exact));
                    idx += query.Length;
                }
                if (blockHits > 0)
                {
                    totalHits += blockHits;
                    var snippet = blk.PlainText.Length <= 140 ? blk.PlainText : blk.PlainText[..140] + "...";
                    matches.Add(new WordSearchMatch(blk.BlockId, blk.Kind, snippet, blockHits));
                }
            }
        }

        if (!dryRun && pendingOps.Count > 0)
        {
            var effectiveAuthor = string.IsNullOrWhiteSpace(author) ? "agent:mcp" : author.Trim();
            foreach (var op in pendingOps)
            {
                ProposeEdit(docxPath, new WordProposeEditRequest(
                    op.BlockId,
                    op.ExactHit,
                    replaceWith ?? string.Empty,
                    effectiveAuthor));
            }
        }

        return new WordSearchReplaceResult(query, dryRun, totalHits, matches.Count, matches);
    }

    public WordInsertStructureResult InsertStructure(string docxPath, WordInsertStructureRequest request)
    {
        EnsureFileExists(docxPath);
        var kind = (request.Kind ?? string.Empty).Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(kind))
        {
            throw new ArgumentException("Kind is required.", nameof(request));
        }

        using var doc = WordprocessingDocument.Open(docxPath, isEditable: true);
        var body = GetRequiredBody(doc);

        var elementsToInsert = new List<OpenXmlElement>();
        switch (kind)
        {
            case "heading1":
            case "heading2":
            case "heading3":
            {
                var styleId = kind == "heading1" ? "Heading1" : kind == "heading2" ? "Heading2" : "Heading3";
                var sizeHalfPt = kind == "heading1" ? "32" : kind == "heading2" ? "26" : "22";
                elementsToInsert.Add(new Paragraph(
                    new ParagraphProperties(new ParagraphStyleId { Val = styleId }),
                    new Run(
                        new RunProperties(new Bold(), new FontSize { Val = sizeHalfPt }),
                        new Text(request.Text ?? string.Empty) { Space = SpaceProcessingModeValues.Preserve })));
                break;
            }
            case "paragraph":
            {
                elementsToInsert.Add(new Paragraph(
                    new Run(new Text(request.Text ?? string.Empty) { Space = SpaceProcessingModeValues.Preserve })));
                break;
            }
            case "bullets":
            {
                var items = request.Items is { Count: > 0 }
                    ? request.Items
                    : string.IsNullOrWhiteSpace(request.Text)
                        ? []
                        : request.Text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                foreach (var item in items)
                {
                    elementsToInsert.Add(new Paragraph(
                        new Run(new Text($"• {item}") { Space = SpaceProcessingModeValues.Preserve })));
                }
                break;
            }
            case "table":
            {
                var rows = request.TableRows ?? [];
                if (rows.Count == 0)
                {
                    throw new ArgumentException("table_rows must contain at least one row when kind='table'.");
                }
                var maxCols = Math.Max(1, rows.Max(r => r.Count));
                var colWidthTwips = Math.Max(1200, 9360 / maxCols).ToString();
                var grid = new TableGrid();
                for (var c = 0; c < maxCols; c++)
                {
                    grid.AppendChild(new GridColumn { Width = colWidthTwips });
                }

                var tbl = new Table(
                    new TableProperties(
                        new TableBorders(
                            new TopBorder { Val = BorderValues.Single, Size = 4, Color = "CBD5E1" },
                            new LeftBorder { Val = BorderValues.Single, Size = 4, Color = "CBD5E1" },
                            new BottomBorder { Val = BorderValues.Single, Size = 4, Color = "CBD5E1" },
                            new RightBorder { Val = BorderValues.Single, Size = 4, Color = "CBD5E1" },
                            new InsideHorizontalBorder { Val = BorderValues.Single, Size = 4, Color = "E2E8F0" },
                            new InsideVerticalBorder { Val = BorderValues.Single, Size = 4, Color = "E2E8F0" })),
                    grid);

                for (var r = 0; r < rows.Count; r++)
                {
                    var tr = new TableRow();
                    for (var c = 0; c < maxCols; c++)
                    {
                        var cellText = c < rows[r].Count ? rows[r][c] : string.Empty;
                        var run = r == 0
                            ? new Run(new RunProperties(new Bold()), new Text(cellText ?? string.Empty) { Space = SpaceProcessingModeValues.Preserve })
                            : new Run(new Text(cellText ?? string.Empty) { Space = SpaceProcessingModeValues.Preserve });
                        tr.AppendChild(new TableCell(new Paragraph(run)));
                    }
                    tbl.AppendChild(tr);
                }
                elementsToInsert.Add(tbl);
                break;
            }
            case "page_break":
            {
                elementsToInsert.Add(new Paragraph(new Run(new Break { Type = BreakValues.Page })));
                break;
            }
            default:
                throw new ArgumentException($"Unsupported word_insert_structure kind '{request.Kind}'.");
        }

        OpenXmlElement? anchor = null;
        if (!string.IsNullOrWhiteSpace(request.AnchorBlockId))
        {
            var (p, _) = LocateParagraphByBlockId(body, request.AnchorBlockId.Trim());
            // Walk up to top-level body child (in case block_id was inside a table)
            OpenXmlElement cur = p;
            while (cur.Parent is not null && cur.Parent != body)
            {
                cur = cur.Parent;
            }
            if (cur.Parent == body) anchor = cur;
        }

        var pos = string.Equals(request.Position, "before", StringComparison.OrdinalIgnoreCase) ? "before" : "after";
        if (anchor is not null)
        {
            if (pos == "before")
            {
                foreach (var el in elementsToInsert)
                {
                    body.InsertBefore(el, anchor);
                }
            }
            else
            {
                var cursor = anchor;
                foreach (var el in elementsToInsert)
                {
                    body.InsertAfter(el, cursor);
                    cursor = el;
                }
            }
        }
        else
        {
            var sectPr = body.Elements<SectionProperties>().LastOrDefault();
            foreach (var el in elementsToInsert)
            {
                if (sectPr is not null)
                {
                    body.InsertBefore(el, sectPr);
                }
                else
                {
                    body.AppendChild(el);
                }
            }
        }

        doc.MainDocumentPart?.Document?.Save();
        return new WordInsertStructureResult(kind, request.AnchorBlockId, pos, elementsToInsert.Count);
    }

    public WordProposeEditResult ProposeEdit(string docxPath, WordProposeEditRequest request)
    {
        EnsureFileExists(docxPath);
        if (string.IsNullOrEmpty(request.FindText) && string.IsNullOrEmpty(request.ReplaceText))
        {
            throw new ArgumentException("At least one of FindText or ReplaceText must be non-empty.");
        }

        using var doc = WordprocessingDocument.Open(docxPath, isEditable: true);
        var body = GetRequiredBody(doc);
        var (paragraph, kind) = LocateParagraphByBlockId(body, request.BlockId);

        var beforeRecord = BuildBlockRecord(request.BlockId, kind, paragraph);
        if (!string.IsNullOrWhiteSpace(request.ExpectedContentHash) &&
            !string.Equals(beforeRecord.ContentHash, request.ExpectedContentHash, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"Content hash mismatch on block '{request.BlockId}': expected {request.ExpectedContentHash}, actual {beforeRecord.ContentHash}.");
        }

        var nextId = GetNextId(doc);
        var utcNow = DateTime.UtcNow;
        string? delRevId = null;
        string? insRevId = null;

        if (string.IsNullOrEmpty(request.FindText))
        {
            insRevId = (nextId++).ToString();
            var lastRPr = paragraph.Elements<Run>().LastOrDefault()?.RunProperties?.CloneNode(true) as RunProperties;
            var insRun = CreateInsertedRun(insRevId, request.Author, utcNow, request.ReplaceText, lastRPr);
            paragraph.AppendChild(insRun);
        }
        else
        {
            var runSpans = CollectDirectTextRuns(paragraph, out var combinedText);
            var matchStart = combinedText.IndexOf(request.FindText, StringComparison.Ordinal);
            if (matchStart < 0)
            {
                throw new InvalidOperationException(
                    $"Anchor text '{request.FindText}' not found in block '{request.BlockId}'.");
            }

            var matchEnd = matchStart + request.FindText.Length;
            var overlaps = runSpans
                .Where(s => s.End > matchStart && s.Start < matchEnd)
                .ToList();

            var anchorNode = overlaps[0].Run;
            var firstRPr = overlaps[0].Run.RunProperties?.CloneNode(true) as RunProperties;

            var firstOverlapStart = Math.Max(matchStart, overlaps[0].Start) - overlaps[0].Start;
            if (firstOverlapStart > 0)
            {
                var prefix = overlaps[0].Text[..firstOverlapStart];
                paragraph.InsertBefore(CreateTextRun(prefix, firstRPr), anchorNode);
            }

            delRevId = (nextId++).ToString();
            var deletedRun = new DeletedRun
            {
                Id = delRevId,
                Author = request.Author,
                Date = DateTimeValue.FromDateTime(utcNow)
            };

            foreach (var span in overlaps)
            {
                var sliceStart = Math.Max(matchStart, span.Start) - span.Start;
                var sliceEnd = Math.Min(matchEnd, span.End) - span.Start;
                var sliceText = span.Text[sliceStart..sliceEnd];
                var sliceRPr = span.Run.RunProperties?.CloneNode(true) as RunProperties;
                deletedRun.AppendChild(CreateDeletedTextRun(sliceText, sliceRPr));
            }
            paragraph.InsertBefore(deletedRun, anchorNode);

            if (!string.IsNullOrEmpty(request.ReplaceText))
            {
                insRevId = (nextId++).ToString();
                var insRun = CreateInsertedRun(insRevId, request.Author, utcNow, request.ReplaceText, firstRPr);
                paragraph.InsertBefore(insRun, anchorNode);
            }

            var lastSpan = overlaps[^1];
            var lastOverlapEnd = Math.Min(matchEnd, lastSpan.End) - lastSpan.Start;
            if (lastOverlapEnd < lastSpan.Text.Length)
            {
                var suffix = lastSpan.Text[lastOverlapEnd..];
                var lastRPr = lastSpan.Run.RunProperties?.CloneNode(true) as RunProperties;
                paragraph.InsertBefore(CreateTextRun(suffix, lastRPr), anchorNode);
            }

            foreach (var span in overlaps)
            {
                span.Run.Remove();
            }
        }

        doc.MainDocumentPart!.Document!.Save();
        var updatedBlock = BuildBlockRecord(request.BlockId, kind, paragraph);

        return new WordProposeEditResult(
            request.BlockId,
            delRevId,
            insRevId,
            updatedBlock.ContentHash,
            updatedBlock);
    }

    public WordAddCommentResult AddComment(string docxPath, WordAddCommentRequest request)
    {
        EnsureFileExists(docxPath);
        if (string.IsNullOrWhiteSpace(request.CommentText))
        {
            throw new ArgumentException("CommentText cannot be empty.", nameof(request));
        }

        using var doc = WordprocessingDocument.Open(docxPath, isEditable: true);
        var mainPart = doc.MainDocumentPart
            ?? throw new InvalidDataException("Invalid DOCX: missing MainDocumentPart.");
        var body = GetRequiredBody(doc);
        var (paragraph, _) = LocateParagraphByBlockId(body, request.BlockId);

        List<(Run Run, int Start, int End, string Text)>? precheckedSpans = null;
        var matchStart = -1;
        if (!string.IsNullOrEmpty(request.AnchorText))
        {
            precheckedSpans = CollectDirectTextRuns(paragraph, out var combinedText);
            matchStart = combinedText.IndexOf(request.AnchorText, StringComparison.Ordinal);
            if (matchStart < 0)
            {
                throw new InvalidOperationException(
                    $"Comment anchor text '{request.AnchorText}' not found in block '{request.BlockId}'.");
            }
        }

        var commentsPart = mainPart.WordprocessingCommentsPart ?? mainPart.AddNewPart<WordprocessingCommentsPart>();
        commentsPart.Comments ??= new Comments();

        var commentId = GetNextId(doc).ToString();
        var utcNow = DateTime.UtcNow;
        var initials = string.IsNullOrWhiteSpace(request.Initials)
            ? request.Author[..Math.Min(2, request.Author.Length)].ToUpperInvariant()
            : request.Initials;

        var comment = new Comment
        {
            Id = commentId,
            Author = request.Author,
            Initials = initials,
            Date = DateTimeValue.FromDateTime(utcNow)
        };
        comment.AppendChild(new Paragraph(CreateTextRun(request.CommentText, null)));
        commentsPart.Comments.AppendChild(comment);
        commentsPart.Comments.Save();

        if (!string.IsNullOrEmpty(request.AnchorText))
        {
            var runSpans = precheckedSpans!;
            var matchEnd = matchStart + request.AnchorText.Length;
            var overlaps = runSpans.Where(s => s.End > matchStart && s.Start < matchEnd).ToList();
            var anchorNode = overlaps[0].Run;

            var firstOffset = Math.Max(matchStart, overlaps[0].Start) - overlaps[0].Start;
            if (firstOffset > 0)
            {
                var prefixRPr = overlaps[0].Run.RunProperties?.CloneNode(true) as RunProperties;
                paragraph.InsertBefore(CreateTextRun(overlaps[0].Text[..firstOffset], prefixRPr), anchorNode);
            }

            paragraph.InsertBefore(new CommentRangeStart { Id = commentId }, anchorNode);

            foreach (var span in overlaps)
            {
                var sliceStart = Math.Max(matchStart, span.Start) - span.Start;
                var sliceEnd = Math.Min(matchEnd, span.End) - span.Start;
                var sliceRPr = span.Run.RunProperties?.CloneNode(true) as RunProperties;
                paragraph.InsertBefore(CreateTextRun(span.Text[sliceStart..sliceEnd], sliceRPr), anchorNode);
            }

            paragraph.InsertBefore(new CommentRangeEnd { Id = commentId }, anchorNode);
            paragraph.InsertBefore(new Run(new CommentReference { Id = commentId }), anchorNode);

            var lastSpan = overlaps[^1];
            var lastOffset = Math.Min(matchEnd, lastSpan.End) - lastSpan.Start;
            if (lastOffset < lastSpan.Text.Length)
            {
                var suffixRPr = lastSpan.Run.RunProperties?.CloneNode(true) as RunProperties;
                paragraph.InsertBefore(CreateTextRun(lastSpan.Text[lastOffset..], suffixRPr), anchorNode);
            }

            foreach (var span in overlaps)
            {
                span.Run.Remove();
            }
        }
        else
        {
            var firstContent = paragraph.ChildElements.FirstOrDefault(c => c is not ParagraphProperties);
            if (firstContent is not null)
            {
                paragraph.InsertBefore(new CommentRangeStart { Id = commentId }, firstContent);
            }
            else
            {
                paragraph.AppendChild(new CommentRangeStart { Id = commentId });
            }

            paragraph.AppendChild(new CommentRangeEnd { Id = commentId });
            paragraph.AppendChild(new Run(new CommentReference { Id = commentId }));
        }

        mainPart.Document!.Save();
        return new WordAddCommentResult(commentId, request.BlockId, request.Author);
    }

    public WordResolveRevisionsResult ResolveRevisions(
        string docxPath,
        IReadOnlyCollection<string>? revisionIds,
        bool accept)
    {
        EnsureFileExists(docxPath);
        using var doc = WordprocessingDocument.Open(docxPath, isEditable: true);
        var body = GetRequiredBody(doc);

        var targetSet = revisionIds is { Count: > 0 }
            ? new HashSet<string>(revisionIds, StringComparer.Ordinal)
            : null;

        var acceptedCount = 0;
        var rejectedCount = 0;
        var resolvedIds = new List<string>();

        var insertedRuns = body.Descendants<InsertedRun>().ToList();
        foreach (var ins in insertedRuns)
        {
            var id = ins.Id?.Value ?? string.Empty;
            if (targetSet is not null && !targetSet.Contains(id)) continue;

            if (accept)
            {
                foreach (var child in ins.ChildElements.ToList())
                {
                    child.Remove();
                    ins.InsertBeforeSelf(child);
                }
                ins.Remove();
                acceptedCount++;
            }
            else
            {
                ins.Remove();
                rejectedCount++;
            }

            resolvedIds.Add(id);
        }

        var deletedRuns = body.Descendants<DeletedRun>().ToList();
        foreach (var del in deletedRuns)
        {
            if (del.Parent is null) continue;
            var id = del.Id?.Value ?? string.Empty;
            if (targetSet is not null && !targetSet.Contains(id)) continue;

            if (accept)
            {
                del.Remove();
                acceptedCount++;
            }
            else
            {
                foreach (var child in del.ChildElements.ToList())
                {
                    if (child is Run run)
                    {
                        var restoredRun = ConvertDeletedRunToNormalRun(run);
                        del.InsertBeforeSelf(restoredRun);
                    }
                    else
                    {
                        child.Remove();
                        del.InsertBeforeSelf(child);
                    }
                }
                del.Remove();
                rejectedCount++;
            }

            resolvedIds.Add(id);
        }

        doc.MainDocumentPart!.Document!.Save();
        return new WordResolveRevisionsResult(acceptedCount, rejectedCount, resolvedIds);
    }

    internal static List<WordBlockRecord> ExtractAllBlocks(Body body, out int tableCount, WordprocessingDocument? doc = null)
    {
        var blocks = new List<WordBlockRecord>();
        var pIndex = 0;
        var tIndex = 0;

        foreach (var element in body.ChildElements)
        {
            if (element is Paragraph p)
            {
                pIndex++;
                var blockId = $"p_{pIndex:D3}";
                var kind = DetectHeadingLevel(p).HasValue ? "heading" : "paragraph";
                blocks.Add(BuildBlockRecord(blockId, kind, p, doc));
            }
            else if (element is Table table)
            {
                tIndex++;
                var rIndex = 0;
                foreach (var row in table.Elements<TableRow>())
                {
                    rIndex++;
                    var cIndex = 0;
                    foreach (var cell in row.Elements<TableCell>())
                    {
                        cIndex++;
                        var cellParagraphs = cell.Elements<Paragraph>().ToList();
                        for (var cp = 0; cp < cellParagraphs.Count; cp++)
                        {
                            var blockId = cellParagraphs.Count == 1
                                ? $"tbl_{tIndex:D3}_r{rIndex}_c{cIndex}"
                                : $"tbl_{tIndex:D3}_r{rIndex}_c{cIndex}_p{cp + 1}";
                            blocks.Add(BuildBlockRecord(blockId, "table_cell", cellParagraphs[cp], doc));
                        }
                    }
                }
            }
        }

        tableCount = tIndex;
        return blocks;
    }

    internal static (Paragraph Paragraph, string Kind) LocateParagraphByBlockId(Body body, string blockId)
    {
        var pIndex = 0;
        var tIndex = 0;

        foreach (var element in body.ChildElements)
        {
            if (element is Paragraph p)
            {
                pIndex++;
                if ($"p_{pIndex:D3}".Equals(blockId, StringComparison.Ordinal))
                {
                    return (p, DetectHeadingLevel(p).HasValue ? "heading" : "paragraph");
                }
            }
            else if (element is Table table)
            {
                tIndex++;
                var rIndex = 0;
                foreach (var row in table.Elements<TableRow>())
                {
                    rIndex++;
                    var cIndex = 0;
                    foreach (var cell in row.Elements<TableCell>())
                    {
                        cIndex++;
                        var cellParagraphs = cell.Elements<Paragraph>().ToList();
                        for (var cp = 0; cp < cellParagraphs.Count; cp++)
                        {
                            var candidateId = cellParagraphs.Count == 1
                                ? $"tbl_{tIndex:D3}_r{rIndex}_c{cIndex}"
                                : $"tbl_{tIndex:D3}_r{rIndex}_c{cIndex}_p{cp + 1}";
                            if (candidateId.Equals(blockId, StringComparison.Ordinal))
                            {
                                return (cellParagraphs[cp], "table_cell");
                            }
                        }
                    }
                }
            }
        }

        throw new KeyNotFoundException($"Block '{blockId}' does not exist in document.");
    }

    internal static WordBlockRecord BuildBlockRecord(string blockId, string kind, Paragraph paragraph, WordprocessingDocument? doc = null)
    {
        var segments = new List<WordInlineSegment>();
        var visibleSb = new StringBuilder();
        var mainPart = doc?.MainDocumentPart;

        foreach (var child in paragraph.ChildElements)
        {
            if (child is Run run)
            {
                var text = ExtractNormalRunText(run);
                if (text.Length == 0) continue;
                var fmt = ExtractRichRunFormatting(run.RunProperties);
                segments.Add(new WordInlineSegment(
                    "text",
                    text,
                    Bold: fmt.Bold,
                    Italic: fmt.Italic,
                    Underline: fmt.Underline,
                    Strike: fmt.Strike,
                    ColorHex: fmt.ColorHex,
                    FontSizePt: fmt.FontSizePt,
                    FontName: fmt.FontName,
                    HighlightColor: fmt.HighlightColor));
                visibleSb.Append(text);
            }
            else if (child is Hyperlink hyperlink)
            {
                string? linkUrl = null;
                if (hyperlink.Id?.Value is { Length: > 0 } relId && mainPart is not null)
                {
                    linkUrl = mainPart.HyperlinkRelationships
                        .FirstOrDefault(r => string.Equals(r.Id, relId, StringComparison.Ordinal))
                        ?.Uri?.ToString();
                }

                foreach (var hRun in hyperlink.Elements<Run>())
                {
                    var text = ExtractNormalRunText(hRun);
                    if (text.Length == 0) continue;
                    var fmt = ExtractRichRunFormatting(hRun.RunProperties);
                    segments.Add(new WordInlineSegment(
                        "link",
                        text,
                        Bold: fmt.Bold,
                        Italic: fmt.Italic,
                        Underline: fmt.Underline || linkUrl is not null,
                        Strike: fmt.Strike,
                        ColorHex: fmt.ColorHex ?? "#0B57D0",
                        FontSizePt: fmt.FontSizePt,
                        FontName: fmt.FontName,
                        HighlightColor: fmt.HighlightColor,
                        LinkUrl: linkUrl));
                    visibleSb.Append(text);
                }
            }
            else if (child is InsertedRun ins)
            {
                var text = string.Concat(ins.Descendants<Text>().Select(t => t.Text));
                if (text.Length == 0) continue;
                var firstRun = ins.Elements<Run>().FirstOrDefault();
                var fmt = ExtractRichRunFormatting(firstRun?.RunProperties);
                segments.Add(new WordInlineSegment(
                    "ins",
                    text,
                    ins.Id?.Value,
                    ins.Author?.Value,
                    fmt.Bold,
                    fmt.Italic,
                    fmt.Underline,
                    fmt.Strike,
                    fmt.ColorHex,
                    fmt.FontSizePt,
                    fmt.FontName,
                    fmt.HighlightColor));
                visibleSb.Append(text);
            }
            else if (child is DeletedRun del)
            {
                var text = string.Concat(del.Descendants<DeletedText>().Select(t => t.Text));
                if (text.Length == 0) continue;
                var firstRun = del.Elements<Run>().FirstOrDefault();
                var fmt = ExtractRichRunFormatting(firstRun?.RunProperties);
                segments.Add(new WordInlineSegment(
                    "del",
                    text,
                    del.Id?.Value,
                    del.Author?.Value,
                    fmt.Bold,
                    fmt.Italic,
                    fmt.Underline,
                    fmt.Strike,
                    fmt.ColorHex,
                    fmt.FontSizePt,
                    fmt.FontName,
                    fmt.HighlightColor));
            }
        }

        var plainText = visibleSb.ToString();
        var hashInput = string.Join('|', segments.Select(s => $"{s.Kind}:{s.RevisionId}:{s.Text}"));
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(hashInput)))[..12].ToLowerInvariant();
        var pPr = paragraph.ParagraphProperties;
        var styleId = pPr?.ParagraphStyleId?.Val?.Value;

        string? alignment = null;
        if (pPr?.Justification?.Val?.Value is { } jc)
        {
            if (jc == JustificationValues.Center) alignment = "center";
            else if (jc == JustificationValues.Right || jc == JustificationValues.End) alignment = "right";
            else if (jc == JustificationValues.Both) alignment = "justify";
            else if (jc == JustificationValues.Left || jc == JustificationValues.Start) alignment = "left";
        }

        var (listKind, listLevel) = doc is not null
            ? WordDeepEngine.ResolveParagraphListInfo(doc, paragraph)
            : (null, null);

        var rawFill = WordDeepEngine.NormalizeHexOrNull(pPr?.Shading?.Fill?.Value);
        var shadingHex = rawFill is not null ? $"#{rawFill}" : null;
        var hasImage = paragraph.Descendants<Drawing>().Any();

        return new WordBlockRecord(
            blockId,
            kind,
            DetectHeadingLevel(paragraph),
            styleId,
            plainText,
            hash,
            segments,
            alignment,
            listKind,
            listLevel,
            shadingHex,
            hasImage);
    }

    private static List<WordRevisionSummary> ExtractRevisions(Body body)
    {
        var result = new List<WordRevisionSummary>();
        var blocks = MapParagraphToBlockId(body);

        foreach (var (paragraph, blockId) in blocks)
        {
            foreach (var child in paragraph.ChildElements)
            {
                if (child is InsertedRun ins)
                {
                    result.Add(new WordRevisionSummary(
                        ins.Id?.Value ?? string.Empty,
                        "ins",
                        blockId,
                        ins.Author?.Value ?? string.Empty,
                        ins.Date?.Value,
                        string.Concat(ins.Descendants<Text>().Select(t => t.Text))));
                }
                else if (child is DeletedRun del)
                {
                    result.Add(new WordRevisionSummary(
                        del.Id?.Value ?? string.Empty,
                        "del",
                        blockId,
                        del.Author?.Value ?? string.Empty,
                        del.Date?.Value,
                        string.Concat(del.Descendants<DeletedText>().Select(t => t.Text))));
                }
            }
        }

        return result;
    }

    private static List<WordCommentSummary> ExtractComments(WordprocessingDocument doc, Body body)
    {
        var commentsPart = doc.MainDocumentPart?.WordprocessingCommentsPart;
        if (commentsPart?.Comments is null) return [];

        var anchorMap = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (paragraph, blockId) in MapParagraphToBlockId(body))
        {
            foreach (var start in paragraph.Descendants<CommentRangeStart>())
            {
                var cid = start.Id?.Value;
                if (!string.IsNullOrEmpty(cid) && !anchorMap.ContainsKey(cid))
                {
                    anchorMap[cid] = blockId;
                }
            }
        }

        var list = new List<WordCommentSummary>();
        foreach (var comment in commentsPart.Comments.Elements<Comment>())
        {
            var cid = comment.Id?.Value ?? string.Empty;
            var text = string.Concat(comment.Descendants<Text>().Select(t => t.Text));
            anchorMap.TryGetValue(cid, out var blockId);
            list.Add(new WordCommentSummary(
                cid,
                blockId ?? string.Empty,
                comment.Author?.Value ?? string.Empty,
                comment.Date?.Value,
                text));
        }

        return list;
    }

    internal static List<(Paragraph Paragraph, string BlockId)> MapParagraphToBlockId(Body body)
    {
        var map = new List<(Paragraph, string)>();
        var pIndex = 0;
        var tIndex = 0;

        foreach (var element in body.ChildElements)
        {
            if (element is Paragraph p)
            {
                pIndex++;
                map.Add((p, $"p_{pIndex:D3}"));
            }
            else if (element is Table table)
            {
                tIndex++;
                var rIndex = 0;
                foreach (var row in table.Elements<TableRow>())
                {
                    rIndex++;
                    var cIndex = 0;
                    foreach (var cell in row.Elements<TableCell>())
                    {
                        cIndex++;
                        var cellParagraphs = cell.Elements<Paragraph>().ToList();
                        for (var cp = 0; cp < cellParagraphs.Count; cp++)
                        {
                            var id = cellParagraphs.Count == 1
                                ? $"tbl_{tIndex:D3}_r{rIndex}_c{cIndex}"
                                : $"tbl_{tIndex:D3}_r{rIndex}_c{cIndex}_p{cp + 1}";
                            map.Add((cellParagraphs[cp], id));
                        }
                    }
                }
            }
        }

        return map;
    }

    internal static List<(Run Run, int Start, int End, string Text)> CollectDirectTextRuns(
        Paragraph paragraph,
        out string combinedText)
    {
        var spans = new List<(Run, int, int, string)>();
        var sb = new StringBuilder();
        var cursor = 0;

        foreach (var run in paragraph.Elements<Run>())
        {
            var text = ExtractNormalRunText(run);
            if (text.Length == 0) continue;
            spans.Add((run, cursor, cursor + text.Length, text));
            sb.Append(text);
            cursor += text.Length;
        }

        combinedText = sb.ToString();
        return spans;
    }

    private static string ExtractNormalRunText(Run run) =>
        string.Concat(run.Elements<Text>().Select(t => t.Text));

    private readonly record struct RichRunFormatting(
        bool Bold,
        bool Italic,
        bool Underline,
        bool Strike,
        string? ColorHex,
        double? FontSizePt,
        string? FontName,
        string? HighlightColor);

    private static RichRunFormatting ExtractRichRunFormatting(RunProperties? rPr)
    {
        if (rPr is null) return default;
        var bold = rPr.Bold is not null && (rPr.Bold.Val is null || rPr.Bold.Val.Value);
        var italic = rPr.Italic is not null && (rPr.Italic.Val is null || rPr.Italic.Val.Value);
        var underline = rPr.Underline?.Val?.Value is { } uVal && uVal != UnderlineValues.None;
        var strike = rPr.Strike is not null && (rPr.Strike.Val is null || rPr.Strike.Val.Value);

        var normHex = WordDeepEngine.NormalizeHexOrNull(rPr.Color?.Val?.Value);
        var colorHex = normHex is not null ? $"#{normHex}" : null;

        double? fontSizePt = null;
        if (int.TryParse(rPr.FontSize?.Val?.Value, out var halfPt) && halfPt > 0)
        {
            fontSizePt = halfPt / 2.0;
        }

        var fontName = rPr.RunFonts?.Ascii?.Value
                       ?? rPr.RunFonts?.EastAsia?.Value
                       ?? rPr.RunFonts?.HighAnsi?.Value;
        var highlight = rPr.Highlight?.Val?.Value.ToString();

        return new RichRunFormatting(bold, italic, underline, strike, colorHex, fontSizePt, fontName, highlight);
    }

    internal static int? DetectHeadingLevel(Paragraph p)
    {
        var pPr = p.ParagraphProperties;
        var styleId = pPr?.ParagraphStyleId?.Val?.Value;
        if (!string.IsNullOrWhiteSpace(styleId))
        {
            var trimmed = styleId.Trim();
            if (trimmed.StartsWith("Heading", StringComparison.OrdinalIgnoreCase) &&
                int.TryParse(trimmed["Heading".Length..].Trim(), out var level) &&
                level is >= 1 and <= 6)
            {
                return level;
            }
            if (trimmed.StartsWith("标题", StringComparison.Ordinal) &&
                int.TryParse(trimmed["标题".Length..].Trim(), out var zhLevel) &&
                zhLevel is >= 1 and <= 6)
            {
                return zhLevel;
            }
        }

        if (pPr?.OutlineLevel?.Val?.Value is { } outlineLvl && outlineLvl is >= 0 and <= 5)
        {
            return outlineLvl + 1;
        }

        return null;
    }

    internal static int GetNextId(WordprocessingDocument doc)
    {
        var maxId = 0;
        var body = doc.MainDocumentPart?.Document?.Body;
        if (body is not null)
        {
            foreach (var ins in body.Descendants<InsertedRun>())
            {
                if (int.TryParse(ins.Id?.Value, out var id) && id > maxId) maxId = id;
            }
            foreach (var del in body.Descendants<DeletedRun>())
            {
                if (int.TryParse(del.Id?.Value, out var id) && id > maxId) maxId = id;
            }
        }

        var comments = doc.MainDocumentPart?.WordprocessingCommentsPart?.Comments;
        if (comments is not null)
        {
            foreach (var c in comments.Elements<Comment>())
            {
                if (int.TryParse(c.Id?.Value, out var id) && id > maxId) maxId = id;
            }
        }

        return maxId + 1;
    }

    private static Run CreateTextRun(string text, RunProperties? rPr)
    {
        var run = new Run();
        if (rPr is not null)
        {
            run.AppendChild(rPr.CloneNode(true));
        }
        run.AppendChild(new Text(text) { Space = SpaceProcessingModeValues.Preserve });
        return run;
    }

    private static Run CreateDeletedTextRun(string text, RunProperties? rPr)
    {
        var run = new Run();
        if (rPr is not null)
        {
            run.AppendChild(rPr.CloneNode(true));
        }
        run.AppendChild(new DeletedText(text) { Space = SpaceProcessingModeValues.Preserve });
        return run;
    }

    private static InsertedRun CreateInsertedRun(
        string id,
        string author,
        DateTime utcNow,
        string text,
        RunProperties? rPr)
    {
        var ins = new InsertedRun
        {
            Id = id,
            Author = author,
            Date = DateTimeValue.FromDateTime(utcNow)
        };
        ins.AppendChild(CreateTextRun(text, rPr));
        return ins;
    }

    private static Run ConvertDeletedRunToNormalRun(Run deletedChildRun)
    {
        var restored = new Run();
        if (deletedChildRun.RunProperties is not null)
        {
            restored.AppendChild(deletedChildRun.RunProperties.CloneNode(true));
        }

        foreach (var child in deletedChildRun.ChildElements)
        {
            if (child is RunProperties) continue;
            if (child is DeletedText dt)
            {
                restored.AppendChild(new Text(dt.Text) { Space = SpaceProcessingModeValues.Preserve });
            }
            else
            {
                restored.AppendChild(child.CloneNode(true));
            }
        }

        return restored;
    }

    internal static Body GetRequiredBody(WordprocessingDocument doc) =>
        doc.MainDocumentPart?.Document?.Body
        ?? throw new InvalidDataException("Invalid DOCX: missing MainDocumentPart or Body.");

    internal static void EnsureFileExists(string docxPath)
    {
        if (!File.Exists(docxPath))
        {
            throw new FileNotFoundException("DOCX file not found.", docxPath);
        }
    }
}

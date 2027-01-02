using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using A = DocumentFormat.OpenXml.Drawing;
using DW = DocumentFormat.OpenXml.Drawing.Wordprocessing;
using PIC = DocumentFormat.OpenXml.Drawing.Pictures;

namespace Studio.Host.Adapters.Word;

public sealed class WordDeepEngine
{
    private const long EmusPerInch = 914400L;
    private const int TwipsPerInch = 1440;
    private const int MaxImageBytes = 15 * 1024 * 1024;

    private static readonly Type[] ParagraphPropertyOrder =
    [
        typeof(ParagraphStyleId),
        typeof(KeepNext),
        typeof(KeepLines),
        typeof(PageBreakBefore),
        typeof(NumberingProperties),
        typeof(ParagraphBorders),
        typeof(Shading),
        typeof(Tabs),
        typeof(SpacingBetweenLines),
        typeof(Indentation),
        typeof(Justification),
        typeof(OutlineLevel),
        typeof(ParagraphMarkRunProperties)
    ];

    private static readonly Type[] RunPropertyOrder =
    [
        typeof(RunStyle),
        typeof(RunFonts),
        typeof(Bold),
        typeof(BoldComplexScript),
        typeof(Italic),
        typeof(ItalicComplexScript),
        typeof(Strike),
        typeof(Color),
        typeof(FontSize),
        typeof(FontSizeComplexScript),
        typeof(Highlight),
        typeof(Underline),
        typeof(Shading)
    ];

    private static readonly Type[] TableCellPropertyOrder =
    [
        typeof(TableCellWidth),
        typeof(GridSpan),
        typeof(VerticalMerge),
        typeof(TableCellBorders),
        typeof(Shading),
        typeof(TableCellMargin),
        typeof(TableCellVerticalAlignment)
    ];

    private static readonly Type[] SectionPropertyOrder =
    [
        typeof(HeaderReference),
        typeof(FooterReference),
        typeof(PageSize),
        typeof(PageMargin),
        typeof(Columns),
        typeof(DocGrid)
    ];

    public WordFormatBlocksResult FormatBlocks(string docxPath, WordFormatBlocksRequest request)
    {
        OpenXmlWordEngine.EnsureFileExists(docxPath);
        if (request.BlockIds is null || request.BlockIds.Count == 0)
        {
            throw new ArgumentException("At least one block_id is required.", nameof(request));
        }

        using var doc = WordprocessingDocument.Open(docxPath, isEditable: true);
        var body = OpenXmlWordEngine.GetRequiredBody(doc);
        var updatedIds = new List<string>();
        int? activeListNumId = null;

        var listKind = request.ListKind?.Trim().ToLowerInvariant();
        if (listKind is "bullet" or "decimal")
        {
            activeListNumId = EnsureNumberingList(doc, listKind);
        }
        else if (listKind is not null and not "none" and not "")
        {
            throw new ArgumentException($"Unsupported list_kind '{request.ListKind}'. Expected bullet, decimal, or none.");
        }

        foreach (var rawId in request.BlockIds.Where(id => !string.IsNullOrWhiteSpace(id)).Distinct(StringComparer.Ordinal))
        {
            var blockId = rawId.Trim();
            var (paragraph, _) = OpenXmlWordEngine.LocateParagraphByBlockId(body, blockId);
            ApplyParagraphFormatting(paragraph, request, activeListNumId, listKind);
            ApplyRunsFormatting(paragraph, request);
            updatedIds.Add(blockId);
        }

        doc.MainDocumentPart!.Document!.Save();
        return new WordFormatBlocksResult(updatedIds.Count, updatedIds);
    }

    public WordManageTableResult ManageTable(string docxPath, WordManageTableRequest request)
    {
        OpenXmlWordEngine.EnsureFileExists(docxPath);
        var action = (request.Action ?? string.Empty).Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(action))
        {
            throw new ArgumentException("Action is required.", nameof(request));
        }

        if (action == "inspect")
        {
            using var readDoc = WordprocessingDocument.Open(docxPath, isEditable: false);
            var readBody = OpenXmlWordEngine.GetRequiredBody(readDoc);
            var (tbl, resolvedId) = ResolveTable(readBody, request.TableId);
            var (rows, cols, preview) = InspectTableMatrix(tbl);
            return new WordManageTableResult(action, resolvedId, rows, cols, $"Inspected {resolvedId} ({rows}x{cols}).", preview);
        }

        using var doc = WordprocessingDocument.Open(docxPath, isEditable: true);
        var body = OpenXmlWordEngine.GetRequiredBody(doc);
        var (table, tableId) = ResolveTable(body, request.TableId);
        EnsureTableStructure(table);

        string summary;
        switch (action)
        {
            case "add_row":
            {
                var colCount = GetTableColumnCount(table);
                var existingRows = table.Elements<TableRow>().ToList();
                var insertAt = request.RowIndex.HasValue
                    ? Math.Clamp(request.RowIndex.Value - 1, 0, existingRows.Count)
                    : existingRows.Count;

                var newRow = new TableRow();
                for (var c = 0; c < colCount; c++)
                {
                    var text = request.RowValues is not null && c < request.RowValues.Count
                        ? request.RowValues[c] ?? string.Empty
                        : string.Empty;
                    newRow.AppendChild(CreateTableCell(text, bold: false));
                }

                if (insertAt < existingRows.Count)
                {
                    table.InsertBefore(newRow, existingRows[insertAt]);
                }
                else
                {
                    table.AppendChild(newRow);
                }
                summary = $"Added row #{insertAt + 1} to {tableId}.";
                break;
            }
            case "delete_row":
            {
                var rows = table.Elements<TableRow>().ToList();
                if (rows.Count <= 1)
                {
                    throw new InvalidOperationException("Cannot delete the last remaining row; use action='delete_table' instead.");
                }
                var idx = (request.RowIndex ?? rows.Count) - 1;
                if (idx < 0 || idx >= rows.Count)
                {
                    throw new ArgumentOutOfRangeException(nameof(request.RowIndex), $"Row index {idx + 1} out of range (1..{rows.Count}).");
                }
                rows[idx].Remove();
                summary = $"Deleted row #{idx + 1} from {tableId}.";
                break;
            }
            case "add_column":
            {
                var grid = table.GetFirstChild<TableGrid>()!;
                var gridCols = grid.Elements<GridColumn>().ToList();
                var insertAt = request.ColumnIndex.HasValue
                    ? Math.Clamp(request.ColumnIndex.Value - 1, 0, gridCols.Count)
                    : gridCols.Count;

                var newGridCol = new GridColumn { Width = "2000" };
                if (insertAt < gridCols.Count)
                {
                    grid.InsertBefore(newGridCol, gridCols[insertAt]);
                }
                else
                {
                    grid.AppendChild(newGridCol);
                }

                var rows = table.Elements<TableRow>().ToList();
                for (var r = 0; r < rows.Count; r++)
                {
                    var text = request.ColumnValues is not null && r < request.ColumnValues.Count
                        ? request.ColumnValues[r] ?? string.Empty
                        : string.Empty;
                    var cell = CreateTableCell(text, bold: r == 0 && !string.IsNullOrEmpty(text));
                    InsertCellAtLogicalColumn(rows[r], insertAt, cell);
                }
                summary = $"Added column #{insertAt + 1} to {tableId}.";
                break;
            }
            case "delete_column":
            {
                var grid = table.GetFirstChild<TableGrid>()!;
                var gridCols = grid.Elements<GridColumn>().ToList();
                if (gridCols.Count <= 1)
                {
                    throw new InvalidOperationException("Cannot delete the last remaining column; use action='delete_table' instead.");
                }
                var colIdx = (request.ColumnIndex ?? gridCols.Count) - 1;
                if (colIdx < 0 || colIdx >= gridCols.Count)
                {
                    throw new ArgumentOutOfRangeException(nameof(request.ColumnIndex), $"Column index {colIdx + 1} out of range (1..{gridCols.Count}).");
                }
                gridCols[colIdx].Remove();
                foreach (var row in table.Elements<TableRow>())
                {
                    RemoveLogicalColumnFromRow(row, colIdx);
                }
                summary = $"Deleted column #{colIdx + 1} from {tableId}.";
                break;
            }
            case "update_cell":
            {
                var rIdx = (request.RowIndex ?? 0) - 1;
                var cIdx = (request.ColumnIndex ?? 0) - 1;
                var rows = table.Elements<TableRow>().ToList();
                if (rIdx < 0 || rIdx >= rows.Count)
                {
                    throw new ArgumentOutOfRangeException(nameof(request.RowIndex), $"Row index {rIdx + 1} out of range (1..{rows.Count}).");
                }
                var targetCell = FindCellAtLogicalColumn(rows[rIdx], cIdx)
                    ?? throw new ArgumentOutOfRangeException(nameof(request.ColumnIndex), $"Column index {cIdx + 1} not found in row {rIdx + 1}.");

                var existingP = targetCell.Elements<Paragraph>().FirstOrDefault() ?? targetCell.AppendChild(new Paragraph());
                var firstRPr = existingP.Elements<Run>().FirstOrDefault()?.RunProperties?.CloneNode(true) as RunProperties;
                foreach (var child in existingP.ChildElements.Where(c => c is not ParagraphProperties).ToList())
                {
                    child.Remove();
                }
                existingP.AppendChild(CreateRun(request.CellText ?? string.Empty, firstRPr));
                foreach (var extraP in targetCell.Elements<Paragraph>().Skip(1).ToList())
                {
                    extraP.Remove();
                }
                summary = $"Updated cell R{rIdx + 1}C{cIdx + 1} in {tableId}.";
                break;
            }
            case "merge_cells":
            {
                var r1 = (request.RowIndex ?? 0) - 1;
                var c1 = (request.ColumnIndex ?? 0) - 1;
                var r2 = (request.EndRowIndex ?? request.RowIndex ?? 0) - 1;
                var c2 = (request.EndColumnIndex ?? request.ColumnIndex ?? 0) - 1;
                if (r1 < 0 || c1 < 0 || r2 < r1 || c2 < c1 || (r1 == r2 && c1 == c2))
                {
                    throw new ArgumentException("Invalid merge_cells range; specify 1-based row/column start and end spanning at least 2 cells.");
                }
                var rows = table.Elements<TableRow>().ToList();
                if (r2 >= rows.Count)
                {
                    throw new ArgumentOutOfRangeException(nameof(request.EndRowIndex), $"EndRowIndex {r2 + 1} exceeds row count {rows.Count}.");
                }
                var colCount = GetTableColumnCount(table);
                if (c2 >= colCount)
                {
                    throw new ArgumentOutOfRangeException(nameof(request.EndColumnIndex), $"EndColumnIndex {c2 + 1} exceeds column count {colCount}.");
                }

                MergeTableRectangle(rows, r1, c1, r2, c2);
                summary = $"Merged cells R{r1 + 1}C{c1 + 1}:R{r2 + 1}C{c2 + 1} in {tableId}.";
                break;
            }
            case "style_table":
            {
                ApplyTableStyle(table, request);
                summary = $"Applied styling to {tableId}.";
                break;
            }
            case "delete_table":
            {
                table.Remove();
                doc.MainDocumentPart!.Document!.Save();
                return new WordManageTableResult(action, tableId, 0, 0, $"Deleted table {tableId}.");
            }
            default:
                throw new ArgumentException($"Unsupported word_manage_table action '{request.Action}'.");
        }

        doc.MainDocumentPart!.Document!.Save();
        var (finalRows, finalCols, _) = InspectTableMatrix(table);
        return new WordManageTableResult(action, tableId, finalRows, finalCols, summary);
    }

    public WordManageSectionsResult ManageSections(string docxPath, WordManageSectionsRequest request)
    {
        OpenXmlWordEngine.EnsureFileExists(docxPath);
        var action = (request.Action ?? string.Empty).Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(action))
        {
            throw new ArgumentException("Action is required.", nameof(request));
        }

        if (action == "inspect")
        {
            using var readDoc = WordprocessingDocument.Open(docxPath, isEditable: false);
            return new WordManageSectionsResult(
                action,
                "Inspected document sections and properties.",
                PageSetup: InspectPageSetup(readDoc),
                HeaderFooter: InspectHeaderFooter(readDoc),
                Properties: InspectDocumentProperties(readDoc));
        }

        if (action == "export_markdown")
        {
            var md = ExportMarkdown(docxPath, Path.GetFileNameWithoutExtension(docxPath));
            return new WordManageSectionsResult(
                action,
                $"Exported {md.BlockCount} blocks ({md.WordCount} words) to Markdown.",
                Markdown: md.Markdown);
        }

        if (action == "reorder_section")
        {
            var reorder = ReorderOutlineSection(docxPath, new WordReorderOutlineRequest(
                SourceHeadingBlockId: request.SourceHeadingBlockId ?? string.Empty,
                TargetHeadingBlockId: request.TargetHeadingBlockId ?? string.Empty,
                Position: string.IsNullOrWhiteSpace(request.Position) ? "before" : request.Position!,
                Author: string.IsNullOrWhiteSpace(request.Author) ? "agent:mcp" : request.Author));
            return new WordManageSectionsResult(action, reorder.Summary, Reorder: reorder);
        }

        if (action == "apply_comment_edit")
        {
            var applied = ApplyCommentAction(
                docxPath,
                new OpenXmlWordEngine(),
                new WordApplyCommentRequest(
                    CommentId: request.CommentId ?? string.Empty,
                    Mode: string.IsNullOrWhiteSpace(request.CommentActionMode) ? "adopt" : request.CommentActionMode!,
                    ReplacementText: request.ReplacementText,
                    ResolveComment: request.ResolveComment ?? false,
                    Author: string.IsNullOrWhiteSpace(request.Author) ? "agent:mcp" : request.Author));
            return new WordManageSectionsResult(action, applied.Summary, CommentApply: applied);
        }

        if (action == "inspect_placeholders")
        {
            var ph = InspectTemplatePlaceholders(docxPath, Path.GetFileNameWithoutExtension(docxPath));
            return new WordManageSectionsResult(
                action,
                $"Found {ph.Placeholders.Count} unique template placeholder(s) ({ph.TotalOccurrences} occurrence(s)).",
                Placeholders: ph);
        }

        if (action == "fill_template")
        {
            var fill = FillTemplate(
                docxPath,
                Path.GetFileNameWithoutExtension(docxPath),
                request.TemplateValues ?? new Dictionary<string, string>());
            return new WordManageSectionsResult(action, fill.Summary, TemplateFill: fill);
        }

        using var doc = WordprocessingDocument.Open(docxPath, isEditable: true);
        var mainPart = doc.MainDocumentPart ?? throw new InvalidDataException("Invalid DOCX: missing MainDocumentPart.");
        var body = OpenXmlWordEngine.GetRequiredBody(doc);
        var sectPr = EnsureSectionProperties(body);
        string summary;
        var deletedCount = 0;

        switch (action)
        {
            case "set_header_footer":
            {
                if (request.HeaderText is not null)
                {
                    SetHeaderPartText(mainPart, sectPr, request.HeaderText);
                }
                if (request.FooterText is not null || request.IncludePageNumber == true)
                {
                    SetFooterPartText(mainPart, sectPr, request.FooterText ?? string.Empty, request.IncludePageNumber == true);
                }
                OrderChildren(sectPr, SectionPropertyOrder);
                summary = "Updated document header/footer.";
                break;
            }
            case "set_page_setup":
            {
                ApplyPageSetup(sectPr, request);
                OrderChildren(sectPr, SectionPropertyOrder);
                summary = "Updated page setup.";
                break;
            }
            case "set_properties":
            {
                var props = doc.PackageProperties;
                if (request.Title is not null) props.Title = request.Title;
                if (request.Subject is not null) props.Subject = request.Subject;
                if (request.Creator is not null) props.Creator = request.Creator;
                if (request.Keywords is not null) props.Keywords = request.Keywords;
                summary = "Updated document metadata properties.";
                break;
            }
            case "delete_blocks":
            {
                if (request.DeleteBlockIds is null || request.DeleteBlockIds.Count == 0)
                {
                    throw new ArgumentException("delete_block_ids is required for action='delete_blocks'.");
                }
                var targets = ResolveBodyElementsForDeletion(body, request.DeleteBlockIds);
                foreach (var el in targets)
                {
                    el.Remove();
                    deletedCount++;
                }
                summary = $"Deleted {deletedCount} block(s)/table(s).";
                break;
            }
            case "delete_comment":
            {
                if (string.IsNullOrWhiteSpace(request.CommentId))
                {
                    throw new ArgumentException("comment_id is required for action='delete_comment'.");
                }
                var cid = request.CommentId.Trim();
                var commentsPart = mainPart.WordprocessingCommentsPart;
                var comment = commentsPart?.Comments?.Elements<Comment>()
                    .FirstOrDefault(c => string.Equals(c.Id?.Value, cid, StringComparison.Ordinal))
                    ?? throw new KeyNotFoundException($"Comment '{cid}' not found.");
                comment.Remove();
                commentsPart!.Comments!.Save();

                foreach (var start in body.Descendants<CommentRangeStart>().Where(x => x.Id?.Value == cid).ToList())
                    start.Remove();
                foreach (var end in body.Descendants<CommentRangeEnd>().Where(x => x.Id?.Value == cid).ToList())
                    end.Remove();
                foreach (var refEl in body.Descendants<CommentReference>().Where(x => x.Id?.Value == cid).ToList())
                {
                    var parentRun = refEl.Parent as Run;
                    refEl.Remove();
                    if (parentRun is not null && !parentRun.ChildElements.Any(c => c is not RunProperties))
                    {
                        parentRun.Remove();
                    }
                }
                summary = $"Deleted comment #{cid}.";
                break;
            }
            case "reply_comment":
            {
                if (string.IsNullOrWhiteSpace(request.CommentId) || string.IsNullOrWhiteSpace(request.ReplyText))
                {
                    throw new ArgumentException("comment_id and reply_text are required for action='reply_comment'.");
                }
                var cid = request.CommentId.Trim();
                var commentsPart = mainPart.WordprocessingCommentsPart;
                var comment = commentsPart?.Comments?.Elements<Comment>()
                    .FirstOrDefault(c => string.Equals(c.Id?.Value, cid, StringComparison.Ordinal))
                    ?? throw new KeyNotFoundException($"Comment '{cid}' not found.");
                var replyAuthor = string.IsNullOrWhiteSpace(request.Author) ? "agent:mcp" : request.Author.Trim();
                comment.AppendChild(new Paragraph(CreateRun($"[{replyAuthor}] {request.ReplyText.Trim()}", null)));
                commentsPart!.Comments!.Save();
                summary = $"Appended reply to comment #{cid}.";
                break;
            }
            default:
                throw new ArgumentException($"Unsupported word_manage_sections action '{request.Action}'.");
        }

        mainPart.Document!.Save();
        return new WordManageSectionsResult(
            action,
            summary,
            DeletedCount: deletedCount,
            PageSetup: InspectPageSetup(doc),
            HeaderFooter: InspectHeaderFooter(doc),
            Properties: InspectDocumentProperties(doc));
    }

    public WordInsertMediaResult InsertMedia(string docxPath, WordInsertMediaRequest request)
    {
        OpenXmlWordEngine.EnsureFileExists(docxPath);
        if (string.IsNullOrWhiteSpace(request.Base64Data))
        {
            throw new ArgumentException("base64_data is required.", nameof(request));
        }

        var rawBase64 = request.Base64Data.Trim();
        var commaIdx = rawBase64.IndexOf(',');
        if (rawBase64.StartsWith("data:", StringComparison.OrdinalIgnoreCase) && commaIdx >= 0)
        {
            rawBase64 = rawBase64[(commaIdx + 1)..];
        }

        byte[] imageBytes;
        try
        {
            imageBytes = Convert.FromBase64String(rawBase64);
        }
        catch (FormatException ex)
        {
            throw new ArgumentException("Invalid Base64 image data.", nameof(request), ex);
        }

        if (imageBytes.Length == 0 || imageBytes.Length > MaxImageBytes)
        {
            throw new ArgumentException($"Image payload must be between 1 byte and {MaxImageBytes / (1024 * 1024)} MB.");
        }

        var (partType, contentType, pxW, pxH) = DetectImageFormatAndSize(imageBytes, request.ContentType);

        var widthIn = request.WidthIn is > 0 ? Math.Min(request.WidthIn.Value, 6.5) : 4.5;
        double heightIn;
        if (request.HeightIn is > 0)
        {
            heightIn = Math.Min(request.HeightIn.Value, 9.0);
        }
        else if (pxW > 0 && pxH > 0)
        {
            heightIn = Math.Clamp(widthIn * pxH / pxW, 0.2, 8.5);
        }
        else
        {
            heightIn = Math.Clamp(widthIn * 0.65, 0.2, 8.5);
        }

        var cx = (long)Math.Round(widthIn * EmusPerInch);
        var cy = (long)Math.Round(heightIn * EmusPerInch);

        using var doc = WordprocessingDocument.Open(docxPath, isEditable: true);
        var mainPart = doc.MainDocumentPart ?? throw new InvalidDataException("Invalid DOCX: missing MainDocumentPart.");
        var body = OpenXmlWordEngine.GetRequiredBody(doc);

        var imagePart = mainPart.AddImagePart(partType);
        using (var ms = new MemoryStream(imageBytes))
        {
            imagePart.FeedData(ms);
        }
        var relId = mainPart.GetIdOfPart(imagePart);
        var docPropId = (uint)(body.Descendants<DW.DocProperties>().Count() + 1);
        var imageName = string.IsNullOrWhiteSpace(request.AltText) ? $"Image {docPropId}" : request.AltText.Trim();

        var drawing = BuildInlineImageDrawing(relId, docPropId, imageName, cx, cy);
        var imgParagraph = new Paragraph(
            new ParagraphProperties(new Justification { Val = JustificationValues.Center }),
            new Run(drawing));

        var elements = new List<OpenXmlElement> { imgParagraph };
        if (!string.IsNullOrWhiteSpace(request.Caption))
        {
            elements.Add(new Paragraph(
                new ParagraphProperties(new Justification { Val = JustificationValues.Center }),
                new Run(
                    new RunProperties(new Italic(), new Color { Val = "64748B" }, new FontSize { Val = "18" }),
                    new Text(request.Caption.Trim()) { Space = SpaceProcessingModeValues.Preserve })));
        }

        var position = string.Equals(request.Position, "before", StringComparison.OrdinalIgnoreCase) ? "before" : "after";
        OpenXmlElement? anchor = null;
        if (!string.IsNullOrWhiteSpace(request.AnchorBlockId))
        {
            var (anchorP, _) = OpenXmlWordEngine.LocateParagraphByBlockId(body, request.AnchorBlockId.Trim());
            OpenXmlElement cur = anchorP;
            while (cur.Parent is not null && cur.Parent != body) cur = cur.Parent;
            if (cur.Parent == body) anchor = cur;
        }

        if (anchor is not null)
        {
            if (position == "before")
            {
                foreach (var el in elements) body.InsertBefore(el, anchor);
            }
            else
            {
                var cursor = anchor;
                foreach (var el in elements)
                {
                    body.InsertAfter(el, cursor);
                    cursor = el;
                }
            }
        }
        else
        {
            var sectPr = body.Elements<SectionProperties>().LastOrDefault();
            foreach (var el in elements)
            {
                if (sectPr is not null) body.InsertBefore(el, sectPr);
                else body.AppendChild(el);
            }
        }

        mainPart.Document!.Save();
        var updatedBlocks = OpenXmlWordEngine.ExtractAllBlocks(body, out _);
        var insertedBlockId = updatedBlocks.FirstOrDefault(b => b.HasImage)?.BlockId ?? $"img_{docPropId}";
        return new WordInsertMediaResult(insertedBlockId, contentType, Math.Round(widthIn, 2), Math.Round(heightIn, 2), elements.Count);
    }

    public WordMarkdownExportResult ExportMarkdown(string docxPath, string documentId)
    {
        OpenXmlWordEngine.EnsureFileExists(docxPath);
        using var doc = WordprocessingDocument.Open(docxPath, isEditable: false);
        var body = OpenXmlWordEngine.GetRequiredBody(doc);
        var blocks = OpenXmlWordEngine.ExtractAllBlocks(body, out _);

        var sb = new StringBuilder();
        var i = 0;
        var wordCount = 0;
        var listIndex = 0;

        while (i < blocks.Count)
        {
            var blk = blocks[i];
            if (blk.Kind == "table_cell" && TryParseTableCellKey(blk.BlockId, out var tblKey, out _, out _))
            {
                listIndex = 0;
                var tableRows = new SortedDictionary<int, SortedDictionary<int, List<string>>>();
                var maxCol = 0;

                while (i < blocks.Count &&
                       blocks[i].Kind == "table_cell" &&
                       TryParseTableCellKey(blocks[i].BlockId, out var curKey, out var rNum, out var cNum) &&
                       curKey == tblKey)
                {
                    if (!tableRows.TryGetValue(rNum, out var cols))
                    {
                        cols = new SortedDictionary<int, List<string>>();
                        tableRows[rNum] = cols;
                    }
                    if (!cols.TryGetValue(cNum, out var cellParts))
                    {
                        cellParts = [];
                        cols[cNum] = cellParts;
                    }
                    cellParts.Add(RenderMarkdownSegments(blocks[i].Segments));
                    if (cNum > maxCol) maxCol = cNum;
                    wordCount += CountWords(blocks[i].PlainText);
                    i++;
                }

                if (maxCol > 0 && tableRows.Count > 0)
                {
                    var isHeader = true;
                    foreach (var row in tableRows.Values)
                    {
                        var cells = new List<string>(maxCol);
                        for (var c = 1; c <= maxCol; c++)
                        {
                            var val = row.TryGetValue(c, out var parts)
                                ? string.Join(" ", parts.Where(p => !string.IsNullOrEmpty(p))).Replace("|", "\\|").Replace("\n", " ")
                                : string.Empty;
                            cells.Add(val);
                        }
                        sb.Append("| ").Append(string.Join(" | ", cells)).AppendLine(" |");
                        if (isHeader)
                        {
                            sb.Append("| ").Append(string.Join(" | ", Enumerable.Repeat("---", maxCol))).AppendLine(" |");
                            isHeader = false;
                        }
                    }
                    sb.AppendLine();
                }
                continue;
            }

            var line = RenderMarkdownSegments(blk.Segments).Trim();
            wordCount += CountWords(blk.PlainText);

            if (blk.HasImage && string.IsNullOrEmpty(line))
            {
                listIndex = 0;
                sb.AppendLine("![image]()").AppendLine();
            }
            else if (blk.HeadingLevel is >= 1 and <= 6)
            {
                listIndex = 0;
                sb.Append(new string('#', blk.HeadingLevel.Value)).Append(' ').AppendLine(line).AppendLine();
            }
            else if (blk.ListKind == "bullet")
            {
                listIndex = 0;
                sb.Append("- ").AppendLine(line);
            }
            else if (blk.ListKind == "decimal")
            {
                listIndex++;
                sb.Append(listIndex).Append(". ").AppendLine(line);
            }
            else if (!string.IsNullOrEmpty(line))
            {
                listIndex = 0;
                sb.AppendLine(line).AppendLine();
            }
            i++;
        }

        return new WordMarkdownExportResult(documentId, blocks.Count, wordCount, sb.ToString().TrimEnd());
    }

    internal static WordPageSetupInfo InspectPageSetup(WordprocessingDocument doc)
    {
        var sectPr = doc.MainDocumentPart?.Document?.Body?.Elements<SectionProperties>().LastOrDefault();
        var pgSz = sectPr?.GetFirstChild<PageSize>();
        var pgMar = sectPr?.GetFirstChild<PageMargin>();

        var w = pgSz?.Width?.Value ?? 11906u;
        var h = pgSz?.Height?.Value ?? 16838u;
        var orient = pgSz?.Orient?.Value == PageOrientationValues.Landscape || w > h ? "landscape" : "portrait";

        var shortSide = Math.Min(w, h);
        var longSide = Math.Max(w, h);
        var pageSize = (Math.Abs((int)shortSide - 11906) < 200 && Math.Abs((int)longSide - 16838) < 200)
            ? "A4"
            : (Math.Abs((int)shortSide - 12240) < 200 && Math.Abs((int)longSide - 15840) < 200)
                ? "Letter"
                : (Math.Abs((int)shortSide - 12240) < 200 && Math.Abs((int)longSide - 20160) < 200)
                    ? "Legal"
                    : "Custom";

        var top = Math.Round((pgMar?.Top?.Value ?? TwipsPerInch) / (double)TwipsPerInch, 2);
        var bottom = Math.Round((pgMar?.Bottom?.Value ?? TwipsPerInch) / (double)TwipsPerInch, 2);
        var left = Math.Round((pgMar?.Left?.Value ?? (uint)TwipsPerInch) / (double)TwipsPerInch, 2);
        var right = Math.Round((pgMar?.Right?.Value ?? (uint)TwipsPerInch) / (double)TwipsPerInch, 2);

        return new WordPageSetupInfo(pageSize, orient, top, bottom, left, right);
    }

    internal static WordHeaderFooterInfo InspectHeaderFooter(WordprocessingDocument doc)
    {
        var mainPart = doc.MainDocumentPart;
        var sectPr = mainPart?.Document?.Body?.Elements<SectionProperties>().LastOrDefault();
        if (mainPart is null || sectPr is null)
        {
            return new WordHeaderFooterInfo(null, null, false);
        }

        string? headerText = null;
        var headerRef = sectPr.Elements<HeaderReference>().FirstOrDefault(h => h.Type?.Value == HeaderFooterValues.Default)
                        ?? sectPr.Elements<HeaderReference>().FirstOrDefault();
        if (headerRef?.Id?.Value is { Length: > 0 } hId && mainPart.GetPartById(hId) is HeaderPart hPart && hPart.Header is not null)
        {
            var raw = string.Concat(hPart.Header.Descendants<Text>().Select(t => t.Text)).Trim();
            if (raw.Length > 0) headerText = raw;
        }

        string? footerText = null;
        var hasPageNum = false;
        var footerRef = sectPr.Elements<FooterReference>().FirstOrDefault(f => f.Type?.Value == HeaderFooterValues.Default)
                        ?? sectPr.Elements<FooterReference>().FirstOrDefault();
        if (footerRef?.Id?.Value is { Length: > 0 } fId && mainPart.GetPartById(fId) is FooterPart fPart && fPart.Footer is not null)
        {
            hasPageNum = fPart.Footer.Descendants<FieldCode>().Any(fc => fc.Text.Contains("PAGE", StringComparison.OrdinalIgnoreCase))
                         || fPart.Footer.Descendants<SimpleField>().Any(sf => sf.Instruction?.Value?.Contains("PAGE", StringComparison.OrdinalIgnoreCase) == true);
            var raw = string.Concat(fPart.Footer.Descendants<Text>().Select(t => t.Text)).Trim();
            if (raw.Length > 0) footerText = raw;
        }

        return new WordHeaderFooterInfo(headerText, footerText, hasPageNum);
    }

    internal static WordDocumentPropertiesInfo InspectDocumentProperties(WordprocessingDocument doc)
    {
        var body = doc.MainDocumentPart?.Document?.Body;
        var pCount = 0;
        var tCount = 0;
        var imgCount = 0;
        var wordCount = 0;

        if (body is not null)
        {
            var blocks = OpenXmlWordEngine.ExtractAllBlocks(body, out tCount);
            pCount = blocks.Count(b => b.Kind != "table_cell");
            imgCount = body.Descendants<Drawing>().Count();
            wordCount = blocks.Sum(b => CountWords(b.PlainText));
        }

        var props = doc.PackageProperties;
        return new WordDocumentPropertiesInfo(
            props.Title,
            props.Subject,
            props.Creator,
            props.Keywords,
            wordCount,
            pCount,
            tCount,
            imgCount);
    }

    internal static (string? ListKind, int? ListLevel) ResolveParagraphListInfo(WordprocessingDocument doc, Paragraph p)
    {
        var numPr = p.ParagraphProperties?.NumberingProperties;
        if (numPr is null) return (null, null);

        var numId = numPr.NumberingId?.Val?.Value;
        var level = numPr.NumberingLevelReference?.Val?.Value ?? 0;
        if (numId is null) return (null, null);

        var numbering = doc.MainDocumentPart?.NumberingDefinitionsPart?.Numbering;
        if (numbering is null) return ("bullet", level);

        var instance = numbering.Elements<NumberingInstance>().FirstOrDefault(n => n.NumberID?.Value == numId.Value);
        var absId = instance?.AbstractNumId?.Val?.Value;
        if (absId is null) return ("bullet", level);

        var absNum = numbering.Elements<AbstractNum>().FirstOrDefault(a => a.AbstractNumberId?.Value == absId.Value);
        var lvlEl = absNum?.Elements<Level>().FirstOrDefault(l => l.LevelIndex?.Value == level)
                    ?? absNum?.Elements<Level>().FirstOrDefault();
        var fmt = lvlEl?.NumberingFormat?.Val?.Value;
        var kind = fmt == NumberFormatValues.Bullet ? "bullet" : "decimal";
        return (kind, level);
    }

    private static void ApplyParagraphFormatting(
        Paragraph paragraph,
        WordFormatBlocksRequest request,
        int? activeListNumId,
        string? listKind)
    {
        var needsPPr = request.StyleId is not null ||
                       request.Alignment is not null ||
                       request.ShadingHex is not null ||
                       request.SpaceBeforePt.HasValue ||
                       request.SpaceAfterPt.HasValue ||
                       request.LineSpacing.HasValue ||
                       listKind is not null;
        if (!needsPPr) return;

        var pPr = paragraph.ParagraphProperties ?? paragraph.InsertAt(new ParagraphProperties(), 0);

        if (request.StyleId is not null)
        {
            pPr.RemoveAllChildren<ParagraphStyleId>();
            var styleVal = request.StyleId.Trim();
            if (styleVal.Length > 0 && !string.Equals(styleVal, "Normal", StringComparison.OrdinalIgnoreCase))
            {
                pPr.AppendChild(new ParagraphStyleId { Val = styleVal });
            }
        }

        if (listKind == "none")
        {
            pPr.RemoveAllChildren<NumberingProperties>();
        }
        else if (activeListNumId.HasValue)
        {
            pPr.RemoveAllChildren<NumberingProperties>();
            pPr.AppendChild(new NumberingProperties(
                new NumberingLevelReference { Val = Math.Clamp(request.ListLevel ?? 0, 0, 8) },
                new NumberingId { Val = activeListNumId.Value }));
        }

        if (request.ShadingHex is not null)
        {
            pPr.RemoveAllChildren<Shading>();
            var hex = NormalizeHexOrNull(request.ShadingHex);
            if (hex is not null)
            {
                pPr.AppendChild(new Shading { Val = ShadingPatternValues.Clear, Color = "auto", Fill = hex });
            }
        }

        if (request.SpaceBeforePt.HasValue || request.SpaceAfterPt.HasValue || request.LineSpacing.HasValue)
        {
            var existing = pPr.GetFirstChild<SpacingBetweenLines>();
            var spacing = existing is not null ? (SpacingBetweenLines)existing.CloneNode(true) : new SpacingBetweenLines();
            if (request.SpaceBeforePt.HasValue)
            {
                spacing.Before = ((int)Math.Round(Math.Max(0, request.SpaceBeforePt.Value) * 20)).ToString();
            }
            if (request.SpaceAfterPt.HasValue)
            {
                spacing.After = ((int)Math.Round(Math.Max(0, request.SpaceAfterPt.Value) * 20)).ToString();
            }
            if (request.LineSpacing.HasValue)
            {
                spacing.Line = ((int)Math.Round(Math.Clamp(request.LineSpacing.Value, 0.8, 3.0) * 240)).ToString();
                spacing.LineRule = LineSpacingRuleValues.Auto;
            }
            existing?.Remove();
            pPr.AppendChild(spacing);
        }

        if (request.Alignment is not null)
        {
            var jcVal = request.Alignment.Trim().ToLowerInvariant() switch
            {
                "left" or "start" => JustificationValues.Left,
                "center" => JustificationValues.Center,
                "right" or "end" => JustificationValues.Right,
                "justify" or "both" => JustificationValues.Both,
                _ => throw new ArgumentException($"Unsupported alignment '{request.Alignment}'.")
            };
            pPr.RemoveAllChildren<Justification>();
            pPr.AppendChild(new Justification { Val = jcVal });
        }

        OrderChildren(pPr, ParagraphPropertyOrder);
    }

    private static void ApplyRunsFormatting(Paragraph paragraph, WordFormatBlocksRequest request)
    {
        var needsRPr = request.Bold.HasValue ||
                       request.Italic.HasValue ||
                       request.Underline.HasValue ||
                       request.Strike.HasValue ||
                       request.FontSizePt.HasValue ||
                       request.ColorHex is not null ||
                       request.FontName is not null;
        if (!needsRPr) return;

        foreach (var run in paragraph.Elements<Run>())
        {
            var rPr = run.RunProperties ?? run.InsertAt(new RunProperties(), 0);

            if (request.FontName is not null)
            {
                rPr.RemoveAllChildren<RunFonts>();
                var name = request.FontName.Trim();
                if (name.Length > 0)
                {
                    rPr.AppendChild(new RunFonts { Ascii = name, HighAnsi = name, EastAsia = name });
                }
            }
            if (request.Bold.HasValue)
            {
                rPr.RemoveAllChildren<Bold>();
                rPr.AppendChild(new Bold { Val = request.Bold.Value });
            }
            if (request.Italic.HasValue)
            {
                rPr.RemoveAllChildren<Italic>();
                rPr.AppendChild(new Italic { Val = request.Italic.Value });
            }
            if (request.Strike.HasValue)
            {
                rPr.RemoveAllChildren<Strike>();
                rPr.AppendChild(new Strike { Val = request.Strike.Value });
            }
            if (request.ColorHex is not null)
            {
                rPr.RemoveAllChildren<Color>();
                var hex = NormalizeHexOrNull(request.ColorHex);
                if (hex is not null)
                {
                    rPr.AppendChild(new Color { Val = hex });
                }
            }
            if (request.FontSizePt.HasValue)
            {
                rPr.RemoveAllChildren<FontSize>();
                rPr.RemoveAllChildren<FontSizeComplexScript>();
                var halfPt = ((int)Math.Round(Math.Clamp(request.FontSizePt.Value, 6, 96) * 2)).ToString();
                rPr.AppendChild(new FontSize { Val = halfPt });
                rPr.AppendChild(new FontSizeComplexScript { Val = halfPt });
            }
            if (request.Underline.HasValue)
            {
                rPr.RemoveAllChildren<Underline>();
                rPr.AppendChild(new Underline
                {
                    Val = request.Underline.Value ? UnderlineValues.Single : UnderlineValues.None
                });
            }

            OrderChildren(rPr, RunPropertyOrder);
        }
    }

    private static int EnsureNumberingList(WordprocessingDocument doc, string kind)
    {
        var mainPart = doc.MainDocumentPart!;
        var numPart = mainPart.NumberingDefinitionsPart ?? mainPart.AddNewPart<NumberingDefinitionsPart>();
        numPart.Numbering ??= new Numbering();
        var numbering = numPart.Numbering;

        var absNums = numbering.Elements<AbstractNum>().ToList();
        var instances = numbering.Elements<NumberingInstance>().ToList();
        var targetFmt = kind == "bullet" ? NumberFormatValues.Bullet : NumberFormatValues.Decimal;

        var nextAbsId = absNums.Count == 0 ? 1 : absNums.Max(a => a.AbstractNumberId?.Value ?? 0) + 1;
        var nextNumId = instances.Count == 0 ? 1 : instances.Max(n => n.NumberID?.Value ?? 0) + 1;

        var existingAbs = absNums.FirstOrDefault(a =>
            a.Elements<Level>().FirstOrDefault()?.NumberingFormat?.Val?.Value == targetFmt);
        if (existingAbs is null)
        {
            var lvl = new Level(
                new StartNumberingValue { Val = 1 },
                new NumberingFormat { Val = targetFmt },
                new LevelText { Val = kind == "bullet" ? "•" : "%1." },
                new LevelJustification { Val = LevelJustificationValues.Left },
                new ParagraphProperties(new Indentation { Left = "720", Hanging = "360" }))
            { LevelIndex = 0 };

            existingAbs = new AbstractNum(lvl) { AbstractNumberId = nextAbsId };
            // Schema requires ALL AbstractNum elements BEFORE any NumberingInstance
            var firstInst = numbering.Elements<NumberingInstance>().FirstOrDefault();
            if (firstInst is not null)
            {
                numbering.InsertBefore(existingAbs, firstInst);
            }
            else
            {
                numbering.AppendChild(existingAbs);
            }
        }

        var existingInst = instances.FirstOrDefault(n => n.AbstractNumId?.Val?.Value == existingAbs.AbstractNumberId!.Value);
        if (existingInst is not null)
        {
            return existingInst.NumberID!.Value;
        }

        var newInst = new NumberingInstance(
            new AbstractNumId { Val = existingAbs.AbstractNumberId!.Value })
        { NumberID = nextNumId };
        numbering.AppendChild(newInst);
        numbering.Save();
        return nextNumId;
    }

    private static (Table Table, string TableId) ResolveTable(Body body, string? tableId)
    {
        var tables = body.Elements<Table>().ToList();
        if (tables.Count == 0)
        {
            throw new KeyNotFoundException("Document contains no tables.");
        }

        int targetIndex;
        if (string.IsNullOrWhiteSpace(tableId))
        {
            targetIndex = 1;
        }
        else
        {
            var raw = tableId.Trim();
            if (raw.StartsWith("tbl_", StringComparison.OrdinalIgnoreCase) &&
                int.TryParse(raw[4..], out var parsedPrefixed))
            {
                targetIndex = parsedPrefixed;
            }
            else if (int.TryParse(raw, out var parsedNum))
            {
                targetIndex = parsedNum;
            }
            else
            {
                throw new ArgumentException($"Invalid table_id '{tableId}'. Expected format like 'tbl_001' or '1'.");
            }
        }

        if (targetIndex < 1 || targetIndex > tables.Count)
        {
            throw new KeyNotFoundException($"Table 'tbl_{targetIndex:D3}' not found (document has {tables.Count} table(s)).");
        }

        return (tables[targetIndex - 1], $"tbl_{targetIndex:D3}");
    }

    private static void EnsureTableStructure(Table table)
    {
        var tblPr = table.GetFirstChild<TableProperties>();
        if (tblPr is null)
        {
            tblPr = new TableProperties();
            table.InsertAt(tblPr, 0);
        }

        var maxCols = table.Elements<TableRow>()
            .Select(GetRowLogicalColumnCount)
            .DefaultIfEmpty(1)
            .Max();
        if (maxCols < 1) maxCols = 1;

        var grid = table.GetFirstChild<TableGrid>();
        if (grid is null)
        {
            grid = new TableGrid();
            table.InsertAfter(grid, tblPr);
        }

        while (grid.Elements<GridColumn>().Count() < maxCols)
        {
            grid.AppendChild(new GridColumn { Width = "2400" });
        }
    }

    private static int GetTableColumnCount(Table table)
    {
        var gridCount = table.GetFirstChild<TableGrid>()?.Elements<GridColumn>().Count() ?? 0;
        if (gridCount > 0) return gridCount;
        return table.Elements<TableRow>().Select(GetRowLogicalColumnCount).DefaultIfEmpty(0).Max();
    }

    private static int GetRowLogicalColumnCount(TableRow row) =>
        row.Elements<TableCell>().Sum(c => c.TableCellProperties?.GridSpan?.Val?.Value ?? 1);

    private static TableCell? FindCellAtLogicalColumn(TableRow row, int targetCol)
    {
        var cursor = 0;
        foreach (var cell in row.Elements<TableCell>())
        {
            var span = cell.TableCellProperties?.GridSpan?.Val?.Value ?? 1;
            if (targetCol >= cursor && targetCol < cursor + span)
            {
                return cell;
            }
            cursor += span;
        }
        return null;
    }

    private static void InsertCellAtLogicalColumn(TableRow row, int targetCol, TableCell newCell)
    {
        var cursor = 0;
        foreach (var cell in row.Elements<TableCell>())
        {
            if (cursor >= targetCol)
            {
                row.InsertBefore(newCell, cell);
                return;
            }
            cursor += cell.TableCellProperties?.GridSpan?.Val?.Value ?? 1;
        }
        row.AppendChild(newCell);
    }

    private static void RemoveLogicalColumnFromRow(TableRow row, int targetCol)
    {
        var cursor = 0;
        foreach (var cell in row.Elements<TableCell>().ToList())
        {
            var span = cell.TableCellProperties?.GridSpan?.Val?.Value ?? 1;
            if (targetCol >= cursor && targetCol < cursor + span)
            {
                if (span > 1)
                {
                    var tcPr = cell.TableCellProperties!;
                    if (span - 1 == 1) tcPr.RemoveAllChildren<GridSpan>();
                    else tcPr.GridSpan!.Val = span - 1;
                }
                else
                {
                    cell.Remove();
                }
                return;
            }
            cursor += span;
        }
    }

    private static void MergeTableRectangle(List<TableRow> rows, int r1, int c1, int r2, int c2)
    {
        var spanCols = c2 - c1 + 1;
        var collectedTexts = new List<string>();

        for (var r = r1; r <= r2; r++)
        {
            var row = rows[r];
            var cursor = 0;
            TableCell? anchor = null;
            var toRemove = new List<TableCell>();

            foreach (var cell in row.Elements<TableCell>().ToList())
            {
                var cellSpan = cell.TableCellProperties?.GridSpan?.Val?.Value ?? 1;
                var cellEnd = cursor + cellSpan - 1;
                var overlaps = cellEnd >= c1 && cursor <= c2;

                if (overlaps)
                {
                    var txt = string.Concat(cell.Descendants<Text>().Select(t => t.Text)).Trim();
                    if (!string.IsNullOrEmpty(txt)) collectedTexts.Add(txt);

                    if (anchor is null) anchor = cell;
                    else toRemove.Add(cell);
                }

                cursor += cellSpan;
            }

            if (anchor is null) continue;
            foreach (var rem in toRemove) rem.Remove();

            var tcPr = anchor.TableCellProperties ?? anchor.InsertAt(new TableCellProperties(), 0);
            tcPr.RemoveAllChildren<GridSpan>();
            if (spanCols > 1)
            {
                tcPr.AppendChild(new GridSpan { Val = spanCols });
            }

            if (r2 > r1)
            {
                tcPr.RemoveAllChildren<VerticalMerge>();
                tcPr.AppendChild(new VerticalMerge
                {
                    Val = r == r1 ? MergedCellValues.Restart : MergedCellValues.Continue
                });
            }

            if (r > r1)
            {
                foreach (var p in anchor.Elements<Paragraph>().ToList()) p.Remove();
                anchor.AppendChild(new Paragraph());
            }

            OrderChildren(tcPr, TableCellPropertyOrder);
        }

        // Write merged text into top-left anchor cell
        var topLeft = FindCellAtLogicalColumn(rows[r1], c1);
        if (topLeft is not null && collectedTexts.Count > 0)
        {
            var p = topLeft.Elements<Paragraph>().FirstOrDefault() ?? topLeft.AppendChild(new Paragraph());
            var rPr = p.Elements<Run>().FirstOrDefault()?.RunProperties?.CloneNode(true) as RunProperties;
            foreach (var child in p.ChildElements.Where(c => c is not ParagraphProperties).ToList()) child.Remove();
            p.AppendChild(CreateRun(string.Join(" ", collectedTexts), rPr));
            foreach (var extra in topLeft.Elements<Paragraph>().Skip(1).ToList()) extra.Remove();
        }
    }

    private static void ApplyTableStyle(Table table, WordManageTableRequest request)
    {
        var tblPr = table.GetFirstChild<TableProperties>()!;
        var borderHex = NormalizeHexOrNull(request.BorderColorHex);
        if (borderHex is not null)
        {
            tblPr.RemoveAllChildren<TableBorders>();
            tblPr.AppendChild(new TableBorders(
                new TopBorder { Val = BorderValues.Single, Size = 4, Color = borderHex },
                new LeftBorder { Val = BorderValues.Single, Size = 4, Color = borderHex },
                new BottomBorder { Val = BorderValues.Single, Size = 4, Color = borderHex },
                new RightBorder { Val = BorderValues.Single, Size = 4, Color = borderHex },
                new InsideHorizontalBorder { Val = BorderValues.Single, Size = 4, Color = borderHex },
                new InsideVerticalBorder { Val = BorderValues.Single, Size = 4, Color = borderHex }));
        }

        if (request.ColumnWidthsIn is { Count: > 0 })
        {
            var grid = table.GetFirstChild<TableGrid>()!;
            var gridCols = grid.Elements<GridColumn>().ToList();
            for (var c = 0; c < Math.Min(gridCols.Count, request.ColumnWidthsIn.Count); c++)
            {
                var wTwips = Math.Max(360, (int)Math.Round(request.ColumnWidthsIn[c] * TwipsPerInch)).ToString();
                gridCols[c].Width = wTwips;
            }
            foreach (var row in table.Elements<TableRow>())
            {
                var cursor = 0;
                foreach (var cell in row.Elements<TableCell>())
                {
                    var span = cell.TableCellProperties?.GridSpan?.Val?.Value ?? 1;
                    if (span == 1 && cursor < request.ColumnWidthsIn.Count)
                    {
                        var tcPr = cell.TableCellProperties ?? cell.InsertAt(new TableCellProperties(), 0);
                        tcPr.RemoveAllChildren<TableCellWidth>();
                        var wTwips = Math.Max(360, (int)Math.Round(request.ColumnWidthsIn[cursor] * TwipsPerInch)).ToString();
                        tcPr.AppendChild(new TableCellWidth { Width = wTwips, Type = TableWidthUnitValues.Dxa });
                        OrderChildren(tcPr, TableCellPropertyOrder);
                    }
                    cursor += span;
                }
            }
        }

        var headerFill = NormalizeHexOrNull(request.HeaderFillHex);
        var headerRow = table.Elements<TableRow>().FirstOrDefault();
        if (headerRow is not null && (headerFill is not null || request.BoldHeader.HasValue))
        {
            foreach (var cell in headerRow.Elements<TableCell>())
            {
                if (headerFill is not null)
                {
                    var tcPr = cell.TableCellProperties ?? cell.InsertAt(new TableCellProperties(), 0);
                    tcPr.RemoveAllChildren<Shading>();
                    tcPr.AppendChild(new Shading { Val = ShadingPatternValues.Clear, Color = "auto", Fill = headerFill });
                    OrderChildren(tcPr, TableCellPropertyOrder);
                }
                if (request.BoldHeader.HasValue)
                {
                    foreach (var run in cell.Descendants<Run>())
                    {
                        var rPr = run.RunProperties ?? run.InsertAt(new RunProperties(), 0);
                        rPr.RemoveAllChildren<Bold>();
                        rPr.AppendChild(new Bold { Val = request.BoldHeader.Value });
                        OrderChildren(rPr, RunPropertyOrder);
                    }
                }
            }
        }
    }

    private static (int RowCount, int ColCount, IReadOnlyList<IReadOnlyList<string>> Preview) InspectTableMatrix(Table table)
    {
        var rows = table.Elements<TableRow>().ToList();
        var colCount = GetTableColumnCount(table);
        var preview = new List<IReadOnlyList<string>>(rows.Count);
        foreach (var row in rows)
        {
            preview.Add(row.Elements<TableCell>()
                .Select(c => string.Concat(c.Descendants<Text>().Select(t => t.Text)).Trim())
                .ToList());
        }
        return (rows.Count, colCount, preview);
    }

    private static SectionProperties EnsureSectionProperties(Body body)
    {
        var sectPr = body.Elements<SectionProperties>().LastOrDefault();
        if (sectPr is null)
        {
            sectPr = new SectionProperties(
                new PageSize { Width = 11906u, Height = 16838u },
                new PageMargin { Top = TwipsPerInch, Bottom = TwipsPerInch, Left = (uint)TwipsPerInch, Right = (uint)TwipsPerInch, Header = 720u, Footer = 720u, Gutter = 0u });
            body.AppendChild(sectPr);
        }
        return sectPr;
    }

    private static void SetHeaderPartText(MainDocumentPart mainPart, SectionProperties sectPr, string text)
    {
        var headerRef = sectPr.Elements<HeaderReference>().FirstOrDefault(h => h.Type?.Value == HeaderFooterValues.Default);
        HeaderPart headerPart;
        if (headerRef?.Id?.Value is { Length: > 0 } hId && mainPart.GetPartById(hId) is HeaderPart existing)
        {
            headerPart = existing;
        }
        else
        {
            headerPart = mainPart.AddNewPart<HeaderPart>();
            var rId = mainPart.GetIdOfPart(headerPart);
            sectPr.AppendChild(new HeaderReference { Type = HeaderFooterValues.Default, Id = rId });
        }

        headerPart.Header = new Header(
            new Paragraph(
                new ParagraphProperties(new Justification { Val = JustificationValues.Right }),
                new Run(
                    new RunProperties(new Color { Val = "64748B" }, new FontSize { Val = "18" }),
                    new Text(text) { Space = SpaceProcessingModeValues.Preserve })));
        headerPart.Header.Save();
    }

    private static void SetFooterPartText(MainDocumentPart mainPart, SectionProperties sectPr, string text, bool includePageNumber)
    {
        var footerRef = sectPr.Elements<FooterReference>().FirstOrDefault(f => f.Type?.Value == HeaderFooterValues.Default);
        FooterPart footerPart;
        if (footerRef?.Id?.Value is { Length: > 0 } fId && mainPart.GetPartById(fId) is FooterPart existing)
        {
            footerPart = existing;
        }
        else
        {
            footerPart = mainPart.AddNewPart<FooterPart>();
            var rId = mainPart.GetIdOfPart(footerPart);
            sectPr.AppendChild(new FooterReference { Type = HeaderFooterValues.Default, Id = rId });
        }

        var p = new Paragraph(new ParagraphProperties(new Justification { Val = JustificationValues.Center }));
        var baseRPr = new RunProperties(new Color { Val = "64748B" }, new FontSize { Val = "18" });
        if (!string.IsNullOrEmpty(text))
        {
            p.AppendChild(CreateRun(includePageNumber ? $"{text} · " : text, baseRPr));
        }

        if (includePageNumber)
        {
            p.AppendChild(new Run((RunProperties)baseRPr.CloneNode(true), new FieldChar { FieldCharType = FieldCharValues.Begin }));
            p.AppendChild(new Run((RunProperties)baseRPr.CloneNode(true), new FieldCode(" PAGE ") { Space = SpaceProcessingModeValues.Preserve }));
            p.AppendChild(new Run((RunProperties)baseRPr.CloneNode(true), new FieldChar { FieldCharType = FieldCharValues.Separate }));
            p.AppendChild(new Run((RunProperties)baseRPr.CloneNode(true), new Text("1")));
            p.AppendChild(new Run((RunProperties)baseRPr.CloneNode(true), new FieldChar { FieldCharType = FieldCharValues.End }));
        }

        footerPart.Footer = new Footer(p);
        footerPart.Footer.Save();
    }

    private static void ApplyPageSetup(SectionProperties sectPr, WordManageSectionsRequest request)
    {
        var pgSz = sectPr.GetFirstChild<PageSize>() ?? sectPr.AppendChild(new PageSize { Width = 11906u, Height = 16838u });

        var currentW = pgSz.Width?.Value ?? 11906u;
        var currentH = pgSz.Height?.Value ?? 16838u;
        var shortSide = Math.Min(currentW, currentH);
        var longSide = Math.Max(currentW, currentH);

        if (!string.IsNullOrWhiteSpace(request.PageSize))
        {
            (shortSide, longSide) = request.PageSize.Trim().ToLowerInvariant() switch
            {
                "a4" => (11906u, 16838u),
                "letter" => (12240u, 15840u),
                "legal" => (12240u, 20160u),
                _ => throw new ArgumentException($"Unsupported page_size '{request.PageSize}'. Expected a4, letter, or legal.")
            };
        }

        var isLandscape = !string.IsNullOrWhiteSpace(request.Orientation)
            ? request.Orientation.Trim().ToLowerInvariant() switch
            {
                "landscape" => true,
                "portrait" => false,
                _ => throw new ArgumentException($"Unsupported orientation '{request.Orientation}'. Expected portrait or landscape.")
            }
            : currentW > currentH;

        pgSz.Width = isLandscape ? longSide : shortSide;
        pgSz.Height = isLandscape ? shortSide : longSide;
        pgSz.Orient = isLandscape ? PageOrientationValues.Landscape : PageOrientationValues.Portrait;

        if (request.MarginTopIn.HasValue || request.MarginBottomIn.HasValue ||
            request.MarginLeftIn.HasValue || request.MarginRightIn.HasValue)
        {
            var pgMar = sectPr.GetFirstChild<PageMargin>() ?? sectPr.AppendChild(new PageMargin
            {
                Top = TwipsPerInch,
                Bottom = TwipsPerInch,
                Left = (uint)TwipsPerInch,
                Right = (uint)TwipsPerInch,
                Header = 720u,
                Footer = 720u,
                Gutter = 0u
            });

            if (request.MarginTopIn.HasValue) pgMar.Top = (int)Math.Round(Math.Clamp(request.MarginTopIn.Value, 0.1, 4.0) * TwipsPerInch);
            if (request.MarginBottomIn.HasValue) pgMar.Bottom = (int)Math.Round(Math.Clamp(request.MarginBottomIn.Value, 0.1, 4.0) * TwipsPerInch);
            if (request.MarginLeftIn.HasValue) pgMar.Left = (uint)Math.Round(Math.Clamp(request.MarginLeftIn.Value, 0.1, 4.0) * TwipsPerInch);
            if (request.MarginRightIn.HasValue) pgMar.Right = (uint)Math.Round(Math.Clamp(request.MarginRightIn.Value, 0.1, 4.0) * TwipsPerInch);
        }
    }

    private static List<OpenXmlElement> ResolveBodyElementsForDeletion(Body body, IReadOnlyList<string> ids)
    {
        var requested = new HashSet<string>(
            ids.Where(id => !string.IsNullOrWhiteSpace(id)).Select(id => id.Trim()),
            StringComparer.Ordinal);
        var toDelete = new List<OpenXmlElement>();

        var pIndex = 0;
        var tIndex = 0;
        foreach (var el in body.ChildElements)
        {
            if (el is Paragraph)
            {
                pIndex++;
                if (requested.Contains($"p_{pIndex:D3}"))
                {
                    toDelete.Add(el);
                }
            }
            else if (el is Table)
            {
                tIndex++;
                if (requested.Contains($"tbl_{tIndex:D3}"))
                {
                    toDelete.Add(el);
                }
            }
        }

        if (toDelete.Count == 0)
        {
            throw new KeyNotFoundException($"None of the requested block/table IDs were found: {string.Join(", ", requested)}.");
        }

        return toDelete;
    }

    private static (PartTypeInfo PartType, string ContentType, int WidthPx, int HeightPx) DetectImageFormatAndSize(
        byte[] bytes,
        string? hintContentType)
    {
        // PNG magic: 89 50 4E 47 0D 0A 1A 0A
        if (bytes.Length >= 24 &&
            bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47)
        {
            var w = BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(16, 4));
            var h = BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(20, 4));
            return (ImagePartType.Png, "image/png", w, h);
        }

        // JPEG magic: FF D8 FF
        if (bytes.Length >= 4 && bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF)
        {
            var (w, h) = ReadJpegDimensions(bytes);
            return (ImagePartType.Jpeg, "image/jpeg", w, h);
        }

        throw new ArgumentException($"Unsupported or invalid image binary (hint='{hintContentType ?? ""}'). Only PNG and JPEG are supported.");
    }

    private static (int Width, int Height) ReadJpegDimensions(byte[] bytes)
    {
        var i = 2;
        while (i + 9 < bytes.Length)
        {
            if (bytes[i] != 0xFF) { i++; continue; }
            var marker = bytes[i + 1];
            i += 2;
            if (marker is 0xD8 or 0xD9) continue;
            if (i + 2 > bytes.Length) break;
            var segLen = BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(i, 2));
            if (marker is 0xC0 or 0xC1 or 0xC2 && i + 7 <= bytes.Length)
            {
                var h = BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(i + 3, 2));
                var w = BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(i + 5, 2));
                return (w, h);
            }
            if (segLen < 2) break;
            i += segLen;
        }
        return (0, 0);
    }

    private static Drawing BuildInlineImageDrawing(string relId, uint docPropId, string name, long cx, long cy) =>
        new(
            new DW.Inline(
                new DW.Extent { Cx = cx, Cy = cy },
                new DW.EffectExtent { LeftEdge = 0L, TopEdge = 0L, RightEdge = 0L, BottomEdge = 0L },
                new DW.DocProperties { Id = docPropId, Name = name },
                new DW.NonVisualGraphicFrameDrawingProperties(new A.GraphicFrameLocks { NoChangeAspect = true }),
                new A.Graphic(
                    new A.GraphicData(
                        new PIC.Picture(
                            new PIC.NonVisualPictureProperties(
                                new PIC.NonVisualDrawingProperties { Id = docPropId, Name = name },
                                new PIC.NonVisualPictureDrawingProperties()),
                            new PIC.BlipFill(
                                new A.Blip { Embed = relId },
                                new A.Stretch(new A.FillRectangle())),
                            new PIC.ShapeProperties(
                                new A.Transform2D(
                                    new A.Offset { X = 0L, Y = 0L },
                                    new A.Extents { Cx = cx, Cy = cy }),
                                new A.PresetGeometry(new A.AdjustValueList()) { Preset = A.ShapeTypeValues.Rectangle })))
                    { Uri = "http://schemas.openxmlformats.org/drawingml/2006/picture" }))
            {
                DistanceFromTop = 0U,
                DistanceFromBottom = 0U,
                DistanceFromLeft = 0U,
                DistanceFromRight = 0U
            });

    private static TableCell CreateTableCell(string text, bool bold) =>
        new(
            new TableCellProperties(new TableCellWidth { Width = "2000", Type = TableWidthUnitValues.Dxa }),
            new Paragraph(CreateRun(text, bold ? new RunProperties(new Bold()) : null)));

    private static Run CreateRun(string text, RunProperties? rPr)
    {
        var run = new Run();
        if (rPr is not null) run.AppendChild((RunProperties)rPr.CloneNode(true));
        run.AppendChild(new Text(text) { Space = SpaceProcessingModeValues.Preserve });
        return run;
    }

    private static string RenderMarkdownSegments(IReadOnlyList<WordInlineSegment> segments)
    {
        var sb = new StringBuilder();
        foreach (var seg in segments)
        {
            if (seg.Kind == "del") continue;
            var txt = seg.Text;
            if (string.IsNullOrEmpty(txt)) continue;
            if (seg.Bold && seg.Italic) txt = $"***{txt}***";
            else if (seg.Bold) txt = $"**{txt}**";
            else if (seg.Italic) txt = $"*{txt}*";
            if (seg.Strike) txt = $"~~{txt}~~";
            if (!string.IsNullOrEmpty(seg.LinkUrl)) txt = $"[{txt}]({seg.LinkUrl})";
            sb.Append(txt);
        }
        return sb.ToString();
    }

    private static bool TryParseTableCellKey(string blockId, out string tableKey, out int row, out int col)
    {
        tableKey = string.Empty;
        row = 0;
        col = 0;
        if (!blockId.StartsWith("tbl_", StringComparison.OrdinalIgnoreCase)) return false;
        var parts = blockId.Split('_');
        if (parts.Length < 4) return false;
        tableKey = $"{parts[0]}_{parts[1]}";
        if (!parts[2].StartsWith('r') || !int.TryParse(parts[2][1..], out row)) return false;
        if (!parts[3].StartsWith('c') || !int.TryParse(parts[3][1..], out col)) return false;
        return true;
    }

    private static int CountWords(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return 0;
        var count = 0;
        var inAsciiWord = false;
        foreach (var ch in text)
        {
            if (ch is >= '\u4E00' and <= '\u9FFF')
            {
                if (inAsciiWord) { count++; inAsciiWord = false; }
                count++;
            }
            else if (char.IsLetterOrDigit(ch))
            {
                inAsciiWord = true;
            }
            else if (inAsciiWord)
            {
                count++;
                inAsciiWord = false;
            }
        }
        if (inAsciiWord) count++;
        return count;
    }

    internal static string? NormalizeHexOrNull(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var s = raw.Trim().TrimStart('#');
        if (s.Equals("auto", StringComparison.OrdinalIgnoreCase) || s.Equals("none", StringComparison.OrdinalIgnoreCase))
            return null;
        if (s.Length != 6 || !s.All(Uri.IsHexDigit)) return null;
        return s.ToUpperInvariant();
    }

    private static void OrderChildren(OpenXmlCompositeElement container, Type[] order)
    {
        var children = container.ChildElements.ToList();
        if (children.Count <= 1) return;

        var ordered = children
            .OrderBy(c =>
            {
                var idx = Array.IndexOf(order, c.GetType());
                return idx >= 0 ? idx : order.Length;
            })
            .ToList();

        container.RemoveAllChildren();
        foreach (var child in ordered)
        {
            container.AppendChild(child);
        }
    }

    // ═════════════════════════════════════════════════════════════════════════
    // v3.0 WordAgent Deepening:
    //   1. Outline Section Reordering
    //   2. Per-Comment AI Adopt / Rewrite (Tracked Changes + Deterministic Fallback)
    //   3. Template Placeholder Detection, Single Fill & Batch Mail-Merge Export
    // ═════════════════════════════════════════════════════════════════════════

    private static readonly Regex PlaceholderRegex = new(
        @"\{\{\s*([A-Za-z0-9_\-\.\u4e00-\u9fa5]+)\s*\}\}",
        RegexOptions.Compiled);

    private static readonly Regex[] TargetedSubstitutionPatterns =
    [
        new(@"(?:把|将)\s*[「“""'](.+?)[」”""']\s*(?:改为|改成|替换为|修改为|更新为|换成)\s*[「“""'](.+?)[」”""']", RegexOptions.Compiled | RegexOptions.IgnoreCase),
        new(@"(?:replace|change)\s+[""'“「](.+?)[""'”」]\s+(?:with|to)\s+[""'“「](.+?)[""'”」]", RegexOptions.Compiled | RegexOptions.IgnoreCase)
    ];

    private static readonly Regex[] ExplicitReplacementPatterns =
    [
        new(@"(?:改为|改成|替换为|修改为|更新为|换成|建议改为|请改为)\s*[「“""'](.+?)[」”""']", RegexOptions.Compiled | RegexOptions.IgnoreCase),
        new(@"(?:改为|改成|替换为|修改为|更新为|换成)\s*[:：]?\s*([^\r\n。；;]+)", RegexOptions.Compiled | RegexOptions.IgnoreCase),
        new(@"(?:replace\s+with|change\s+to|update\s+to|rewrite\s+as|use)\s*[""'“「](.+?)[""'”」]", RegexOptions.Compiled | RegexOptions.IgnoreCase),
        new(@"(?:replace\s+with|change\s+to|update\s+to|rewrite\s+as)\s*[:：]?\s*([^\r\n.;]+)", RegexOptions.Compiled | RegexOptions.IgnoreCase),
        new(@"(?:->|=>|→)\s*[""'“「]?(.+?)[""'”」]?$", RegexOptions.Compiled | RegexOptions.Multiline)
    ];

    private static readonly Regex DeleteDirectiveRegex = new(
        @"(?:删除|删掉|去掉|移除|delete\s+this|remove\s+this|remove\s+phrase|drop\s+this)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    internal sealed record CommentAnchorContext(
        string CommentId,
        string BlockId,
        string CommentText,
        string OriginalCommentLine,
        string AnchoredText,
        string BlockPlainText);

    public WordReorderOutlineResult ReorderOutlineSection(string docxPath, WordReorderOutlineRequest request)
    {
        OpenXmlWordEngine.EnsureFileExists(docxPath);
        var sourceId = (request.SourceHeadingBlockId ?? string.Empty).Trim();
        var targetId = (request.TargetHeadingBlockId ?? string.Empty).Trim();
        var position = string.Equals(request.Position, "after", StringComparison.OrdinalIgnoreCase) ? "after" : "before";

        if (string.IsNullOrEmpty(sourceId) || string.IsNullOrEmpty(targetId))
        {
            throw new ArgumentException("Both sourceHeadingBlockId and targetHeadingBlockId are required.");
        }
        if (string.Equals(sourceId, targetId, StringComparison.Ordinal))
        {
            throw new ArgumentException("Source and target heading cannot be the same.");
        }

        using var doc = WordprocessingDocument.Open(docxPath, isEditable: true);
        var body = OpenXmlWordEngine.GetRequiredBody(doc);

        var bodyChildren = body.ChildElements.Where(el => el is not SectionProperties).ToList();
        var pIndex = 0;
        var headingEntries = new List<(int ChildIndex, string BlockId, int Level, string Text)>();
        for (var i = 0; i < bodyChildren.Count; i++)
        {
            if (bodyChildren[i] is Paragraph p)
            {
                pIndex++;
                var blockId = $"p_{pIndex:D3}";
                var level = OpenXmlWordEngine.DetectHeadingLevel(p);
                if (level.HasValue)
                {
                    var text = string.Concat(p.Descendants<Text>().Select(t => t.Text)).Trim();
                    headingEntries.Add((i, blockId, level.Value, text));
                }
            }
        }

        var sourceHeading = headingEntries.FirstOrDefault(h => string.Equals(h.BlockId, sourceId, StringComparison.Ordinal));
        if (sourceHeading.BlockId is null)
        {
            throw new KeyNotFoundException($"Source heading '{sourceId}' was not found in document outline.");
        }

        var targetHeading = headingEntries.FirstOrDefault(h => string.Equals(h.BlockId, targetId, StringComparison.Ordinal));
        if (targetHeading.BlockId is null)
        {
            throw new KeyNotFoundException($"Target heading '{targetId}' was not found in document outline.");
        }

        var sourceStart = sourceHeading.ChildIndex;
        var sourceEnd = FindSectionEndIndex(bodyChildren, sourceStart, sourceHeading.Level);

        if (targetHeading.ChildIndex >= sourceStart && targetHeading.ChildIndex <= sourceEnd)
        {
            throw new InvalidOperationException("Cannot move a section into its own subordinate heading.");
        }

        var targetStart = targetHeading.ChildIndex;
        var targetEnd = FindSectionEndIndex(bodyChildren, targetStart, targetHeading.Level);

        var movingElements = bodyChildren.GetRange(sourceStart, sourceEnd - sourceStart + 1);
        var targetAnchor = position == "before"
            ? bodyChildren[targetStart]
            : bodyChildren[targetEnd];

        foreach (var el in movingElements)
        {
            el.Remove();
        }

        if (position == "before")
        {
            foreach (var el in movingElements)
            {
                body.InsertBefore(el, targetAnchor);
            }
        }
        else
        {
            var cursor = targetAnchor;
            foreach (var el in movingElements)
            {
                body.InsertAfter(el, cursor);
                cursor = el;
            }
        }

        doc.MainDocumentPart!.Document!.Save();
        var summary = $"Moved section '{sourceHeading.Text}' ({movingElements.Count} block(s)) {position} '{targetHeading.Text}'.";
        return new WordReorderOutlineResult(
            sourceId,
            targetId,
            position,
            movingElements.Count,
            sourceHeading.Text,
            targetHeading.Text,
            summary);
    }

    private static int FindSectionEndIndex(List<OpenXmlElement> bodyChildren, int startIndex, int headingLevel)
    {
        var end = startIndex;
        for (var i = startIndex + 1; i < bodyChildren.Count; i++)
        {
            if (bodyChildren[i] is Paragraph p)
            {
                var lvl = OpenXmlWordEngine.DetectHeadingLevel(p);
                if (lvl.HasValue && lvl.Value <= headingLevel)
                {
                    break;
                }
            }
            end = i;
        }
        return end;
    }

    internal CommentAnchorContext ExtractCommentContext(string docxPath, string commentId)
    {
        OpenXmlWordEngine.EnsureFileExists(docxPath);
        var cid = (commentId ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(cid))
        {
            throw new ArgumentException("commentId is required.", nameof(commentId));
        }

        using var doc = WordprocessingDocument.Open(docxPath, isEditable: false);
        var mainPart = doc.MainDocumentPart ?? throw new InvalidDataException("Invalid DOCX: missing MainDocumentPart.");
        var body = OpenXmlWordEngine.GetRequiredBody(doc);

        var comment = mainPart.WordprocessingCommentsPart?.Comments?.Elements<Comment>()
            .FirstOrDefault(c => string.Equals(c.Id?.Value, cid, StringComparison.Ordinal))
            ?? throw new KeyNotFoundException($"Comment '{cid}' not found.");

        var commentParagraphs = comment.Elements<Paragraph>()
            .Select(p => string.Concat(p.Descendants<Text>().Select(t => t.Text)).Trim())
            .Where(t => t.Length > 0)
            .ToList();
        var fullCommentText = string.Join("\n", commentParagraphs);
        var originalLine = commentParagraphs.FirstOrDefault() ?? string.Empty;

        string? matchedBlockId = null;
        Paragraph? matchedParagraph = null;
        foreach (var (p, blockId) in OpenXmlWordEngine.MapParagraphToBlockId(body))
        {
            if (p.Descendants<CommentRangeStart>().Any(s => string.Equals(s.Id?.Value, cid, StringComparison.Ordinal)))
            {
                matchedParagraph = p;
                matchedBlockId = blockId;
                break;
            }
        }

        if (matchedParagraph is null || string.IsNullOrEmpty(matchedBlockId))
        {
            throw new KeyNotFoundException($"Anchored block for comment '{cid}' was not found in document body.");
        }

        OpenXmlWordEngine.CollectDirectTextRuns(matchedParagraph, out var directPlainText);
        var anchoredText = ExtractCommentRangeText(matchedParagraph, cid);
        if (string.IsNullOrWhiteSpace(anchoredText))
        {
            anchoredText = directPlainText;
        }

        return new CommentAnchorContext(
            cid,
            matchedBlockId,
            fullCommentText,
            originalLine,
            anchoredText,
            directPlainText);
    }

    public WordApplyCommentResult ApplyCommentAction(
        string docxPath,
        OpenXmlWordEngine wordEngine,
        WordApplyCommentRequest request,
        string? llmSuggestedText = null,
        string source = "deterministic")
    {
        var mode = string.Equals(request.Mode, "rewrite", StringComparison.OrdinalIgnoreCase) ? "rewrite" : "adopt";
        var author = string.IsNullOrWhiteSpace(request.Author) ? "agent:word-ai" : request.Author.Trim();
        var ctx = ExtractCommentContext(docxPath, request.CommentId);

        var findText = ctx.AnchoredText;
        string replaceText;
        var effectiveSource = source;

        if (!string.IsNullOrWhiteSpace(request.ReplacementText))
        {
            replaceText = request.ReplacementText.Trim();
            effectiveSource = "explicit";
        }
        else if (!string.IsNullOrWhiteSpace(llmSuggestedText))
        {
            replaceText = llmSuggestedText.Trim();
            effectiveSource = string.IsNullOrWhiteSpace(source) ? "llm" : source;
        }
        else
        {
            replaceText = ComputeDeterministicCommentReplacement(ctx, mode, out var shouldAppend);
            if (shouldAppend)
            {
                findText = string.Empty;
            }
        }

        // Ensure findText exists in direct runs of the paragraph; otherwise gracefully append
        if (!string.IsNullOrEmpty(findText) &&
            !ctx.BlockPlainText.Contains(findText, StringComparison.Ordinal))
        {
            findText = string.Empty;
        }

        if (string.IsNullOrEmpty(findText) && string.IsNullOrEmpty(replaceText))
        {
            replaceText = ctx.OriginalCommentLine;
        }

        var editResult = wordEngine.ProposeEdit(
            docxPath,
            new WordProposeEditRequest(
                BlockId: ctx.BlockId,
                FindText: findText,
                ReplaceText: replaceText,
                Author: author));

        var resolved = false;
        if (request.ResolveComment)
        {
            ManageSections(docxPath, new WordManageSectionsRequest(
                Action: "delete_comment",
                CommentId: ctx.CommentId,
                Author: author));
            resolved = true;
        }
        else
        {
            var modeLabel = mode == "rewrite" ? "AI 改写" : "AI 采纳";
            var preview = replaceText.Length == 0
                ? "(删除锚定文本)"
                : (replaceText.Length <= 80 ? replaceText : replaceText[..80] + "…");
            ManageSections(docxPath, new WordManageSectionsRequest(
                Action: "reply_comment",
                CommentId: ctx.CommentId,
                ReplyText: $"{modeLabel}（{effectiveSource}）已生成修订：{preview}",
                Author: author));
        }

        var summary = $"Applied comment #{ctx.CommentId} ({mode}/{effectiveSource}) on {ctx.BlockId}.";
        return new WordApplyCommentResult(
            CommentId: ctx.CommentId,
            BlockId: ctx.BlockId,
            Mode: mode,
            Source: effectiveSource,
            OriginalText: findText,
            AppliedText: replaceText,
            DeletedRevisionId: editResult.DeletedRevisionId,
            InsertedRevisionId: editResult.InsertedRevisionId,
            CommentResolved: resolved,
            Summary: summary);
    }

    private static string ExtractCommentRangeText(Paragraph paragraph, string commentId)
    {
        var sb = new StringBuilder();
        var inside = false;
        foreach (var child in paragraph.ChildElements)
        {
            if (child is CommentRangeStart start && string.Equals(start.Id?.Value, commentId, StringComparison.Ordinal))
            {
                inside = true;
                continue;
            }
            if (child is CommentRangeEnd end && string.Equals(end.Id?.Value, commentId, StringComparison.Ordinal))
            {
                break;
            }
            if (inside && child is Run run)
            {
                sb.Append(string.Concat(run.Elements<Text>().Select(t => t.Text)));
            }
        }
        return sb.ToString();
    }

    private static string ComputeDeterministicCommentReplacement(
        CommentAnchorContext ctx,
        string mode,
        out bool shouldAppend)
    {
        shouldAppend = false;
        var directive = ctx.OriginalCommentLine.Trim();

        foreach (var pattern in TargetedSubstitutionPatterns)
        {
            var match = pattern.Match(directive);
            if (match.Success && match.Groups.Count > 2)
            {
                var fromText = match.Groups[1].Value.Trim();
                var toText = match.Groups[2].Value.Trim();
                if (fromText.Length > 0 && !string.IsNullOrEmpty(ctx.AnchoredText)
                    && ctx.AnchoredText.Contains(fromText, StringComparison.Ordinal))
                {
                    return ctx.AnchoredText.Replace(fromText, toText, StringComparison.Ordinal);
                }
            }
        }

        foreach (var pattern in ExplicitReplacementPatterns)
        {
            var match = pattern.Match(directive);
            if (match.Success && match.Groups.Count > 1)
            {
                var candidate = match.Groups[1].Value.Trim().Trim('「', '」', '“', '”', '"', '\'');
                if (candidate.Length > 0)
                {
                    return candidate;
                }
            }
        }

        if (DeleteDirectiveRegex.IsMatch(directive) && !string.IsNullOrEmpty(ctx.AnchoredText))
        {
            return string.Empty;
        }

        if (mode == "rewrite")
        {
            var baseText = string.IsNullOrWhiteSpace(ctx.AnchoredText) ? ctx.BlockPlainText : ctx.AnchoredText;
            var normalized = Regex.Replace(baseText, @"\s+", " ").Trim();
            if (string.IsNullOrEmpty(directive))
            {
                return normalized;
            }
            return string.IsNullOrEmpty(normalized)
                ? directive
                : $"{normalized}（{directive}）";
        }

        // Default adopt: if comment looks like a concise replacement value and anchor is a short span, replace directly;
        // otherwise append as a clean revision.
        if (!string.IsNullOrEmpty(ctx.AnchoredText) &&
            ctx.AnchoredText.Length < ctx.BlockPlainText.Length &&
            directive.Length > 0 &&
            directive.Length <= 80 &&
            !directive.Contains('？') &&
            !directive.Contains('?'))
        {
            return directive;
        }

        if (!string.IsNullOrEmpty(ctx.AnchoredText))
        {
            return $"{ctx.AnchoredText}（{directive}）";
        }

        shouldAppend = true;
        return $" {directive}";
    }

    public WordTemplatePlaceholdersResult InspectTemplatePlaceholders(string docxPath, string documentId)
    {
        OpenXmlWordEngine.EnsureFileExists(docxPath);
        using var doc = WordprocessingDocument.Open(docxPath, isEditable: false);
        var mainPart = doc.MainDocumentPart ?? throw new InvalidDataException("Invalid DOCX: missing MainDocumentPart.");
        var body = OpenXmlWordEngine.GetRequiredBody(doc);

        var stats = new Dictionary<string, (int Count, List<string> Locations)>(StringComparer.Ordinal);

        void ScanParagraph(Paragraph p, string location)
        {
            OpenXmlWordEngine.CollectDirectTextRuns(p, out var combined);
            if (string.IsNullOrEmpty(combined)) return;
            foreach (Match m in PlaceholderRegex.Matches(combined))
            {
                var key = m.Groups[1].Value.Trim();
                if (key.Length == 0) continue;
                if (!stats.TryGetValue(key, out var entry))
                {
                    entry = (0, new List<string>());
                }
                if (!entry.Locations.Contains(location, StringComparer.Ordinal))
                {
                    entry.Locations.Add(location);
                }
                stats[key] = (entry.Count + 1, entry.Locations);
            }
        }

        foreach (var (p, blockId) in OpenXmlWordEngine.MapParagraphToBlockId(body))
        {
            ScanParagraph(p, blockId);
        }

        var hIdx = 0;
        foreach (var headerPart in mainPart.HeaderParts)
        {
            hIdx++;
            if (headerPart.Header is null) continue;
            foreach (var p in headerPart.Header.Descendants<Paragraph>())
            {
                ScanParagraph(p, $"header_{hIdx}");
            }
        }

        var fIdx = 0;
        foreach (var footerPart in mainPart.FooterParts)
        {
            fIdx++;
            if (footerPart.Footer is null) continue;
            foreach (var p in footerPart.Footer.Descendants<Paragraph>())
            {
                ScanParagraph(p, $"footer_{fIdx}");
            }
        }

        var placeholders = stats
            .OrderBy(kv => kv.Key, StringComparer.Ordinal)
            .Select(kv => new WordTemplatePlaceholderInfo(kv.Key, kv.Value.Count, kv.Value.Locations))
            .ToList();
        var total = placeholders.Sum(p => p.Count);

        return new WordTemplatePlaceholdersResult(documentId, total, placeholders);
    }

    public WordFillTemplateResult FillTemplate(
        string docxPath,
        string documentId,
        IReadOnlyDictionary<string, string> values)
    {
        OpenXmlWordEngine.EnsureFileExists(docxPath);
        if (values is null || values.Count == 0)
        {
            throw new ArgumentException("At least one template placeholder value is required.", nameof(values));
        }

        var normalizedValues = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var kv in values)
        {
            if (!string.IsNullOrWhiteSpace(kv.Key))
            {
                normalizedValues[kv.Key.Trim()] = kv.Value ?? string.Empty;
            }
        }

        var replacedKeys = new HashSet<string>(StringComparer.Ordinal);
        var unmatchedKeys = new HashSet<string>(StringComparer.Ordinal);
        var totalReplaced = 0;

        using (var doc = WordprocessingDocument.Open(docxPath, isEditable: true))
        {
            var mainPart = doc.MainDocumentPart ?? throw new InvalidDataException("Invalid DOCX: missing MainDocumentPart.");
            var body = OpenXmlWordEngine.GetRequiredBody(doc);

            foreach (var p in body.Descendants<Paragraph>())
            {
                totalReplaced += ReplacePlaceholdersInParagraph(p, normalizedValues, replacedKeys, unmatchedKeys);
            }

            foreach (var headerPart in mainPart.HeaderParts)
            {
                if (headerPart.Header is null) continue;
                var changed = 0;
                foreach (var p in headerPart.Header.Descendants<Paragraph>())
                {
                    changed += ReplacePlaceholdersInParagraph(p, normalizedValues, replacedKeys, unmatchedKeys);
                }
                if (changed > 0)
                {
                    headerPart.Header.Save();
                    totalReplaced += changed;
                }
            }

            foreach (var footerPart in mainPart.FooterParts)
            {
                if (footerPart.Footer is null) continue;
                var changed = 0;
                foreach (var p in footerPart.Footer.Descendants<Paragraph>())
                {
                    changed += ReplacePlaceholdersInParagraph(p, normalizedValues, replacedKeys, unmatchedKeys);
                }
                if (changed > 0)
                {
                    footerPart.Footer.Save();
                    totalReplaced += changed;
                }
            }

            mainPart.Document!.Save();
        }

        var summary = $"Filled {totalReplaced} placeholder occurrence(s) across {replacedKeys.Count} field(s).";
        return new WordFillTemplateResult(
            documentId,
            totalReplaced,
            replacedKeys.OrderBy(k => k, StringComparer.Ordinal).ToList(),
            unmatchedKeys.OrderBy(k => k, StringComparer.Ordinal).ToList(),
            summary);
    }

    public (byte[] Bytes, WordFillTemplateResult Result) FillTemplateToBytes(
        string docxPath,
        string documentId,
        IReadOnlyDictionary<string, string> values)
    {
        OpenXmlWordEngine.EnsureFileExists(docxPath);
        var tempFile = Path.Combine(Path.GetTempPath(), $"oas-fill-{Guid.NewGuid():N}.docx");
        try
        {
            File.Copy(docxPath, tempFile, overwrite: true);
            var fillResult = FillTemplate(tempFile, documentId, values);
            var bytes = File.ReadAllBytes(tempFile);
            return (bytes, fillResult);
        }
        finally
        {
            try { if (File.Exists(tempFile)) File.Delete(tempFile); } catch { }
        }
    }

    public WordMailMergeResult BatchMailMergeToBytes(
        string docxPath,
        string documentId,
        WordMailMergeRequest request)
    {
        OpenXmlWordEngine.EnsureFileExists(docxPath);
        if (request.Records is null || request.Records.Count == 0)
        {
            throw new ArgumentException("At least one record is required for batch mail-merge.", nameof(request));
        }
        if (request.Records.Count > 200)
        {
            throw new ArgumentException("Batch mail-merge supports at most 200 records per request.", nameof(request));
        }

        var format = string.Equals(request.OutputFormat, "merged_docx", StringComparison.OrdinalIgnoreCase)
            ? "merged_docx"
            : "zip";

        var totalReplacements = 0;

        if (format == "zip")
        {
            using var zipMs = new MemoryStream();
            var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            using (var archive = new ZipArchive(zipMs, ZipArchiveMode.Create, leaveOpen: true))
            {
                for (var i = 0; i < request.Records.Count; i++)
                {
                    var record = request.Records[i] ?? new Dictionary<string, string>();
                    var (docBytes, fillRes) = FillTemplateToBytes(docxPath, documentId, record);
                    totalReplacements += fillRes.ReplacedCount;

                    var entryBase = BuildMailMergeEntryName(documentId, request.FileNamePattern, record, i + 1);
                    var entryName = $"{entryBase}.docx";
                    var suffix = 2;
                    while (!usedNames.Add(entryName))
                    {
                        entryName = $"{entryBase}-{suffix++}.docx";
                    }

                    var entry = archive.CreateEntry(entryName, CompressionLevel.Optimal);
                    using var entryStream = entry.Open();
                    entryStream.Write(docBytes, 0, docBytes.Length);
                }
            }

            return new WordMailMergeResult(
                DocumentId: documentId,
                OutputFormat: "zip",
                RecordCount: request.Records.Count,
                TotalReplacements: totalReplacements,
                FileName: $"{documentId}-mailmerge.zip",
                ContentType: "application/zip",
                Bytes: zipMs.ToArray());
        }

        // Merged single .docx with page breaks between records
        var mergedTemp = Path.Combine(Path.GetTempPath(), $"oas-merge-{Guid.NewGuid():N}.docx");
        try
        {
            File.Copy(docxPath, mergedTemp, overwrite: true);
            var recordBodies = new List<List<OpenXmlElement>>();

            for (var i = 0; i < request.Records.Count; i++)
            {
                var record = request.Records[i] ?? new Dictionary<string, string>();
                var (docBytes, fillRes) = FillTemplateToBytes(docxPath, documentId, record);
                totalReplacements += fillRes.ReplacedCount;

                using var recMs = new MemoryStream(docBytes);
                using var recDoc = WordprocessingDocument.Open(recMs, isEditable: false);
                var recBody = OpenXmlWordEngine.GetRequiredBody(recDoc);
                var clones = recBody.ChildElements
                    .Where(el => el is not SectionProperties)
                    .Select(el => el.CloneNode(true))
                    .ToList();
                recordBodies.Add(clones);
            }

            using (var mergedDoc = WordprocessingDocument.Open(mergedTemp, isEditable: true))
            {
                var body = OpenXmlWordEngine.GetRequiredBody(mergedDoc);
                var sectPr = body.Elements<SectionProperties>().LastOrDefault()?.CloneNode(true);
                body.RemoveAllChildren();

                for (var i = 0; i < recordBodies.Count; i++)
                {
                    if (i > 0)
                    {
                        body.AppendChild(new Paragraph(new Run(new Break { Type = BreakValues.Page })));
                    }
                    foreach (var el in recordBodies[i])
                    {
                        body.AppendChild(el);
                    }
                }

                if (sectPr is not null)
                {
                    body.AppendChild(sectPr);
                }

                mergedDoc.MainDocumentPart!.Document!.Save();
            }

            return new WordMailMergeResult(
                DocumentId: documentId,
                OutputFormat: "merged_docx",
                RecordCount: request.Records.Count,
                TotalReplacements: totalReplacements,
                FileName: $"{documentId}-merged.docx",
                ContentType: "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
                Bytes: File.ReadAllBytes(mergedTemp));
        }
        finally
        {
            try { if (File.Exists(mergedTemp)) File.Delete(mergedTemp); } catch { }
        }
    }

    private static int ReplacePlaceholdersInParagraph(
        Paragraph paragraph,
        IReadOnlyDictionary<string, string> values,
        HashSet<string> replacedKeys,
        HashSet<string> unmatchedKeys)
    {
        var count = 0;
        var guard = 0;

        while (guard++ < 256)
        {
            var runSpans = OpenXmlWordEngine.CollectDirectTextRuns(paragraph, out var combined);
            if (runSpans.Count == 0 || string.IsNullOrEmpty(combined)) break;

            Match? actionable = null;
            foreach (Match m in PlaceholderRegex.Matches(combined))
            {
                var key = m.Groups[1].Value.Trim();
                if (values.ContainsKey(key))
                {
                    actionable = m;
                    break;
                }
                else if (key.Length > 0)
                {
                    unmatchedKeys.Add(key);
                }
            }

            if (actionable is null) break;

            var matchKey = actionable.Groups[1].Value.Trim();
            var replacement = values[matchKey];
            var matchStart = actionable.Index;
            var matchEnd = actionable.Index + actionable.Length;

            var overlaps = runSpans.Where(s => s.End > matchStart && s.Start < matchEnd).ToList();
            if (overlaps.Count == 0) break;

            var anchorNode = overlaps[0].Run;
            var firstRPr = overlaps[0].Run.RunProperties?.CloneNode(true) as RunProperties;

            var firstOffset = Math.Max(matchStart, overlaps[0].Start) - overlaps[0].Start;
            if (firstOffset > 0)
            {
                paragraph.InsertBefore(CreateRun(overlaps[0].Text[..firstOffset], firstRPr), anchorNode);
            }

            if (replacement.Length > 0)
            {
                paragraph.InsertBefore(CreateRun(replacement, firstRPr), anchorNode);
            }

            var lastSpan = overlaps[^1];
            var lastOffset = Math.Min(matchEnd, lastSpan.End) - lastSpan.Start;
            if (lastOffset < lastSpan.Text.Length)
            {
                var lastRPr = lastSpan.Run.RunProperties?.CloneNode(true) as RunProperties;
                paragraph.InsertBefore(CreateRun(lastSpan.Text[lastOffset..], lastRPr), anchorNode);
            }

            foreach (var span in overlaps)
            {
                span.Run.Remove();
            }

            replacedKeys.Add(matchKey);
            count++;
        }

        return count;
    }

    private static string BuildMailMergeEntryName(
        string documentId,
        string? pattern,
        IReadOnlyDictionary<string, string> record,
        int index)
    {
        var raw = string.IsNullOrWhiteSpace(pattern)
            ? $"{documentId}-{index:D3}"
            : PlaceholderRegex.Replace(pattern, m =>
            {
                var key = m.Groups[1].Value.Trim();
                return record.TryGetValue(key, out var val) && !string.IsNullOrWhiteSpace(val)
                    ? val.Trim()
                    : $"{index:D3}";
            });

        var invalid = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder(raw.Length);
        foreach (var ch in raw)
        {
            if (ch == '/' || ch == '\\' || ch == ':' || Array.IndexOf(invalid, ch) >= 0)
            {
                sb.Append('_');
            }
            else
            {
                sb.Append(ch);
            }
        }
        var cleaned = sb.ToString().Trim().Trim('.');
        return string.IsNullOrEmpty(cleaned) ? $"{documentId}-{index:D3}" : cleaned;
    }
}

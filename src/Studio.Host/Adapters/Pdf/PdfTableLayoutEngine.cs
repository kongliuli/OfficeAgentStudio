using System.Text;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Graphics;

namespace Studio.Host.Adapters.Pdf;

/// <summary>
/// PDF 版面与表格增强引擎：
/// 1. XY-Cut 双栏阅读顺序检测（优先提取左栏自上而下，再读右栏）；
/// 2. 基于线条几何（page.Paths）的网格表格提取，无框线表格自动回退至改进的列聚类；
/// 3. 输出带 [Page N] 锚点的干净 Markdown（过滤隐写微字号文本并受字符预算保护）。
/// </summary>
public sealed class PdfTableLayoutEngine
{
    public sealed record VisibleWordSlice(string Text, PdfRectangle BoundingBox, IReadOnlyList<Letter> Letters);

    private sealed record Segment(double Fixed, double Start, double End);

    internal sealed record DetectedTable(
        PdfRectangle Bounds,
        IReadOnlyList<IReadOnlyList<string>> Rows,
        string Markdown);

    internal List<DetectedTable> DetectTableRegionsOnPage(
        Page page,
        PdfRectangle pageBox,
        IReadOnlyList<VisibleWordSlice> words,
        PdfInspectorOptions options,
        bool allowBorderless = true) =>
        DetectTablesOnPage(page, pageBox, words, options, allowBorderless);

    public PdfExtractTablesResult ExtractTables(
        string pdfPath,
        int startPage,
        int? endPage,
        PdfInspectorOptions options)
    {
        if (!File.Exists(pdfPath))
        {
            throw new FileNotFoundException("PDF file not found.", pdfPath);
        }

        using var doc = PdfDocument.Open(pdfPath);
        if (doc.NumberOfPages == 0)
        {
            return new PdfExtractTablesResult(0, 0, 0, 0, [], PdfPigInspector.DefaultUntrustedNotice);
        }

        var from = Math.Clamp(startPage, 1, doc.NumberOfPages);
        var to = Math.Clamp(endPage ?? Math.Min(doc.NumberOfPages, from + 4), from, doc.NumberOfPages);
        var tables = new List<PdfExtractedTable>();

        for (var p = from; p <= to; p++)
        {
            var page = doc.GetPage(p);
            var box = PdfPigInspector.GetEffectivePageBox(page);
            var dummyAlerts = new List<PdfHiddenTextAlert>();
            var hidden = PdfPigInspector.CollectHiddenLetterAlerts(page, box, options, dummyAlerts);
            var words = CollectVisibleWords(page, hidden);
            var detected = DetectTablesOnPage(page, box, words, options);

            foreach (var dt in detected)
            {
                var cols = dt.Rows.Max(r => r.Count);
                tables.Add(new PdfExtractedTable(
                    p,
                    tables.Count + 1,
                    dt.Rows.Count,
                    cols,
                    dt.Rows,
                    dt.Markdown));
            }
        }

        return new PdfExtractTablesResult(doc.NumberOfPages, from, to, tables.Count, tables, PdfPigInspector.DefaultUntrustedNotice);
    }

    public PdfMarkdownResult ExtractPagesMarkdown(
        string pdfPath,
        int startPage,
        int? endPage,
        bool stripHiddenText,
        PdfInspectorOptions options)
    {
        if (!File.Exists(pdfPath))
        {
            throw new FileNotFoundException("PDF file not found.", pdfPath);
        }

        using var doc = PdfDocument.Open(pdfPath);
        if (doc.NumberOfPages == 0)
        {
            return new PdfMarkdownResult(0, 0, 0, [], PdfPigInspector.DefaultUntrustedNotice, false);
        }

        var from = Math.Clamp(startPage, 1, doc.NumberOfPages);
        var to = Math.Clamp(endPage ?? doc.NumberOfPages, from, doc.NumberOfPages);

        var pages = new List<PdfPageMarkdown>();
        var totalChars = 0;
        var truncated = false;

        for (var p = from; p <= to; p++)
        {
            var page = doc.GetPage(p);
            var box = PdfPigInspector.GetEffectivePageBox(page);
            var alerts = new List<PdfHiddenTextAlert>();
            var hidden = PdfPigInspector.CollectHiddenLetterAlerts(page, box, options, alerts);
            var words = CollectVisibleWords(page, stripHiddenText ? hidden : null);

            var isMultiColumn = HasSignificantColumnSplit(words, box, options.LineMergeTolerancePt);
            var detectedTables = DetectTablesOnPage(page, box, words, options, allowBorderless: !isMultiColumn);
            var proseWords = words
                .Where(w => !detectedTables.Any(t => IsWordInsideRect(w.BoundingBox, t.Bounds)))
                .ToList();

            var orderedLines = OrderLinesXyCut(proseWords, box, options.LineMergeTolerancePt);
            var sb = new StringBuilder();
            sb.Append("## [Page ").Append(p).AppendLine("]");
            sb.AppendLine();

            var allSizes = proseWords
                .SelectMany(w => w.Letters)
                .Select(l => l.PointSize)
                .Where(s => s > 0)
                .OrderBy(s => s)
                .ToList();
            var medianFont = allSizes.Count > 0 ? allSizes[allSizes.Count / 2] : 10.0;

            // 按 Y 坐标自上而下混排正文段落与表格
            var items = new List<(double TopY, string Content)>();
            foreach (var line in orderedLines)
            {
                var lineText = string.Join(' ', line.Select(w => w.Text)).Trim();
                if (string.IsNullOrEmpty(lineText)) continue;
                var lineSizes = line.SelectMany(w => w.Letters).Select(l => l.PointSize).Where(s => s > 0).ToList();
                var avgSize = lineSizes.Count > 0 ? lineSizes.Average() : medianFont;
                var formatted = avgSize >= medianFont * 1.25 && lineText.Length <= 120
                    ? $"### {lineText}"
                    : lineText;
                items.Add((line.Max(w => w.BoundingBox.Top), formatted));
            }

            foreach (var tbl in detectedTables)
            {
                items.Add((tbl.Bounds.Top, "\n" + tbl.Markdown + "\n"));
            }

            // 注意：XY-Cut 已给出正确阅读顺序，仅当未检测到多栏切分时按 TopY 混排表格
            if (!isMultiColumn)
            {
                items.Sort((a, b) => b.TopY.CompareTo(a.TopY));
                foreach (var item in items)
                {
                    if (totalChars + item.Content.Length > options.MaxCharsPerResponse)
                    {
                        truncated = true;
                        break;
                    }
                    sb.AppendLine(item.Content);
                    totalChars += item.Content.Length;
                }
            }
            else
            {
                foreach (var line in orderedLines)
                {
                    var lineText = string.Join(' ', line.Select(w => w.Text)).Trim();
                    if (string.IsNullOrEmpty(lineText)) continue;
                    var lineSizes = line.SelectMany(w => w.Letters).Select(l => l.PointSize).Where(s => s > 0).ToList();
                    var avgSize = lineSizes.Count > 0 ? lineSizes.Average() : medianFont;
                    var formatted = avgSize >= medianFont * 1.25 && lineText.Length <= 120
                        ? $"### {lineText}"
                        : lineText;
                    if (totalChars + formatted.Length > options.MaxCharsPerResponse)
                    {
                        truncated = true;
                        break;
                    }
                    sb.AppendLine(formatted);
                    totalChars += formatted.Length;
                }

                if (!truncated)
                {
                    foreach (var tbl in detectedTables.OrderByDescending(t => t.Bounds.Top))
                    {
                        if (totalChars + tbl.Markdown.Length > options.MaxCharsPerResponse)
                        {
                            truncated = true;
                            break;
                        }
                        sb.AppendLine();
                        sb.AppendLine(tbl.Markdown);
                        totalChars += tbl.Markdown.Length;
                    }
                }
            }

            pages.Add(new PdfPageMarkdown(p, sb.ToString().TrimEnd(), alerts.Count > 0));
            if (truncated) break;
        }

        return new PdfMarkdownResult(
            doc.NumberOfPages,
            from,
            pages.Count > 0 ? pages[^1].PageNumber : to,
            pages,
            PdfPigInspector.DefaultUntrustedNotice,
            truncated);
    }

    /// <summary>
    /// XY-Cut 双栏阅读顺序排序：识别居中竖向空白走廊，按 Header -> 左栏(上到下) -> 右栏(上到下) -> Footer 输出行。
    /// </summary>
    public static List<List<VisibleWordSlice>> OrderLinesXyCut(
        IReadOnlyList<VisibleWordSlice> words,
        PdfRectangle pageBox,
        double lineMergeTolerancePt = 3.0)
    {
        if (words.Count == 0) return [];

        var allLines = GroupWordsIntoLines(words, lineMergeTolerancePt);
        if (allLines.Count < 3 || words.Count < 6 || pageBox.Width <= 0)
        {
            return allLines;
        }

        var pageMidX = (pageBox.Left + pageBox.Right) / 2.0;

        // 剥离顶部和底部明显跨栏的全宽标题/页脚行
        var headerLines = new List<List<VisibleWordSlice>>();
        var footerLines = new List<List<VisibleWordSlice>>();
        var bodyStart = 0;
        var bodyEnd = allLines.Count - 1;

        while (bodyStart < bodyEnd && IsFullWidthLine(allLines[bodyStart], pageMidX, pageBox.Width))
        {
            headerLines.Add(allLines[bodyStart]);
            bodyStart++;
        }

        while (bodyEnd > bodyStart && IsFullWidthLine(allLines[bodyEnd], pageMidX, pageBox.Width))
        {
            footerLines.Add(allLines[bodyEnd]);
            bodyEnd--;
        }
        footerLines.Reverse();

        var bodyWords = new List<VisibleWordSlice>();
        for (var i = bodyStart; i <= bodyEnd; i++)
        {
            bodyWords.AddRange(allLines[i]);
        }

        var splitX = FindVerticalGutterSplitX(bodyWords, pageBox);
        if (splitX is null)
        {
            return allLines;
        }

        var leftWords = bodyWords.Where(w => (w.BoundingBox.Left + w.BoundingBox.Right) / 2.0 < splitX.Value).ToList();
        var rightWords = bodyWords.Where(w => (w.BoundingBox.Left + w.BoundingBox.Right) / 2.0 >= splitX.Value).ToList();

        var leftLines = GroupWordsIntoLines(leftWords, lineMergeTolerancePt);
        var rightLines = GroupWordsIntoLines(rightWords, lineMergeTolerancePt);

        if (leftLines.Count < 2 || rightLines.Count < 2)
        {
            return allLines;
        }

        var result = new List<List<VisibleWordSlice>>(headerLines.Count + leftLines.Count + rightLines.Count + footerLines.Count);
        result.AddRange(headerLines);
        result.AddRange(leftLines);
        result.AddRange(rightLines);
        result.AddRange(footerLines);
        return result;
    }

    public static bool HasSignificantColumnSplit(
        IReadOnlyList<VisibleWordSlice> words,
        PdfRectangle pageBox,
        double lineMergeTolerancePt = 3.0)
    {
        if (words.Count < 6 || pageBox.Width <= 0) return false;
        var allLines = GroupWordsIntoLines(words, lineMergeTolerancePt);
        if (allLines.Count < 3) return false;

        var pageMidX = (pageBox.Left + pageBox.Right) / 2.0;
        var bodyStart = 0;
        var bodyEnd = allLines.Count - 1;
        while (bodyStart < bodyEnd && IsFullWidthLine(allLines[bodyStart], pageMidX, pageBox.Width)) bodyStart++;
        while (bodyEnd > bodyStart && IsFullWidthLine(allLines[bodyEnd], pageMidX, pageBox.Width)) bodyEnd--;

        var bodyWords = new List<VisibleWordSlice>();
        for (var i = bodyStart; i <= bodyEnd; i++) bodyWords.AddRange(allLines[i]);

        var splitX = FindVerticalGutterSplitX(bodyWords, pageBox);
        if (splitX is null) return false;

        var leftLines = GroupWordsIntoLines(bodyWords.Where(w => (w.BoundingBox.Left + w.BoundingBox.Right) / 2.0 < splitX.Value).ToList(), lineMergeTolerancePt);
        var rightLines = GroupWordsIntoLines(bodyWords.Where(w => (w.BoundingBox.Left + w.BoundingBox.Right) / 2.0 >= splitX.Value).ToList(), lineMergeTolerancePt);
        return leftLines.Count >= 2 && rightLines.Count >= 2;
    }

    public static List<VisibleWordSlice> CollectVisibleWords(Page page, HashSet<Letter>? excludedLetters)
    {
        var visibleWords = new List<VisibleWordSlice>();
        foreach (var word in page.GetWords())
        {
            if (string.IsNullOrWhiteSpace(word.Text)) continue;

            if (excludedLetters is null || word.Letters.Count == 0)
            {
                visibleWords.Add(new VisibleWordSlice(word.Text, word.BoundingBox, word.Letters));
                continue;
            }

            var keptLetters = word.Letters.Where(l => !excludedLetters.Contains(l)).ToList();
            if (keptLetters.Count == 0) continue;

            if (keptLetters.Count == word.Letters.Count)
            {
                visibleWords.Add(new VisibleWordSlice(word.Text, word.BoundingBox, word.Letters));
            }
            else
            {
                var keptText = string.Concat(keptLetters.Select(l => l.Value));
                if (string.IsNullOrWhiteSpace(keptText)) continue;
                var keptRect = new PdfRectangle(
                    keptLetters.Min(l => l.BoundingBox.Left),
                    keptLetters.Min(l => l.BoundingBox.Bottom),
                    keptLetters.Max(l => l.BoundingBox.Right),
                    keptLetters.Max(l => l.BoundingBox.Top));
                visibleWords.Add(new VisibleWordSlice(keptText, keptRect, keptLetters));
            }
        }
        return visibleWords;
    }

    private static List<DetectedTable> DetectTablesOnPage(
        Page page,
        PdfRectangle pageBox,
        IReadOnlyList<VisibleWordSlice> words,
        PdfInspectorOptions options,
        bool allowBorderless = true)
    {
        if (words.Count == 0) return [];

        var tables = new List<DetectedTable>();

        // 1) 优先从 page.Paths 中提取横竖线条构建有框线网格表格
        var bordered = ExtractBorderedTables(page, words);
        tables.AddRange(bordered);

        // 2) 对未被有框线表格覆盖的剩余词块，回退至改进的列对齐聚类
        if (allowBorderless)
        {
            var remaining = words
                .Where(w => !tables.Any(t => IsWordInsideRect(w.BoundingBox, t.Bounds)))
                .ToList();

            if (remaining.Count >= 4)
            {
                var borderless = ExtractBorderlessTables(remaining, options);
                tables.AddRange(borderless);
            }
        }

        return tables;
    }

    private static List<DetectedTable> ExtractBorderedTables(Page page, IReadOnlyList<VisibleWordSlice> words)
    {
        var hSegments = new List<Segment>();
        var vSegments = new List<Segment>();

        foreach (var path in page.Paths)
        {
            var rect = path.GetBoundingRectangle();
            if (rect.HasValue)
            {
                var r = rect.Value;
                if (r.Height <= 2.5 && r.Width >= 24)
                {
                    hSegments.Add(new Segment((r.Top + r.Bottom) / 2.0, r.Left, r.Right));
                }
                else if (r.Width <= 2.5 && r.Height >= 16)
                {
                    vSegments.Add(new Segment((r.Left + r.Right) / 2.0, r.Bottom, r.Top));
                }
            }

            foreach (var subpath in path)
            {
                if (subpath.IsDrawnAsRectangle)
                {
                    var srect = subpath.GetBoundingRectangle();
                    if (srect.HasValue)
                    {
                        var rc = srect.Value;
                        if (rc.Width >= 24 && rc.Height >= 8)
                        {
                            hSegments.Add(new Segment(rc.Bottom, rc.Left, rc.Right));
                            hSegments.Add(new Segment(rc.Top, rc.Left, rc.Right));
                            vSegments.Add(new Segment(rc.Left, rc.Bottom, rc.Top));
                            vSegments.Add(new Segment(rc.Right, rc.Bottom, rc.Top));
                        }
                    }
                    continue;
                }

                foreach (var cmd in subpath.Commands)
                {
                    if (cmd is PdfSubpath.Line line)
                    {
                        if (Math.Abs(line.From.Y - line.To.Y) <= 1.5 && Math.Abs(line.From.X - line.To.X) >= 24)
                        {
                            hSegments.Add(new Segment(
                                (line.From.Y + line.To.Y) / 2.0,
                                Math.Min(line.From.X, line.To.X),
                                Math.Max(line.From.X, line.To.X)));
                        }
                        else if (Math.Abs(line.From.X - line.To.X) <= 1.5 && Math.Abs(line.From.Y - line.To.Y) >= 16)
                        {
                            vSegments.Add(new Segment(
                                (line.From.X + line.To.X) / 2.0,
                                Math.Min(line.From.Y, line.To.Y),
                                Math.Max(line.From.Y, line.To.Y)));
                        }
                    }
                }
            }
        }

        if (hSegments.Count < 3 || vSegments.Count < 3) return [];

        var hLines = ClusterCoords(hSegments.Select(s => s.Fixed), tolerance: 2.5, descending: true);
        var vLines = ClusterCoords(vSegments.Select(s => s.Fixed), tolerance: 2.5, descending: false);

        if (hLines.Count < 3 || vLines.Count < 3) return [];

        var minX = vLines.First() - 2.0;
        var maxX = vLines.Last() + 2.0;
        var minY = hLines.Last() - 2.0;
        var maxY = hLines.First() + 2.0;
        var tableBounds = new PdfRectangle(minX, minY, maxX, maxY);

        var rowCount = hLines.Count - 1;
        var colCount = vLines.Count - 1;
        var grid = new List<VisibleWordSlice>[rowCount, colCount];

        var insideWords = 0;
        foreach (var w in words)
        {
            var cx = (w.BoundingBox.Left + w.BoundingBox.Right) / 2.0;
            var cy = (w.BoundingBox.Top + w.BoundingBox.Bottom) / 2.0;
            if (cx < minX || cx > maxX || cy < minY || cy > maxY) continue;

            var rIdx = -1;
            for (var r = 0; r < rowCount; r++)
            {
                if (cy <= hLines[r] + 2.0 && cy >= hLines[r + 1] - 2.0)
                {
                    rIdx = r;
                    break;
                }
            }
            var cIdx = -1;
            for (var c = 0; c < colCount; c++)
            {
                if (cx >= vLines[c] - 2.0 && cx <= vLines[c + 1] + 2.0)
                {
                    cIdx = c;
                    break;
                }
            }

            if (rIdx >= 0 && cIdx >= 0)
            {
                grid[rIdx, cIdx] ??= [];
                grid[rIdx, cIdx].Add(w);
                insideWords++;
            }
        }

        if (insideWords < 4) return [];

        var rows = new List<IReadOnlyList<string>>();
        for (var r = 0; r < rowCount; r++)
        {
            var rowCells = new List<string>(colCount);
            var hasText = false;
            for (var c = 0; c < colCount; c++)
            {
                var cellWords = grid[r, c];
                if (cellWords is null || cellWords.Count == 0)
                {
                    rowCells.Add(string.Empty);
                }
                else
                {
                    var text = string.Join(' ', cellWords
                        .OrderByDescending(w => w.BoundingBox.Top)
                        .ThenBy(w => w.BoundingBox.Left)
                        .Select(w => w.Text));
                    rowCells.Add(text);
                    hasText = true;
                }
            }
            if (hasText) rows.Add(rowCells);
        }

        if (rows.Count < 2) return [];

        // 剔除完全空白的列
        var nonEmptyCols = Enumerable.Range(0, colCount)
            .Where(c => rows.Any(r => !string.IsNullOrWhiteSpace(r[c])))
            .ToList();
        if (nonEmptyCols.Count < 2) return [];

        var compacted = rows
            .Select(r => (IReadOnlyList<string>)nonEmptyCols.Select(c => r[c]).ToList())
            .ToList();

        return [new DetectedTable(tableBounds, compacted, FormatMarkdownTable(compacted))];
    }

    private static List<DetectedTable> ExtractBorderlessTables(
        IReadOnlyList<VisibleWordSlice> words,
        PdfInspectorOptions options)
    {
        var rowTol = Math.Max(options.LineMergeTolerancePt, 4.0);
        var rowGroups = GroupWordsIntoLines(words, rowTol);

        var candidateRowData = new List<(List<VisibleWordSlice> Words, List<(double X0, string Text)> Cells)>();
        foreach (var g in rowGroups)
        {
            var sorted = g.OrderBy(w => w.BoundingBox.Left).ToList();
            var cells = new List<(double X0, string Text)>();
            var current = new List<string> { sorted[0].Text };
            var cellStart = sorted[0].BoundingBox.Left;
            var prevRight = sorted[0].BoundingBox.Right;

            for (var i = 1; i < sorted.Count; i++)
            {
                var gap = sorted[i].BoundingBox.Left - prevRight;
                if (gap > 14.0)
                {
                    cells.Add((cellStart, string.Join(' ', current)));
                    current.Clear();
                    cellStart = sorted[i].BoundingBox.Left;
                }
                current.Add(sorted[i].Text);
                prevRight = Math.Max(prevRight, sorted[i].BoundingBox.Right);
            }
            if (current.Count > 0)
            {
                cells.Add((cellStart, string.Join(' ', current)));
            }

            if (cells.Count >= 2)
            {
                candidateRowData.Add((sorted, cells));
            }
        }

        if (candidateRowData.Count < 2) return [];

        // 按列起点 X 聚类，避免稀疏行造成列错位
        var colAnchors = ClusterCoords(
            candidateRowData.SelectMany(r => r.Cells.Select(c => c.X0)),
            tolerance: 18.0,
            descending: false);

        var useAnchors = colAnchors.Count >= 2 && colAnchors.Count <= 16;
        List<IReadOnlyList<string>> normalizedRows;
        if (useAnchors)
        {
            normalizedRows = new List<IReadOnlyList<string>>(candidateRowData.Count);
            foreach (var row in candidateRowData)
            {
                var arr = Enumerable.Repeat(string.Empty, colAnchors.Count).ToArray();
                foreach (var (x0, text) in row.Cells)
                {
                    var bestCol = 0;
                    var bestDist = Math.Abs(colAnchors[0] - x0);
                    for (var c = 1; c < colAnchors.Count; c++)
                    {
                        var dist = Math.Abs(colAnchors[c] - x0);
                        if (dist < bestDist)
                        {
                            bestDist = dist;
                            bestCol = c;
                        }
                    }
                    arr[bestCol] = string.IsNullOrEmpty(arr[bestCol]) ? text : $"{arr[bestCol]} {text}";
                }
                normalizedRows.Add(arr);
            }
        }
        else
        {
            var maxCols = candidateRowData.Max(r => r.Cells.Count);
            normalizedRows = candidateRowData
                .Select(r => (IReadOnlyList<string>)r.Cells
                    .Select(c => c.Text)
                    .Concat(Enumerable.Repeat(string.Empty, maxCols - r.Cells.Count))
                    .ToList())
                .ToList();
        }

        var allTableWords = candidateRowData.SelectMany(r => r.Words).ToList();
        var bounds = new PdfRectangle(
            allTableWords.Min(w => w.BoundingBox.Left),
            allTableWords.Min(w => w.BoundingBox.Bottom),
            allTableWords.Max(w => w.BoundingBox.Right),
            allTableWords.Max(w => w.BoundingBox.Top));

        return [new DetectedTable(bounds, normalizedRows, FormatMarkdownTable(normalizedRows))];
    }

    private static List<List<VisibleWordSlice>> GroupWordsIntoLines(
        IReadOnlyList<VisibleWordSlice> words,
        double tolerance)
    {
        if (words.Count == 0) return [];
        var sorted = words
            .OrderByDescending(w => (w.BoundingBox.Top + w.BoundingBox.Bottom) / 2.0)
            .ThenBy(w => w.BoundingBox.Left)
            .ToList();

        var lines = new List<List<VisibleWordSlice>>();
        foreach (var word in sorted)
        {
            var wy = (word.BoundingBox.Top + word.BoundingBox.Bottom) / 2.0;
            var matched = lines.FirstOrDefault(line =>
            {
                var ly = (line[0].BoundingBox.Top + line[0].BoundingBox.Bottom) / 2.0;
                return Math.Abs(ly - wy) <= tolerance;
            });

            if (matched is not null) matched.Add(word);
            else lines.Add([word]);
        }

        foreach (var line in lines)
        {
            line.Sort((a, b) => a.BoundingBox.Left.CompareTo(b.BoundingBox.Left));
        }
        return lines;
    }

    private static bool IsFullWidthLine(List<VisibleWordSlice> line, double pageMidX, double pageWidth)
    {
        if (line.Count == 0 || pageWidth <= 0) return false;
        var minX = line.Min(w => w.BoundingBox.Left);
        var maxX = line.Max(w => w.BoundingBox.Right);
        if (minX >= pageMidX || maxX <= pageMidX) return false;

        // 若单行在页面中线附近有宽大空白间隔，则是双栏并行行而非全宽标题
        var sorted = line.OrderBy(w => w.BoundingBox.Left).ToList();
        for (var i = 1; i < sorted.Count; i++)
        {
            var prevRight = sorted[i - 1].BoundingBox.Right;
            var curLeft = sorted[i].BoundingBox.Left;
            if (curLeft - prevRight >= Math.Max(18.0, pageWidth * 0.035) &&
                prevRight <= pageMidX + pageWidth * 0.12 &&
                curLeft >= pageMidX - pageWidth * 0.12)
            {
                return false;
            }
        }
        return true;
    }

    private static double? FindVerticalGutterSplitX(IReadOnlyList<VisibleWordSlice> bodyWords, PdfRectangle pageBox)
    {
        if (bodyWords.Count < 4) return null;

        var intervals = bodyWords
            .Select(w => (Left: w.BoundingBox.Left, Right: w.BoundingBox.Right))
            .OrderBy(iv => iv.Left)
            .ToList();

        var merged = new List<(double Left, double Right)>();
        foreach (var iv in intervals)
        {
            if (merged.Count == 0 || iv.Left > merged[^1].Right)
            {
                merged.Add(iv);
            }
            else
            {
                merged[^1] = (merged[^1].Left, Math.Max(merged[^1].Right, iv.Right));
            }
        }

        var minSearchX = pageBox.Left + pageBox.Width * 0.25;
        var maxSearchX = pageBox.Left + pageBox.Width * 0.75;
        var minGapWidth = Math.Max(14.0, pageBox.Width * 0.025);

        double bestGap = 0;
        double? bestSplitX = null;

        for (var i = 1; i < merged.Count; i++)
        {
            var gapLeft = merged[i - 1].Right;
            var gapRight = merged[i].Left;
            var gapWidth = gapRight - gapLeft;
            var mid = (gapLeft + gapRight) / 2.0;

            if (gapWidth >= minGapWidth && mid >= minSearchX && mid <= maxSearchX && gapWidth > bestGap)
            {
                bestGap = gapWidth;
                bestSplitX = mid;
            }
        }

        return bestSplitX;
    }

    private static List<double> ClusterCoords(IEnumerable<double> values, double tolerance, bool descending)
    {
        var sorted = (descending ? values.OrderByDescending(v => v) : values.OrderBy(v => v)).ToList();
        if (sorted.Count == 0) return [];

        var clusters = new List<List<double>> { new() { sorted[0] } };
        for (var i = 1; i < sorted.Count; i++)
        {
            if (Math.Abs(sorted[i] - clusters[^1][^1]) <= tolerance)
            {
                clusters[^1].Add(sorted[i]);
            }
            else
            {
                clusters.Add([sorted[i]]);
            }
        }

        return clusters.Select(c => c.Average()).ToList();
    }

    private static bool IsWordInsideRect(PdfRectangle word, PdfRectangle container)
    {
        var cx = (word.Left + word.Right) / 2.0;
        var cy = (word.Top + word.Bottom) / 2.0;
        return cx >= container.Left && cx <= container.Right &&
               cy >= container.Bottom && cy <= container.Top;
    }

    private static string FormatMarkdownTable(IReadOnlyList<IReadOnlyList<string>> rows)
    {
        if (rows.Count == 0) return string.Empty;
        var cols = rows.Max(r => r.Count);
        string EscapeCell(string cell) =>
            (cell ?? string.Empty).Replace("\r", " ").Replace("\n", " ").Replace("|", "\\|").Trim();

        var mdLines = new List<string>(rows.Count + 1)
        {
            "| " + string.Join(" | ", Enumerable.Range(0, cols).Select(c => EscapeCell(c < rows[0].Count ? rows[0][c] : string.Empty))) + " |",
            "| " + string.Join(" | ", Enumerable.Repeat("---", cols)) + " |"
        };

        for (var r = 1; r < rows.Count; r++)
        {
            mdLines.Add("| " + string.Join(" | ", Enumerable.Range(0, cols).Select(c => EscapeCell(c < rows[r].Count ? rows[r][c] : string.Empty))) + " |");
        }

        return string.Join('\n', mdLines);
    }
}

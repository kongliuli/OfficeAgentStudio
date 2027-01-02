using System.Text.RegularExpressions;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;

namespace Studio.Host.Adapters.Pdf;

/// <summary>
/// 扫描件/图像页版面分析与视觉读页增强引擎：
/// 1. 自动识别扫描件或图像为主页面（可提取文本密度、内嵌图像占比、推荐读页模式）；
/// 2. 分析页面版面区块（标题/正文/表格/图像/印章/签名/页眉页脚）及 XY-Cut 阅读顺序；
/// 3. 输出面向多模态视觉模型与前端叠层渲染的结构化元数据与局部裁剪建议。
/// </summary>
public sealed class PdfLayoutVisionEngine
{
    private static readonly Regex SignatureCueRegex = new(
        @"(签字|签名|盖章|公章|签署|授权代表|甲方|乙方|丙方|signature|signed\s+by|authorized\s+signatory|seal|stamp)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private readonly PdfInspectorOptions _options;
    private readonly PdfTableLayoutEngine _tableEngine = new();

    public PdfLayoutVisionEngine(PdfInspectorOptions? options = null)
    {
        _options = options ?? new PdfInspectorOptions();
    }

    public PdfLayoutVisionResult Analyze(
        string documentId,
        string pdfPath,
        int startPage = 1,
        int? endPage = null,
        bool stripHiddenText = true)
    {
        if (!File.Exists(pdfPath))
        {
            throw new FileNotFoundException("PDF file not found.", pdfPath);
        }

        using var doc = PdfDocument.Open(pdfPath);
        if (doc.NumberOfPages == 0)
        {
            return new PdfLayoutVisionResult(
                DocumentId: documentId,
                TotalPages: 0,
                StartPage: 0,
                EndPage: 0,
                ScannedPageCount: 0,
                ScannedPageNumbers: [],
                VisualReadingRecommended: false,
                Summary: "PDF contains 0 pages.",
                Pages: [],
                UntrustedContentNotice: PdfPigInspector.DefaultUntrustedNotice);
        }

        var from = Math.Clamp(startPage, 1, doc.NumberOfPages);
        var to = Math.Clamp(endPage ?? Math.Min(doc.NumberOfPages, from + 9), from, doc.NumberOfPages);

        var pageResults = new List<PdfPageLayoutAnalysis>(to - from + 1);
        var scannedPages = new List<int>();

        for (var p = from; p <= to; p++)
        {
            var page = doc.GetPage(p);
            var analysis = AnalyzePage(page, stripHiddenText);
            pageResults.Add(analysis);
            if (analysis.IsScannedOrImageHeavy)
            {
                scannedPages.Add(p);
            }
        }

        var visualRecommended = scannedPages.Count > 0 ||
                                pageResults.Any(pg => pg.Regions.Any(r => r.RegionType is "stamp" or "signature" or "image"));
        var summary = scannedPages.Count > 0
            ? $"Detected {scannedPages.Count}/{pageResults.Count} scanned or image-heavy page(s) [{string.Join(", ", scannedPages)}]. Visual reading (pdf_render_page_image) is strongly recommended."
            : $"Analyzed {pageResults.Count} page(s): native text extraction is sufficient ({pageResults.Sum(p => p.Regions.Count)} layout regions detected).";

        return new PdfLayoutVisionResult(
            DocumentId: documentId,
            TotalPages: doc.NumberOfPages,
            StartPage: from,
            EndPage: to,
            ScannedPageCount: scannedPages.Count,
            ScannedPageNumbers: scannedPages,
            VisualReadingRecommended: visualRecommended,
            Summary: summary,
            Pages: pageResults,
            UntrustedContentNotice: PdfPigInspector.DefaultUntrustedNotice);
    }

    private PdfPageLayoutAnalysis AnalyzePage(Page page, bool stripHiddenText)
    {
        var box = PdfPigInspector.GetEffectivePageBox(page);
        var pageArea = Math.Max(1.0, box.Width * box.Height);

        var alerts = new List<PdfHiddenTextAlert>();
        var hidden = PdfPigInspector.CollectHiddenLetterAlerts(page, box, _options, alerts);
        var words = PdfTableLayoutEngine.CollectVisibleWords(page, stripHiddenText ? hidden : null);

        var extractableChars = words.Sum(w => w.Text.Length);
        var wordCount = words.Count;
        // Characters per 100,000 square points (~1/5 of an A4 page)
        var textDensity = Math.Round((extractableChars / pageArea) * 100_000.0, 2);

        // Collect embedded images
        var images = new List<(PdfRectangle Bounds, NormalizedBBox NormBox, double AreaRatio)>();
        double totalImageArea = 0;
        try
        {
            foreach (var img in page.GetImages())
            {
                var b = img.BoundingBox;
                var area = Math.Max(0, b.Width) * Math.Max(0, b.Height);
                totalImageArea += area;
                images.Add((b, PdfPigInspector.ToNormalizedBBox(b, box), Math.Clamp(area / pageArea, 0.0, 1.0)));
            }
        }
        catch
        {
            // Some malformed PDFs may throw while enumerating inline images; treat gracefully
        }

        var imageCoverage = Math.Round(Math.Clamp(totalImageArea / pageArea, 0.0, 1.0), 4);
        var isScanned = (imageCoverage >= 0.45 && extractableChars < 100)
                        || (images.Count >= 1 && extractableChars < 30 && imageCoverage >= 0.15)
                        || (extractableChars == 0 && images.Count > 0);

        var scanConfidence = ComputeScanConfidence(extractableChars, images.Count, imageCoverage);
        var readingMode = isScanned
            ? "visual_ocr_preferred"
            : (imageCoverage >= 0.20 || images.Count >= 2 ? "hybrid_visual_and_text" : "text_extraction_sufficient");

        var isMultiColumn = PdfTableLayoutEngine.HasSignificantColumnSplit(words, box, _options.LineMergeTolerancePt);
        var detectedTables = _tableEngine.DetectTableRegionsOnPage(page, box, words, _options, allowBorderless: !isMultiColumn);

        var proseWords = words
            .Where(w => !detectedTables.Any(t => IsWordInsideRect(w.BoundingBox, t.Bounds)))
            .ToList();

        var orderedLines = PdfTableLayoutEngine.OrderLinesXyCut(proseWords, box, _options.LineMergeTolerancePt);
        var allSizes = proseWords
            .SelectMany(w => w.Letters)
            .Select(l => l.PointSize)
            .Where(s => s > 0)
            .OrderBy(s => s)
            .ToList();
        var medianFont = allSizes.Count > 0 ? allSizes[allSizes.Count / 2] : 10.5;

        var rawRegions = new List<(int ColumnHint, double TopY, string RegionType, NormalizedBBox BBox, string Preview, double Confidence, double? AvgFont)>();

        // 1. Group prose lines into paragraph/title/header_footer/signature regions preserving XY-Cut order
        var pageMidX = (box.Left + box.Right) / 2.0;
        var currentParaLines = new List<List<PdfTableLayoutEngine.VisibleWordSlice>>();
        string? currentParaType = null;

        void FlushParagraph()
        {
            if (currentParaLines.Count == 0 || currentParaType is null) return;
            var allW = currentParaLines.SelectMany(l => l).ToList();
            var rect = new PdfRectangle(
                allW.Min(w => w.BoundingBox.Left),
                allW.Min(w => w.BoundingBox.Bottom),
                allW.Max(w => w.BoundingBox.Right),
                allW.Max(w => w.BoundingBox.Top));
            var norm = PdfPigInspector.ToNormalizedBBox(rect, box);
            var previewText = string.Join(" ", currentParaLines.Select(l => string.Join(' ', l.Select(w => w.Text)))).Trim();
            if (previewText.Length > 140) previewText = previewText[..140] + "...";
            var sizes = allW.SelectMany(w => w.Letters).Select(l => l.PointSize).Where(s => s > 0).ToList();
            var avgFont = sizes.Count > 0 ? Math.Round(sizes.Average(), 2) : (double?)null;
            var colHint = isMultiColumn && norm.X0 >= 0.45 ? 2 : 1;
            var conf = currentParaType is "title" or "signature" ? 0.88 : 0.92;
            rawRegions.Add((colHint, rect.Top, currentParaType, norm, previewText, conf, avgFont));
            currentParaLines.Clear();
            currentParaType = null;
        }

        double? prevBottom = null;
        for (var i = 0; i < orderedLines.Count; i++)
        {
            var line = orderedLines[i];
            var lineText = string.Join(' ', line.Select(w => w.Text)).Trim();
            if (string.IsNullOrEmpty(lineText)) continue;

            var lineRect = new PdfRectangle(
                line.Min(w => w.BoundingBox.Left),
                line.Min(w => w.BoundingBox.Bottom),
                line.Max(w => w.BoundingBox.Right),
                line.Max(w => w.BoundingBox.Top));
            var lineNorm = PdfPigInspector.ToNormalizedBBox(lineRect, box);
            var lineSizes = line.SelectMany(w => w.Letters).Select(l => l.PointSize).Where(s => s > 0).ToList();
            var avgSize = lineSizes.Count > 0 ? lineSizes.Average() : medianFont;

            var lineType = ClassifyTextLine(lineText, lineNorm, avgSize, medianFont);

            var verticalGap = prevBottom.HasValue ? prevBottom.Value - lineRect.Top : 0;
            var jumpedColumn = prevBottom.HasValue && lineRect.Top > prevBottom.Value + 40;
            var shouldBreak = currentParaType is null
                              || currentParaType != lineType
                              || lineType is "title" or "header_footer"
                              || jumpedColumn
                              || verticalGap > Math.Max(16.0, avgSize * 1.8);

            if (shouldBreak)
            {
                FlushParagraph();
                currentParaType = lineType;
            }

            currentParaLines.Add(line);
            prevBottom = lineRect.Bottom;
        }
        FlushParagraph();

        // 2. Add detected tables
        foreach (var tbl in detectedTables)
        {
            var norm = PdfPigInspector.ToNormalizedBBox(tbl.Bounds, box);
            var colHint = isMultiColumn && norm.X0 >= 0.45 ? 2 : 1;
            var preview = tbl.Rows.Count > 0
                ? $"Table ({tbl.Rows.Count}x{tbl.Rows.Max(r => r.Count)}): {string.Join(" | ", tbl.Rows[0].Take(4))}"
                : "Table";
            if (preview.Length > 140) preview = preview[..140] + "...";
            rawRegions.Add((colHint, tbl.Bounds.Top, "table", norm, preview, 0.90, null));
        }

        // 3. Add embedded images (classifying likely stamps & signatures)
        for (var idx = 0; idx < images.Count; idx++)
        {
            var (bounds, norm, areaRatio) = images[idx];
            var (imgType, conf, label) = ClassifyImageRegion(norm, areaRatio, idx + 1);
            var colHint = isMultiColumn && norm.X0 >= 0.45 ? 2 : 1;
            rawRegions.Add((colHint, bounds.Top, imgType, norm, label, conf, null));
        }

        // Order regions in reading order: header_footer(top) -> col 1 top-down -> col 2 top-down -> header_footer(bottom)
        var ordered = rawRegions
            .OrderBy(r => r.RegionType == "header_footer" && r.BBox.Y0 < 0.2 ? 0
                : (r.RegionType == "header_footer" && r.BBox.Y1 > 0.8 ? 3 : r.ColumnHint))
            .ThenByDescending(r => r.TopY)
            .ThenBy(r => r.BBox.X0)
            .ToList();

        var regions = new List<PdfLayoutRegion>(ordered.Count);
        for (var i = 0; i < ordered.Count; i++)
        {
            var r = ordered[i];
            regions.Add(new PdfLayoutRegion(
                RegionId: $"p{page.Number}_r{i + 1:D2}",
                PageNumber: page.Number,
                ReadingOrder: i + 1,
                RegionType: r.RegionType,
                BBox: r.BBox,
                TextPreview: r.Preview,
                Confidence: r.Confidence,
                AvgFontSizePt: r.AvgFont));
        }

        var focusCrops = regions
            .Where(r => r.RegionType is "stamp" or "signature" or "table" or "image")
            .Take(6)
            .Select(r => r.BBox)
            .ToList();
        if (focusCrops.Count == 0 && isScanned)
        {
            focusCrops.Add(new NormalizedBBox(0, 0, 1, 1));
        }

        var visualHints = new PdfPageVisualHints(
            SuggestedScale: isScanned ? 2.0 : 1.5,
            SuggestedContrast: isScanned ? 1.25 : 1.0,
            PreferVisualInspection: isScanned || focusCrops.Count > 0,
            FocusCropRegions: focusCrops);

        return new PdfPageLayoutAnalysis(
            PageNumber: page.Number,
            WidthPt: Math.Round(box.Width, 2),
            HeightPt: Math.Round(box.Height, 2),
            ExtractableCharCount: extractableChars,
            WordCount: wordCount,
            TextDensity: textDensity,
            EmbeddedImageCount: images.Count,
            ImageCoverageRatio: imageCoverage,
            IsScannedOrImageHeavy: isScanned,
            ScanConfidence: scanConfidence,
            RecommendedReadingMode: readingMode,
            IsMultiColumn: isMultiColumn,
            TableCount: detectedTables.Count,
            Regions: regions,
            VisualHints: visualHints);
    }

    private static string ClassifyTextLine(string text, NormalizedBBox bbox, double avgFontSize, double medianFont)
    {
        if ((bbox.Y1 <= 0.08 || bbox.Y0 >= 0.92) && text.Length <= 80)
        {
            return "header_footer";
        }

        if (bbox.Y0 >= 0.55 && SignatureCueRegex.IsMatch(text) && text.Length <= 100)
        {
            return "signature";
        }

        if (avgFontSize >= medianFont * 1.22 && text.Length <= 120)
        {
            return "title";
        }

        return "body";
    }

    private static (string RegionType, double Confidence, string Label) ClassifyImageRegion(
        NormalizedBBox bbox,
        double areaRatio,
        int index)
    {
        var w = Math.Max(0.001, bbox.X1 - bbox.X0);
        var h = Math.Max(0.001, bbox.Y1 - bbox.Y0);
        var aspect = w / h;

        // Square-ish small/medium image in lower half is commonly a company seal/stamp
        if (bbox.Y0 >= 0.45 && areaRatio is >= 0.005 and <= 0.14 && aspect is >= 0.65 and <= 1.55)
        {
            return ("stamp", 0.78, $"Potential Stamp / Seal #{index} ({Math.Round(areaRatio * 100, 1)}% area)");
        }

        // Wide short image in lower half is commonly a handwritten signature block
        if (bbox.Y0 >= 0.55 && areaRatio is >= 0.003 and <= 0.10 && aspect > 1.55 && aspect <= 6.5)
        {
            return ("signature", 0.74, $"Potential Signature Image #{index} ({Math.Round(areaRatio * 100, 1)}% area)");
        }

        return ("image", 0.95, $"Embedded Image #{index} ({Math.Round(areaRatio * 100, 1)}% page coverage)");
    }

    private static double ComputeScanConfidence(int extractableChars, int imageCount, double imageCoverage)
    {
        if (imageCount == 0) return extractableChars == 0 ? 0.1 : 0.0;
        var coverageScore = Math.Clamp(imageCoverage / 0.75, 0.0, 1.0);
        var lowTextScore = extractableChars <= 10 ? 1.0 : Math.Clamp(1.0 - (extractableChars / 150.0), 0.0, 1.0);
        return Math.Round(Math.Clamp(coverageScore * 0.6 + lowTextScore * 0.4, 0.0, 1.0), 3);
    }

    private static bool IsWordInsideRect(PdfRectangle word, PdfRectangle container)
    {
        var cx = (word.Left + word.Right) / 2.0;
        var cy = (word.Top + word.Bottom) / 2.0;
        return cx >= container.Left && cx <= container.Right &&
               cy >= container.Bottom && cy <= container.Top;
    }
}

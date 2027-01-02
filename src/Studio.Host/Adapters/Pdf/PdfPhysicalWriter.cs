using System.Collections.Concurrent;
using System.Globalization;
using PdfSharp.Drawing;
using PdfSharp.Fonts;
using PdfSharp.Pdf;
using PdfSharp.Pdf.AcroForms;
using PdfSharp.Pdf.Advanced;
using PdfSharp.Pdf.IO;

namespace Studio.Host.Adapters.Pdf;

/// <summary>
/// 跨平台 PDFsharp 6.1.1 字体解析器：优先选择独立 TrueType (.ttf) 中英文字体，
/// 确保水印、批注和表单文本在 Windows / Linux 上稳定渲染且不抛 MissingFont 异常。
/// </summary>
public sealed class StudioPdfFontResolver : IFontResolver
{
    private const string CjkFamily = "StudioCJK";
    private const string LatinFamily = "StudioSans";
    private const string FaceCjk = "studio-cjk";
    private const string FaceLatin = "studio-latin";
    private const string FaceLatinBold = "studio-latin-bold";

    private static readonly object InitLock = new();
    private static readonly ConcurrentDictionary<string, byte[]> FontCache = new(StringComparer.Ordinal);

    private static readonly string[] CjkCandidates =
    [
        // Windows standalone TTF (preferred over TTC so PDFsharp 6.1.1 parses cleanly and generates ToUnicode CMap)
        @"C:\Windows\Fonts\simhei.ttf",
        @"C:\Windows\Fonts\Deng.ttf",
        @"C:\Windows\Fonts\simkai.ttf",
        @"C:\Windows\Fonts\simfang.ttf",
        @"C:\Windows\Fonts\msyh.ttf",
        // Linux standalone TrueType CJK fonts (skip .ttc collections for PDFsharp 6.1.1 stability)
        "/usr/share/fonts/opentype/ipafont-gothic/ipag.ttf",
        "/usr/share/fonts/opentype/ipafont-gothic/ipagp.ttf",
        "/usr/share/fonts/truetype/fonts-japanese-gothic.ttf",
        "/usr/share/fonts/truetype/droid/DroidSansFallbackFull.ttf",
        "/usr/share/fonts/truetype/arphic/uming.ttf",
        "/usr/share/fonts/truetype/arphic/ukai.ttf",
        "/usr/share/fonts/truetype/noto/NotoSansCJK-Regular.ttf",
        "/usr/share/fonts/truetype/wqy/wqy-microhei.ttf",
        // Fallback to standalone Latin TTF
        @"C:\Windows\Fonts\arial.ttf",
        @"C:\Windows\Fonts\segoeui.ttf",
        "/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf",
        "/usr/share/fonts/truetype/liberation/LiberationSans-Regular.ttf",
        "/usr/share/fonts/truetype/freefont/FreeSans.ttf"
    ];

    private static readonly string[] LatinCandidates =
    [
        @"C:\Windows\Fonts\arial.ttf",
        @"C:\Windows\Fonts\segoeui.ttf",
        @"C:\Windows\Fonts\calibri.ttf",
        "/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf",
        "/usr/share/fonts/truetype/liberation/LiberationSans-Regular.ttf",
        "/usr/share/fonts/truetype/freefont/FreeSans.ttf",
        @"C:\Windows\Fonts\simhei.ttf"
    ];

    private static readonly string[] LatinBoldCandidates =
    [
        @"C:\Windows\Fonts\arialbd.ttf",
        @"C:\Windows\Fonts\segoeuib.ttf",
        @"C:\Windows\Fonts\calibrib.ttf",
        "/usr/share/fonts/truetype/dejavu/DejaVuSans-Bold.ttf",
        "/usr/share/fonts/truetype/liberation/LiberationSans-Bold.ttf",
        "/usr/share/fonts/truetype/freefont/FreeSansBold.ttf",
        @"C:\Windows\Fonts\arial.ttf",
        @"C:\Windows\Fonts\simhei.ttf"
    ];

    public static void EnsureRegistered()
    {
        if (GlobalFontSettings.FontResolver is not null)
        {
            return;
        }

        lock (InitLock)
        {
            if (GlobalFontSettings.FontResolver is null)
            {
                GlobalFontSettings.FontResolver = new StudioPdfFontResolver();
            }
        }
    }

    public FontResolverInfo? ResolveTypeface(string familyName, bool bold, bool italic)
    {
        if (string.Equals(familyName, CjkFamily, StringComparison.OrdinalIgnoreCase) ||
            familyName.Contains("CJK", StringComparison.OrdinalIgnoreCase) ||
            familyName.Contains("YaHei", StringComparison.OrdinalIgnoreCase) ||
            familyName.Contains("SimHei", StringComparison.OrdinalIgnoreCase) ||
            familyName.Contains("Microsoft", StringComparison.OrdinalIgnoreCase))
        {
            return new FontResolverInfo(FaceCjk, mustSimulateBold: bold, mustSimulateItalic: italic);
        }

        if (bold)
        {
            return new FontResolverInfo(FaceLatinBold, mustSimulateBold: false, mustSimulateItalic: italic);
        }

        return new FontResolverInfo(FaceLatin, mustSimulateBold: false, mustSimulateItalic: italic);
    }

    public byte[]? GetFont(string faceName)
    {
        return FontCache.GetOrAdd(faceName, static key =>
        {
            var candidates = key switch
            {
                FaceCjk => CjkCandidates,
                FaceLatinBold => LatinBoldCandidates,
                _ => LatinCandidates
            };

            foreach (var path in candidates)
            {
                if (!File.Exists(path)) continue;
                try
                {
                    var bytes = File.ReadAllBytes(path);
                    if (IsSupportedTrueTypeFont(bytes)) return bytes;
                }
                catch
                {
                    // Try next candidate
                }
            }

            throw new InvalidOperationException($"No usable system font found for PDFsharp face '{key}'.");
        });
    }

    private static bool IsSupportedTrueTypeFont(byte[] bytes)
    {
        if (bytes.Length < 4) return false;
        // Standard TrueType sfnt header (0x00010000) or Apple 'true' — skip TTC ('ttcf') and CFF ('OTTO')
        return (bytes[0] == 0x00 && bytes[1] == 0x01 && bytes[2] == 0x00 && bytes[3] == 0x00)
            || (bytes[0] == (byte)'t' && bytes[1] == (byte)'r' && bytes[2] == (byte)'u' && bytes[3] == (byte)'e');
    }

    public static XFont CreateFont(string text, double sizePt, bool bold = false)
    {
        EnsureRegistered();
        var useCjk = ContainsCjk(text);
        var family = useCjk ? CjkFamily : LatinFamily;
        var style = bold ? XFontStyleEx.Bold : XFontStyleEx.Regular;
        var options = useCjk
            ? new XPdfFontOptions(PdfFontEncoding.Unicode)
            : XPdfFontOptions.UnicodeDefault;
        return new XFont(family, sizePt, style, options);
    }

    private static bool ContainsCjk(string text)
    {
        foreach (var ch in text)
        {
            if (ch >= 0x2E80) return true;
        }
        return false;
    }
}

public sealed record PdfBakedWriteSummary(
    int PageCount,
    int AppliedHighlights,
    int AppliedFormFields);

/// <summary>
/// 基于 PDFsharp 6.1.1 的物理 PDF 写回器：烘焙高亮/批注/页序、合并/拆分/旋转/水印/物理遮盖脱敏、AcroForm 检查与填表。
/// 所有写入均经临时文件 + 原子移动落盘，支持 sourcePath == outputPath。
/// </summary>
public sealed class PdfPhysicalWriter
{
    public PdfPhysicalWriter()
    {
        StudioPdfFontResolver.EnsureRegistered();
    }

    public PdfBakedWriteSummary ExportBakedPdf(string sourcePdfPath, string outputPdfPath, PdfOverlayState overlay)
    {
        EnsureFileExists(sourcePdfPath);
        StudioPdfFontResolver.EnsureRegistered();

        var fullSource = Path.GetFullPath(sourcePdfPath);
        var fullOutput = Path.GetFullPath(outputPdfPath);

        string workingSource = fullSource;
        string? tempAcroPath = null;
        var appliedFormFields = 0;

        try
        {
            // 若存在表单覆写值且源 PDF 含真实 AcroForm，先写入临时副本以保留表单字典与外观标志
            if (overlay.FormFields.Count > 0)
            {
                var forms = InspectAcroForms(fullSource);
                if (forms.Count > 0)
                {
                    tempAcroPath = Path.Combine(Path.GetTempPath(), $"studio-pdf-acro-{Guid.NewGuid():N}.pdf");
                    appliedFormFields = FillAcroForms(fullSource, tempAcroPath, overlay.FormFields);
                    workingSource = tempAcroPath;
                }
            }

            using var probeDoc = PdfReader.Open(workingSource, PdfDocumentOpenMode.Import);
            var srcCount = probeDoc.PageCount;
            if (srcCount == 0)
            {
                throw new InvalidDataException("Source PDF has no pages.");
            }

            var effectiveOrder = overlay.PageOrder is { Count: > 0 }
                ? overlay.PageOrder.Where(p => p >= 1 && p <= srcCount).ToList()
                : Enumerable.Range(1, srcCount).ToList();
            if (effectiveOrder.Count == 0)
            {
                effectiveOrder = Enumerable.Range(1, srcCount).ToList();
            }

            var isIdentityOrder = effectiveOrder.Count == srcCount &&
                                  effectiveOrder.Select((p, idx) => p == idx + 1).All(x => x);

            var highlightsByPage = overlay.Highlights
                .GroupBy(h => h.PageNumber)
                .ToDictionary(g => g.Key, g => g.ToList());

            var appliedHighlights = 0;

            if (isIdentityOrder)
            {
                // 页序未变时采用 Modify 模式直接保留原文档 AcroForm、书签与链接结构
                using var doc = PdfReader.Open(workingSource, PdfDocumentOpenMode.Modify);
                var identityPageCount = doc.PageCount;
                for (var i = 0; i < identityPageCount; i++)
                {
                    var origPageNum = i + 1;
                    if (highlightsByPage.TryGetValue(origPageNum, out var pageHighlights))
                    {
                        appliedHighlights += DrawHighlightsOnPage(doc.Pages[i], pageHighlights);
                    }
                }
                SaveAtomically(doc, fullOutput);
                return new PdfBakedWriteSummary(identityPageCount, appliedHighlights, appliedFormFields);
            }

            using var outDoc = new PdfDocument();
            for (var i = 0; i < effectiveOrder.Count; i++)
            {
                var origPageNum = effectiveOrder[i];
                var addedPage = outDoc.AddPage(probeDoc.Pages[origPageNum - 1]);
                if (highlightsByPage.TryGetValue(origPageNum, out var pageHighlights))
                {
                    appliedHighlights += DrawHighlightsOnPage(addedPage, pageHighlights);
                }
            }
            var outPageCount = outDoc.PageCount;
            SaveAtomically(outDoc, fullOutput);
            return new PdfBakedWriteSummary(outPageCount, appliedHighlights, appliedFormFields);
        }
        finally
        {
            if (tempAcroPath is not null)
            {
                try { if (File.Exists(tempAcroPath)) File.Delete(tempAcroPath); } catch { /* ignore cleanup */ }
            }
        }
    }

    public int MergePdfs(IReadOnlyList<string> sourcePdfPaths, string outputPdfPath)
    {
        if (sourcePdfPaths is null || sourcePdfPaths.Count == 0)
        {
            throw new ArgumentException("At least one source PDF path is required for merge.", nameof(sourcePdfPaths));
        }

        using var outDoc = new PdfDocument();
        foreach (var path in sourcePdfPaths)
        {
            EnsureFileExists(path);
            using var src = PdfReader.Open(path, PdfDocumentOpenMode.Import);
            for (var i = 0; i < src.PageCount; i++)
            {
                outDoc.AddPage(src.Pages[i]);
            }
        }

        var mergedPageCount = outDoc.PageCount;
        if (mergedPageCount == 0)
        {
            throw new InvalidDataException("Merged PDF would contain zero pages.");
        }

        SaveAtomically(outDoc, Path.GetFullPath(outputPdfPath));
        return mergedPageCount;
    }

    public IReadOnlyList<string> SplitPdf(string sourcePdfPath, string outputDir, string baseName, string? pageRanges)
    {
        EnsureFileExists(sourcePdfPath);
        Directory.CreateDirectory(outputDir);

        using var src = PdfReader.Open(sourcePdfPath, PdfDocumentOpenMode.Import);
        if (src.PageCount == 0)
        {
            throw new InvalidDataException("Source PDF has no pages.");
        }

        var segments = ParseSplitRanges(pageRanges, src.PageCount);
        var outputs = new List<string>(segments.Count);

        for (var idx = 0; idx < segments.Count; idx++)
        {
            var pages = segments[idx];
            using var part = new PdfDocument();
            foreach (var p in pages)
            {
                part.AddPage(src.Pages[p - 1]);
            }

            var suffix = segments.Count == src.PageCount && pages.Count == 1
                ? $"_p{pages[0]:D3}"
                : $"_part{idx + 1:D2}";
            var outPath = Path.Combine(outputDir, $"{baseName}{suffix}.pdf");
            SaveAtomically(part, outPath);
            outputs.Add(outPath);
        }

        return outputs;
    }

    public int RotatePages(string sourcePdfPath, string outputPdfPath, IReadOnlyList<int>? pages, int rotateDegrees)
    {
        EnsureFileExists(sourcePdfPath);

        var normalizedDelta = ((rotateDegrees % 360) + 360) % 360;
        normalizedDelta = ((int)Math.Round(normalizedDelta / 90.0) * 90) % 360;

        using var doc = PdfReader.Open(sourcePdfPath, PdfDocumentOpenMode.Modify);
        var targets = pages is { Count: > 0 }
            ? pages.Distinct().ToList()
            : Enumerable.Range(1, doc.PageCount).ToList();

        foreach (var p in targets)
        {
            if (p < 1 || p > doc.PageCount)
            {
                throw new ArgumentOutOfRangeException(nameof(pages), $"Page {p} is out of range (1..{doc.PageCount}).");
            }
            var page = doc.Pages[p - 1];
            page.Rotate = (page.Rotate + normalizedDelta) % 360;
        }

        var rotatedPageCount = doc.PageCount;
        SaveAtomically(doc, Path.GetFullPath(outputPdfPath));
        return rotatedPageCount;
    }

    public int AddWatermark(string sourcePdfPath, string outputPdfPath, string text, double opacity = 0.2)
    {
        EnsureFileExists(sourcePdfPath);
        if (string.IsNullOrWhiteSpace(text))
        {
            throw new ArgumentException("Watermark text cannot be empty.", nameof(text));
        }

        StudioPdfFontResolver.EnsureRegistered();
        var clampedOpacity = Math.Clamp(opacity, 0.03, 0.9);
        var alpha = (byte)Math.Clamp(Math.Round(clampedOpacity * 255), 8, 230);

        using var doc = PdfReader.Open(sourcePdfPath, PdfDocumentOpenMode.Modify);
        for (var i = 0; i < doc.PageCount; i++)
        {
            var page = doc.Pages[i];
            var w = page.Width.Point;
            var h = page.Height.Point;
            var fontSize = Math.Clamp(Math.Min(w, h) * 0.075, 16, 56);
            if (text.Length > 18)
            {
                fontSize = Math.Max(14, fontSize * (18.0 / text.Length));
            }

            var font = StudioPdfFontResolver.CreateFont(text, fontSize, bold: true);
            var brush = new XSolidBrush(XColor.FromArgb(alpha, 90, 96, 110));

            using var gfx = XGraphics.FromPdfPage(page, XGraphicsPdfPageOptions.Append);
            gfx.Save();
            gfx.TranslateTransform(w / 2.0, h / 2.0);
            gfx.RotateTransform(-35);
            gfx.DrawString(text, font, brush, new XPoint(0, 0), XStringFormats.Center);
            gfx.Restore();
        }

        var watermarkedPageCount = doc.PageCount;
        SaveAtomically(doc, Path.GetFullPath(outputPdfPath));
        return watermarkedPageCount;
    }

    /// <summary>
    /// 在指定归一化矩形区域绘制不透明黑色物理遮盖框（若提供 label 则在框内居中印制白色标签）。
    /// 注意：该操作为覆盖层物理遮盖；若需彻底清除底层字符流仍需光栅化或重写内容流。
    /// </summary>
    public int RedactRegions(string sourcePdfPath, string outputPdfPath, IReadOnlyList<PdfRedactRegion> regions)
    {
        EnsureFileExists(sourcePdfPath);
        if (regions is null || regions.Count == 0)
        {
            throw new ArgumentException("At least one redact region is required.", nameof(regions));
        }

        StudioPdfFontResolver.EnsureRegistered();
        using var doc = PdfReader.Open(sourcePdfPath, PdfDocumentOpenMode.Modify);

        var blackBrush = new XSolidBrush(XColor.FromArgb(255, 0, 0, 0));
        var whiteBrush = new XSolidBrush(XColor.FromArgb(255, 255, 255, 255));

        foreach (var group in regions.GroupBy(r => r.PageNumber))
        {
            if (group.Key < 1 || group.Key > doc.PageCount)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(regions),
                    $"Redact page number {group.Key} is out of range (1..{doc.PageCount}).");
            }

            var page = doc.Pages[group.Key - 1];
            var w = page.Width.Point;
            var h = page.Height.Point;

            using var gfx = XGraphics.FromPdfPage(page, XGraphicsPdfPageOptions.Append);
            foreach (var region in group)
            {
                var rect = ToXRect(region.BBox, w, h);
                gfx.DrawRectangle(blackBrush, rect);

                if (!string.IsNullOrWhiteSpace(region.Label) && rect.Width > 24 && rect.Height > 10)
                {
                    var labelSize = Math.Clamp(rect.Height * 0.45, 7, 12);
                    var font = StudioPdfFontResolver.CreateFont(region.Label, labelSize, bold: true);
                    gfx.DrawString(region.Label.Trim(), font, whiteBrush, rect, XStringFormats.Center);
                }
            }
        }

        var redactedPageCount = doc.PageCount;
        SaveAtomically(doc, Path.GetFullPath(outputPdfPath));
        return redactedPageCount;
    }

    public IReadOnlyList<PdfFormFieldInfo> InspectAcroForms(string pdfPath)
    {
        EnsureFileExists(pdfPath);

        using var doc = PdfReader.Open(pdfPath, PdfDocumentOpenMode.Import);
        if (!doc.Internals.Catalog.Elements.ContainsKey("/AcroForm"))
        {
            return [];
        }
        var form = doc.AcroForm;
        if (form is null || form.Fields.Count == 0)
        {
            return [];
        }

        var pageObjToNum = new Dictionary<PdfObjectID, int>();
        var annotObjToPage = new Dictionary<PdfObjectID, int>();
        for (var i = 0; i < doc.PageCount; i++)
        {
            var page = doc.Pages[i];
            var pageNum = i + 1;
            if (page.Reference is not null)
            {
                pageObjToNum[page.Reference.ObjectID] = pageNum;
            }

            var annots = page.Elements.GetArray("/Annots");
            if (annots is null) continue;
            foreach (var item in annots.Elements)
            {
                if (item is PdfReference annotRef)
                {
                    annotObjToPage[annotRef.ObjectID] = pageNum;
                }
            }
        }

        var result = new List<PdfFormFieldInfo>();
        foreach (var rawName in form.Fields.Names)
        {
            var field = form.Fields[rawName];
            if (field is null) continue;

            var pageNum = ResolveFieldPageNumber(field, pageObjToNum, annotObjToPage);
            var pageBox = doc.Pages[Math.Clamp(pageNum - 1, 0, doc.PageCount - 1)];
            var bbox = ExtractFieldNormalizedBBox(field, pageBox.Width.Point, pageBox.Height.Point);
            var (fieldType, value, options) = ExtractFieldDetails(field);
            var fieldFlags = field.Elements.GetInteger("/Ff");
            var isRequired = (fieldFlags & 0x02) != 0;

            result.Add(new PdfFormFieldInfo(
                Name: field.Name,
                FieldType: fieldType,
                Value: value,
                Options: options,
                PageNumber: pageNum,
                BBox: bbox,
                ReadOnly: field.ReadOnly,
                Required: isRequired));
        }

        return result;
    }

    public int FillAcroForms(
        string sourcePdfPath,
        string outputPdfPath,
        IReadOnlyDictionary<string, string> fieldValues,
        bool flatten = false)
    {
        EnsureFileExists(sourcePdfPath);
        StudioPdfFontResolver.EnsureRegistered();
        var fullSource = Path.GetFullPath(sourcePdfPath);
        var fullOutput = Path.GetFullPath(outputPdfPath);

        if ((fieldValues is null || fieldValues.Count == 0) && !flatten)
        {
            if (!string.Equals(fullSource, fullOutput, StringComparison.OrdinalIgnoreCase))
            {
                CopyAtomically(fullSource, fullOutput);
            }
            return 0;
        }

        using var doc = PdfReader.Open(fullSource, PdfDocumentOpenMode.Modify);
        if (!doc.Internals.Catalog.Elements.ContainsKey("/AcroForm"))
        {
            if (!string.Equals(fullSource, fullOutput, StringComparison.OrdinalIgnoreCase))
            {
                CopyAtomically(fullSource, fullOutput);
            }
            return 0;
        }
        var form = doc.AcroForm;
        if (form is null || form.Fields.Count == 0)
        {
            if (!string.Equals(fullSource, fullOutput, StringComparison.OrdinalIgnoreCase))
            {
                CopyAtomically(fullSource, fullOutput);
            }
            return 0;
        }

        var updated = 0;
        if (fieldValues is not null)
        {
            foreach (var kv in fieldValues)
            {
                var field = form.Fields[kv.Key];
                if (field is null || field.ReadOnly) continue;

                switch (field)
                {
                    case PdfTextField textField:
                        textField.Value = new PdfString(kv.Value, PdfStringEncoding.Unicode);
                        updated++;
                        break;
                    case PdfCheckBoxField checkBox:
                    {
                        var isChecked = IsTruthyCheckboxValue(kv.Value);
                        var stateName = isChecked ? "/Yes" : "/Off";
                        checkBox.Elements.SetName("/V", stateName);
                        checkBox.Elements.SetName("/AS", stateName);
                        updated++;
                        break;
                    }
                    case PdfComboBoxField comboBox:
                        comboBox.Value = new PdfString(kv.Value, PdfStringEncoding.Unicode);
                        updated++;
                        break;
                    case PdfListBoxField listBox:
                        listBox.Value = new PdfString(kv.Value, PdfStringEncoding.Unicode);
                        updated++;
                        break;
                    case PdfRadioButtonField radio:
                        var nameVal = kv.Value.Trim();
                        radio.Value = new PdfName(nameVal.StartsWith('/') ? nameVal : "/" + nameVal);
                        updated++;
                        break;
                    default:
                        field.Value = new PdfString(kv.Value, PdfStringEncoding.Unicode);
                        updated++;
                        break;
                }
            }
        }

        if (flatten)
        {
            FlattenAcroFormFields(doc, form, fieldValues);
            SaveAtomically(doc, fullOutput);
            return updated;
        }

        if (updated > 0)
        {
            form.Elements.SetBoolean("/NeedAppearances", true);
            SaveAtomically(doc, fullOutput);
        }
        else if (!string.Equals(fullSource, fullOutput, StringComparison.OrdinalIgnoreCase))
        {
            CopyAtomically(fullSource, fullOutput);
        }

        return updated;
    }

    private static void FlattenAcroFormFields(
        PdfDocument doc,
        PdfAcroForm form,
        IReadOnlyDictionary<string, string>? overrides)
    {
        var pageObjToNum = new Dictionary<PdfObjectID, int>();
        var annotObjToPage = new Dictionary<PdfObjectID, int>();
        for (var i = 0; i < doc.PageCount; i++)
        {
            var page = doc.Pages[i];
            var pageNum = i + 1;
            if (page.Reference is not null)
            {
                pageObjToNum[page.Reference.ObjectID] = pageNum;
            }

            var annots = page.Elements.GetArray("/Annots");
            if (annots is null) continue;
            foreach (var item in annots.Elements)
            {
                if (item is PdfReference annotRef)
                {
                    annotObjToPage[annotRef.ObjectID] = pageNum;
                }
            }
        }

        var drawByPage = new Dictionary<int, List<(NormalizedBBox BBox, string FieldType, string DisplayText)>>();
        foreach (var rawName in form.Fields.Names)
        {
            var field = form.Fields[rawName];
            if (field is null) continue;

            var pageNum = ResolveFieldPageNumber(field, pageObjToNum, annotObjToPage);
            var page = doc.Pages[Math.Clamp(pageNum - 1, 0, doc.PageCount - 1)];
            var bbox = ExtractFieldNormalizedBBox(field, page.Width.Point, page.Height.Point);
            if (bbox is null) continue;

            var (fieldType, currentVal, _) = ExtractFieldDetails(field);
            var effectiveVal = overrides is not null && overrides.TryGetValue(field.Name, out var ov)
                ? ov
                : (currentVal ?? string.Empty);

            if (!drawByPage.TryGetValue(pageNum, out var list))
            {
                list = [];
                drawByPage[pageNum] = list;
            }
            list.Add((bbox, fieldType, effectiveVal));
        }

        var textBrush = new XSolidBrush(XColor.FromArgb(255, 15, 23, 42));
        var boxPen = new XPen(XColor.FromArgb(200, 71, 85, 105), 0.9);
        var checkPen = new XPen(XColor.FromArgb(255, 15, 23, 42), 1.5);

        foreach (var kv in drawByPage)
        {
            var page = doc.Pages[Math.Clamp(kv.Key - 1, 0, doc.PageCount - 1)];
            var w = page.Width.Point;
            var h = page.Height.Point;

            using var gfx = XGraphics.FromPdfPage(page, XGraphicsPdfPageOptions.Append);
            foreach (var (bbox, fieldType, displayText) in kv.Value)
            {
                var rect = ToXRect(bbox, w, h);
                if (fieldType == "checkbox")
                {
                    gfx.DrawRectangle(boxPen, rect);
                    if (IsTruthyCheckboxValue(displayText))
                    {
                        var padX = Math.Max(1.5, rect.Width * 0.22);
                        var padY = Math.Max(1.5, rect.Height * 0.22);
                        gfx.DrawLine(checkPen, rect.Left + padX, rect.Top + rect.Height * 0.52, rect.Left + rect.Width * 0.44, rect.Bottom - padY);
                        gfx.DrawLine(checkPen, rect.Left + rect.Width * 0.44, rect.Bottom - padY, rect.Right - padX, rect.Top + padY);
                    }
                }
                else if (!string.IsNullOrWhiteSpace(displayText))
                {
                    var fontSize = Math.Clamp(rect.Height * 0.58, 7.5, 13.0);
                    var font = StudioPdfFontResolver.CreateFont(displayText, fontSize, bold: false);
                    var padded = new XRect(rect.Left + 2, rect.Top, Math.Max(4, rect.Width - 4), rect.Height);
                    gfx.DrawString(displayText, font, textBrush, padded, XStringFormats.CenterLeft);
                }
            }
        }

        // Remove Widget annotations from every page and remove /AcroForm dictionary from catalog
        for (var i = 0; i < doc.PageCount; i++)
        {
            var page = doc.Pages[i];
            var annots = page.Elements.GetArray("/Annots");
            if (annots is null) continue;

            for (var idx = annots.Elements.Count - 1; idx >= 0; idx--)
            {
                var elem = annots.Elements[idx];
                var dict = elem is PdfReference r ? r.Value as PdfDictionary : elem as PdfDictionary;
                if (dict is not null && string.Equals(dict.Elements.GetName("/Subtype"), "/Widget", StringComparison.Ordinal))
                {
                    annots.Elements.RemoveAt(idx);
                }
            }
        }

        doc.Internals.Catalog.Elements.Remove("/AcroForm");
    }

    private static int DrawHighlightsOnPage(PdfPage page, IReadOnlyList<PdfOverlayHighlight> highlights)
    {
        if (highlights.Count == 0) return 0;

        var w = page.Width.Point;
        var h = page.Height.Point;
        var applied = 0;

        using var gfx = XGraphics.FromPdfPage(page, XGraphicsPdfPageOptions.Append);
        foreach (var hl in highlights)
        {
            var rect = ToXRect(hl.BBox, w, h);
            var (r, g, b) = ParseHexColor(hl.Color);
            var kind = (hl.Kind ?? "highlight").Trim().ToLowerInvariant();

            if (kind == "underline")
            {
                var pen = new XPen(XColor.FromArgb(230, r, g, b), 2.0);
                var y = rect.Bottom;
                gfx.DrawLine(pen, rect.Left, y, rect.Right, y);
            }
            else if (kind == "note")
            {
                var fill = new XSolidBrush(XColor.FromArgb(110, r, g, b));
                var border = new XPen(XColor.FromArgb(220, r, g, b), 1.0);
                gfx.DrawRectangle(border, fill, rect);
                if (!string.IsNullOrWhiteSpace(hl.Note))
                {
                    var label = hl.Note.Trim();
                    if (label.Length > 60) label = label[..60] + "...";
                    var font = StudioPdfFontResolver.CreateFont(label, 8.5, bold: false);
                    var badgeW = Math.Clamp(Math.Max(rect.Width, label.Length * 6.5), 48, Math.Max(48, w - rect.Left - 8));
                    var badgeRect = new XRect(rect.Left, Math.Max(4, rect.Top - 16), badgeW, 14);
                    gfx.DrawRectangle(new XSolidBrush(XColor.FromArgb(235, 30, 41, 59)), badgeRect);
                    gfx.DrawString(label, font, XBrushes.White, new XRect(badgeRect.Left + 3, badgeRect.Top, badgeRect.Width - 6, badgeRect.Height), XStringFormats.CenterLeft);
                }
            }
            else
            {
                var brush = new XSolidBrush(XColor.FromArgb(88, r, g, b));
                gfx.DrawRectangle(brush, rect);
            }

            applied++;
        }

        return applied;
    }

    private static (string FieldType, string? Value, IReadOnlyList<string> Options) ExtractFieldDetails(PdfAcroField field)
    {
        switch (field)
        {
            case PdfCheckBoxField cb:
                return ("checkbox", cb.Checked ? "true" : "false", []);
            case PdfComboBoxField combo:
                return ("combobox", NormalizePdfValue(combo.Value), ExtractOptArray(combo.Elements));
            case PdfListBoxField listBox:
                return ("listbox", NormalizePdfValue(listBox.Value), ExtractOptArray(listBox.Elements));
            case PdfRadioButtonField radio:
                return ("radio", NormalizePdfValue(radio.Value), ExtractOptArray(radio.Elements));
            case PdfTextField tf:
                return ("text", tf.Text ?? NormalizePdfValue(tf.Value), []);
            case PdfPushButtonField:
                return ("button", null, []);
            case PdfSignatureField:
                return ("signature", NormalizePdfValue(field.Value), []);
            default:
                var ft = field.Elements.GetName("/FT");
                var mapped = ft switch
                {
                    "/Tx" => "text",
                    "/Btn" => "button",
                    "/Ch" => "choice",
                    "/Sig" => "signature",
                    _ => "unknown"
                };
                return (mapped, NormalizePdfValue(field.Value), ExtractOptArray(field.Elements));
        }
    }

    private static IReadOnlyList<string> ExtractOptArray(PdfDictionary.DictionaryElements elements)
    {
        var optArray = elements.GetArray("/Opt");
        if (optArray is null || optArray.Elements.Count == 0) return [];

        var options = new List<string>(optArray.Elements.Count);
        foreach (var item in optArray.Elements)
        {
            if (item is PdfString s)
            {
                options.Add(s.Value);
            }
            else if (item is PdfArray pair && pair.Elements.Count > 0)
            {
                var display = pair.Elements.Count > 1 ? pair.Elements[1] : pair.Elements[0];
                if (display is PdfString ds) options.Add(ds.Value);
            }
        }
        return options;
    }

    private static string? NormalizePdfValue(PdfItem? item) => item switch
    {
        null => null,
        PdfString s => s.Value,
        PdfName n => n.Value.TrimStart('/'),
        PdfInteger i => i.Value.ToString(CultureInfo.InvariantCulture),
        PdfReal r => r.Value.ToString(CultureInfo.InvariantCulture),
        _ => item.ToString()
    };

    private static int ResolveFieldPageNumber(
        PdfAcroField field,
        Dictionary<PdfObjectID, int> pageObjToNum,
        Dictionary<PdfObjectID, int> annotObjToPage)
    {
        if (field.Elements.GetReference("/P") is { } pRef &&
            pageObjToNum.TryGetValue(pRef.ObjectID, out var byP))
        {
            return byP;
        }

        if (field.Reference is not null &&
            annotObjToPage.TryGetValue(field.Reference.ObjectID, out var byAnnot))
        {
            return byAnnot;
        }

        var kids = field.Elements.GetArray("/Kids");
        if (kids is not null)
        {
            foreach (var kid in kids.Elements)
            {
                if (kid is PdfReference kidRef)
                {
                    if (annotObjToPage.TryGetValue(kidRef.ObjectID, out var byKid)) return byKid;
                    if (kidRef.Value is PdfDictionary kidDict &&
                        kidDict.Elements.GetReference("/P") is { } kidP &&
                        pageObjToNum.TryGetValue(kidP.ObjectID, out var byKidP))
                    {
                        return byKidP;
                    }
                }
            }
        }

        return 1;
    }

    private static NormalizedBBox? ExtractFieldNormalizedBBox(PdfAcroField field, double pageW, double pageH)
    {
        if (pageW <= 0 || pageH <= 0) return null;

        PdfArray? rectArr = field.Elements.GetArray("/Rect");
        if (rectArr is null && field.Elements.GetArray("/Kids") is { } kids && kids.Elements.Count > 0)
        {
            if (kids.Elements[0] is PdfReference kidRef && kidRef.Value is PdfDictionary kidDict)
            {
                rectArr = kidDict.Elements.GetArray("/Rect");
            }
        }

        if (rectArr is null || rectArr.Elements.Count < 4) return null;

        var llx = rectArr.Elements.GetReal(0);
        var lly = rectArr.Elements.GetReal(1);
        var urx = rectArr.Elements.GetReal(2);
        var ury = rectArr.Elements.GetReal(3);

        var x0 = Math.Round(Math.Clamp(Math.Min(llx, urx) / pageW, 0.0, 1.0), 4);
        var x1 = Math.Round(Math.Clamp(Math.Max(llx, urx) / pageW, 0.0, 1.0), 4);
        var y0 = Math.Round(Math.Clamp(1.0 - (Math.Max(lly, ury) / pageH), 0.0, 1.0), 4);
        var y1 = Math.Round(Math.Clamp(1.0 - (Math.Min(lly, ury) / pageH), 0.0, 1.0), 4);
        return new NormalizedBBox(x0, y0, x1, y1);
    }

    private static List<List<int>> ParseSplitRanges(string? pageRanges, int totalPages)
    {
        if (string.IsNullOrWhiteSpace(pageRanges))
        {
            return Enumerable.Range(1, totalPages).Select(p => new List<int> { p }).ToList();
        }

        var segments = new List<List<int>>();
        var parts = pageRanges.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var part in parts)
        {
            var dash = part.IndexOf('-');
            if (dash < 0)
            {
                if (!int.TryParse(part, NumberStyles.Integer, CultureInfo.InvariantCulture, out var single) ||
                    single < 1 || single > totalPages)
                {
                    throw new ArgumentException($"Invalid split page '{part}' (valid range 1..{totalPages}).", nameof(pageRanges));
                }
                segments.Add([single]);
            }
            else
            {
                var startStr = part[..dash].Trim();
                var endStr = part[(dash + 1)..].Trim();
                if (!int.TryParse(startStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out var start) ||
                    !int.TryParse(endStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out var end) ||
                    start < 1 || end > totalPages || start > end)
                {
                    throw new ArgumentException($"Invalid split range '{part}' (valid range 1..{totalPages}).", nameof(pageRanges));
                }
                segments.Add(Enumerable.Range(start, end - start + 1).ToList());
            }
        }

        if (segments.Count == 0)
        {
            throw new ArgumentException("Split ranges cannot be empty.", nameof(pageRanges));
        }

        return segments;
    }

    private static XRect ToXRect(NormalizedBBox bbox, double pageW, double pageH)
    {
        var x0 = Math.Clamp(Math.Min(bbox.X0, bbox.X1), 0.0, 1.0) * pageW;
        var x1 = Math.Clamp(Math.Max(bbox.X0, bbox.X1), 0.0, 1.0) * pageW;
        var y0 = Math.Clamp(Math.Min(bbox.Y0, bbox.Y1), 0.0, 1.0) * pageH;
        var y1 = Math.Clamp(Math.Max(bbox.Y0, bbox.Y1), 0.0, 1.0) * pageH;
        return new XRect(x0, y0, Math.Max(1.0, x1 - x0), Math.Max(1.0, y1 - y0));
    }

    private static (byte R, byte G, byte B) ParseHexColor(string? hex)
    {
        var s = (hex ?? string.Empty).Trim().TrimStart('#');
        if (s.Length == 6 &&
            byte.TryParse(s[..2], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var r) &&
            byte.TryParse(s[2..4], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var g) &&
            byte.TryParse(s[4..6], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var b))
        {
            return (r, g, b);
        }
        return (250, 204, 21); // Default #FACC15
    }

    private static bool IsTruthyCheckboxValue(string? value)
    {
        var v = (value ?? string.Empty).Trim().ToLowerInvariant();
        return v is "true" or "1" or "yes" or "on" or "checked";
    }

    private static void SaveAtomically(PdfDocument doc, string outputPath)
    {
        var dir = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        var tempPath = $"{outputPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            doc.Save(tempPath);
            doc.Close();
            File.Move(tempPath, outputPath, overwrite: true);
        }
        catch
        {
            try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { /* ignore cleanup */ }
            throw;
        }
    }

    private static void CopyAtomically(string sourcePath, string outputPath)
    {
        var dir = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        var tempPath = $"{outputPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.Copy(sourcePath, tempPath, overwrite: true);
            File.Move(tempPath, outputPath, overwrite: true);
        }
        catch
        {
            try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { /* ignore cleanup */ }
            throw;
        }
    }

    private static void EnsureFileExists(string pdfPath)
    {
        if (!File.Exists(pdfPath))
        {
            throw new FileNotFoundException("PDF file not found.", pdfPath);
        }
    }
}

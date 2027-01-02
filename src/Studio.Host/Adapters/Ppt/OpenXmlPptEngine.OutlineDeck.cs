using System.Text.RegularExpressions;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using A = DocumentFormat.OpenXml.Drawing;
using P = DocumentFormat.OpenXml.Presentation;

namespace Studio.Host.Adapters.Ppt;

public sealed partial class OpenXmlPptEngine
{
    private sealed record ParsedOutlineSection(
        string Title,
        List<string> Bullets,
        List<(string Label, string Value, string Caption)> Metrics,
        List<List<string>>? TableRows,
        List<(string SubTitle, List<string> Items)> SubColumns,
        string? ExplicitNotes);

    private static readonly Regex MetricPairRegex = new(
        @"^(?<label>[^:：|]{2,28})\s*[:：|]\s*(?<value>[+\-¥$€£]?\d+(?:[.,]\d+)?(?:\s*[%万亿千百kKmMbBxX倍个天项条次]+)?)\s*(?:[(（](?<caption>[^)）]{1,40})[)）]|(?:\s*[-—]\s*(?<caption2>.{1,40})))?$",
        RegexOptions.Compiled);

    public PptGenerateDeckFromOutlineResult GenerateDeckFromOutline(
        string pptxPath,
        PptGenerateDeckFromOutlineRequest req)
    {
        if (string.IsNullOrWhiteSpace(req.SourceText))
        {
            throw new ArgumentException("Source outline or document text cannot be empty.", nameof(req));
        }

        if (!File.Exists(pptxPath))
        {
            CreateDefaultSampleDeck(pptxPath);
        }
        else
        {
            EnsureFileExists(pptxPath);
        }
        var maxSlides = Math.Clamp(req.MaxSlides <= 0 ? 12 : req.MaxSlides, 3, 25);
        var preset = ResolveThemePreset(req.ThemePresetId);
        var (parsedTitle, parsedSubtitle, sections) = ParseOutlineOrLongDoc(req.SourceText, req.DeckTitle, req.Subtitle);

        var deckTitle = !string.IsNullOrWhiteSpace(req.DeckTitle) ? req.DeckTitle.Trim() : parsedTitle;
        var subtitle = !string.IsNullOrWhiteSpace(req.Subtitle) ? req.Subtitle.Trim() : parsedSubtitle;

        using var doc = PresentationDocument.Open(pptxPath, isEditable: true);
        var presPart = GetRequiredPresentationPart(doc);
        var presentation = presPart.Presentation!;
        var (cx, cy) = GetSlideSizeEmu(presentation);

        // Apply chosen theme preset directly to ThemePart
        ApplyThemeToPresentationPart(presPart, preset.PresetId, preset.ColorScheme, preset.MajorFont, preset.MinorFont);

        var slideIdList = presentation.SlideIdList ?? presentation.AppendChild(new P.SlideIdList());
        var layoutPart = presPart.SlideMasterParts
            .SelectMany(m => m.SlideLayoutParts)
            .FirstOrDefault()
            ?? throw new InvalidOperationException("Presentation contains no SlideLayoutPart.");

        if (req.ReplaceExisting)
        {
            var oldIds = slideIdList.Elements<P.SlideId>().ToList();
            foreach (var oldId in oldIds)
            {
                var relId = oldId.RelationshipId?.Value;
                if (!string.IsNullOrEmpty(relId) && presPart.GetPartById(relId) is SlidePart oldSlidePart)
                {
                    presPart.DeletePart(oldSlidePart);
                }
                oldId.Remove();
            }
        }

        var nextSlideId = slideIdList.Elements<P.SlideId>()
            .Select(s => s.Id?.Value ?? 255U)
            .DefaultIfEmpty(255U)
            .Max() + 1U;
        if (nextSlideId < 256U) nextSlideId = 256U;

        var startSlideNumber = slideIdList.Elements<P.SlideId>().Count() + 1;
        var generatedSummaries = new List<PptGeneratedSlideSummary>();
        var currentSlideNum = startSlideNumber;

        // Calculate budget for content slides
        var willIncludeAgenda = req.IncludeAgenda && sections.Count >= 2 && maxSlides >= 4;
        var willIncludeSummary = req.IncludeSummary && sections.Count >= 1 && maxSlides >= 3;
        var reserved = 1 + (willIncludeAgenda ? 1 : 0) + (willIncludeSummary ? 1 : 0);
        var contentBudget = Math.Max(1, maxSlides - reserved);
        var activeSections = sections.Take(contentBudget).ToList();

        // 1. Cover Slide
        {
            var tree = CreateEmptyShapeTree();
            var bgHex = PptStyleResolver.StripHash(preset.ColorScheme["lt1"]);
            var accent1 = PptStyleResolver.StripHash(preset.ColorScheme["accent1"]);
            var accent2 = PptStyleResolver.StripHash(preset.ColorScheme["accent2"]);
            var dk1 = PptStyleResolver.StripHash(preset.ColorScheme["dk1"]);
            var dk2 = PptStyleResolver.StripHash(preset.ColorScheme["dk2"]);

            // Left accent stripe
            tree.AppendChild(CreateStyledBoxShape(
                2, "AccentStripe",
                (long)(cx * 0.05), (long)(cy * 0.22), (long)(cx * 0.012), (long)(cy * 0.44),
                string.Empty, 12, false, accent1, null, accent1, preset.MajorFont, rounded: false));

            // Title
            tree.AppendChild(CreateStyledBoxShape(
                3, "Title",
                (long)(cx * 0.09), (long)(cy * 0.23), (long)(cx * 0.84), (long)(cy * 0.22),
                deckTitle, 38, true, null, null, dk1, preset.MajorFont, rounded: false));

            // Subtitle
            tree.AppendChild(CreateStyledBoxShape(
                4, "Subtitle",
                (long)(cx * 0.09), (long)(cy * 0.47), (long)(cx * 0.82), (long)(cy * 0.14),
                subtitle, 20, false, null, null, dk2, preset.MinorFont, rounded: false));

            // Footer meta pill
            var metaText = $"{preset.Name}  ·  {activeSections.Count} Sections";
            tree.AppendChild(CreateStyledBoxShape(
                5, "AccentBadge",
                (long)(cx * 0.09), (long)(cy * 0.68), (long)(cx * 0.34), (long)(cy * 0.09),
                metaText, 13, true, accent2, null, PickReadableHexNoHash(accent2), preset.MinorFont, rounded: true, alignCenter: true));

            var sp = AddThemedSlide(presPart, slideIdList, layoutPart, tree, nextSlideId++, bgHex);
            var notes = req.GenerateNotes
                ? $"开场致辞：欢迎各位审阅《{deckTitle}》。本次汇报共包含 {activeSections.Count} 个核心章节：{string.Join("、", activeSections.Select(s => s.Title))}。"
                : null;
            if (!string.IsNullOrWhiteSpace(notes)) UpsertSpeakerNotes(sp, notes);
            generatedSummaries.Add(new PptGeneratedSlideSummary(currentSlideNum++, deckTitle, "cover", !string.IsNullOrWhiteSpace(notes)));
        }

        // 2. Agenda / TOC Slide
        if (willIncludeAgenda)
        {
            var tree = CreateEmptyShapeTree();
            var bgHex = PptStyleResolver.StripHash(preset.ColorScheme["lt1"]);
            var surfaceHex = PptStyleResolver.StripHash(preset.ColorScheme["lt2"]);
            var accent1 = PptStyleResolver.StripHash(preset.ColorScheme["accent1"]);
            var dk1 = PptStyleResolver.StripHash(preset.ColorScheme["dk1"]);

            var agendaTitle = ContainsCjk(deckTitle) ? "汇报目录" : "Agenda";
            tree.AppendChild(CreateStyledBoxShape(
                2, "Title",
                (long)(cx * 0.06), (long)(cy * 0.06), (long)(cx * 0.88), (long)(cy * 0.12),
                agendaTitle, 28, true, null, null, accent1, preset.MajorFont, rounded: false));

            uint id = 3;
            var items = activeSections.Take(6).ToList();
            var cols = items.Count <= 3 ? 1 : 2;
            var rows = (int)Math.Ceiling(items.Count / (double)cols);
            var cardW = cols == 1 ? 0.86 : 0.415;
            var gapX = 0.03;
            var gapY = 0.04;
            var availH = 0.68;
            var cardH = Math.Min(0.18, (availH - gapY * Math.Max(0, rows - 1)) / Math.Max(1, rows));

            for (var i = 0; i < items.Count; i++)
            {
                var c = cols == 1 ? 0 : i % cols;
                var r = cols == 1 ? i : i / cols;
                var x0 = 0.06 + c * (cardW + gapX);
                var y0 = 0.22 + r * (cardH + gapY);
                var label = $"0{i + 1}  {items[i].Title}";
                tree.AppendChild(CreateStyledBoxShape(
                    id++, $"SurfaceAgenda{i + 1}",
                    (long)(cx * x0), (long)(cy * y0), (long)(cx * cardW), (long)(cy * cardH),
                    label, 17, true, surfaceHex, accent1, dk1, preset.MinorFont, rounded: true));
            }

            var sp = AddThemedSlide(presPart, slideIdList, layoutPart, tree, nextSlideId++, bgHex);
            var notes = req.GenerateNotes
                ? $"目录概览：接下来我们将依次围绕以下 {items.Count} 个主题展开：{string.Join("；", items.Select((s, i) => $"{i + 1}. {s.Title}"))}。"
                : null;
            if (!string.IsNullOrWhiteSpace(notes)) UpsertSpeakerNotes(sp, notes);
            generatedSummaries.Add(new PptGeneratedSlideSummary(currentSlideNum++, agendaTitle, "agenda", !string.IsNullOrWhiteSpace(notes)));
        }

        // 3. Content Slides (multi-layout selection)
        foreach (var sec in activeSections)
        {
            var (tree, layoutKind) = BuildSectionSlideTree(sec, preset, cx, cy);
            var bgHex = PptStyleResolver.StripHash(preset.ColorScheme["lt1"]);
            var sp = AddThemedSlide(presPart, slideIdList, layoutPart, tree, nextSlideId++, bgHex);

            string? notes = null;
            if (req.GenerateNotes)
            {
                notes = !string.IsNullOrWhiteSpace(sec.ExplicitNotes)
                    ? sec.ExplicitNotes
                    : BuildAutoSpeakerNotes(sec, layoutKind);
                UpsertSpeakerNotes(sp, notes);
            }

            generatedSummaries.Add(new PptGeneratedSlideSummary(currentSlideNum++, sec.Title, layoutKind, !string.IsNullOrWhiteSpace(notes)));
        }

        // 4. Summary / Next Steps Slide
        if (willIncludeSummary)
        {
            var tree = CreateEmptyShapeTree();
            var bgHex = PptStyleResolver.StripHash(preset.ColorScheme["lt1"]);
            var surfaceHex = PptStyleResolver.StripHash(preset.ColorScheme["lt2"]);
            var accent1 = PptStyleResolver.StripHash(preset.ColorScheme["accent1"]);
            var dk1 = PptStyleResolver.StripHash(preset.ColorScheme["dk1"]);

            var summaryTitle = ContainsCjk(deckTitle) ? "核心总结与下一步行动" : "Key Takeaways & Next Steps";
            tree.AppendChild(CreateStyledBoxShape(
                2, "Title",
                (long)(cx * 0.06), (long)(cy * 0.06), (long)(cx * 0.88), (long)(cy * 0.12),
                summaryTitle, 28, true, null, null, accent1, preset.MajorFont, rounded: false));

            var takeaways = activeSections.Take(4)
                .Select((s, i) =>
                {
                    var highlight = s.Metrics.FirstOrDefault() is { Label: not null } m
                        ? $"{m.Label}: {m.Value}"
                        : s.Bullets.FirstOrDefault() ?? s.Title;
                    return $"{i + 1}. {s.Title} — {TruncateText(highlight, 68)}";
                })
                .ToList();

            tree.AppendChild(CreateStyledBoxShape(
                3, "SurfaceSummary",
                (long)(cx * 0.06), (long)(cy * 0.22), (long)(cx * 0.88), (long)(cy * 0.64),
                string.Join('\n', takeaways), 17, false, surfaceHex, accent1, dk1, preset.MinorFont, rounded: true));

            var sp = AddThemedSlide(presPart, slideIdList, layoutPart, tree, nextSlideId++, bgHex);
            var notes = req.GenerateNotes
                ? $"总结收尾：回顾本次《{deckTitle}》的 {takeaways.Count} 项核心结论，建议会后立即明确责任人与时间节点并推进落地。"
                : null;
            if (!string.IsNullOrWhiteSpace(notes)) UpsertSpeakerNotes(sp, notes);
            generatedSummaries.Add(new PptGeneratedSlideSummary(currentSlideNum++, summaryTitle, "summary", !string.IsNullOrWhiteSpace(notes)));
        }

        presentation.Save();
        var totalSlides = slideIdList.Elements<P.SlideId>().Count();
        doc.Dispose();

        var audit = AuditLayout(pptxPath);
        return new PptGenerateDeckFromOutlineResult(
            DeckTitle: deckTitle,
            AppliedThemeId: preset.PresetId,
            SlideCount: totalSlides,
            GeneratedSlideCount: generatedSummaries.Count,
            Slides: generatedSummaries,
            LayoutWarningCount: audit.TotalWarnings);
    }

    private static (P.ShapeTree Tree, string LayoutKind) BuildSectionSlideTree(
        ParsedOutlineSection sec,
        PptThemePresetInfo preset,
        long cx,
        long cy)
    {
        var tree = CreateEmptyShapeTree();
        var surfaceHex = PptStyleResolver.StripHash(preset.ColorScheme["lt2"]);
        var accent1 = PptStyleResolver.StripHash(preset.ColorScheme["accent1"]);
        var accent2 = PptStyleResolver.StripHash(preset.ColorScheme["accent2"]);
        var accent3 = PptStyleResolver.StripHash(preset.ColorScheme["accent3"]);
        var dk1 = PptStyleResolver.StripHash(preset.ColorScheme["dk1"]);
        var dk2 = PptStyleResolver.StripHash(preset.ColorScheme["dk2"]);

        // Slide Title (top-safe margin)
        tree.AppendChild(CreateStyledBoxShape(
            2, "Title",
            (long)(cx * 0.06), (long)(cy * 0.06), (long)(cx * 0.88), (long)(cy * 0.12),
            sec.Title, 28, true, null, null, accent1, preset.MajorFont, rounded: false));

        // 1. Native Table layout if markdown table detected
        if (sec.TableRows is { Count: >= 2 })
        {
            var tableY = sec.Bullets.Count > 0 ? 0.34 : 0.22;
            var tableH = sec.Bullets.Count > 0 ? 0.54 : 0.66;
            uint nextId = 3;

            if (sec.Bullets.Count > 0)
            {
                tree.AppendChild(CreateStyledBoxShape(
                    nextId++, "Subtitle",
                    (long)(cx * 0.06), (long)(cy * 0.20), (long)(cx * 0.88), (long)(cy * 0.10),
                    TruncateText(sec.Bullets[0], 110), 16, false, null, null, dk2, preset.MinorFont, rounded: false));
            }

            var tableFrame = CreateTableGraphicFrame(
                nextId++, "DataTable",
                (long)(cx * 0.06), (long)(cy * tableY), (long)(cx * 0.88), (long)(cy * tableH),
                sec.TableRows.Select(r => r.ToArray()).ToArray());
            // Style header row with accent1
            var tbl = tableFrame.Descendants<A.Table>().FirstOrDefault();
            if (tbl is not null)
            {
                var rIdx = 0;
                foreach (var row in tbl.Elements<A.TableRow>())
                {
                    foreach (var cell in row.Elements<A.TableCell>())
                    {
                        var tcPr = cell.TableCellProperties ?? cell.AppendChild(new A.TableCellProperties());
                        var fill = rIdx == 0 ? accent1 : (rIdx % 2 == 1 ? PptStyleResolver.StripHash(preset.ColorScheme["lt1"]) : surfaceHex);
                        var fg = rIdx == 0 ? PickReadableHexNoHash(accent1) : dk1;
                        tcPr.GetFirstChild<A.SolidFill>()?.Remove();
                        tcPr.PrependChild(new A.SolidFill(new A.RgbColorModelHex { Val = fill }));
                        ApplyThemeStyleToDrawingTextBody(cell.TextBody, fg, rIdx == 0 ? preset.MajorFont : preset.MinorFont);
                    }
                    rIdx++;
                }
            }
            tree.AppendChild(tableFrame);
            return (tree, "table");
        }

        // 2. Metric Cards layout if >= 2 KPI metrics detected
        if (sec.Metrics.Count >= 2)
        {
            var cards = sec.Metrics.Take(4).ToList();
            var cardCount = cards.Count;
            var gap = 0.025;
            var totalW = 0.88;
            var cardW = (totalW - gap * (cardCount - 1)) / cardCount;
            var cardAccents = new[] { accent1, accent2, accent3, accent1 };
            uint id = 3;

            for (var i = 0; i < cardCount; i++)
            {
                var x0 = 0.06 + i * (cardW + gap);
                var m = cards[i];
                var cardText = string.IsNullOrWhiteSpace(m.Caption)
                    ? $"{m.Value}\n{m.Label}"
                    : $"{m.Value}\n{m.Label}\n{m.Caption}";
                var cardFill = cardAccents[i % cardAccents.Length];
                tree.AppendChild(CreateStyledBoxShape(
                    id++, $"MetricCard{i + 1}",
                    (long)(cx * x0), (long)(cy * 0.24), (long)(cx * cardW), (long)(cy * 0.36),
                    cardText, 20, true, cardFill, null, PickReadableHexNoHash(cardFill), preset.MajorFont, rounded: true, alignCenter: true));
            }

            if (sec.Bullets.Count > 0)
            {
                var summaryBullets = string.Join('\n', sec.Bullets.Take(3).Select(b => $"• {TruncateText(b, 85)}"));
                tree.AppendChild(CreateStyledBoxShape(
                    id++, "SurfaceInsights",
                    (long)(cx * 0.06), (long)(cy * 0.65), (long)(cx * 0.88), (long)(cy * 0.23),
                    summaryBullets, 15, false, surfaceHex, accent1, dk1, preset.MinorFont, rounded: true));
            }

            return (tree, "metric_cards");
        }

        // 3. Two-Column Comparison layout if 2 sub-columns or comparison cue
        if (sec.SubColumns.Count >= 2 ||
            (sec.Bullets.Count >= 4 && (sec.Title.Contains("vs", StringComparison.OrdinalIgnoreCase) ||
                                        sec.Title.Contains("对比", StringComparison.Ordinal) ||
                                        sec.Title.Contains("Comparison", StringComparison.OrdinalIgnoreCase))))
        {
            string leftTitle, rightTitle;
            List<string> leftItems, rightItems;

            if (sec.SubColumns.Count >= 2)
            {
                leftTitle = sec.SubColumns[0].SubTitle;
                leftItems = sec.SubColumns[0].Items;
                rightTitle = sec.SubColumns[1].SubTitle;
                rightItems = sec.SubColumns[1].Items;
            }
            else
            {
                var mid = sec.Bullets.Count / 2;
                leftTitle = ContainsCjk(sec.Title) ? "维度一 / 现状" : "Option A / Current";
                rightTitle = ContainsCjk(sec.Title) ? "维度二 / 目标" : "Option B / Target";
                leftItems = sec.Bullets.Take(mid).ToList();
                rightItems = sec.Bullets.Skip(mid).ToList();
            }

            tree.AppendChild(CreateStyledBoxShape(
                3, "ColumnLeftHeader",
                (long)(cx * 0.06), (long)(cy * 0.21), (long)(cx * 0.42), (long)(cy * 0.10),
                leftTitle, 17, true, accent1, null, PickReadableHexNoHash(accent1), preset.MajorFont, rounded: true, alignCenter: true));
            tree.AppendChild(CreateStyledBoxShape(
                4, "SurfaceColumnLeft",
                (long)(cx * 0.06), (long)(cy * 0.33), (long)(cx * 0.42), (long)(cy * 0.54),
                string.Join('\n', leftItems.Take(5).Select(b => $"• {TruncateText(b, 65)}")),
                15, false, surfaceHex, accent1, dk1, preset.MinorFont, rounded: true));

            tree.AppendChild(CreateStyledBoxShape(
                5, "ColumnRightHeader",
                (long)(cx * 0.52), (long)(cy * 0.21), (long)(cx * 0.42), (long)(cy * 0.10),
                rightTitle, 17, true, accent2, null, PickReadableHexNoHash(accent2), preset.MajorFont, rounded: true, alignCenter: true));
            tree.AppendChild(CreateStyledBoxShape(
                6, "SurfaceColumnRight",
                (long)(cx * 0.52), (long)(cy * 0.33), (long)(cx * 0.42), (long)(cy * 0.54),
                string.Join('\n', rightItems.Take(5).Select(b => $"• {TruncateText(b, 65)}")),
                15, false, surfaceHex, accent2, dk1, preset.MinorFont, rounded: true));

            return (tree, "two_column");
        }

        // 4. Default: Clean Title + Structured Bullets
        var bulletLines = sec.Bullets.Count > 0
            ? sec.Bullets.Take(6).Select(b => $"• {TruncateText(b, 100)}").ToList()
            : [$"• {sec.Title}"];

        tree.AppendChild(CreateStyledBoxShape(
            3, "SurfaceBody",
            (long)(cx * 0.06), (long)(cy * 0.22), (long)(cx * 0.88), (long)(cy * 0.66),
            string.Join('\n', bulletLines), 18, false, surfaceHex, accent1, dk1, preset.MinorFont, rounded: true));

        return (tree, "bullets");
    }

    private static SlidePart AddThemedSlide(
        PresentationPart presPart,
        P.SlideIdList slideIdList,
        SlideLayoutPart layoutPart,
        P.ShapeTree shapeTree,
        uint slideId,
        string bgHexNoHash)
    {
        var slidePart = presPart.AddNewPart<SlidePart>();
        slidePart.Slide = new P.Slide(
            new P.CommonSlideData(
                new P.Background(
                    new P.BackgroundProperties(
                        new A.SolidFill(new A.RgbColorModelHex { Val = bgHexNoHash }),
                        new A.EffectList())),
                shapeTree),
            new P.ColorMapOverride(new A.MasterColorMapping()));
        slidePart.AddPart(layoutPart);
        slidePart.Slide.Save();

        slideIdList.AppendChild(new P.SlideId
        {
            Id = slideId,
            RelationshipId = presPart.GetIdOfPart(slidePart)
        });
        return slidePart;
    }

    private static P.Shape CreateStyledBoxShape(
        uint id,
        string name,
        long x,
        long y,
        long cx,
        long cy,
        string text,
        double fontSizePt,
        bool bold,
        string? fillHexNoHash,
        string? borderHexNoHash,
        string textHexNoHash,
        string fontFace,
        bool rounded,
        bool alignCenter = false)
    {
        var spPr = new P.ShapeProperties(
            new A.Transform2D(
                new A.Offset { X = x, Y = y },
                new A.Extents { Cx = cx, Cy = cy }),
            new A.PresetGeometry(new A.AdjustValueList())
            {
                Preset = rounded ? A.ShapeTypeValues.RoundRectangle : A.ShapeTypeValues.Rectangle
            });

        if (!string.IsNullOrWhiteSpace(fillHexNoHash))
        {
            spPr.AppendChild(new A.SolidFill(new A.RgbColorModelHex { Val = fillHexNoHash }));
        }
        else
        {
            spPr.AppendChild(new A.NoFill());
        }

        if (!string.IsNullOrWhiteSpace(borderHexNoHash))
        {
            spPr.AppendChild(new A.Outline(new A.SolidFill(new A.RgbColorModelHex { Val = borderHexNoHash })) { Width = 12700 });
        }

        var textBody = new P.TextBody(
            new A.BodyProperties
            {
                Wrap = A.TextWrappingValues.Square,
                LeftInset = 114300,
                RightInset = 114300,
                TopInset = 68580,
                BottomInset = 68580
            },
            new A.ListStyle());

        var lines = (text ?? string.Empty).Replace("\r\n", "\n").Split('\n');
        var fontSizeHundredths = (int)Math.Round(fontSizePt * 100);

        foreach (var line in lines)
        {
            var rPr = new A.RunProperties
            {
                Language = "zh-CN",
                FontSize = fontSizeHundredths,
                Bold = bold
            };
            rPr.AppendChild(new A.SolidFill(new A.RgbColorModelHex { Val = textHexNoHash }));
            if (!string.IsNullOrWhiteSpace(fontFace))
            {
                rPr.AppendChild(new A.LatinFont { Typeface = fontFace });
                rPr.AppendChild(new A.EastAsianFont { Typeface = fontFace });
            }

            var p = new A.Paragraph();
            if (alignCenter)
            {
                p.AppendChild(new A.ParagraphProperties { Alignment = A.TextAlignmentTypeValues.Center });
            }
            p.AppendChild(new A.Run(rPr, new A.Text(line)));
            textBody.AppendChild(p);
        }

        return new P.Shape(
            new P.NonVisualShapeProperties(
                new P.NonVisualDrawingProperties { Id = id, Name = name },
                new P.NonVisualShapeDrawingProperties { TextBox = string.IsNullOrWhiteSpace(fillHexNoHash) },
                new P.ApplicationNonVisualDrawingProperties()),
            spPr,
            textBody);
    }

    private static (string Title, string Subtitle, List<ParsedOutlineSection> Sections) ParseOutlineOrLongDoc(
        string raw,
        string? explicitTitle,
        string? explicitSubtitle)
    {
        var lines = raw.Replace("\r\n", "\n").Split('\n');
        string? docTitle = null;
        string? docSubtitle = null;
        var sections = new List<ParsedOutlineSection>();
        ParsedOutlineSection? current = null;
        (string SubTitle, List<string> Items)? currentSub = null;
        List<List<string>>? pendingTable = null;

        void FlushSub()
        {
            if (current is not null && currentSub is not null)
            {
                current.SubColumns.Add(currentSub.Value);
                currentSub = null;
            }
        }

        void FlushTable()
        {
            if (current is not null && pendingTable is { Count: >= 2 })
            {
                current = current with { TableRows = pendingTable };
                sections[^1] = current;
            }
            pendingTable = null;
        }

        foreach (var rawLine in lines)
        {
            var line = rawLine.Trim();
            if (string.IsNullOrEmpty(line))
            {
                FlushTable();
                continue;
            }

            // Markdown H1 -> Deck Title
            if (line.StartsWith("# ", StringComparison.Ordinal))
            {
                FlushTable();
                FlushSub();
                var h1 = line[2..].Trim();
                if (docTitle is null)
                {
                    docTitle = h1;
                }
                else
                {
                    current = new ParsedOutlineSection(h1, [], [], null, [], null);
                    sections.Add(current);
                }
                continue;
            }

            // Markdown H2 -> New Section Slide
            if (line.StartsWith("## ", StringComparison.Ordinal))
            {
                FlushTable();
                FlushSub();
                current = new ParsedOutlineSection(line[3..].Trim(), [], [], null, [], null);
                sections.Add(current);
                continue;
            }

            // Markdown H3 -> Sub-column inside current section
            if (line.StartsWith("### ", StringComparison.Ordinal))
            {
                FlushTable();
                FlushSub();
                if (current is null)
                {
                    current = new ParsedOutlineSection(line[4..].Trim(), [], [], null, [], null);
                    sections.Add(current);
                }
                else
                {
                    currentSub = (line[4..].Trim(), []);
                }
                continue;
            }

            // Markdown Table row
            if (line.StartsWith('|') && line.EndsWith('|') && line.Length > 2)
            {
                var cells = line.Trim('|').Split('|').Select(c => c.Trim()).ToList();
                // Skip separator row | --- | --- |
                if (cells.All(c => c.Length > 0 && c.All(ch => ch == '-' || ch == ':' || ch == ' ')))
                {
                    continue;
                }
                if (current is null)
                {
                    current = new ParsedOutlineSection(docTitle ?? "Data Overview", [], [], null, [], null);
                    sections.Add(current);
                }
                pendingTable ??= [];
                pendingTable.Add(cells);
                continue;
            }

            FlushTable();

            // Explicit Speaker Notes line: > Notes: ... or 备注：...
            if (line.StartsWith("> 备注：", StringComparison.Ordinal) ||
                line.StartsWith("> Notes:", StringComparison.OrdinalIgnoreCase) ||
                line.StartsWith("备注：", StringComparison.Ordinal) ||
                line.StartsWith("Notes:", StringComparison.OrdinalIgnoreCase))
            {
                var noteBody = line.TrimStart('>').Trim();
                var colonIdx = noteBody.IndexOfAny([':', '：']);
                if (colonIdx >= 0) noteBody = noteBody[(colonIdx + 1)..].Trim();
                if (current is not null && !string.IsNullOrWhiteSpace(noteBody))
                {
                    current = current with
                    {
                        ExplicitNotes = string.IsNullOrWhiteSpace(current.ExplicitNotes)
                            ? noteBody
                            : $"{current.ExplicitNotes}\n{noteBody}"
                    };
                    sections[^1] = current;
                }
                continue;
            }

            // Bullet or numbered line
            var isBullet = line.StartsWith("- ", StringComparison.Ordinal) ||
                           line.StartsWith("* ", StringComparison.Ordinal) ||
                           line.StartsWith("• ", StringComparison.Ordinal) ||
                           Regex.IsMatch(line, @"^\d+[.)、]\s+");
            var cleanLine = isBullet
                ? Regex.Replace(line, @"^(?:[-*•]|\d+[.)、])\s+", string.Empty).Trim()
                : line;

            if (current is null)
            {
                // Before first section: treat as subtitle if docTitle already exists
                if (docTitle is not null && docSubtitle is null && !isBullet)
                {
                    docSubtitle = cleanLine;
                    continue;
                }
                // Plain long-document fallback: create a section from this paragraph
                var inferredTitle = InferHeadingFromParagraph(cleanLine, sections.Count + 1);
                var bodyItems = SplitSentencesForBullets(cleanLine);
                current = new ParsedOutlineSection(inferredTitle, bodyItems, [], null, [], null);
                sections.Add(current);
                continue;
            }

            if (currentSub is not null)
            {
                currentSub.Value.Items.Add(cleanLine);
                continue;
            }

            var metricMatch = MetricPairRegex.Match(cleanLine);
            if (metricMatch.Success)
            {
                var label = metricMatch.Groups["label"].Value.Trim();
                var val = metricMatch.Groups["value"].Value.Trim();
                var cap = metricMatch.Groups["caption"].Success
                    ? metricMatch.Groups["caption"].Value.Trim()
                    : metricMatch.Groups["caption2"].Success ? metricMatch.Groups["caption2"].Value.Trim() : string.Empty;
                current.Metrics.Add((label, val, cap));
            }
            else
            {
                current.Bullets.Add(cleanLine);
            }
        }

        FlushTable();
        FlushSub();

        // If user pasted plain paragraphs without headings, split long sections if only 1 huge section exists
        if (sections.Count == 0)
        {
            var fallbackBullets = SplitSentencesForBullets(raw);
            sections.Add(new ParsedOutlineSection(
                docTitle ?? explicitTitle ?? "Overview",
                fallbackBullets,
                [],
                null,
                [],
                null));
        }

        var finalTitle = docTitle ?? explicitTitle ?? sections[0].Title;
        var finalSubtitle = docSubtitle ?? explicitSubtitle
            ?? (ContainsCjk(finalTitle) ? "基于大纲自动生成的结构化演示文稿" : "Structured Presentation Generated from Outline");

        return (finalTitle, finalSubtitle, sections);
    }

    private static string InferHeadingFromParagraph(string text, int index)
    {
        var sepIdx = text.IndexOfAny(['。', '！', '？', '.', '!', '?', '：', ':']);
        var candidate = sepIdx > 2 && sepIdx <= 28 ? text[..sepIdx].Trim() : TruncateText(text, 24);
        return string.IsNullOrWhiteSpace(candidate) ? $"Section {index}" : candidate;
    }

    private static List<string> SplitSentencesForBullets(string text)
    {
        var parts = Regex.Split(text.Trim(), @"(?<=[。！？.!?])\s+|\n+")
            .Select(p => p.Trim())
            .Where(p => p.Length > 0)
            .Take(5)
            .ToList();
        return parts.Count > 0 ? parts : [TruncateText(text.Trim(), 100)];
    }

    private static string BuildAutoSpeakerNotes(ParsedOutlineSection sec, string layoutKind)
    {
        if (layoutKind == "metric_cards" && sec.Metrics.Count > 0)
        {
            var kpis = string.Join("；", sec.Metrics.Take(4).Select(m => $"{m.Label} 达到 {m.Value}"));
            return $"讲解要点（{sec.Title}）：重点强调关键指标表现——{kpis}，并结合业务背景解释增长动因。";
        }
        if (layoutKind == "two_column")
        {
            return $"讲解要点（{sec.Title}）：通过左右双栏对比清晰呈现差异与权衡，引导听众聚焦核心决策项。";
        }
        if (layoutKind == "table")
        {
            return $"讲解要点（{sec.Title}）：结合结构化数据表逐项解读核心维度与变化趋势，突出关键异常值或亮点。";
        }
        var lead = sec.Bullets.Count > 0 ? string.Join("；", sec.Bullets.Take(3)) : sec.Title;
        return $"讲解要点（{sec.Title}）：围绕以下要点展开阐述——{TruncateText(lead, 160)}。";
    }

    private static string TruncateText(string text, int maxLen)
    {
        if (string.IsNullOrEmpty(text) || text.Length <= maxLen) return text;
        return text[..Math.Max(1, maxLen - 1)].TrimEnd() + "…";
    }

    private static bool ContainsCjk(string text) =>
        text.Any(c => c >= '\u4E00' && c <= '\u9FFF');
}

using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using Studio.Host.Adapters.Pdf;
using A = DocumentFormat.OpenXml.Drawing;
using P = DocumentFormat.OpenXml.Presentation;

namespace Studio.Host.Adapters.Ppt;

public sealed partial class OpenXmlPptEngine
{
    public const long DefaultSlideWidthEmu = 12_192_000L; // 13.333 in (16:9)
    public const long DefaultSlideHeightEmu = 6_858_000L; // 7.5 in (16:9)
    private const double EmuPerPoint = 12_700.0;

    [GeneratedRegex(@"^s(\d+)_tbl(\d+)_r(\d+)_c(\d+)$", RegexOptions.Compiled)]
    private static partial Regex TableCellIdRegex();

    public PptDeckOutlineResult InspectDeck(string pptxPath)
    {
        EnsureFileExists(pptxPath);
        using var doc = PresentationDocument.Open(pptxPath, isEditable: false);
        var presPart = GetRequiredPresentationPart(doc);
        var (cx, cy) = GetSlideSizeEmu(presPart.Presentation!);

        var layoutNames = presPart.SlideMasterParts
            .SelectMany(m => m.SlideLayoutParts)
            .Select(l => l.SlideLayout?.CommonSlideData?.Name?.Value ?? l.SlideLayout?.Type?.ToString() ?? "Layout")
            .Distinct(StringComparer.Ordinal)
            .ToList();

        var slideParts = GetOrderedSlideParts(presPart);
        var summaries = new List<PptSlideSummary>();
        var allWarnings = new List<PptLayoutWarning>();

        for (var i = 0; i < slideParts.Count; i++)
        {
            var detail = BuildSlideDetail(slideParts[i], i + 1, cx, cy);
            allWarnings.AddRange(detail.LayoutWarnings);
            summaries.Add(new PptSlideSummary(
                detail.SlideId,
                detail.SlideNumber,
                detail.Title,
                detail.Shapes.Count,
                detail.Shapes.Count(s => s.Kind == "table"),
                !string.IsNullOrWhiteSpace(detail.Notes),
                detail.LayoutWarnings.Count));
        }

        return new PptDeckOutlineResult(
            slideParts.Count,
            Math.Round(cx / EmuPerPoint, 2),
            Math.Round(cy / EmuPerPoint, 2),
            FormatAspectRatio(cx, cy),
            layoutNames,
            summaries,
            allWarnings);
    }

    public PptSlideDetail ReadSlide(string pptxPath, int slideNumber)
    {
        EnsureFileExists(pptxPath);
        using var doc = PresentationDocument.Open(pptxPath, isEditable: false);
        var presPart = GetRequiredPresentationPart(doc);
        var (cx, cy) = GetSlideSizeEmu(presPart.Presentation!);
        var slideParts = GetOrderedSlideParts(presPart);

        if (slideNumber < 1 || slideNumber > slideParts.Count)
        {
            throw new ArgumentOutOfRangeException(
                nameof(slideNumber),
                $"SlideNumber {slideNumber} is out of range (1..{slideParts.Count}).");
        }

        return BuildSlideDetail(slideParts[slideNumber - 1], slideNumber, cx, cy);
    }

    public PptDeckProjection BuildProjection(string pptxPath, string documentId)
    {
        EnsureFileExists(pptxPath);
        using var doc = PresentationDocument.Open(pptxPath, isEditable: false);
        var presPart = GetRequiredPresentationPart(doc);
        var (cx, cy) = GetSlideSizeEmu(presPart.Presentation!);
        var slideParts = GetOrderedSlideParts(presPart);

        var slides = new List<PptSlideDetail>();
        var allWarnings = new List<PptLayoutWarning>();
        for (var i = 0; i < slideParts.Count; i++)
        {
            var detail = BuildSlideDetail(slideParts[i], i + 1, cx, cy);
            slides.Add(detail);
            allWarnings.AddRange(detail.LayoutWarnings);
        }

        return new PptDeckProjection(
            documentId,
            slides.Count,
            Math.Round(cx / EmuPerPoint, 2),
            Math.Round(cy / EmuPerPoint, 2),
            FormatAspectRatio(cx, cy),
            slides,
            allWarnings);
    }

    public PptAuditLayoutResult AuditLayout(string pptxPath)
    {
        EnsureFileExists(pptxPath);
        using var doc = PresentationDocument.Open(pptxPath, isEditable: false);
        var presPart = GetRequiredPresentationPart(doc);
        var (cx, cy) = GetSlideSizeEmu(presPart.Presentation!);
        var slideParts = GetOrderedSlideParts(presPart);

        var warnings = new List<PptLayoutWarning>();
        for (var i = 0; i < slideParts.Count; i++)
        {
            var detail = BuildSlideDetail(slideParts[i], i + 1, cx, cy);
            warnings.AddRange(detail.LayoutWarnings);
        }

        return new PptAuditLayoutResult(slideParts.Count, warnings.Count, warnings);
    }

    public PptReadSlidesBatchResult ReadSlidesBatch(
        string pptxPath,
        IReadOnlyList<int>? slideNumbers = null,
        int startSlide = 1,
        int? endSlide = null,
        bool includeNotes = true)
    {
        EnsureFileExists(pptxPath);
        using var doc = PresentationDocument.Open(pptxPath, isEditable: false);
        var presPart = GetRequiredPresentationPart(doc);
        var (cx, cy) = GetSlideSizeEmu(presPart.Presentation!);
        var slideParts = GetOrderedSlideParts(presPart);
        if (slideParts.Count == 0)
        {
            return new PptReadSlidesBatchResult(0, 0, []);
        }

        List<int> targetNumbers;
        if (slideNumbers is { Count: > 0 })
        {
            targetNumbers = slideNumbers
                .Where(n => n >= 1 && n <= slideParts.Count)
                .Distinct()
                .OrderBy(n => n)
                .ToList();
        }
        else
        {
            var from = Math.Clamp(startSlide, 1, slideParts.Count);
            var to = Math.Clamp(endSlide ?? slideParts.Count, from, slideParts.Count);
            targetNumbers = Enumerable.Range(from, to - from + 1).ToList();
        }

        var items = new List<PptCompactSlideItem>(targetNumbers.Count);
        foreach (var num in targetNumbers)
        {
            var detail = BuildSlideDetail(slideParts[num - 1], num, cx, cy);
            var lines = detail.Shapes
                .Where(s => s.Kind == "textbox" && !string.IsNullOrWhiteSpace(s.Text))
                .Select(s => s.Text.Trim())
                .ToList();
            var tables = detail.Shapes
                .Where(s => s.Kind == "table" && s.TableRows is { Count: > 0 })
                .Select(s => s.TableRows!)
                .ToList();

            items.Add(new PptCompactSlideItem(
                detail.SlideId,
                detail.SlideNumber,
                detail.Title,
                lines,
                tables,
                includeNotes && !string.IsNullOrWhiteSpace(detail.Notes) ? detail.Notes : null,
                detail.LayoutWarnings.Count));
        }

        return new PptReadSlidesBatchResult(slideParts.Count, items.Count, items);
    }

    public PptSearchReplaceResult SearchAndReplace(
        string pptxPath,
        string query,
        string? replaceWith = null,
        bool caseSensitive = false,
        bool dryRun = true)
    {
        if (string.IsNullOrEmpty(query))
        {
            throw new ArgumentException("Query cannot be empty.", nameof(query));
        }

        EnsureFileExists(pptxPath);
        var comparison = caseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        var matches = new List<PptSearchMatch>();
        var affectedSlides = new HashSet<int>();
        var totalHits = 0;

        using var doc = PresentationDocument.Open(pptxPath, isEditable: !dryRun);
        var presPart = GetRequiredPresentationPart(doc);
        var slideParts = GetOrderedSlideParts(presPart);

        for (var i = 0; i < slideParts.Count; i++)
        {
            var slideNum = i + 1;
            var slideId = $"s{slideNum:D2}";
            var slidePart = slideParts[i];
            var shapeTree = slidePart.Slide?.CommonSlideData?.ShapeTree;
            if (shapeTree is null) continue;

            var slideModified = false;

            foreach (var shape in shapeTree.Descendants<P.Shape>())
            {
                if (shape.TextBody is null) continue;
                var name = shape.NonVisualShapeProperties?.NonVisualDrawingProperties?.Name?.Value ?? "TextBox";
                var before = ExtractTextBodyPlainText(shape.TextBody);
                var count = CountOccurrences(before, query, comparison);
                if (count == 0) continue;

                totalHits += count;
                affectedSlides.Add(slideNum);
                string? after = null;
                if (!dryRun)
                {
                    var replaced = ReplaceOccurrences(before, query, replaceWith ?? string.Empty, comparison);
                    UpdateShapeText(shape, replaced, null, null);
                    after = ClipSnippet(replaced);
                    slideModified = true;
                }
                matches.Add(new PptSearchMatch(slideNum, slideId, name, ClipSnippet(before), after, count));
            }

            foreach (var cell in shapeTree.Descendants<A.TableCell>())
            {
                if (cell.TextBody is null) continue;
                var before = ExtractDrawingText(cell.TextBody);
                var count = CountOccurrences(before, query, comparison);
                if (count == 0) continue;

                totalHits += count;
                affectedSlides.Add(slideNum);
                string? after = null;
                if (!dryRun)
                {
                    var replaced = ReplaceOccurrences(before, query, replaceWith ?? string.Empty, comparison);
                    var templateRPr = cell.TextBody.Descendants<A.RunProperties>().FirstOrDefault()?.CloneNode(true) as A.RunProperties;
                    cell.TextBody.RemoveAllChildren<A.Paragraph>();
                    foreach (var line in replaced.Split('\n'))
                    {
                        var rPr = templateRPr?.CloneNode(true) as A.RunProperties ?? new A.RunProperties { Language = "en-US", FontSize = 1200 };
                        cell.TextBody.AppendChild(new A.Paragraph(new A.Run(rPr, new A.Text(line))));
                    }
                    after = ClipSnippet(replaced);
                    slideModified = true;
                }
                matches.Add(new PptSearchMatch(slideNum, slideId, "TableCell", ClipSnippet(before), after, count));
            }

            if (slideModified)
            {
                slidePart.Slide!.Save();
            }
        }

        return new PptSearchReplaceResult(query, dryRun, totalHits, affectedSlides.Count, matches);
    }

    private static int CountOccurrences(string source, string query, StringComparison comparison)
    {
        var count = 0;
        var idx = 0;
        while ((idx = source.IndexOf(query, idx, comparison)) >= 0)
        {
            count++;
            idx += query.Length;
        }
        return count;
    }

    private static string ReplaceOccurrences(string source, string query, string replacement, StringComparison comparison)
    {
        var sb = new StringBuilder(source.Length);
        var idx = 0;
        while (true)
        {
            var next = source.IndexOf(query, idx, comparison);
            if (next < 0)
            {
                sb.Append(source, idx, source.Length - idx);
                break;
            }
            sb.Append(source, idx, next - idx);
            sb.Append(replacement);
            idx = next + query.Length;
        }
        return sb.ToString();
    }

    private static string ClipSnippet(string text)
    {
        var single = text.Replace('\n', ' ').Trim();
        return single.Length <= 120 ? single : single[..120] + "...";
    }

    public PptEditSlideResult EditSlideContent(string pptxPath, PptEditSlideRequest request)
    {
        EnsureFileExists(pptxPath);
        using var doc = PresentationDocument.Open(pptxPath, isEditable: true);
        var presPart = GetRequiredPresentationPart(doc);
        var (cx, cy) = GetSlideSizeEmu(presPart.Presentation!);
        var slideParts = GetOrderedSlideParts(presPart);

        if (request.SlideNumber < 1 || request.SlideNumber > slideParts.Count)
        {
            throw new ArgumentOutOfRangeException(
                nameof(request.SlideNumber),
                $"SlideNumber {request.SlideNumber} is out of range (1..{slideParts.Count}).");
        }

        var slidePart = slideParts[request.SlideNumber - 1];
        var slideId = $"s{request.SlideNumber:D2}";
        var shapeTree = slidePart.Slide?.CommonSlideData?.ShapeTree
            ?? throw new InvalidDataException($"Slide {request.SlideNumber} is missing ShapeTree.");

        string targetId;
        string action;

        if (request.NotesText is not null)
        {
            UpsertSpeakerNotes(slidePart, request.NotesText);
            targetId = $"{slideId}_notes";
            action = "update_notes";
        }
        else if (request.InsertBox is not null)
        {
            var nextShapeNum = shapeTree.ChildElements.Count(c => c is P.Shape or P.Picture) + 1;
            var maxXmlId = shapeTree.Descendants<P.NonVisualDrawingProperties>()
                .Select(n => n.Id?.Value ?? 0U)
                .DefaultIfEmpty(1U)
                .Max();

            var minX = Math.Clamp(Math.Min(request.InsertBox.X0, request.InsertBox.X1), 0, 1);
            var maxX = Math.Clamp(Math.Max(request.InsertBox.X0, request.InsertBox.X1), 0, 1);
            var minY = Math.Clamp(Math.Min(request.InsertBox.Y0, request.InsertBox.Y1), 0, 1);
            var maxY = Math.Clamp(Math.Max(request.InsertBox.Y0, request.InsertBox.Y1), 0, 1);

            var x = (long)Math.Round(minX * cx);
            var y = (long)Math.Round(minY * cy);
            var w = Math.Max(127_000L, (long)Math.Round(Math.Clamp(maxX - minX, 0.02, 1) * cx));
            var h = Math.Max(127_000L, (long)Math.Round(Math.Clamp(maxY - minY, 0.02, 1) * cy));

            var newShape = CreateTextBoxShape(
                maxXmlId + 1,
                string.IsNullOrWhiteSpace(request.InsertName) ? $"TextBox {nextShapeNum}" : request.InsertName!,
                x,
                y,
                w,
                h,
                request.NewText ?? string.Empty,
                request.FontSizePt ?? 16.0,
                request.Bold ?? false);

            shapeTree.AppendChild(newShape);
            slidePart.Slide!.Save();
            targetId = $"{slideId}_sh{nextShapeNum:D3}";
            action = "insert_textbox";
        }
        else if (!string.IsNullOrWhiteSpace(request.ShapeId))
        {
            var cellMatch = TableCellIdRegex().Match(request.ShapeId);
            if (cellMatch.Success)
            {
                var tblIdx = int.Parse(cellMatch.Groups[2].Value);
                var rowIdx = int.Parse(cellMatch.Groups[3].Value);
                var colIdx = int.Parse(cellMatch.Groups[4].Value);
                UpdateTableCellText(shapeTree, tblIdx, rowIdx, colIdx, request.NewText ?? string.Empty, request.FontSizePt, request.Bold);
                slidePart.Slide!.Save();
                targetId = request.ShapeId;
                action = "update_table_cell";
            }
            else
            {
                var targetShape = LocateShapeById(shapeTree, slideId, request.ShapeId)
                    ?? throw new KeyNotFoundException($"Shape '{request.ShapeId}' not found on slide {request.SlideNumber}.");

                if (!string.IsNullOrWhiteSpace(request.ExpectedContentHash))
                {
                    var currentText = ExtractTextBodyPlainText(targetShape.TextBody);
                    var actualHash = ComputeShortHash(currentText);
                    if (!actualHash.Equals(request.ExpectedContentHash, StringComparison.OrdinalIgnoreCase))
                    {
                        throw new InvalidOperationException(
                            $"Content hash mismatch on shape '{request.ShapeId}': expected {request.ExpectedContentHash}, actual {actualHash}.");
                    }
                }

                UpdateShapeText(targetShape, request.NewText ?? string.Empty, request.FontSizePt, request.Bold);
                slidePart.Slide!.Save();
                targetId = request.ShapeId;
                action = "update_shape_text";
            }
        }
        else
        {
            throw new ArgumentException("Provide ShapeId, InsertBox, or NotesText to edit a slide.");
        }

        var updated = BuildSlideDetail(slidePart, request.SlideNumber, cx, cy);
        return new PptEditSlideResult(slideId, request.SlideNumber, targetId, action, updated, updated.LayoutWarnings);
    }

    public PptManageSlidesResult ManageSlides(string pptxPath, PptManageSlidesRequest request)
    {
        EnsureFileExists(pptxPath);
        using var doc = PresentationDocument.Open(pptxPath, isEditable: true);
        var presPart = GetRequiredPresentationPart(doc);
        var presentation = presPart.Presentation!;
        var slideIdList = presentation.SlideIdList ?? presentation.AppendChild(new P.SlideIdList());
        var slideIds = slideIdList.Elements<P.SlideId>().ToList();

        var action = request.Action?.Trim().ToLowerInvariant()
            ?? throw new ArgumentException("Action is required.", nameof(request));

        switch (action)
        {
            case "clone_slide":
            {
                if (slideIds.Count == 0)
                {
                    throw new InvalidOperationException("Cannot clone from an empty presentation.");
                }

                var srcNum = Math.Clamp(request.SourceSlideNumber ?? 1, 1, slideIds.Count);
                var srcRelId = slideIds[srcNum - 1].RelationshipId!.Value!;
                var srcPart = (SlidePart)presPart.GetPartById(srcRelId);

                var newSlidePart = presPart.AddNewPart<SlidePart>();
                newSlidePart.Slide = (P.Slide)srcPart.Slide!.CloneNode(true);
                if (srcPart.SlideLayoutPart is not null)
                {
                    newSlidePart.AddPart(srcPart.SlideLayoutPart, srcPart.GetIdOfPart(srcPart.SlideLayoutPart));
                }

                foreach (var pair in srcPart.Parts)
                {
                    if (pair.OpenXmlPart is SlideLayoutPart or NotesSlidePart) continue;
                    newSlidePart.AddPart(pair.OpenXmlPart, pair.RelationshipId);
                }

                foreach (var hl in srcPart.HyperlinkRelationships)
                {
                    newSlidePart.AddHyperlinkRelationship(hl.Uri, hl.IsExternal, hl.Id);
                }

                foreach (var ext in srcPart.ExternalRelationships)
                {
                    newSlidePart.AddExternalRelationship(ext.RelationshipType, ext.Uri, ext.Id);
                }

                if (!string.IsNullOrWhiteSpace(request.NewTitle))
                {
                    var firstShape = newSlidePart.Slide.CommonSlideData?.ShapeTree?.Elements<P.Shape>().FirstOrDefault();
                    if (firstShape is not null)
                    {
                        UpdateShapeText(firstShape, request.NewTitle!, null, null);
                    }
                }

                newSlidePart.Slide.Save();

                var maxSlideId = slideIds.Select(s => s.Id?.Value ?? 255U).DefaultIfEmpty(255U).Max();
                var newSlideId = new P.SlideId
                {
                    Id = Math.Max(256U, maxSlideId + 1),
                    RelationshipId = presPart.GetIdOfPart(newSlidePart)
                };

                if (request.InsertAtSlideNumber is int insertAt && insertAt >= 1 && insertAt <= slideIds.Count)
                {
                    slideIdList.InsertBefore(newSlideId, slideIds[insertAt - 1]);
                }
                else
                {
                    slideIdList.AppendChild(newSlideId);
                }
                break;
            }
            case "reorder_slides":
            {
                if (request.SlideOrder is null || request.SlideOrder.Count != slideIds.Count)
                {
                    throw new ArgumentException(
                        $"SlideOrder must be a permutation of 1..{slideIds.Count}.");
                }

                var expected = Enumerable.Range(1, slideIds.Count).ToHashSet();
                if (!request.SlideOrder.ToHashSet().SetEquals(expected))
                {
                    throw new ArgumentException($"SlideOrder must contain each slide index 1..{slideIds.Count} exactly once.");
                }

                var clones = request.SlideOrder
                    .Select(idx => (P.SlideId)slideIds[idx - 1].CloneNode(true))
                    .ToList();
                slideIdList.RemoveAllChildren<P.SlideId>();
                foreach (var item in clones)
                {
                    slideIdList.AppendChild(item);
                }
                break;
            }
            case "delete_slide":
            {
                if (slideIds.Count <= 1)
                {
                    throw new InvalidOperationException("Cannot delete the last remaining slide in the presentation.");
                }

                var delNum = request.DeleteSlideNumber
                    ?? throw new ArgumentException("DeleteSlideNumber is required for delete_slide.");
                if (delNum < 1 || delNum > slideIds.Count)
                {
                    throw new ArgumentOutOfRangeException(
                        nameof(request.DeleteSlideNumber),
                        $"DeleteSlideNumber {delNum} is out of range (1..{slideIds.Count}).");
                }

                var targetSlideId = slideIds[delNum - 1];
                var relId = targetSlideId.RelationshipId?.Value;
                targetSlideId.Remove();

                if (!string.IsNullOrEmpty(relId) && presPart.GetPartById(relId) is SlidePart delPart)
                {
                    if (delPart.NotesSlidePart is not null)
                    {
                        delPart.DeletePart(delPart.NotesSlidePart);
                    }
                    presPart.DeletePart(delPart);
                }
                break;
            }
            default:
                throw new ArgumentException($"Unsupported ppt_manage_slides action '{request.Action}'.");
        }

        presentation.Save();

        var (cx, cy) = GetSlideSizeEmu(presentation);
        var updatedParts = GetOrderedSlideParts(presPart);
        var summaries = new List<PptSlideSummary>();
        for (var i = 0; i < updatedParts.Count; i++)
        {
            var detail = BuildSlideDetail(updatedParts[i], i + 1, cx, cy);
            summaries.Add(new PptSlideSummary(
                detail.SlideId,
                detail.SlideNumber,
                detail.Title,
                detail.Shapes.Count,
                detail.Shapes.Count(s => s.Kind == "table"),
                !string.IsNullOrWhiteSpace(detail.Notes),
                detail.LayoutWarnings.Count));
        }

        return new PptManageSlidesResult(action, updatedParts.Count, summaries);
    }

    public static void CreateDefaultSampleDeck(string outputPath)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(outputPath));
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        using var doc = PresentationDocument.Create(outputPath, PresentationDocumentType.Presentation);
        var presPart = doc.AddPresentationPart();
        presPart.Presentation = new P.Presentation();

        var slideMasterPart = presPart.AddNewPart<SlideMasterPart>();
        var slideLayoutPart = slideMasterPart.AddNewPart<SlideLayoutPart>();
        var themePart = slideMasterPart.AddNewPart<ThemePart>();
        themePart.Theme = BuildMinimalTheme();
        themePart.Theme.Save();

        slideLayoutPart.SlideLayout = new P.SlideLayout(
            new P.CommonSlideData(CreateEmptyShapeTree()) { Name = "Blank" },
            new P.ColorMapOverride(new A.MasterColorMapping()))
        {
            Type = P.SlideLayoutValues.Blank
        };
        slideLayoutPart.AddPart(slideMasterPart);
        slideLayoutPart.SlideLayout.Save();

        slideMasterPart.SlideMaster = new P.SlideMaster(
            new P.CommonSlideData(CreateEmptyShapeTree()),
            new P.ColorMap
            {
                Background1 = A.ColorSchemeIndexValues.Light1,
                Text1 = A.ColorSchemeIndexValues.Dark1,
                Background2 = A.ColorSchemeIndexValues.Light2,
                Text2 = A.ColorSchemeIndexValues.Dark2,
                Accent1 = A.ColorSchemeIndexValues.Accent1,
                Accent2 = A.ColorSchemeIndexValues.Accent2,
                Accent3 = A.ColorSchemeIndexValues.Accent3,
                Accent4 = A.ColorSchemeIndexValues.Accent4,
                Accent5 = A.ColorSchemeIndexValues.Accent5,
                Accent6 = A.ColorSchemeIndexValues.Accent6,
                Hyperlink = A.ColorSchemeIndexValues.Hyperlink,
                FollowedHyperlink = A.ColorSchemeIndexValues.FollowedHyperlink
            },
            new P.SlideLayoutIdList(
                new P.SlideLayoutId
                {
                    Id = 2147483649U,
                    RelationshipId = slideMasterPart.GetIdOfPart(slideLayoutPart)
                }));
        slideMasterPart.SlideMaster.Save();

        presPart.Presentation.AppendChild(new P.SlideMasterIdList(
            new P.SlideMasterId
            {
                Id = 2147483648U,
                RelationshipId = presPart.GetIdOfPart(slideMasterPart)
            }));

        var slideIdList = presPart.Presentation.AppendChild(new P.SlideIdList());

        // Slide 1: Cover
        var s1Tree = CreateEmptyShapeTree();
        s1Tree.AppendChild(CreateTextBoxShape(2, "Title", 914_400, 1_371_600, 10_363_200, 1_200_000, "Q4 Business Review", 36, bold: true));
        s1Tree.AppendChild(CreateTextBoxShape(3, "Subtitle", 914_400, 2_850_000, 10_363_200, 900_000, "Regional Revenue Performance & 2027 Outlook", 20, bold: false));
        AddSlideToPresentation(presPart, slideIdList, slideLayoutPart, s1Tree, 256U);

        // Slide 2: Metrics + Table
        var s2Tree = CreateEmptyShapeTree();
        s2Tree.AppendChild(CreateTextBoxShape(2, "Title", 685_800, 457_200, 10_820_400, 800_000, "Regional Revenue Summary", 28, bold: true));
        s2Tree.AppendChild(CreateTextBoxShape(3, "KeyTakeaway", 685_800, 1_450_000, 10_820_400, 900_000, "North region grew 30% QoQ while South region grew 14.3%.", 18, bold: false));
        s2Tree.AppendChild(CreateTableGraphicFrame(4, "RevenueTable", 685_800, 2_600_000, 10_820_400, 2_400_000,
        [
            ["Region", "Q3", "Q4", "Growth"],
            ["North", "1200", "1560", "30.0%"],
            ["South", "980", "1120", "14.3%"]
        ]));
        AddSlideToPresentation(presPart, slideIdList, slideLayoutPart, s2Tree, 257U);

        // Slide 3: Risks & Next Steps
        var s3Tree = CreateEmptyShapeTree();
        s3Tree.AppendChild(CreateTextBoxShape(2, "Title", 685_800, 457_200, 10_820_400, 800_000, "Risks & Action Plan", 28, bold: true));
        s3Tree.AppendChild(CreateTextBoxShape(3, "Body", 685_800, 1_550_000, 10_820_400, 3_600_000,
            "1. Optimize cloud inference cost before Q1 scale-up.\n2. Lock annual pricing tiers with top 5 enterprise accounts.", 18, bold: false));
        var s3Part = AddSlideToPresentation(presPart, slideIdList, slideLayoutPart, s3Tree, 258U);
        UpsertSpeakerNotes(s3Part, "Emphasize Q1 cloud budget guardrails during leadership Q&A.");

        presPart.Presentation.AppendChild(new P.SlideSize
        {
            Cx = (int)DefaultSlideWidthEmu,
            Cy = (int)DefaultSlideHeightEmu,
            Type = P.SlideSizeValues.Custom
        });
        presPart.Presentation.AppendChild(new P.NotesSize
        {
            Cx = (int)DefaultSlideHeightEmu,
            Cy = (int)DefaultSlideWidthEmu
        });

        presPart.Presentation.Save();
    }

    private readonly record struct GroupAffine(double ScaleX, double ScaleY, double OffsetX, double OffsetY)
    {
        public static GroupAffine Identity => new(1.0, 1.0, 0.0, 0.0);

        public (double X, double Y, double W, double H) Map(double x, double y, double w, double h) =>
            (OffsetX + x * ScaleX, OffsetY + y * ScaleY, w * ScaleX, h * ScaleY);

        public GroupAffine ComposeChild(A.TransformGroup? grpXfrm)
        {
            if (grpXfrm is null) return this;
            var gx = grpXfrm.Offset?.X?.Value ?? 0L;
            var gy = grpXfrm.Offset?.Y?.Value ?? 0L;
            var gw = grpXfrm.Extents?.Cx?.Value ?? 0L;
            var gh = grpXfrm.Extents?.Cy?.Value ?? 0L;
            var chx = grpXfrm.ChildOffset?.X?.Value ?? 0L;
            var chy = grpXfrm.ChildOffset?.Y?.Value ?? 0L;
            var chw = grpXfrm.ChildExtents?.Cx?.Value ?? 0L;
            var chh = grpXfrm.ChildExtents?.Cy?.Value ?? 0L;

            if (gw <= 0 || gh <= 0 || chw <= 0 || chh <= 0) return this;

            var sx = (double)gw / chw;
            var sy = (double)gh / chh;
            var ox = gx - chx * sx;
            var oy = gy - chy * sy;

            return new GroupAffine(
                ScaleX * sx,
                ScaleY * sy,
                OffsetX + ox * ScaleX,
                OffsetY + oy * ScaleY);
        }
    }

    private static PptSlideDetail BuildSlideDetail(SlidePart slidePart, int slideNumber, long cx, long cy)
    {
        var slideId = $"s{slideNumber:D2}";
        var shapeTree = slidePart.Slide?.CommonSlideData?.ShapeTree;
        var shapes = new List<PptShapeRecord>();

        if (shapeTree is not null)
        {
            var shIndex = 0;
            var tblIndex = 0;
            CollectElementsRecursive(slidePart, slideId, shapeTree.ChildElements, GroupAffine.Identity, cx, cy, ref shIndex, ref tblIndex, shapes);
        }

        var (bgColorHex, bgImagePath) = ExtractSlideBackground(slidePart);

        var title = shapes
            .Where(s => s.Kind == "textbox" && !string.IsNullOrWhiteSpace(s.Text))
            .OrderBy(s => s.BBox.Y0)
            .Select(s => s.Text.Split('\n')[0].Trim())
            .FirstOrDefault() ?? $"第 {slideNumber} 页";

        var notes = ExtractSpeakerNotes(slidePart);
        var slideWidthPt = Math.Round(cx / EmuPerPoint, 2);
        var slideHeightPt = Math.Round(cy / EmuPerPoint, 2);
        var warnings = AnalyzeSlideLayout(slideId, slideNumber, slideWidthPt, slideHeightPt, shapes);

        return new PptSlideDetail(
            slideId,
            slideNumber,
            slideWidthPt,
            slideHeightPt,
            title,
            notes,
            shapes,
            warnings,
            bgColorHex,
            bgImagePath);
    }

    private static void CollectElementsRecursive(
        SlidePart slidePart,
        string slideId,
        OpenXmlElementList elements,
        GroupAffine affine,
        long cx,
        long cy,
        ref int shIndex,
        ref int tblIndex,
        List<PptShapeRecord> shapes)
    {
        foreach (var child in elements)
        {
            if (child is P.Shape shape)
            {
                shIndex++;
                var id = $"{slideId}_sh{shIndex:D3}";
                var name = shape.NonVisualShapeProperties?.NonVisualDrawingProperties?.Name?.Value ?? $"Shape {shIndex}";
                var bbox = ExtractBBoxMapped(shape.ShapeProperties?.Transform2D, affine, cx, cy);
                var text = ExtractTextBodyPlainText(shape.TextBody);
                var (fontPt, bold) = ExtractFontInfo(shape.TextBody);
                var fillHex = shape.ShapeProperties?.GetFirstChild<A.SolidFill>()?.RgbColorModelHex?.Val?.Value;
                var textColorHex = ExtractTextColorHex(shape.TextBody);
                var textAlign = ExtractTextAlign(shape.TextBody);
                var shapeBlipEmbed = shape.ShapeProperties?.GetFirstChild<A.BlipFill>()?.Blip?.Embed?.Value;
                var imgPath = ResolveMediaPartPath(slidePart, shapeBlipEmbed);

                shapes.Add(new PptShapeRecord(
                    id,
                    name,
                    !string.IsNullOrEmpty(imgPath) && string.IsNullOrWhiteSpace(text) ? "picture" : "textbox",
                    bbox,
                    text,
                    fontPt,
                    bold,
                    fillHex,
                    ComputeShortHash(text),
                    TableRows: null,
                    ImagePath: imgPath,
                    TextColorHex: textColorHex,
                    TextAlign: textAlign));
            }
            else if (child is P.GraphicFrame gf)
            {
                var table = gf.Descendants<A.Table>().FirstOrDefault();
                if (table is null) continue;

                tblIndex++;
                var id = $"{slideId}_tbl{tblIndex:D3}";
                var name = gf.NonVisualGraphicFrameProperties?.NonVisualDrawingProperties?.Name?.Value ?? $"Table {tblIndex}";
                var bbox = ExtractBBoxMapped(gf.Transform, affine, cx, cy);

                var rows = new List<IReadOnlyList<string>>();
                foreach (var tr in table.Elements<A.TableRow>())
                {
                    var cells = tr.Elements<A.TableCell>()
                        .Select(tc => ExtractDrawingText(tc.TextBody))
                        .ToList();
                    rows.Add(cells);
                }

                var flatText = string.Join('\n', rows.Select(r => string.Join(" | ", r)));
                shapes.Add(new PptShapeRecord(
                    id,
                    name,
                    "table",
                    bbox,
                    flatText,
                    12.0,
                    false,
                    null,
                    ComputeShortHash(flatText),
                    rows));
            }
            else if (child is P.Picture pic)
            {
                shIndex++;
                var id = $"{slideId}_pic{shIndex:D3}";
                var name = pic.NonVisualPictureProperties?.NonVisualDrawingProperties?.Name?.Value ?? $"Picture {shIndex}";
                var bbox = ExtractBBoxMapped(pic.ShapeProperties?.Transform2D, affine, cx, cy);
                var embedId = pic.BlipFill?.Blip?.Embed?.Value;
                var imgPath = ResolveMediaPartPath(slidePart, embedId);
                shapes.Add(new PptShapeRecord(
                    id,
                    name,
                    "picture",
                    bbox,
                    string.Empty,
                    0,
                    false,
                    null,
                    ComputeShortHash(name),
                    TableRows: null,
                    ImagePath: imgPath));
            }
            else if (child is P.GroupShape group)
            {
                var nextAffine = affine.ComposeChild(group.GroupShapeProperties?.TransformGroup);
                CollectElementsRecursive(slidePart, slideId, group.ChildElements, nextAffine, cx, cy, ref shIndex, ref tblIndex, shapes);
            }
        }
    }

    private static NormalizedBBox ExtractBBoxMapped(A.Transform2D? xfrm, GroupAffine affine, long slideCx, long slideCy)
    {
        if (xfrm is null || slideCx <= 0 || slideCy <= 0) return new NormalizedBBox(0, 0, 0, 0);
        var x = xfrm.Offset?.X?.Value ?? 0L;
        var y = xfrm.Offset?.Y?.Value ?? 0L;
        var w = xfrm.Extents?.Cx?.Value ?? 0L;
        var h = xfrm.Extents?.Cy?.Value ?? 0L;
        var (mx, my, mw, mh) = affine.Map(x, y, w, h);
        return ToNormalized((long)Math.Round(mx), (long)Math.Round(my), (long)Math.Round(mw), (long)Math.Round(mh), slideCx, slideCy);
    }

    private static NormalizedBBox ExtractBBoxMapped(P.Transform? xfrm, GroupAffine affine, long slideCx, long slideCy)
    {
        if (xfrm is null || slideCx <= 0 || slideCy <= 0) return new NormalizedBBox(0, 0, 0, 0);
        var x = xfrm.Offset?.X?.Value ?? 0L;
        var y = xfrm.Offset?.Y?.Value ?? 0L;
        var w = xfrm.Extents?.Cx?.Value ?? 0L;
        var h = xfrm.Extents?.Cy?.Value ?? 0L;
        var (mx, my, mw, mh) = affine.Map(x, y, w, h);
        return ToNormalized((long)Math.Round(mx), (long)Math.Round(my), (long)Math.Round(mw), (long)Math.Round(mh), slideCx, slideCy);
    }

    private static string? ResolveMediaPartPath(OpenXmlPartContainer container, string? relId)
    {
        if (string.IsNullOrWhiteSpace(relId)) return null;
        try
        {
            if (container.TryGetPartById(relId, out var part) && part is ImagePart)
            {
                var rawUri = part.Uri.OriginalString.TrimStart('/');
                if (rawUri.StartsWith("ppt/media/", StringComparison.OrdinalIgnoreCase))
                {
                    return rawUri;
                }
            }
        }
        catch
        {
            // Ignore malformed relationship references
        }
        return null;
    }

    private static (string? ColorHex, string? ImagePath) ExtractSlideBackground(SlidePart slidePart)
    {
        var bg = slidePart.Slide?.CommonSlideData?.Background;
        var res = ExtractBackgroundFromElement(slidePart, bg);
        if (res.ColorHex is not null || res.ImagePath is not null) return res;

        if (slidePart.SlideLayoutPart is not null)
        {
            var layoutRes = ExtractBackgroundFromElement(slidePart.SlideLayoutPart, slidePart.SlideLayoutPart.SlideLayout?.CommonSlideData?.Background);
            if (layoutRes.ColorHex is not null || layoutRes.ImagePath is not null) return layoutRes;
        }

        var masterPart = slidePart.SlideLayoutPart?.SlideMasterPart;
        if (masterPart is not null)
        {
            var masterRes = ExtractBackgroundFromElement(masterPart, masterPart.SlideMaster?.CommonSlideData?.Background);
            if (masterRes.ColorHex is not null || masterRes.ImagePath is not null) return masterRes;
        }

        return (null, null);
    }

    private static (string? ColorHex, string? ImagePath) ExtractBackgroundFromElement(OpenXmlPartContainer container, P.Background? bg)
    {
        var props = bg?.BackgroundProperties;
        if (props is null) return (null, null);

        var solid = props.GetFirstChild<A.SolidFill>()?.RgbColorModelHex?.Val?.Value;
        var blipEmbed = props.GetFirstChild<A.BlipFill>()?.Blip?.Embed?.Value;
        var imgPath = ResolveMediaPartPath(container, blipEmbed);
        return (solid, imgPath);
    }

    private static string? ExtractTextColorHex(P.TextBody? textBody)
    {
        if (textBody is null) return null;
        foreach (var run in textBody.Descendants<A.Run>())
        {
            var hex = run.RunProperties?.GetFirstChild<A.SolidFill>()?.RgbColorModelHex?.Val?.Value;
            if (!string.IsNullOrWhiteSpace(hex)) return hex;
        }
        return null;
    }

    private static string? ExtractTextAlign(P.TextBody? textBody)
    {
        var algn = textBody?.Elements<A.Paragraph>().FirstOrDefault()?.ParagraphProperties?.Alignment?.Value;
        if (algn == A.TextAlignmentTypeValues.Center) return "center";
        if (algn == A.TextAlignmentTypeValues.Right) return "right";
        if (algn == A.TextAlignmentTypeValues.Justified) return "justify";
        return null;
    }

    private static List<PptLayoutWarning> AnalyzeSlideLayout(
        string slideId,
        int slideNumber,
        double slideWidthPt,
        double slideHeightPt,
        IReadOnlyList<PptShapeRecord> shapes)
    {
        var warnings = new List<PptLayoutWarning>();

        foreach (var sh in shapes)
        {
            if (sh.Kind != "textbox") continue;

            var trimmed = sh.Text.Trim();
            if (trimmed.Contains("Click to add", StringComparison.OrdinalIgnoreCase) ||
                trimmed.Contains("单击此处添加", StringComparison.Ordinal))
            {
                warnings.Add(new PptLayoutWarning(
                    slideId, slideNumber, sh.ShapeId, "empty_placeholder", "warning",
                    $"Shape '{sh.ShapeId}' still contains default placeholder text."));
            }

            if (string.IsNullOrWhiteSpace(sh.Text)) continue;

            var boxWidthPt = (sh.BBox.X1 - sh.BBox.X0) * slideWidthPt;
            var boxHeightPt = (sh.BBox.Y1 - sh.BBox.Y0) * slideHeightPt;
            if (boxWidthPt <= 20 || boxHeightPt <= 10) continue;

            var usableW = Math.Max(20.0, boxWidthPt - 4.0);
            var usableH = Math.Max(10.0, boxHeightPt);
            var fontPt = sh.FontSizePt > 0 ? sh.FontSizePt : 18.0;

            var totalLines = 0;
            foreach (var rawLine in sh.Text.Split('\n'))
            {
                if (rawLine.Length == 0)
                {
                    totalLines += 1;
                    continue;
                }

                double lineWidthPt = 0;
                foreach (var ch in rawLine)
                {
                    lineWidthPt += ch > 127 ? fontPt * 1.02 : fontPt * 0.56;
                }
                totalLines += Math.Max(1, (int)Math.Ceiling(lineWidthPt / usableW));
            }

            var estimatedHeightPt = totalLines * fontPt * 1.28;
            var hasSolidFill = !string.IsNullOrWhiteSpace(sh.FillHex);
            var estimatedBottomPt = sh.BBox.Y0 * slideHeightPt + estimatedHeightPt;
            var overflowsCard = hasSolidFill && estimatedHeightPt > usableH * 1.18;
            var overflowsSlideBottom = estimatedBottomPt > slideHeightPt + 6.0;

            if (overflowsCard || overflowsSlideBottom)
            {
                warnings.Add(new PptLayoutWarning(
                    slideId,
                    slideNumber,
                    sh.ShapeId,
                    "text_overflow",
                    "warning",
                    overflowsSlideBottom
                        ? $"文字预计底部（{Math.Round(estimatedBottomPt, 1)}pt）超出幻灯片高度（{Math.Round(slideHeightPt, 1)}pt），建议精简文字或调小字号。"
                        : $"文字预计高度（{Math.Round(estimatedHeightPt, 1)}pt）超出色块高度（{Math.Round(usableH, 1)}pt），建议精简文字或调小字号。"));
            }
        }

        // Pairwise overlap check for content-bearing shapes only (ignore decorative background shapes)
        var checkShapes = shapes
            .Where(s =>
            {
                if (s.Kind != "table" && string.IsNullOrWhiteSpace(s.Text)) return false;
                var area = (s.BBox.X1 - s.BBox.X0) * (s.BBox.Y1 - s.BBox.Y0);
                return area > 0.002 && area < 0.85;
            })
            .ToList();

        for (var i = 0; i < checkShapes.Count; i++)
        {
            for (var j = i + 1; j < checkShapes.Count; j++)
            {
                var a = checkShapes[i];
                var b = checkShapes[j];
                var ix = Math.Max(0, Math.Min(a.BBox.X1, b.BBox.X1) - Math.Max(a.BBox.X0, b.BBox.X0));
                var iy = Math.Max(0, Math.Min(a.BBox.Y1, b.BBox.Y1) - Math.Max(a.BBox.Y0, b.BBox.Y0));
                var interArea = ix * iy;
                if (interArea <= 0) continue;

                var minArea = Math.Min(
                    (a.BBox.X1 - a.BBox.X0) * (a.BBox.Y1 - a.BBox.Y0),
                    (b.BBox.X1 - b.BBox.X0) * (b.BBox.Y1 - b.BBox.Y0));

                if (minArea > 0 && interArea / minArea > 0.20)
                {
                    warnings.Add(new PptLayoutWarning(
                        slideId,
                        slideNumber,
                        b.ShapeId,
                        "shape_overlap",
                        "warning",
                        $"Shape '{b.ShapeId}' overlaps significantly with '{a.ShapeId}'."));
                }
            }
        }

        return warnings;
    }

    private static P.Shape? LocateShapeById(P.ShapeTree shapeTree, string slideId, string targetShapeId)
    {
        var shIndex = 0;
        foreach (var child in shapeTree.ChildElements)
        {
            if (child is P.Shape shape)
            {
                shIndex++;
                if ($"{slideId}_sh{shIndex:D3}".Equals(targetShapeId, StringComparison.Ordinal))
                {
                    return shape;
                }
            }
            else if (child is P.Picture)
            {
                shIndex++;
            }
        }
        return null;
    }

    private static void UpdateShapeText(P.Shape shape, string newText, double? fontSizePt, bool? bold)
    {
        var textBody = shape.TextBody;
        if (textBody is null)
        {
            textBody = new P.TextBody(new A.BodyProperties(), new A.ListStyle());
            shape.AppendChild(textBody);
        }

        var templateRPr = textBody.Descendants<A.RunProperties>().FirstOrDefault()?.CloneNode(true) as A.RunProperties;
        textBody.RemoveAllChildren<A.Paragraph>();

        var lines = newText.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        foreach (var line in lines)
        {
            var rPr = templateRPr?.CloneNode(true) as A.RunProperties ?? new A.RunProperties { Language = "en-US" };
            if (fontSizePt.HasValue)
            {
                rPr.FontSize = (int)Math.Round(Math.Clamp(fontSizePt.Value, 6, 144) * 100);
            }
            if (bold.HasValue)
            {
                rPr.Bold = bold.Value;
            }

            textBody.AppendChild(new A.Paragraph(new A.Run(rPr, new A.Text(line))));
        }
    }

    private static void UpdateTableCellText(
        P.ShapeTree shapeTree,
        int tableIndex1Based,
        int rowIndex1Based,
        int colIndex1Based,
        string newText,
        double? fontSizePt,
        bool? bold)
    {
        var tables = shapeTree.Elements<P.GraphicFrame>()
            .Select(gf => gf.Descendants<A.Table>().FirstOrDefault())
            .Where(t => t is not null)
            .Cast<A.Table>()
            .ToList();

        if (tableIndex1Based < 1 || tableIndex1Based > tables.Count)
        {
            throw new KeyNotFoundException($"Table index {tableIndex1Based} not found on slide.");
        }

        var rows = tables[tableIndex1Based - 1].Elements<A.TableRow>().ToList();
        if (rowIndex1Based < 1 || rowIndex1Based > rows.Count)
        {
            throw new KeyNotFoundException($"Row index {rowIndex1Based} not found in table {tableIndex1Based}.");
        }

        var cells = rows[rowIndex1Based - 1].Elements<A.TableCell>().ToList();
        if (colIndex1Based < 1 || colIndex1Based > cells.Count)
        {
            throw new KeyNotFoundException($"Column index {colIndex1Based} not found in row {rowIndex1Based}.");
        }

        var cell = cells[colIndex1Based - 1];
        var tb = cell.TextBody ?? cell.AppendChild(new A.TextBody(new A.BodyProperties(), new A.ListStyle()));
        var templateRPr = tb.Descendants<A.RunProperties>().FirstOrDefault()?.CloneNode(true) as A.RunProperties;
        tb.RemoveAllChildren<A.Paragraph>();

        var rPr = templateRPr ?? new A.RunProperties { Language = "en-US", FontSize = 1200 };
        if (fontSizePt.HasValue) rPr.FontSize = (int)Math.Round(Math.Clamp(fontSizePt.Value, 6, 144) * 100);
        if (bold.HasValue) rPr.Bold = bold.Value;

        tb.AppendChild(new A.Paragraph(new A.Run(rPr, new A.Text(newText))));
    }

    private static void UpsertSpeakerNotes(SlidePart slidePart, string notesText)
    {
        var notesPart = slidePart.NotesSlidePart;
        if (notesPart is null)
        {
            notesPart = slidePart.AddNewPart<NotesSlidePart>();
            var tree = CreateEmptyShapeTree();
            var bodyShape = CreateTextBoxShape(2, "Notes Placeholder", 685_800, 1_143_000, 5_486_400, 4_572_000, notesText, 12, false);
            bodyShape.NonVisualShapeProperties!.ApplicationNonVisualDrawingProperties!
                .AppendChild(new P.PlaceholderShape { Type = P.PlaceholderValues.Body, Index = 1U });
            tree.AppendChild(bodyShape);

            notesPart.NotesSlide = new P.NotesSlide(
                new P.CommonSlideData(tree),
                new P.ColorMapOverride(new A.MasterColorMapping()));
            notesPart.AddPart(slidePart);
            notesPart.NotesSlide.Save();
            return;
        }

        var existingBody = notesPart.NotesSlide?.CommonSlideData?.ShapeTree?
            .Elements<P.Shape>()
            .FirstOrDefault(s => s.NonVisualShapeProperties?.ApplicationNonVisualDrawingProperties?
                .GetFirstChild<P.PlaceholderShape>()?.Type?.Value == P.PlaceholderValues.Body)
            ?? notesPart.NotesSlide?.CommonSlideData?.ShapeTree?.Elements<P.Shape>().FirstOrDefault();

        if (existingBody is not null)
        {
            UpdateShapeText(existingBody, notesText, null, null);
        }

        notesPart.NotesSlide?.Save();
    }

    private static string ExtractSpeakerNotes(SlidePart slidePart)
    {
        var notesSlide = slidePart.NotesSlidePart?.NotesSlide;
        if (notesSlide is null) return string.Empty;

        var bodyShape = notesSlide.CommonSlideData?.ShapeTree?
            .Elements<P.Shape>()
            .FirstOrDefault(s => s.NonVisualShapeProperties?.ApplicationNonVisualDrawingProperties?
                .GetFirstChild<P.PlaceholderShape>()?.Type?.Value == P.PlaceholderValues.Body)
            ?? notesSlide.CommonSlideData?.ShapeTree?.Elements<P.Shape>().FirstOrDefault();

        return ExtractTextBodyPlainText(bodyShape?.TextBody);
    }

    private static SlidePart AddSlideToPresentation(
        PresentationPart presPart,
        P.SlideIdList slideIdList,
        SlideLayoutPart slideLayoutPart,
        P.ShapeTree shapeTree,
        uint slideIdValue)
    {
        var slidePart = presPart.AddNewPart<SlidePart>();
        slidePart.Slide = new P.Slide(
            new P.CommonSlideData(shapeTree),
            new P.ColorMapOverride(new A.MasterColorMapping()));
        slidePart.AddPart(slideLayoutPart);
        slidePart.Slide.Save();

        slideIdList.AppendChild(new P.SlideId
        {
            Id = slideIdValue,
            RelationshipId = presPart.GetIdOfPart(slidePart)
        });

        return slidePart;
    }

    private static P.ShapeTree CreateEmptyShapeTree() =>
        new(
            new P.NonVisualGroupShapeProperties(
                new P.NonVisualDrawingProperties { Id = 1U, Name = string.Empty },
                new P.NonVisualGroupShapeDrawingProperties(),
                new P.ApplicationNonVisualDrawingProperties()),
            new P.GroupShapeProperties(new A.TransformGroup()));

    private static P.Shape CreateTextBoxShape(
        uint id,
        string name,
        long x,
        long y,
        long cx,
        long cy,
        string text,
        double fontSizePt,
        bool bold)
    {
        var textBody = new P.TextBody(new A.BodyProperties(), new A.ListStyle());
        foreach (var line in text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
        {
            textBody.AppendChild(new A.Paragraph(
                new A.Run(
                    new A.RunProperties
                    {
                        Language = "en-US",
                        FontSize = (int)Math.Round(fontSizePt * 100),
                        Bold = bold
                    },
                    new A.Text(line))));
        }

        return new P.Shape(
            new P.NonVisualShapeProperties(
                new P.NonVisualDrawingProperties { Id = id, Name = name },
                new P.NonVisualShapeDrawingProperties(new A.ShapeLocks { NoGrouping = true }),
                new P.ApplicationNonVisualDrawingProperties()),
            new P.ShapeProperties(
                new A.Transform2D(
                    new A.Offset { X = x, Y = y },
                    new A.Extents { Cx = cx, Cy = cy }),
                new A.PresetGeometry(new A.AdjustValueList()) { Preset = A.ShapeTypeValues.Rectangle }),
            textBody);
    }

    private static P.GraphicFrame CreateTableGraphicFrame(
        uint id,
        string name,
        long x,
        long y,
        long cx,
        long cy,
        string[][] rows)
    {
        var colCount = rows.Length > 0 ? rows[0].Length : 1;
        var colWidth = cx / Math.Max(1, colCount);
        var rowHeight = cy / Math.Max(1, rows.Length);

        var tableGrid = new A.TableGrid();
        for (var c = 0; c < colCount; c++)
        {
            tableGrid.AppendChild(new A.GridColumn { Width = colWidth });
        }

        var table = new A.Table(new A.TableProperties { FirstRow = true, BandRow = true }, tableGrid);
        for (var r = 0; r < rows.Length; r++)
        {
            var tr = new A.TableRow { Height = rowHeight };
            for (var c = 0; c < colCount; c++)
            {
                var text = c < rows[r].Length ? rows[r][c] : string.Empty;
                tr.AppendChild(new A.TableCell(
                    new A.TextBody(
                        new A.BodyProperties(),
                        new A.ListStyle(),
                        new A.Paragraph(
                            new A.Run(
                                new A.RunProperties { Language = "en-US", FontSize = 1400, Bold = r == 0 },
                                new A.Text(text)))),
                    new A.TableCellProperties()));
            }
            table.AppendChild(tr);
        }

        return new P.GraphicFrame(
            new P.NonVisualGraphicFrameProperties(
                new P.NonVisualDrawingProperties { Id = id, Name = name },
                new P.NonVisualGraphicFrameDrawingProperties(new A.GraphicFrameLocks { NoGrouping = true }),
                new P.ApplicationNonVisualDrawingProperties()),
            new P.Transform(
                new A.Offset { X = x, Y = y },
                new A.Extents { Cx = cx, Cy = cy }),
            new A.Graphic(
                new A.GraphicData(table)
                {
                    Uri = "http://schemas.openxmlformats.org/drawingml/2006/table"
                }));
    }

    private static A.Theme BuildMinimalTheme()
    {
        return new A.Theme(
            new A.ThemeElements(
                new A.ColorScheme(
                    new A.Dark1Color(new A.SystemColor { Val = A.SystemColorValues.WindowText, LastColor = "000000" }),
                    new A.Light1Color(new A.SystemColor { Val = A.SystemColorValues.Window, LastColor = "FFFFFF" }),
                    new A.Dark2Color(new A.RgbColorModelHex { Val = "1E293B" }),
                    new A.Light2Color(new A.RgbColorModelHex { Val = "F8FAFC" }),
                    new A.Accent1Color(new A.RgbColorModelHex { Val = "2563EB" }),
                    new A.Accent2Color(new A.RgbColorModelHex { Val = "059669" }),
                    new A.Accent3Color(new A.RgbColorModelHex { Val = "D97706" }),
                    new A.Accent4Color(new A.RgbColorModelHex { Val = "7C3AED" }),
                    new A.Accent5Color(new A.RgbColorModelHex { Val = "0891B2" }),
                    new A.Accent6Color(new A.RgbColorModelHex { Val = "DC2626" }),
                    new A.Hyperlink(new A.RgbColorModelHex { Val = "2563EB" }),
                    new A.FollowedHyperlinkColor(new A.RgbColorModelHex { Val = "6D28D9" }))
                { Name = "StudioTheme" },
                new A.FontScheme(
                    new A.MajorFont(
                        new A.LatinFont { Typeface = "Calibri" },
                        new A.EastAsianFont { Typeface = string.Empty },
                        new A.ComplexScriptFont { Typeface = string.Empty }),
                    new A.MinorFont(
                        new A.LatinFont { Typeface = "Calibri" },
                        new A.EastAsianFont { Typeface = string.Empty },
                        new A.ComplexScriptFont { Typeface = string.Empty }))
                { Name = "StudioFonts" },
                new A.FormatScheme(
                    new A.FillStyleList(
                        new A.SolidFill(new A.SchemeColor { Val = A.SchemeColorValues.PhColor }),
                        new A.SolidFill(new A.SchemeColor { Val = A.SchemeColorValues.PhColor }),
                        new A.SolidFill(new A.SchemeColor { Val = A.SchemeColorValues.PhColor })),
                    new A.LineStyleList(
                        new A.Outline(new A.SolidFill(new A.SchemeColor { Val = A.SchemeColorValues.PhColor })) { Width = 12700 },
                        new A.Outline(new A.SolidFill(new A.SchemeColor { Val = A.SchemeColorValues.PhColor })) { Width = 12700 },
                        new A.Outline(new A.SolidFill(new A.SchemeColor { Val = A.SchemeColorValues.PhColor })) { Width = 12700 }),
                    new A.EffectStyleList(
                        new A.EffectStyle(new A.EffectList()),
                        new A.EffectStyle(new A.EffectList()),
                        new A.EffectStyle(new A.EffectList())),
                    new A.BackgroundFillStyleList(
                        new A.SolidFill(new A.SchemeColor { Val = A.SchemeColorValues.PhColor }),
                        new A.SolidFill(new A.SchemeColor { Val = A.SchemeColorValues.PhColor }),
                        new A.SolidFill(new A.SchemeColor { Val = A.SchemeColorValues.PhColor })))
                { Name = "StudioFormats" }),
            new A.ObjectDefaults())
        { Name = "StudioTheme" };
    }

    private static List<SlidePart> GetOrderedSlideParts(PresentationPart presPart)
    {
        var result = new List<SlidePart>();
        var slideIdList = presPart.Presentation?.SlideIdList;
        if (slideIdList is null) return result;

        foreach (var sid in slideIdList.Elements<P.SlideId>())
        {
            var relId = sid.RelationshipId?.Value;
            if (!string.IsNullOrEmpty(relId) && presPart.GetPartById(relId) is SlidePart sp)
            {
                result.Add(sp);
            }
        }
        return result;
    }

    private static (long Cx, long Cy) GetSlideSizeEmu(P.Presentation presentation)
    {
        var size = presentation.SlideSize;
        var cx = size?.Cx?.Value > 0 ? (long)size.Cx.Value : DefaultSlideWidthEmu;
        var cy = size?.Cy?.Value > 0 ? (long)size.Cy.Value : DefaultSlideHeightEmu;
        return (cx, cy);
    }

    private static NormalizedBBox ExtractBBox(A.Transform2D? xfrm, long slideCx, long slideCy)
    {
        if (xfrm?.Offset is null || xfrm.Extents is null)
        {
            return new NormalizedBBox(0, 0, 0, 0);
        }

        return ToNormalized(xfrm.Offset.X?.Value ?? 0, xfrm.Offset.Y?.Value ?? 0, xfrm.Extents.Cx?.Value ?? 0, xfrm.Extents.Cy?.Value ?? 0, slideCx, slideCy);
    }

    private static NormalizedBBox ExtractBBox(P.Transform? xfrm, long slideCx, long slideCy)
    {
        if (xfrm?.Offset is null || xfrm.Extents is null)
        {
            return new NormalizedBBox(0, 0, 0, 0);
        }

        return ToNormalized(xfrm.Offset.X?.Value ?? 0, xfrm.Offset.Y?.Value ?? 0, xfrm.Extents.Cx?.Value ?? 0, xfrm.Extents.Cy?.Value ?? 0, slideCx, slideCy);
    }

    private static NormalizedBBox ToNormalized(long x, long y, long w, long h, long slideCx, long slideCy)
    {
        var x0 = Math.Round(Math.Clamp((double)x / slideCx, 0, 1), 4);
        var y0 = Math.Round(Math.Clamp((double)y / slideCy, 0, 1), 4);
        var x1 = Math.Round(Math.Clamp((double)(x + w) / slideCx, 0, 1), 4);
        var y1 = Math.Round(Math.Clamp((double)(y + h) / slideCy, 0, 1), 4);
        return new NormalizedBBox(Math.Min(x0, x1), Math.Min(y0, y1), Math.Max(x0, x1), Math.Max(y0, y1));
    }

    private static string ExtractTextBodyPlainText(P.TextBody? textBody)
    {
        if (textBody is null) return string.Empty;
        return string.Join('\n', textBody.Elements<A.Paragraph>()
            .Select(p => string.Concat(p.Descendants<A.Text>().Select(t => t.Text))));
    }

    private static string ExtractDrawingText(A.TextBody? textBody)
    {
        if (textBody is null) return string.Empty;
        return string.Join('\n', textBody.Elements<A.Paragraph>()
            .Select(p => string.Concat(p.Descendants<A.Text>().Select(t => t.Text))));
    }

    private static (double FontSizePt, bool Bold) ExtractFontInfo(P.TextBody? textBody)
    {
        if (textBody is null) return (18.0, false);
        var firstRPr = textBody.Descendants<A.RunProperties>().FirstOrDefault();
        var fontPt = firstRPr?.FontSize?.Value is int fs && fs > 0 ? Math.Round(fs / 100.0, 1) : 18.0;
        var bold = firstRPr?.Bold?.Value == true;
        return (fontPt, bold);
    }

    private static string FormatAspectRatio(long cx, long cy)
    {
        var ratio = (double)cx / Math.Max(1, cy);
        if (Math.Abs(ratio - 16.0 / 9.0) < 0.05) return "16:9";
        if (Math.Abs(ratio - 4.0 / 3.0) < 0.05) return "4:3";
        return $"{Math.Round(ratio, 2)}:1";
    }

    private static string ComputeShortHash(string text) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..12].ToLowerInvariant();

    private static PresentationPart GetRequiredPresentationPart(PresentationDocument doc) =>
        doc.PresentationPart
        ?? throw new InvalidDataException("Invalid PPTX: missing PresentationPart.");

    private static void EnsureFileExists(string path)
    {
        if (!File.Exists(path))
        {
            throw new FileNotFoundException("PPTX file not found.", path);
        }
    }
}

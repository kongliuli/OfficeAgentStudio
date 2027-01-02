using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Studio.Core.Bridge;
using Studio.Core.GitEngine;
using Studio.Core.Handoff;
using Studio.Core.Workspace;
using Studio.Host.Adapters.Excel;
using Studio.Host.Adapters.Pdf;
using Studio.Host.Adapters.Ppt;
using Studio.Host.Adapters.Word;
using Studio.Host.Workspace;

namespace Studio.Host.Endpoints;

public sealed record WordImportHandoffHttpRequest(
    string WorkspaceId,
    string BranchId,
    string DocumentId,
    HandoffArtifact? Handoff = null,
    string? HandoffJson = null,
    string? AnchorBlockId = null,
    string? Position = "after",
    string? Author = null,
    string? CommitMessage = null);

public sealed record PptImportHandoffHttpRequest(
    string WorkspaceId,
    string BranchId,
    string DocumentId,
    HandoffArtifact? Handoff = null,
    string? HandoffJson = null,
    string? ThemePresetId = null,
    bool IncludeAgenda = true,
    bool IncludeSummary = true,
    bool GenerateNotes = true,
    bool ReplaceExisting = true,
    int MaxSlides = 12,
    string? Author = null,
    string? CommitMessage = null);

public static class CrossProductHandoffEndpoints
{
    public static IEndpointRouteBuilder MapExcelHandoffEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/excel/handoff", async (
            string? documentId,
            string? workspaceId,
            string? branchId,
            string? target,
            string? sheetName,
            WorkspaceStateRegistry state,
            SqliteHotSnapshotEngine hotEngine,
            WorkspaceDocumentCatalog catalog,
            ExcelWorkbookAnalyzer analyzer,
            CancellationToken ct) =>
        {
            try
            {
                var docId = string.IsNullOrWhiteSpace(documentId) ? state.DefaultDocumentId : documentId.Trim();
                string? snapshotJson = null;

                if (!string.IsNullOrWhiteSpace(branchId))
                {
                    var wsId = string.IsNullOrWhiteSpace(workspaceId) ? state.DefaultWorkspaceId : workspaceId.Trim();
                    var headCommit = await hotEngine.GetBranchHeadCommitIdAsync(wsId, branchId.Trim(), ct, docId);
                    if (!string.IsNullOrWhiteSpace(headCommit))
                    {
                        var restored = await hotEngine.ReconstructStateAsync(wsId, headCommit, ct);
                        snapshotJson = restored.SnapshotJson;
                    }
                }

                snapshotJson ??= await catalog.GetExcelUniverJsonAsync(docId, ct);
                if (string.IsNullOrWhiteSpace(snapshotJson))
                {
                    return Results.NotFound(new { error = $"Excel workbook '{docId}' not found." });
                }

                var artifact = BuildExcelHandoffArtifact(docId, snapshotJson, analyzer, target, sheetName);
                return Results.Ok(artifact);
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidDataException or JsonException)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        return app;
    }

    public static IEndpointRouteBuilder MapWordHandoffEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/word/handoff", async (
            string? documentId,
            string? target,
            WordDocumentStore wordStore,
            CancellationToken ct) =>
        {
            try
            {
                var docId = string.IsNullOrWhiteSpace(documentId) ? "report-q4-01" : documentId.Trim();
                var projection = await wordStore.GetProjectionAsync(docId, ct);
                var artifact = BuildWordHandoffArtifact(docId, projection, target);
                return Results.Ok(artifact);
            }
            catch (Exception ex) when (ex is ArgumentException or FileNotFoundException)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        app.MapPost("/api/word/handoff/import", async (
            WordImportHandoffHttpRequest req,
            WordDocumentStore wordStore,
            CanvasRpcBridge bridge,
            CancellationToken ct) =>
        {
            try
            {
                var artifact = ResolveHandoffArtifact(req.Handoff, req.HandoffJson);
                var wsId = string.IsNullOrWhiteSpace(req.WorkspaceId) ? "word-main" : req.WorkspaceId.Trim();
                var brId = string.IsNullOrWhiteSpace(req.BranchId) ? "main" : req.BranchId.Trim();
                var docId = string.IsNullOrWhiteSpace(req.DocumentId) ? "report-q4-01" : req.DocumentId.Trim();
                var author = string.IsNullOrWhiteSpace(req.Author) ? $"handoff:{artifact.SourceProduct}" : req.Author.Trim();
                var position = string.IsNullOrWhiteSpace(req.Position) ? "after" : req.Position.Trim();

                var insertedBlocks = 0;
                WordMutationTrackReceipt? lastTrack = null;

                // 1. Insert top-level H1 heading for the imported handoff artifact
                var (titleRes, titleTrack) = await wordStore.InsertStructureAndTrackAsync(
                    wsId, brId, docId,
                    new WordInsertStructureRequest(
                        Kind: "heading1",
                        AnchorBlockId: req.AnchorBlockId,
                        Position: position,
                        Text: artifact.Title,
                        Author: author),
                    req.CommitMessage ?? $"Import handoff title from {artifact.SourceProduct}",
                    ct);
                insertedBlocks += titleRes.InsertedElements;
                lastTrack = titleTrack;

                // 2. Insert summary paragraph if available
                if (!string.IsNullOrWhiteSpace(artifact.Summary))
                {
                    var (sumRes, sumTrack) = await wordStore.InsertStructureAndTrackAsync(
                        wsId, brId, docId,
                        new WordInsertStructureRequest(
                            Kind: "paragraph",
                            Position: "after",
                            Text: artifact.Summary,
                            Author: author),
                        $"Import handoff summary from {artifact.SourceProduct}",
                        ct);
                    insertedBlocks += sumRes.InsertedElements;
                    lastTrack = sumTrack;
                }

                // 3. Insert sections (heading + bullets + tables)
                var sections = artifact.Sections is { Count: > 0 }
                    ? artifact.Sections
                    : (artifact.Slides ?? []).Select(s => new HandoffSection(
                        Heading: s.Title,
                        Level: 2,
                        Bullets: s.Bullets,
                        Metrics: s.Metrics,
                        Tables: s.Table is not null ? [s.Table] : null,
                        SpeakerNotes: s.SpeakerNotes)).ToList();

                foreach (var sec in sections.Take(12))
                {
                    var headingKind = sec.Level >= 3 ? "heading3" : "heading2";
                    var (hRes, hTrack) = await wordStore.InsertStructureAndTrackAsync(
                        wsId, brId, docId,
                        new WordInsertStructureRequest(Kind: headingKind, Position: "after", Text: sec.Heading, Author: author),
                        $"Import section '{sec.Heading}'",
                        ct);
                    insertedBlocks += hRes.InsertedElements;
                    lastTrack = hTrack;

                    if (!string.IsNullOrWhiteSpace(sec.Summary))
                    {
                        var (pRes, pTrack) = await wordStore.InsertStructureAndTrackAsync(
                            wsId, brId, docId,
                            new WordInsertStructureRequest(Kind: "paragraph", Position: "after", Text: sec.Summary, Author: author),
                            $"Import section summary '{sec.Heading}'",
                            ct);
                        insertedBlocks += pRes.InsertedElements;
                        lastTrack = pTrack;
                    }

                    var combinedBullets = new List<string>();
                    if (sec.Metrics is { Count: > 0 })
                    {
                        foreach (var m in sec.Metrics)
                        {
                            combinedBullets.Add(string.IsNullOrWhiteSpace(m.Caption)
                                ? $"{m.Label}: {m.Value}"
                                : $"{m.Label}: {m.Value} ({m.Caption})");
                        }
                    }
                    if (sec.Bullets is { Count: > 0 })
                    {
                        combinedBullets.AddRange(sec.Bullets.Where(b => !string.IsNullOrWhiteSpace(b)));
                    }

                    if (combinedBullets.Count > 0)
                    {
                        var (bRes, bTrack) = await wordStore.InsertStructureAndTrackAsync(
                            wsId, brId, docId,
                            new WordInsertStructureRequest(Kind: "bullets", Position: "after", Items: combinedBullets.Take(15).ToList(), Author: author),
                            $"Import bullet points for '{sec.Heading}'",
                            ct);
                        insertedBlocks += bRes.InsertedElements;
                        lastTrack = bTrack;
                    }

                    if (sec.Tables is { Count: > 0 })
                    {
                        foreach (var tbl in sec.Tables.Take(3))
                        {
                            if (tbl.Headers.Count == 0) continue;
                            var rows = new List<IReadOnlyList<string>> { tbl.Headers };
                            rows.AddRange(tbl.Rows.Take(15));
                            var (tRes, tTrack) = await wordStore.InsertStructureAndTrackAsync(
                                wsId, brId, docId,
                                new WordInsertStructureRequest(Kind: "table", Position: "after", TableRows: rows, Author: author),
                                $"Import table '{tbl.Title}'",
                                ct);
                            insertedBlocks += tRes.InsertedElements;
                            lastTrack = tTrack;
                        }
                    }
                }

                if (lastTrack is not null)
                {
                    await bridge.TryPushEventAsync(
                        wsId,
                        "word_render_projection",
                        new { documentId = docId, projection = lastTrack.Projection },
                        ct);
                }

                return Results.Ok(new
                {
                    importedFrom = artifact.SourceProduct,
                    sourceDocumentId = artifact.SourceDocumentId,
                    schemaVersion = artifact.SchemaVersion,
                    title = artifact.Title,
                    sectionsImported = sections.Count,
                    insertedElements = insertedBlocks,
                    track = lastTrack
                });
            }
            catch (Exception ex) when (ex is ArgumentException or KeyNotFoundException or InvalidOperationException or FileNotFoundException)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        return app;
    }

    public static IEndpointRouteBuilder MapPdfHandoffEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/pdf/handoff", async (
            string? documentId,
            int? startPage,
            int? endPage,
            bool? stripHiddenText,
            PdfDocumentStore pdfStore,
            CancellationToken ct) =>
        {
            try
            {
                var docId = string.IsNullOrWhiteSpace(documentId) ? "filing-q4-01" : documentId.Trim();
                var layout = await pdfStore.AnalyzeLayoutAndVisionAsync(docId, startPage ?? 1, endPage, stripHiddenText ?? true, ct);
                var markdownRes = await pdfStore.ExtractMarkdownAsync(docId, startPage ?? 1, endPage, stripHiddenText ?? true, ct);
                var artifact = BuildPdfLayoutHandoffArtifact(docId, layout, markdownRes);
                return Results.Ok(artifact);
            }
            catch (Exception ex) when (ex is ArgumentException or FileNotFoundException)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        app.MapPost("/api/pdf/compare/handoff", async (
            PdfCompareHttpRequest req,
            PdfDocumentStore pdfStore,
            CancellationToken ct) =>
        {
            try
            {
                if (string.IsNullOrWhiteSpace(req.BaselineDocumentId) || string.IsNullOrWhiteSpace(req.RevisedDocumentId))
                {
                    return Results.BadRequest(new { error = "Both baselineDocumentId and revisedDocumentId are required." });
                }

                var compare = await pdfStore.CompareDocumentsAsync(
                    req.BaselineDocumentId.Trim(),
                    req.RevisedDocumentId.Trim(),
                    req.StartPage ?? 1,
                    req.EndPage,
                    req.IgnoreWhitespace ?? true,
                    req.IgnoreCase ?? false,
                    ct);
                var artifact = BuildPdfCompareHandoffArtifact(compare);
                return Results.Ok(artifact);
            }
            catch (FileNotFoundException ex)
            {
                return Results.NotFound(new { error = ex.Message });
            }
            catch (Exception ex) when (ex is ArgumentException or ArgumentOutOfRangeException or InvalidDataException)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        return app;
    }

    public static IEndpointRouteBuilder MapPptHandoffEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost("/api/ppt/handoff/import", async (
            PptImportHandoffHttpRequest req,
            PptDocumentStore pptStore,
            CanvasRpcBridge bridge,
            CancellationToken ct) =>
        {
            try
            {
                var artifact = ResolveHandoffArtifact(req.Handoff, req.HandoffJson);
                var markdownSource = HandoffSerializer.ToMarkdown(artifact);

                var wsId = string.IsNullOrWhiteSpace(req.WorkspaceId) ? "ppt-main" : req.WorkspaceId.Trim();
                var brId = string.IsNullOrWhiteSpace(req.BranchId) ? "main" : req.BranchId.Trim();
                var docId = string.IsNullOrWhiteSpace(req.DocumentId) ? "deck-q4-01" : req.DocumentId.Trim();

                var (result, track) = await pptStore.GenerateDeckFromOutlineAndTrackAsync(
                    wsId,
                    brId,
                    docId,
                    new PptGenerateDeckFromOutlineRequest(
                        SourceText: markdownSource,
                        DeckTitle: artifact.Title,
                        Subtitle: artifact.Subtitle ?? artifact.Summary,
                        ThemePresetId: req.ThemePresetId,
                        IncludeAgenda: req.IncludeAgenda,
                        IncludeSummary: req.IncludeSummary,
                        GenerateNotes: req.GenerateNotes,
                        ReplaceExisting: req.ReplaceExisting,
                        MaxSlides: req.MaxSlides,
                        Author: string.IsNullOrWhiteSpace(req.Author) ? $"handoff:{artifact.SourceProduct}" : req.Author.Trim()),
                    req.CommitMessage ?? $"Import deck from {artifact.SourceProduct} handoff ({artifact.SourceDocumentId})",
                    ct);

                await bridge.TryPushEventAsync(
                    wsId,
                    "ppt_render_deck",
                    new { documentId = docId, projection = track.Projection, focusSlide = 1 },
                    ct);

                return Results.Ok(new
                {
                    importedFrom = artifact.SourceProduct,
                    sourceDocumentId = artifact.SourceDocumentId,
                    schemaVersion = artifact.SchemaVersion,
                    result,
                    track
                });
            }
            catch (Exception ex) when (ex is ArgumentException or ArgumentOutOfRangeException or KeyNotFoundException or InvalidOperationException)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        return app;
    }

    public static HandoffArtifact ResolveHandoffArtifact(HandoffArtifact? artifact, string? handoffJson)
    {
        if (artifact is not null)
        {
            var validation = HandoffSerializer.Validate(artifact);
            if (!validation.IsValid)
            {
                throw new ArgumentException($"Invalid Handoff artifact: {string.Join("; ", validation.Errors)}");
            }
            return artifact;
        }

        if (!string.IsNullOrWhiteSpace(handoffJson))
        {
            if (HandoffSerializer.TryParseHandoffJson(handoffJson, out var parsed, out var err) && parsed is not null)
            {
                return parsed;
            }
            throw new ArgumentException(err ?? "Provided handoffJson is not a valid HandoffArtifact v1.0 JSON payload.");
        }

        throw new ArgumentException("Either 'handoff' object or 'handoffJson' string must be provided.");
    }

    public static HandoffArtifact BuildExcelHandoffArtifact(
        string documentId,
        string snapshotJson,
        ExcelWorkbookAnalyzer analyzer,
        string? target,
        string? sheetFilter)
    {
        var root = JsonNode.Parse(snapshotJson)?.AsObject()
            ?? throw new InvalidDataException("Excel snapshot JSON is not a valid JSON object.");

        var workbookName = root["name"]?.GetValue<string>();
        var title = string.IsNullOrWhiteSpace(workbookName) ? $"Workbook Summary: {documentId}" : workbookName.Trim();
        var sheetsObj = root["sheets"]?.AsObject() ?? new JsonObject();

        var crossRef = analyzer.AnalyzeCrossSheetReferences(snapshotJson, includeCellGraph: false);
        var formulaCount = crossRef["summary"]?["formulaCells"]?.GetValue<int>() ?? 0;
        var brokenCount = crossRef["summary"]?["brokenReferences"]?.GetValue<int>() ?? 0;

        var sections = new List<HandoffSection>();
        var slides = new List<HandoffSlide>();
        var allTables = new List<HandoffTable>();
        var topMetrics = new List<HandoffMetric>();

        var sheetCount = 0;
        var totalDataRows = 0;

        foreach (var kv in sheetsObj)
        {
            if (kv.Value is not JsonObject sheetObj) continue;
            var sName = sheetObj["name"]?.GetValue<string>() ?? kv.Key;
            if (!string.IsNullOrWhiteSpace(sheetFilter) &&
                !string.Equals(sName, sheetFilter.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            sheetCount++;
            var cellData = sheetObj["cellData"]?.AsObject();
            var (headers, rows, numericSums, nonEmptyCells) = ExtractSheetMatrix(cellData);
            totalDataRows += rows.Count;

            var sheetMetrics = new List<HandoffMetric>
            {
                new("Rows", rows.Count.ToString(CultureInfo.InvariantCulture), sName),
                new("Columns", headers.Count.ToString(CultureInfo.InvariantCulture), sName),
                new("Non-Empty Cells", nonEmptyCells.ToString(CultureInfo.InvariantCulture), sName)
            };

            foreach (var (colName, sumVal) in numericSums.Take(3))
            {
                sheetMetrics.Add(new HandoffMetric(
                    Label: $"{colName} Total",
                    Value: FormatNumber(sumVal),
                    Caption: sName));
            }

            var table = headers.Count > 0
                ? new HandoffTable(
                    Title: $"{sName} Data Preview",
                    Headers: headers,
                    Rows: rows.Take(12).ToList(),
                    SourceSheet: sName)
                : null;
            if (table is not null)
            {
                allTables.Add(table);
            }

            var bullets = new List<string>
            {
                $"Sheet '{sName}' contains {rows.Count} data row(s) across {headers.Count} column(s)."
            };
            foreach (var (colName, sumVal) in numericSums.Take(3))
            {
                bullets.Add($"Aggregate total for {colName}: {FormatNumber(sumVal)}.");
            }

            sections.Add(new HandoffSection(
                Heading: sName,
                Level: 2,
                Summary: $"Structured summary and key figures extracted from worksheet '{sName}'.",
                Bullets: bullets,
                Metrics: sheetMetrics,
                Tables: table is not null ? [table] : null,
                SpeakerNotes: $"Highlight the key metrics and summary rows from worksheet '{sName}'.",
                SourceAnchor: sName));

            slides.Add(new HandoffSlide(
                Title: sName,
                LayoutHint: table is not null ? "table" : "metrics",
                Bullets: bullets,
                Metrics: sheetMetrics,
                Table: table,
                SpeakerNotes: $"Walk through the key figures from worksheet '{sName}'."));
        }

        topMetrics.Add(new HandoffMetric("Worksheets", sheetCount.ToString(CultureInfo.InvariantCulture)));
        topMetrics.Add(new HandoffMetric("Total Data Rows", totalDataRows.ToString(CultureInfo.InvariantCulture)));
        topMetrics.Add(new HandoffMetric("Formula Cells", formulaCount.ToString(CultureInfo.InvariantCulture)));
        topMetrics.Add(new HandoffMetric("Broken References", brokenCount.ToString(CultureInfo.InvariantCulture)));

        var targets = ResolveTargetProducts(target, ["word", "ppt"]);
        var summary = $"Exported {sheetCount} worksheet(s), {totalDataRows} data row(s), and {formulaCount} formula cell(s) from Excel workbook '{documentId}'.";

        var draft = new HandoffArtifact(
            SchemaVersion: HandoffSerializer.CurrentSchemaVersion,
            ArtifactKind: "outline",
            SourceProduct: "excel",
            TargetProducts: targets,
            SourceDocumentId: documentId,
            CreatedAtUtc: DateTimeOffset.UtcNow,
            Title: title,
            Subtitle: $"Generated from ExcelAgent ({documentId})",
            Summary: summary,
            Sections: sections,
            Slides: slides,
            Tables: allTables,
            Metrics: topMetrics,
            Metadata: new Dictionary<string, string>
            {
                ["sheetCount"] = sheetCount.ToString(CultureInfo.InvariantCulture),
                ["formulaCells"] = formulaCount.ToString(CultureInfo.InvariantCulture),
                ["brokenReferences"] = brokenCount.ToString(CultureInfo.InvariantCulture)
            });

        return draft with { Markdown = HandoffSerializer.ToMarkdown(draft) };
    }

    public static HandoffArtifact BuildWordHandoffArtifact(
        string documentId,
        WordProjectionResult projection,
        string? target)
    {
        var title = projection.Properties?.Title;
        var blocks = projection.Blocks ?? [];
        if (string.IsNullOrWhiteSpace(title))
        {
            title = blocks.FirstOrDefault(b => b.HeadingLevel == 1 && !string.IsNullOrWhiteSpace(b.PlainText))?.PlainText?.Trim()
                ?? $"Document Outline: {documentId}";
        }

        var sections = new List<HandoffSection>();
        var slides = new List<HandoffSlide>();

        string? currentHeading = null;
        int currentLevel = 2;
        string? currentAnchor = null;
        var currentBullets = new List<string>();
        var currentTables = new List<HandoffTable>();

        void FlushSection()
        {
            if (string.IsNullOrWhiteSpace(currentHeading) && currentBullets.Count == 0 && currentTables.Count == 0)
            {
                return;
            }

            var heading = string.IsNullOrWhiteSpace(currentHeading) ? "Overview" : currentHeading.Trim();
            var bulletsCopy = currentBullets.Take(10).ToList();
            var tablesCopy = currentTables.ToList();
            sections.Add(new HandoffSection(
                Heading: heading,
                Level: currentLevel,
                Bullets: bulletsCopy,
                Tables: tablesCopy.Count > 0 ? tablesCopy : null,
                SpeakerNotes: bulletsCopy.Count > 0 ? $"Key points for '{heading}': {string.Join("; ", bulletsCopy.Take(3))}." : null,
                SourceAnchor: currentAnchor));

            slides.Add(new HandoffSlide(
                Title: heading,
                LayoutHint: tablesCopy.Count > 0 ? "table" : "bullets",
                Bullets: bulletsCopy,
                Table: tablesCopy.FirstOrDefault(),
                SpeakerNotes: bulletsCopy.Count > 0 ? $"Discuss '{heading}' focusing on {bulletsCopy[0]}" : null));

            currentHeading = null;
            currentLevel = 2;
            currentAnchor = null;
            currentBullets = [];
            currentTables = [];
        }

        foreach (var block in blocks)
        {
            var text = block.PlainText?.Trim() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(text)) continue;

            if (block.HeadingLevel is >= 1 and <= 4)
            {
                if (block.HeadingLevel == 1 && sections.Count == 0 && currentHeading is null &&
                    string.Equals(text, title, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                FlushSection();
                currentHeading = text;
                currentLevel = Math.Max(2, block.HeadingLevel.Value);
                currentAnchor = block.BlockId;
            }
            else if (string.Equals(block.Kind, "table", StringComparison.OrdinalIgnoreCase))
            {
                var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                if (lines.Length >= 1)
                {
                    var parsedRows = lines
                        .Select(l => (IReadOnlyList<string>)l.Split('|', StringSplitOptions.TrimEntries).Where(c => c.Length > 0).ToList())
                        .Where(r => r.Count > 0)
                        .ToList();
                    if (parsedRows.Count >= 1)
                    {
                        currentTables.Add(new HandoffTable(
                            Title: currentHeading ?? "Table",
                            Headers: parsedRows[0],
                            Rows: parsedRows.Skip(1).ToList()));
                    }
                }
            }
            else
            {
                currentBullets.Add(text);
            }
        }
        FlushSection();

        if (sections.Count == 0)
        {
            sections.Add(new HandoffSection(
                Heading: title,
                Level: 2,
                Summary: "Document exported from WordAgent."));
        }

        var metrics = new List<HandoffMetric>
        {
            new("Sections", sections.Count.ToString(CultureInfo.InvariantCulture)),
            new("Blocks", blocks.Count.ToString(CultureInfo.InvariantCulture)),
            new("Comments", (projection.Comments?.Count ?? 0).ToString(CultureInfo.InvariantCulture)),
            new("Pending Revisions", (projection.PendingRevisions?.Count ?? 0).ToString(CultureInfo.InvariantCulture))
        };

        var targets = ResolveTargetProducts(target, ["ppt"]);
        var draft = new HandoffArtifact(
            SchemaVersion: HandoffSerializer.CurrentSchemaVersion,
            ArtifactKind: "outline",
            SourceProduct: "word",
            TargetProducts: targets,
            SourceDocumentId: documentId,
            CreatedAtUtc: DateTimeOffset.UtcNow,
            Title: title,
            Subtitle: projection.Properties?.Subject ?? $"Exported from WordAgent ({documentId})",
            Summary: $"Structured outline with {sections.Count} section(s) exported from Word document '{documentId}'.",
            Sections: sections,
            Slides: slides,
            Metrics: metrics,
            Metadata: new Dictionary<string, string>
            {
                ["blockCount"] = blocks.Count.ToString(CultureInfo.InvariantCulture),
                ["pendingRevisions"] = (projection.PendingRevisions?.Count ?? 0).ToString(CultureInfo.InvariantCulture),
                ["comments"] = (projection.Comments?.Count ?? 0).ToString(CultureInfo.InvariantCulture)
            });

        return draft with { Markdown = HandoffSerializer.ToMarkdown(draft) };
    }

    public static HandoffArtifact BuildPdfLayoutHandoffArtifact(
        string documentId,
        PdfLayoutVisionResult layout,
        PdfMarkdownResult markdown)
    {
        var sections = new List<HandoffSection>();
        var slides = new List<HandoffSlide>();

        foreach (var pg in layout.Pages)
        {
            var bullets = new List<string>
            {
                $"Reading mode: {pg.RecommendedReadingMode}; text density={pg.TextDensity}, images={pg.EmbeddedImageCount}, regions={pg.Regions.Count}."
            };
            foreach (var region in pg.Regions.Take(8))
            {
                if (!string.IsNullOrWhiteSpace(region.TextPreview))
                {
                    bullets.Add($"[{region.RegionType}] {region.TextPreview.Trim()}");
                }
            }

            var heading = $"Page {pg.PageNumber}";
            sections.Add(new HandoffSection(
                Heading: heading,
                Level: 2,
                Summary: pg.IsScannedOrImageHeavy
                    ? "Scanned/image-heavy page (Vision review recommended)."
                    : "Native text page layout extracted.",
                Bullets: bullets,
                SourceAnchor: $"page:{pg.PageNumber}"));

            slides.Add(new HandoffSlide(
                Title: $"{documentId} · Page {pg.PageNumber}",
                LayoutHint: "bullets",
                Bullets: bullets));
        }

        var metrics = new List<HandoffMetric>
        {
            new("Total Pages", layout.TotalPages.ToString(CultureInfo.InvariantCulture)),
            new("Analyzed Pages", layout.Pages.Count.ToString(CultureInfo.InvariantCulture)),
            new("Scanned Pages", layout.ScannedPageCount.ToString(CultureInfo.InvariantCulture)),
            new("Visual Reading Recommended", layout.VisualReadingRecommended ? "Yes" : "No")
        };

        var draft = new HandoffArtifact(
            SchemaVersion: HandoffSerializer.CurrentSchemaVersion,
            ArtifactKind: "layout_extract",
            SourceProduct: "pdf",
            TargetProducts: ["word", "ppt"],
            SourceDocumentId: documentId,
            CreatedAtUtc: DateTimeOffset.UtcNow,
            Title: $"PDF Layout & Content Extract: {documentId}",
            Subtitle: $"Pages {layout.StartPage}-{layout.EndPage} of {layout.TotalPages}",
            Summary: layout.Summary,
            Sections: sections,
            Slides: slides,
            Metrics: metrics,
            Metadata: new Dictionary<string, string>
            {
                ["totalPages"] = layout.TotalPages.ToString(CultureInfo.InvariantCulture),
                ["scannedPageCount"] = layout.ScannedPageCount.ToString(CultureInfo.InvariantCulture),
                ["visualReadingRecommended"] = layout.VisualReadingRecommended.ToString().ToLowerInvariant()
            });

        var extractedPagesMd = string.Join(
            "\n\n",
            (markdown.Pages ?? [])
                .Where(p => !string.IsNullOrWhiteSpace(p.Markdown))
                .Select(p => $"### Page {p.PageNumber}\n\n{p.Markdown.Trim()}"));
        var combinedMd = string.IsNullOrWhiteSpace(extractedPagesMd)
            ? HandoffSerializer.ToMarkdown(draft)
            : $"{HandoffSerializer.ToMarkdown(draft)}\n\n## Extracted Full Markdown\n\n{extractedPagesMd}";

        return draft with { Markdown = combinedMd };
    }

    public static HandoffArtifact BuildPdfCompareHandoffArtifact(PdfCompareResult compare)
    {
        var metrics = new List<HandoffMetric>
        {
            new("Total Changes", compare.TotalChanges.ToString(CultureInfo.InvariantCulture)),
            new("Added", compare.AddedCount.ToString(CultureInfo.InvariantCulture)),
            new("Removed", compare.RemovedCount.ToString(CultureInfo.InvariantCulture)),
            new("Modified", compare.ModifiedCount.ToString(CultureInfo.InvariantCulture))
        };

        var sections = new List<HandoffSection>();
        var slides = new List<HandoffSlide>();

        var overviewRows = new List<IReadOnlyList<string>>
        {
            new[] { "Baseline", compare.BaselineDocumentId, compare.BaselinePageCount.ToString(CultureInfo.InvariantCulture) },
            new[] { "Revised", compare.RevisedDocumentId, compare.RevisedPageCount.ToString(CultureInfo.InvariantCulture) }
        };
        var overviewTable = new HandoffTable(
            Title: "Compared Documents",
            Headers: ["Role", "Document ID", "Pages"],
            Rows: overviewRows);

        sections.Add(new HandoffSection(
            Heading: "Comparison Overview",
            Level: 2,
            Summary: compare.SummaryText,
            Metrics: metrics,
            Tables: [overviewTable]));

        slides.Add(new HandoffSlide(
            Title: "PDF Diff Summary",
            LayoutHint: "metrics",
            Metrics: metrics,
            Table: overviewTable,
            SpeakerNotes: compare.SummaryText));

        foreach (var pg in compare.Pages.Where(p => p.Changes.Count > 0).Take(10))
        {
            var bullets = pg.Changes.Take(10).Select(c =>
            {
                var before = string.IsNullOrWhiteSpace(c.BaselineText) ? string.Empty : $"\"{Truncate(c.BaselineText, 60)}\"";
                var after = string.IsNullOrWhiteSpace(c.RevisedText) ? string.Empty : $"\"{Truncate(c.RevisedText, 60)}\"";
                return c.ChangeType switch
                {
                    "added" => $"[Added] {after}",
                    "removed" => $"[Removed] {before}",
                    _ => $"[Modified] {before} -> {after}"
                };
            }).ToList();

            var heading = $"Page {pg.PageNumber} Changes ({pg.Changes.Count})";
            sections.Add(new HandoffSection(
                Heading: heading,
                Level: 2,
                Bullets: bullets,
                SourceAnchor: $"page:{pg.PageNumber}"));

            slides.Add(new HandoffSlide(
                Title: heading,
                LayoutHint: "bullets",
                Bullets: bullets));
        }

        var draft = new HandoffArtifact(
            SchemaVersion: HandoffSerializer.CurrentSchemaVersion,
            ArtifactKind: "diff_summary",
            SourceProduct: "pdf",
            TargetProducts: ["word", "ppt"],
            SourceDocumentId: $"{compare.BaselineDocumentId}..{compare.RevisedDocumentId}",
            CreatedAtUtc: DateTimeOffset.UtcNow,
            Title: $"PDF Diff Report: {compare.BaselineDocumentId} vs {compare.RevisedDocumentId}",
            Subtitle: $"Pages {compare.StartPage}-{compare.EndPage} · {compare.TotalChanges} change(s)",
            Summary: compare.SummaryText,
            Sections: sections,
            Slides: slides,
            Tables: [overviewTable],
            Metrics: metrics,
            Metadata: new Dictionary<string, string>
            {
                ["baselineDocumentId"] = compare.BaselineDocumentId,
                ["revisedDocumentId"] = compare.RevisedDocumentId,
                ["totalChanges"] = compare.TotalChanges.ToString(CultureInfo.InvariantCulture),
                ["changedPages"] = compare.ChangedPageCount.ToString(CultureInfo.InvariantCulture)
            });

        return draft with { Markdown = HandoffSerializer.ToMarkdown(draft) };
    }

    private static (List<string> Headers, List<IReadOnlyList<string>> Rows, Dictionary<string, double> NumericSums, int NonEmptyCells)
        ExtractSheetMatrix(JsonObject? cellData)
    {
        var headers = new List<string>();
        var rows = new List<IReadOnlyList<string>>();
        var numericSums = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        var nonEmpty = 0;

        if (cellData is null) return (headers, rows, numericSums, nonEmpty);

        var rowMap = new SortedDictionary<int, SortedDictionary<int, (string Text, double? Num)>>();
        var maxCol = -1;

        foreach (var rowKv in cellData)
        {
            if (!int.TryParse(rowKv.Key, NumberStyles.Integer, CultureInfo.InvariantCulture, out var rIdx)) continue;
            if (rowKv.Value is not JsonObject colObj) continue;

            var cols = new SortedDictionary<int, (string, double?)>();
            foreach (var colKv in colObj)
            {
                if (!int.TryParse(colKv.Key, NumberStyles.Integer, CultureInfo.InvariantCulture, out var cIdx)) continue;
                if (colKv.Value is not JsonObject cell) continue;

                var vNode = cell["v"];
                var fNode = cell["f"];
                string text = string.Empty;
                double? num = null;
                if (vNode is JsonValue val)
                {
                    if (val.TryGetValue<double>(out var d))
                    {
                        num = d;
                        text = FormatNumber(d);
                    }
                    else
                    {
                        text = val.ToString();
                    }
                }
                else if (fNode is JsonValue fVal)
                {
                    text = fVal.ToString();
                }

                if (!string.IsNullOrWhiteSpace(text))
                {
                    nonEmpty++;
                    cols[cIdx] = (text.Trim(), num);
                    if (cIdx > maxCol) maxCol = cIdx;
                }
            }

            if (cols.Count > 0)
            {
                rowMap[rIdx] = cols;
            }
        }

        if (rowMap.Count == 0 || maxCol < 0) return (headers, rows, numericSums, nonEmpty);

        var cappedCols = Math.Min(maxCol + 1, 10);
        var firstRow = rowMap.First();
        for (var c = 0; c < cappedCols; c++)
        {
            headers.Add(firstRow.Value.TryGetValue(c, out var hCell) && !string.IsNullOrWhiteSpace(hCell.Text)
                ? hCell.Text
                : $"Col {ExcelWorkbookAnalyzer.IndexToColumnLetters(c)}");
        }

        foreach (var rowEntry in rowMap.Skip(1))
        {
            var rowValues = new List<string>(cappedCols);
            for (var c = 0; c < cappedCols; c++)
            {
                if (rowEntry.Value.TryGetValue(c, out var cell))
                {
                    rowValues.Add(cell.Text);
                    if (cell.Num.HasValue)
                    {
                        var colHeader = headers[c];
                        numericSums[colHeader] = numericSums.GetValueOrDefault(colHeader) + cell.Num.Value;
                    }
                }
                else
                {
                    rowValues.Add(string.Empty);
                }
            }
            rows.Add(rowValues);
        }

        return (headers, rows, numericSums, nonEmpty);
    }

    private static IReadOnlyList<string> ResolveTargetProducts(string? target, IReadOnlyList<string> defaults)
    {
        if (string.IsNullOrWhiteSpace(target) || target.Equals("all", StringComparison.OrdinalIgnoreCase))
        {
            return defaults;
        }
        var norm = target.Trim().ToLowerInvariant();
        return HandoffSerializer.SupportedProducts.Contains(norm) ? [norm] : defaults;
    }

    private static string FormatNumber(double value) =>
        Math.Abs(value - Math.Round(value)) < 0.0001
            ? Math.Round(value).ToString("N0", CultureInfo.InvariantCulture)
            : value.ToString("N2", CultureInfo.InvariantCulture);

    private static string Truncate(string text, int maxLen)
    {
        var single = text.Replace("\r", " ", StringComparison.Ordinal).Replace("\n", " ", StringComparison.Ordinal).Trim();
        return single.Length <= maxLen ? single : single[..maxLen] + "...";
    }
}

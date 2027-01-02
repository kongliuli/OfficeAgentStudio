using System.Text.RegularExpressions;

namespace Studio.Host.Adapters.Pdf;

/// <summary>
/// 多文档 PDF 对比引擎：基于逐页归一化文本块执行 LCS 对齐与相似度配对，
/// 输出增/删/改分类统计、结构化变更摘要及可用于前端定位高亮的归一化坐标。
/// </summary>
public sealed class PdfDiffEngine
{
    private const double ModifiedSimilarityThreshold = 0.35;
    private static readonly Regex WhitespaceCollapseRegex = new(@"\s+", RegexOptions.Compiled);

    private readonly PdfPigInspector _inspector;

    public PdfDiffEngine(PdfPigInspector? inspector = null)
    {
        _inspector = inspector ?? new PdfPigInspector();
    }

    public PdfCompareResult Compare(
        string baselineDocumentId,
        string baselinePdfPath,
        string revisedDocumentId,
        string revisedPdfPath,
        int startPage = 1,
        int? endPage = null,
        bool ignoreWhitespace = true,
        bool ignoreCase = false)
    {
        if (!File.Exists(baselinePdfPath))
        {
            throw new FileNotFoundException("Baseline PDF file not found.", baselinePdfPath);
        }
        if (!File.Exists(revisedPdfPath))
        {
            throw new FileNotFoundException("Revised PDF file not found.", revisedPdfPath);
        }

        var baselineStruct = _inspector.InspectStructure(baselinePdfPath);
        var revisedStruct = _inspector.InspectStructure(revisedPdfPath);
        var maxTotalPages = Math.Max(baselineStruct.PageCount, revisedStruct.PageCount);

        if (maxTotalPages == 0)
        {
            return new PdfCompareResult(
                BaselineDocumentId: baselineDocumentId,
                RevisedDocumentId: revisedDocumentId,
                BaselinePageCount: 0,
                RevisedPageCount: 0,
                StartPage: 0,
                EndPage: 0,
                TotalChanges: 0,
                AddedCount: 0,
                RemovedCount: 0,
                ModifiedCount: 0,
                ChangedPageCount: 0,
                UnchangedPageCount: 0,
                SummaryText: "Both documents contain 0 pages.",
                Pages: [],
                UntrustedContentNotice: PdfPigInspector.DefaultUntrustedNotice);
        }

        var from = Math.Clamp(startPage, 1, maxTotalPages);
        var to = Math.Clamp(endPage ?? maxTotalPages, from, maxTotalPages);

        var basePagesByNum = baselineStruct.PageCount >= from
            ? _inspector.ReadPages(
                    baselinePdfPath,
                    from,
                    Math.Min(to, baselineStruct.PageCount),
                    stripHiddenText: true)
                .Pages
                .ToDictionary(p => p.PageNumber)
            : new Dictionary<int, PdfPageContent>();

        var revPagesByNum = revisedStruct.PageCount >= from
            ? _inspector.ReadPages(
                    revisedPdfPath,
                    from,
                    Math.Min(to, revisedStruct.PageCount),
                    stripHiddenText: true)
                .Pages
                .ToDictionary(p => p.PageNumber)
            : new Dictionary<int, PdfPageContent>();

        var pageSummaries = new List<PdfPageDiffSummary>(to - from + 1);
        var totalAdded = 0;
        var totalRemoved = 0;
        var totalModified = 0;
        var changedPages = 0;
        var diffCounter = 0;

        for (var pageNum = from; pageNum <= to; pageNum++)
        {
            var hasBase = basePagesByNum.TryGetValue(pageNum, out var basePage);
            var hasRev = revPagesByNum.TryGetValue(pageNum, out var revPage);

            var baseBlocks = hasBase ? basePage!.Blocks : [];
            var revBlocks = hasRev ? revPage!.Blocks : [];

            var pageChanges = DiffPageBlocks(
                pageNum,
                baseBlocks,
                revBlocks,
                ignoreWhitespace,
                ignoreCase,
                ref diffCounter);

            var added = pageChanges.Count(c => c.ChangeType == "added");
            var removed = pageChanges.Count(c => c.ChangeType == "removed");
            var modified = pageChanges.Count(c => c.ChangeType == "modified");

            totalAdded += added;
            totalRemoved += removed;
            totalModified += modified;
            if (pageChanges.Count > 0)
            {
                changedPages++;
            }

            pageSummaries.Add(new PdfPageDiffSummary(
                PageNumber: pageNum,
                ExistsInBaseline: hasBase,
                ExistsInRevised: hasRev,
                AddedCount: added,
                RemovedCount: removed,
                ModifiedCount: modified,
                Changes: pageChanges));
        }

        var totalChanges = totalAdded + totalRemoved + totalModified;
        var unchangedPages = pageSummaries.Count - changedPages;
        var summaryText = totalChanges == 0
            ? $"No visible text differences detected across pages {from}-{to}."
            : $"Detected {totalChanges} change(s) across {changedPages}/{pageSummaries.Count} page(s): +{totalAdded} added, -{totalRemoved} removed, ~{totalModified} modified.";

        return new PdfCompareResult(
            BaselineDocumentId: baselineDocumentId,
            RevisedDocumentId: revisedDocumentId,
            BaselinePageCount: baselineStruct.PageCount,
            RevisedPageCount: revisedStruct.PageCount,
            StartPage: from,
            EndPage: to,
            TotalChanges: totalChanges,
            AddedCount: totalAdded,
            RemovedCount: totalRemoved,
            ModifiedCount: totalModified,
            ChangedPageCount: changedPages,
            UnchangedPageCount: unchangedPages,
            SummaryText: summaryText,
            Pages: pageSummaries,
            UntrustedContentNotice: PdfPigInspector.DefaultUntrustedNotice);
    }

    private static List<PdfDiffItem> DiffPageBlocks(
        int pageNumber,
        IReadOnlyList<PdfTextBlock> baseBlocks,
        IReadOnlyList<PdfTextBlock> revBlocks,
        bool ignoreWhitespace,
        bool ignoreCase,
        ref int diffCounter)
    {
        var baseNorm = baseBlocks.Select(b => NormalizeText(b.Text, ignoreWhitespace, ignoreCase)).ToArray();
        var revNorm = revBlocks.Select(b => NormalizeText(b.Text, ignoreWhitespace, ignoreCase)).ToArray();

        // Build LCS table
        var m = baseBlocks.Count;
        var n = revBlocks.Count;
        var dp = new int[m + 1, n + 1];
        for (var i = m - 1; i >= 0; i--)
        {
            for (var j = n - 1; j >= 0; j--)
            {
                if (string.Equals(baseNorm[i], revNorm[j], StringComparison.Ordinal))
                {
                    dp[i, j] = dp[i + 1, j + 1] + 1;
                }
                else
                {
                    dp[i, j] = Math.Max(dp[i + 1, j], dp[i, j + 1]);
                }
            }
        }

        // Extract raw ops grouped into hunks between matched anchors
        var rawOps = new List<(char Op, PdfTextBlock? Base, PdfTextBlock? Rev)>();
        var bi = 0;
        var ri = 0;
        while (bi < m && ri < n)
        {
            if (string.Equals(baseNorm[bi], revNorm[ri], StringComparison.Ordinal))
            {
                rawOps.Add(('=', baseBlocks[bi], revBlocks[ri]));
                bi++;
                ri++;
            }
            else if (dp[bi + 1, ri] >= dp[bi, ri + 1])
            {
                rawOps.Add(('-', baseBlocks[bi], null));
                bi++;
            }
            else
            {
                rawOps.Add(('+', null, revBlocks[ri]));
                ri++;
            }
        }
        while (bi < m)
        {
            rawOps.Add(('-', baseBlocks[bi], null));
            bi++;
        }
        while (ri < n)
        {
            rawOps.Add(('+', null, revBlocks[ri]));
            ri++;
        }

        // Process contiguous non-'=' hunks to pair removed + added into modified items
        var changes = new List<PdfDiffItem>();
        var idx = 0;
        while (idx < rawOps.Count)
        {
            if (rawOps[idx].Op == '=')
            {
                idx++;
                continue;
            }

            var removed = new List<PdfTextBlock>();
            var added = new List<PdfTextBlock>();
            while (idx < rawOps.Count && rawOps[idx].Op != '=')
            {
                if (rawOps[idx].Op == '-' && rawOps[idx].Base is not null)
                {
                    removed.Add(rawOps[idx].Base!);
                }
                else if (rawOps[idx].Op == '+' && rawOps[idx].Rev is not null)
                {
                    added.Add(rawOps[idx].Rev!);
                }
                idx++;
            }

            PairHunkChanges(pageNumber, removed, added, ignoreWhitespace, ignoreCase, changes, ref diffCounter);
        }

        return changes;
    }

    private static void PairHunkChanges(
        int pageNumber,
        List<PdfTextBlock> removed,
        List<PdfTextBlock> added,
        bool ignoreWhitespace,
        bool ignoreCase,
        List<PdfDiffItem> output,
        ref int diffCounter)
    {
        var usedAdded = new bool[added.Count];
        var usedRemoved = new bool[removed.Count];

        // Greedy best-similarity pairing for modified lines
        for (var i = 0; i < removed.Count; i++)
        {
            var baseKey = NormalizeText(removed[i].Text, ignoreWhitespace, ignoreCase);
            var bestJ = -1;
            var bestSim = ModifiedSimilarityThreshold;

            for (var j = 0; j < added.Count; j++)
            {
                if (usedAdded[j]) continue;
                var revKey = NormalizeText(added[j].Text, ignoreWhitespace, ignoreCase);
                var sim = ComputeSimilarity(baseKey, revKey);
                if (sim >= bestSim)
                {
                    bestSim = sim;
                    bestJ = j;
                }
            }

            if (bestJ >= 0)
            {
                usedRemoved[i] = true;
                usedAdded[bestJ] = true;
                diffCounter++;
                var b = removed[i];
                var r = added[bestJ];
                output.Add(new PdfDiffItem(
                    DiffId: $"diff_{diffCounter:D4}",
                    PageNumber: pageNumber,
                    ChangeType: "modified",
                    BaselineText: b.Text,
                    RevisedText: r.Text,
                    BaselineBBox: b.BBox,
                    RevisedBBox: r.BBox,
                    Similarity: Math.Round(bestSim, 3),
                    Summary: $"P.{pageNumber} modified: \"{Truncate(b.Text, 48)}\" -> \"{Truncate(r.Text, 48)}\""));
            }
        }

        for (var i = 0; i < removed.Count; i++)
        {
            if (usedRemoved[i]) continue;
            diffCounter++;
            var b = removed[i];
            output.Add(new PdfDiffItem(
                DiffId: $"diff_{diffCounter:D4}",
                PageNumber: pageNumber,
                ChangeType: "removed",
                BaselineText: b.Text,
                RevisedText: null,
                BaselineBBox: b.BBox,
                RevisedBBox: null,
                Similarity: 0.0,
                Summary: $"P.{pageNumber} removed: \"{Truncate(b.Text, 64)}\""));
        }

        for (var j = 0; j < added.Count; j++)
        {
            if (usedAdded[j]) continue;
            diffCounter++;
            var r = added[j];
            output.Add(new PdfDiffItem(
                DiffId: $"diff_{diffCounter:D4}",
                PageNumber: pageNumber,
                ChangeType: "added",
                BaselineText: null,
                RevisedText: r.Text,
                BaselineBBox: null,
                RevisedBBox: r.BBox,
                Similarity: 0.0,
                Summary: $"P.{pageNumber} added: \"{Truncate(r.Text, 64)}\""));
        }
    }

    private static string NormalizeText(string text, bool ignoreWhitespace, bool ignoreCase)
    {
        var s = text.Trim();
        if (ignoreWhitespace)
        {
            s = WhitespaceCollapseRegex.Replace(s, " ");
        }
        return ignoreCase ? s.ToLowerInvariant() : s;
    }

    private static double ComputeSimilarity(string a, string b)
    {
        if (string.IsNullOrEmpty(a) && string.IsNullOrEmpty(b)) return 1.0;
        if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b)) return 0.0;
        if (string.Equals(a, b, StringComparison.Ordinal)) return 1.0;

        // Character bigram Dice coefficient works cleanly for both CJK and Latin text
        var bigramsA = BuildBigrams(a);
        var bigramsB = BuildBigrams(b);
        if (bigramsA.Count == 0 || bigramsB.Count == 0)
        {
            return a.Equals(b, StringComparison.OrdinalIgnoreCase) ? 1.0 : 0.0;
        }

        var intersection = 0;
        foreach (var kv in bigramsA)
        {
            if (bigramsB.TryGetValue(kv.Key, out var countB))
            {
                intersection += Math.Min(kv.Value, countB);
            }
        }

        var totalA = bigramsA.Values.Sum();
        var totalB = bigramsB.Values.Sum();
        return (2.0 * intersection) / (totalA + totalB);
    }

    private static Dictionary<string, int> BuildBigrams(string s)
    {
        var map = new Dictionary<string, int>(StringComparer.Ordinal);
        if (s.Length < 2)
        {
            map[s] = 1;
            return map;
        }

        for (var i = 0; i < s.Length - 1; i++)
        {
            var bg = s.Substring(i, 2);
            map[bg] = map.TryGetValue(bg, out var c) ? c + 1 : 1;
        }
        return map;
    }

    private static string Truncate(string s, int maxLen) =>
        s.Length <= maxLen ? s : s[..maxLen] + "...";
}

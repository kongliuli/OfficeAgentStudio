using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Studio.Host.Adapters.Excel;

/// <summary>
/// Deterministic backend analysis & modeling engine operating on Univer workbook JSON snapshots.
/// Provides multi-sheet cross-reference analysis, root-cause formula debugging, and dynamic
/// formula-backed pivot/summary table generation.
/// </summary>
public sealed partial class ExcelWorkbookAnalyzer
{
    public static readonly HashSet<string> FormulaErrorCodes = new(StringComparer.OrdinalIgnoreCase)
    {
        "#REF!", "#DIV/0!", "#VALUE!", "#NAME?", "#N/A", "#NUM!", "#NULL!", "#CALC!", "#SPILL!"
    };

    private static readonly Regex UnsafeFormulaRegex = new(
        @"(?:^|[^A-Za-z0-9_])(?:_xlfn\.|_xlws\.)?(WEBSERVICE|FILTERXML|IMPORTDATA|IMPORTXML|IMPORTRANGE|IMPORTHTML|IMPORTFEED|HYPERLINK|IMAGE|STOCKHISTORY|RTD|CALL|REGISTER|REGISTER\.ID|EXEC|DDE|INFO|CELL|SQL\.REQUEST)\s*\(",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    [GeneratedRegex(@"""(?:[^""]|"""")*""", RegexOptions.CultureInvariant)]
    private static partial Regex QuotedStringLiteralRegex();

    [GeneratedRegex(
        @"(?:('(?:[^']|'')+'|[A-Za-z0-9_\u4e00-\u9fa5.\-]+)!)?(\$?[A-Za-z]{1,3}\$?[1-9][0-9]*(?::\$?[A-Za-z]{1,3}\$?[1-9][0-9]*)?)",
        RegexOptions.CultureInvariant)]
    private static partial Regex FormulaRefRegex();

    [GeneratedRegex(@"^\$?([A-Za-z]{1,3})\$?([1-9][0-9]*)$", RegexOptions.CultureInvariant)]
    private static partial Regex SingleCellRegex();

    [GeneratedRegex(@"^[A-Za-z_][A-Za-z0-9_.]*$", RegexOptions.CultureInvariant)]
    private static partial Regex SimpleSheetNameRegex();

    public sealed record CellCoordinate(int Row, int Col)
    {
        public string ToA1() => $"{IndexToColumnLetters(Col)}{Row + 1}";
    }

    public sealed record RangeBounds(int StartRow, int StartCol, int EndRow, int EndCol)
    {
        public string ToA1() =>
            StartRow == EndRow && StartCol == EndCol
                ? $"{IndexToColumnLetters(StartCol)}{StartRow + 1}"
                : $"{IndexToColumnLetters(StartCol)}{StartRow + 1}:{IndexToColumnLetters(EndCol)}{EndRow + 1}";
    }

    public sealed record FormulaReferenceToken(
        string SheetName,
        bool ExplicitSheet,
        string RangeA1,
        RangeBounds Bounds);

    private sealed record CellRecord(
        string SheetId,
        string SheetName,
        int Row,
        int Col,
        string A1,
        string Key,
        JsonNode? ValueNode,
        string? ValueText,
        double? NumericValue,
        string? Formula);

    private sealed class WorkbookGraph
    {
        public required JsonObject Root { get; init; }
        public required List<string> SheetNames { get; init; }
        public required Dictionary<string, string> SheetNameCanonical { get; init; }
        public required Dictionary<string, CellRecord> Cells { get; init; }
        public required Dictionary<string, List<FormulaReferenceToken>> FormulaTokens { get; init; }
        public required Dictionary<string, List<string>> Precedents { get; init; }
        public required Dictionary<string, List<string>> Dependents { get; init; }
        public required List<JsonObject> BrokenReferences { get; init; }
    }

    public static int ColumnLettersToIndex(string letters)
    {
        var idx = 0;
        foreach (var ch in letters.ToUpperInvariant())
        {
            if (ch is < 'A' or > 'Z') throw new ArgumentException($"Invalid column letters '{letters}'.", nameof(letters));
            idx = idx * 26 + (ch - 'A' + 1);
        }
        return idx - 1;
    }

    public static string IndexToColumnLetters(int index)
    {
        var n = index + 1;
        var chars = new Stack<char>();
        while (n > 0)
        {
            var rem = (n - 1) % 26;
            chars.Push((char)('A' + rem));
            n = (n - 1) / 26;
        }
        return new string(chars.ToArray());
    }

    public static CellCoordinate? TryParseCellA1(string? a1)
    {
        if (string.IsNullOrWhiteSpace(a1)) return null;
        var m = SingleCellRegex().Match(a1.Trim());
        if (!m.Success) return null;
        var col = ColumnLettersToIndex(m.Groups[1].Value);
        var row = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture) - 1;
        return new CellCoordinate(row, col);
    }

    public static RangeBounds? TryParseRangeA1(string? rangeA1)
    {
        if (string.IsNullOrWhiteSpace(rangeA1)) return null;
        var raw = rangeA1.Trim();
        var bang = raw.LastIndexOf('!');
        if (bang >= 0) raw = raw[(bang + 1)..];
        var parts = raw.Split(':');
        if (parts.Length > 2) return null;
        var start = TryParseCellA1(parts[0]);
        if (start is null) return null;
        var end = parts.Length == 2 ? TryParseCellA1(parts[1]) : start;
        if (end is null) return null;
        return new RangeBounds(
            Math.Min(start.Row, end.Row),
            Math.Min(start.Col, end.Col),
            Math.Max(start.Row, end.Row),
            Math.Max(start.Col, end.Col));
    }

    public static string FormatSheetPrefix(string sheetName)
    {
        if (SimpleSheetNameRegex().IsMatch(sheetName))
        {
            return $"{sheetName}!";
        }
        return $"'{sheetName.Replace("'", "''")}'!";
    }

    public static List<FormulaReferenceToken> ExtractFormulaReferenceTokens(string? formula, string defaultSheetName)
    {
        var tokens = new List<FormulaReferenceToken>();
        if (string.IsNullOrWhiteSpace(formula) || !formula.TrimStart().StartsWith('='))
        {
            return tokens;
        }

        // Strip string literals first so ="A1" is not treated as a reference.
        var sanitized = QuotedStringLiteralRegex().Replace(formula, "\"\"");
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (Match m in FormulaRefRegex().Matches(sanitized))
        {
            // Skip function names followed by '(' (e.g. LOG10(...) or B2(...) - though valid refs don't have '(' immediately after)
            var nextIdx = m.Index + m.Length;
            if (nextIdx < sanitized.Length && sanitized[nextIdx] == '(')
            {
                continue;
            }

            var sheetGroup = m.Groups[1].Value;
            var refGroup = m.Groups[2].Value;
            var explicitSheet = !string.IsNullOrEmpty(sheetGroup);
            var targetSheet = defaultSheetName;
            if (explicitSheet)
            {
                targetSheet = sheetGroup.StartsWith('\'') && sheetGroup.EndsWith('\'') && sheetGroup.Length >= 2
                    ? sheetGroup[1..^1].Replace("''", "'")
                    : sheetGroup;
            }

            var bounds = TryParseRangeA1(refGroup);
            if (bounds is null) continue;

            var normalizedRange = bounds.ToA1();
            var dedupeKey = $"{targetSheet}!{normalizedRange}";
            if (seen.Add(dedupeKey))
            {
                tokens.Add(new FormulaReferenceToken(targetSheet, explicitSheet, normalizedRange, bounds));
            }
        }

        return tokens;
    }

    /// <summary>
    /// Analyzes multi-sheet cross-references, sheet-level dependency graph, broken references,
    /// circular references, and optional focused cell/range precedents & dependents.
    /// </summary>
    public JsonObject AnalyzeCrossSheetReferences(
        string snapshotJson,
        string? sheetName = null,
        string? cellA1 = null,
        string? rangeA1 = null,
        bool includeCellGraph = false,
        int maxEdges = 200)
    {
        var graph = BuildWorkbookGraph(snapshotJson);
        maxEdges = Math.Clamp(maxEdges, 10, 1000);

        var filterSheet = ResolveCanonicalSheetName(graph, sheetName);
        var filterBounds = TryParseRangeA1(rangeA1);

        var perSheetFormulaCount = graph.SheetNames.ToDictionary(s => s, _ => 0, StringComparer.OrdinalIgnoreCase);
        var perSheetOutbound = graph.SheetNames.ToDictionary(s => s, _ => 0, StringComparer.OrdinalIgnoreCase);
        var perSheetInbound = graph.SheetNames.ToDictionary(s => s, _ => 0, StringComparer.OrdinalIgnoreCase);
        var perSheetBroken = graph.SheetNames.ToDictionary(s => s, _ => 0, StringComparer.OrdinalIgnoreCase);

        foreach (var br in graph.BrokenReferences)
        {
            var sn = br["sheet_name"]?.GetValue<string>();
            if (sn is not null && perSheetBroken.ContainsKey(sn))
            {
                perSheetBroken[sn]++;
            }
        }

        // Sheet-level dependency edges: (fromSheet -> toSheet)
        var sheetEdgeMap = new Dictionary<(string From, string To), (int Count, List<JsonObject> Samples)>();
        var crossSheetLinks = new JsonArray();
        var cellGraphEdges = new JsonArray();

        foreach (var (nodeKey, tokens) in graph.FormulaTokens)
        {
            if (!graph.Cells.TryGetValue(nodeKey, out var cell)) continue;
            if (perSheetFormulaCount.ContainsKey(cell.SheetName))
            {
                perSheetFormulaCount[cell.SheetName]++;
            }

            foreach (var tok in tokens)
            {
                var targetCanonical = graph.SheetNameCanonical.TryGetValue(tok.SheetName, out var canon)
                    ? canon
                    : tok.SheetName;
                var isCrossSheet = !string.Equals(cell.SheetName, targetCanonical, StringComparison.OrdinalIgnoreCase);

                if (includeCellGraph && cellGraphEdges.Count < maxEdges)
                {
                    if (filterSheet is null ||
                        string.Equals(cell.SheetName, filterSheet, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(targetCanonical, filterSheet, StringComparison.OrdinalIgnoreCase))
                    {
                        cellGraphEdges.Add(new JsonObject
                        {
                            ["from_sheet"] = cell.SheetName,
                            ["from_a1"] = cell.A1,
                            ["to_sheet"] = targetCanonical,
                            ["to_range_a1"] = tok.RangeA1,
                            ["is_cross_sheet"] = isCrossSheet
                        });
                    }
                }

                if (!isCrossSheet) continue;

                if (perSheetOutbound.ContainsKey(cell.SheetName)) perSheetOutbound[cell.SheetName]++;
                if (perSheetInbound.ContainsKey(targetCanonical)) perSheetInbound[targetCanonical]++;

                var edgeKey = (cell.SheetName, targetCanonical);
                if (!sheetEdgeMap.TryGetValue(edgeKey, out var agg))
                {
                    agg = (0, []);
                }
                agg.Count++;
                if (agg.Samples.Count < 8)
                {
                    agg.Samples.Add(new JsonObject
                    {
                        ["from_a1"] = cell.A1,
                        ["to_range_a1"] = tok.RangeA1,
                        ["formula"] = cell.Formula
                    });
                }
                sheetEdgeMap[edgeKey] = agg;

                var matchesFilter =
                    (filterSheet is null ||
                     string.Equals(cell.SheetName, filterSheet, StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(targetCanonical, filterSheet, StringComparison.OrdinalIgnoreCase)) &&
                    (filterBounds is null ||
                     (string.Equals(cell.SheetName, filterSheet ?? cell.SheetName, StringComparison.OrdinalIgnoreCase) &&
                      cell.Row >= filterBounds.StartRow && cell.Row <= filterBounds.EndRow &&
                      cell.Col >= filterBounds.StartCol && cell.Col <= filterBounds.EndCol));

                if (matchesFilter && crossSheetLinks.Count < maxEdges)
                {
                    crossSheetLinks.Add(new JsonObject
                    {
                        ["from_sheet"] = cell.SheetName,
                        ["from_a1"] = cell.A1,
                        ["to_sheet"] = targetCanonical,
                        ["to_range_a1"] = tok.RangeA1,
                        ["formula"] = cell.Formula,
                        ["target_sheet_exists"] = graph.SheetNameCanonical.ContainsKey(tok.SheetName)
                    });
                }
            }
        }

        var cycles = DetectCircularReferences(graph);
        var cyclesJson = new JsonArray();
        foreach (var cycle in cycles)
        {
            var sheetsInCycle = cycle.Select(k => k.Split('!')[0]).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var nodesArr = new JsonArray();
            foreach (var n in cycle) nodesArr.Add(n);
            cyclesJson.Add(new JsonObject
            {
                ["path"] = nodesArr,
                ["is_cross_sheet"] = sheetsInCycle.Count > 1,
                ["sheets_involved"] = new JsonArray(sheetsInCycle.Select(s => (JsonNode)s).ToArray())
            });
        }

        var sheetsSummary = new JsonArray();
        foreach (var s in graph.SheetNames)
        {
            sheetsSummary.Add(new JsonObject
            {
                ["sheet_name"] = s,
                ["formula_count"] = perSheetFormulaCount[s],
                ["outbound_cross_sheet_refs"] = perSheetOutbound[s],
                ["inbound_cross_sheet_refs"] = perSheetInbound[s],
                ["broken_ref_count"] = perSheetBroken[s]
            });
        }

        var sheetDepGraph = new JsonArray();
        foreach (var ((fromSheet, toSheet), (count, samples)) in sheetEdgeMap.OrderByDescending(kv => kv.Value.Count))
        {
            var sampleArr = new JsonArray();
            foreach (var s in samples) sampleArr.Add(s.DeepClone());
            sheetDepGraph.Add(new JsonObject
            {
                ["from_sheet"] = fromSheet,
                ["to_sheet"] = toSheet,
                ["ref_count"] = count,
                ["target_exists"] = graph.SheetNameCanonical.ContainsKey(toSheet),
                ["sample_refs"] = sampleArr
            });
        }

        var brokenArr = new JsonArray();
        foreach (var b in graph.BrokenReferences)
        {
            brokenArr.Add(b.DeepClone());
        }

        JsonObject? focusTrace = null;
        var highlightRegions = new JsonArray();

        if (!string.IsNullOrWhiteSpace(cellA1))
        {
            var focusSheet = filterSheet ?? graph.SheetNames.FirstOrDefault() ?? "Sheet1";
            var normCell = cellA1.Trim().ToUpperInvariant();
            var focusKey = $"{focusSheet}!{normCell}";

            var directPrec = graph.Precedents.TryGetValue(focusKey, out var dp) ? dp : [];
            var directDep = graph.Dependents.TryGetValue(focusKey, out var dd) ? dd : [];
            var allPrec = CollectTransitive(focusKey, graph.Precedents, 120);
            var allDep = CollectTransitive(focusKey, graph.Dependents, 120);

            var crossPrec = allPrec.Where(k => !k.StartsWith(focusSheet + "!", StringComparison.OrdinalIgnoreCase)).ToList();
            var crossDep = allDep.Where(k => !k.StartsWith(focusSheet + "!", StringComparison.OrdinalIgnoreCase)).ToList();

            var traceEdges = BuildVisualTraceEdges(focusKey, graph, includeDependents: true);
            var crossSheetJumps = BuildCrossSheetJumps(focusSheet, allPrec.Concat(allDep));

            focusTrace = new JsonObject
            {
                ["cell"] = focusKey,
                ["sheet_name"] = focusSheet,
                ["a1"] = normCell,
                ["formula"] = graph.Cells.TryGetValue(focusKey, out var fc) ? fc.Formula : null,
                ["value"] = graph.Cells.TryGetValue(focusKey, out var fc2) ? fc2.ValueNode?.DeepClone() : null,
                ["direct_precedents"] = ToJsonArray(directPrec),
                ["direct_dependents"] = ToJsonArray(directDep),
                ["precedents"] = ToJsonArray(allPrec),
                ["dependents"] = ToJsonArray(allDep),
                ["cross_sheet_precedents"] = ToJsonArray(crossPrec),
                ["cross_sheet_dependents"] = ToJsonArray(crossDep),
                ["edges"] = traceEdges,
                ["cross_sheet_jumps"] = crossSheetJumps
            };

            highlightRegions.Add(new JsonObject
            {
                ["sheet_name"] = focusSheet,
                ["range_a1"] = normCell,
                ["role"] = "target",
                ["label"] = $"目标 {normCell}"
            });
            foreach (var p in directPrec.Take(12))
            {
                var (ps, pa) = SplitCellKey(p);
                highlightRegions.Add(new JsonObject
                {
                    ["sheet_name"] = ps,
                    ["range_a1"] = pa,
                    ["role"] = "precedent",
                    ["label"] = $"前驱 {p}"
                });
            }
            foreach (var d in directDep.Take(12))
            {
                var (ds, da) = SplitCellKey(d);
                highlightRegions.Add(new JsonObject
                {
                    ["sheet_name"] = ds,
                    ["range_a1"] = da,
                    ["role"] = "dependent",
                    ["label"] = $"后继 {d}"
                });
            }
        }
        else
        {
            foreach (var link in crossSheetLinks.Take(10))
            {
                if (link is not JsonObject lo) continue;
                highlightRegions.Add(new JsonObject
                {
                    ["sheet_name"] = lo["from_sheet"]?.GetValue<string>(),
                    ["range_a1"] = lo["from_a1"]?.GetValue<string>(),
                    ["role"] = "source",
                    ["label"] = $"引用 → {lo["to_sheet"]?.GetValue<string>()}!{lo["to_range_a1"]?.GetValue<string>()}"
                });
            }
        }

        var result = new JsonObject
        {
            ["status"] = "ok",
            ["sheet_count"] = graph.SheetNames.Count,
            ["total_formulas"] = graph.FormulaTokens.Count,
            ["cross_sheet_edge_count"] = sheetDepGraph.Count,
            ["cross_sheet_link_count"] = crossSheetLinks.Count,
            ["broken_reference_count"] = brokenArr.Count,
            ["circular_reference_count"] = cyclesJson.Count,
            ["sheets"] = sheetsSummary,
            ["sheet_dependency_graph"] = sheetDepGraph,
            ["cross_sheet_links"] = crossSheetLinks,
            ["broken_references"] = brokenArr,
            ["circular_references"] = cyclesJson,
            ["highlight_regions"] = highlightRegions
        };

        if (focusTrace is not null)
        {
            result["focus_trace"] = focusTrace;
        }
        if (includeCellGraph)
        {
            result["cell_graph_edges"] = cellGraphEdges;
        }

        return result;
    }

    /// <summary>
    /// Debugs formula errors across the workbook, a worksheet, or a specific cell.
    /// Traces backward along the precedent graph to pinpoint root-cause error cells,
    /// produces ordered dependency chains, actionable fix suggestions, and visual animation steps.
    /// </summary>
    public JsonObject DebugFormulas(
        string snapshotJson,
        string? sheetName = null,
        string? cellA1 = null,
        int maxDepth = 12)
    {
        var graph = BuildWorkbookGraph(snapshotJson);
        maxDepth = Math.Clamp(maxDepth, 1, 32);

        var filterSheet = ResolveCanonicalSheetName(graph, sheetName);
        var cycles = DetectCircularReferences(graph);
        var cycleNodeMap = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var cyc in cycles)
        {
            foreach (var n in cyc)
            {
                cycleNodeMap.TryAdd(n, cyc);
            }
        }

        // Identify all error cells in the workbook (value error, #REF! in formula, missing sheet ref, or cycle)
        var errorByKey = new Dictionary<string, (string ErrorCode, string Reason)>(StringComparer.OrdinalIgnoreCase);
        foreach (var cell in graph.Cells.Values)
        {
            if (cell.ValueText is not null && FormulaErrorCodes.Contains(cell.ValueText))
            {
                errorByKey[cell.Key] = (cell.ValueText.ToUpperInvariant(), $"Cell evaluates to {cell.ValueText}.");
            }
            else if (cell.Formula is not null && cell.Formula.Contains("#REF!", StringComparison.OrdinalIgnoreCase))
            {
                errorByKey[cell.Key] = ("#REF!", "Formula contains a literal #REF! broken reference.");
            }
        }

        foreach (var br in graph.BrokenReferences)
        {
            var s = br["sheet_name"]?.GetValue<string>() ?? string.Empty;
            var a1 = br["a1"]?.GetValue<string>() ?? string.Empty;
            var key = $"{s}!{a1}";
            var reason = br["reason"]?.GetValue<string>() ?? "Broken cross-sheet reference.";
            errorByKey.TryAdd(key, ("#REF!", reason));
        }

        foreach (var (nodeKey, cyc) in cycleNodeMap)
        {
            errorByKey.TryAdd(nodeKey, ("CIRCULAR_REF", $"Circular reference cycle: {string.Join(" -> ", cyc)}"));
        }

        var targetKeys = new List<string>();
        if (!string.IsNullOrWhiteSpace(cellA1))
        {
            var targetSheet = filterSheet ?? graph.SheetNames.FirstOrDefault() ?? "Sheet1";
            targetKeys.Add($"{targetSheet}!{cellA1.Trim().ToUpperInvariant()}");
        }
        else
        {
            foreach (var key in errorByKey.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase))
            {
                if (filterSheet is null || key.StartsWith(filterSheet + "!", StringComparison.OrdinalIgnoreCase))
                {
                    targetKeys.Add(key);
                }
            }
        }

        var debugReports = new JsonArray();
        var highlightRegions = new JsonArray();
        JsonObject? primaryVisualTrace = null;

        foreach (var targetKey in targetKeys.Take(50))
        {
            var (tSheet, tA1) = SplitCellKey(targetKey);
            graph.Cells.TryGetValue(targetKey, out var targetCell);
            var hasError = errorByKey.TryGetValue(targetKey, out var errInfo);
            var errorCode = hasError ? errInfo.ErrorCode : "OK";

            // Walk precedent DAG backward to locate root causes and build ordered trace chain
            var rootCauses = new List<JsonObject>();
            var chainSteps = new List<JsonObject>();
            var traceEdges = new JsonArray();
            var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            void TraceBackward(string currentKey, int depth)
            {
                if (depth > maxDepth || !visited.Add(currentKey)) return;

                var precs = graph.Precedents.TryGetValue(currentKey, out var pList) ? pList : [];
                var errorPrecs = precs.Where(p => errorByKey.ContainsKey(p)).ToList();

                // Walk upstream error precedents first (or all direct precedents if depth == 0)
                var toExplore = errorPrecs.Count > 0 ? errorPrecs : (depth == 0 ? precs.Take(8).ToList() : []);
                foreach (var p in toExplore)
                {
                    var (ps, pa) = SplitCellKey(p);
                    var (cs, ca) = SplitCellKey(currentKey);
                    traceEdges.Add(new JsonObject
                    {
                        ["from_sheet"] = ps,
                        ["from_a1"] = pa,
                        ["to_sheet"] = cs,
                        ["to_a1"] = ca,
                        ["kind"] = errorByKey.ContainsKey(p) ? "error_propagation" : "precedent"
                    });
                    TraceBackward(p, depth + 1);
                }

                var (currSheet, currA1) = SplitCellKey(currentKey);
                graph.Cells.TryGetValue(currentKey, out var currCell);
                var currHasErr = errorByKey.TryGetValue(currentKey, out var currErr);
                var isRoot = currHasErr && errorPrecs.Count == 0;
                var role = currentKey.Equals(targetKey, StringComparison.OrdinalIgnoreCase)
                    ? (isRoot ? "root_cause" : (currHasErr ? "target_error" : "target"))
                    : (isRoot ? "root_cause" : (currHasErr ? "propagated_error" : "precedent"));

                if (isRoot)
                {
                    rootCauses.Add(new JsonObject
                    {
                        ["sheet_name"] = currSheet,
                        ["a1"] = currA1,
                        ["formula"] = currCell?.Formula ?? string.Empty,
                        ["value"] = currCell?.ValueNode?.DeepClone(),
                        ["error_code"] = currErr.ErrorCode,
                        ["reason"] = DiagnoseSpecificCause(currCell, currErr.ErrorCode, currErr.Reason, graph)
                    });
                }

                chainSteps.Add(new JsonObject
                {
                    ["step_index"] = chainSteps.Count + 1,
                    ["sheet_name"] = currSheet,
                    ["a1"] = currA1,
                    ["cell"] = currentKey,
                    ["formula"] = currCell?.Formula ?? string.Empty,
                    ["value"] = currCell?.ValueNode?.DeepClone(),
                    ["error_code"] = currHasErr ? currErr.ErrorCode : null,
                    ["role"] = role
                });
            }

            TraceBackward(targetKey, 0);

            var suggestions = BuildFixSuggestions(targetCell, errorCode, rootCauses, cycleNodeMap.GetValueOrDefault(targetKey));
            var chainArr = new JsonArray();
            foreach (var st in chainSteps) chainArr.Add(st);
            var rootArr = new JsonArray();
            foreach (var rc in rootCauses) rootArr.Add(rc);

            var allTraceKeys = chainSteps
                .Select(s => s["cell"]?.GetValue<string>())
                .Where(k => !string.IsNullOrWhiteSpace(k))
                .Cast<string>();
            var crossSheetJumps = BuildCrossSheetJumps(tSheet, allTraceKeys);

            var visualTrace = new JsonObject
            {
                ["target_sheet"] = tSheet,
                ["target_a1"] = tA1,
                ["error_code"] = hasError ? errorCode : null,
                ["steps"] = chainArr.DeepClone(),
                ["edges"] = traceEdges.DeepClone(),
                ["cross_sheet_jumps"] = crossSheetJumps
            };

            primaryVisualTrace ??= visualTrace;

            debugReports.Add(new JsonObject
            {
                ["sheet_name"] = tSheet,
                ["a1"] = tA1,
                ["cell"] = targetKey,
                ["formula"] = targetCell?.Formula ?? string.Empty,
                ["evaluated_value"] = targetCell?.ValueNode?.DeepClone(),
                ["has_error"] = hasError,
                ["error_code"] = hasError ? errorCode : null,
                ["is_root_cause"] = rootCauses.Any(r =>
                    string.Equals(r["sheet_name"]?.GetValue<string>(), tSheet, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(r["a1"]?.GetValue<string>(), tA1, StringComparison.OrdinalIgnoreCase)),
                ["root_causes"] = rootArr,
                ["dependency_chain"] = chainArr,
                ["fix_suggestions"] = ToJsonArray(suggestions),
                ["visual_trace"] = visualTrace
            });

            if (highlightRegions.Count < 20)
            {
                highlightRegions.Add(new JsonObject
                {
                    ["sheet_name"] = tSheet,
                    ["range_a1"] = tA1,
                    ["role"] = hasError ? "error" : "target",
                    ["label"] = hasError ? $"{tA1} ({errorCode})" : $"检查 {tA1}"
                });
            }
        }

        return new JsonObject
        {
            ["status"] = "ok",
            ["scanned_error_count"] = errorByKey.Count,
            ["circular_reference_count"] = cycles.Count,
            ["report_count"] = debugReports.Count,
            ["reports"] = debugReports,
            ["visual_trace"] = primaryVisualTrace?.DeepClone(),
            ["highlight_regions"] = highlightRegions
        };
    }

    /// <summary>
    /// Generates a dynamic formula-backed pivot / summary table on a target worksheet
    /// using native Excel SUMIFS / COUNTIFS / AVERAGEIFS / MINIFS / MAXIFS formulas,
    /// with precomputed cached values, clean visual styles, and optional grand total row/column.
    /// </summary>
    public JsonObject CreatePivotSummary(
        string snapshotJson,
        string sourceSheetName,
        string rowField,
        IReadOnlyList<PivotValueFieldSpec> valueFields,
        string? sourceRangeA1 = null,
        string? targetSheetName = null,
        string targetStartA1 = "A1",
        string? columnField = null,
        bool includeGrandTotalRow = true,
        bool includeGrandTotalColumn = true,
        bool useDynamicFormulas = true)
    {
        if (string.IsNullOrWhiteSpace(sourceSheetName))
        {
            throw new ArgumentException("source_sheet_name is required.", nameof(sourceSheetName));
        }
        if (string.IsNullOrWhiteSpace(rowField))
        {
            throw new ArgumentException("row_field is required.", nameof(rowField));
        }
        if (valueFields is null || valueFields.Count == 0)
        {
            throw new ArgumentException("At least one value_fields item is required.", nameof(valueFields));
        }

        var root = JsonNode.Parse(snapshotJson)?.AsObject()
            ?? throw new ArgumentException("Invalid Univer workbook JSON.", nameof(snapshotJson));
        var sheetsObj = root["sheets"]?.AsObject()
            ?? throw new ArgumentException("Workbook JSON missing 'sheets'.", nameof(snapshotJson));

        var srcEntry = sheetsObj
            .FirstOrDefault(kv => kv.Value is JsonObject so &&
                string.Equals(so["name"]?.GetValue<string>(), sourceSheetName, StringComparison.OrdinalIgnoreCase));
        if (srcEntry.Value is not JsonObject srcSheet)
        {
            throw new InvalidOperationException($"Source worksheet '{sourceSheetName}' not found.");
        }

        var actualSrcName = srcSheet["name"]?.GetValue<string>() ?? sourceSheetName;
        var srcBounds = ResolveSourceBounds(srcSheet, sourceRangeA1);
        var srcCellData = srcSheet["cellData"]?.AsObject() ?? new JsonObject();

        // Read headers from first row of source bounds
        var headerCount = srcBounds.EndCol - srcBounds.StartCol + 1;
        var headers = new string[headerCount];
        for (var i = 0; i < headerCount; i++)
        {
            var rawHeader = GetCellRawValueText(srcCellData, srcBounds.StartRow, srcBounds.StartCol + i);
            headers[i] = string.IsNullOrWhiteSpace(rawHeader)
                ? IndexToColumnLetters(srcBounds.StartCol + i)
                : rawHeader.Trim();
        }

        var rowFieldRelCol = ResolveFieldIndex(rowField, headers, srcBounds.StartCol);
        if (rowFieldRelCol < 0)
        {
            throw new ArgumentException($"Row field '{rowField}' not found in headers: [{string.Join(", ", headers)}].");
        }

        var colFieldRelCol = -1;
        if (!string.IsNullOrWhiteSpace(columnField))
        {
            colFieldRelCol = ResolveFieldIndex(columnField, headers, srcBounds.StartCol);
            if (colFieldRelCol < 0)
            {
                throw new ArgumentException($"Column field '{columnField}' not found in headers: [{string.Join(", ", headers)}].");
            }
        }

        var resolvedValues = new List<(int RelCol, int AbsCol, string Header, string Func, string Label)>();
        foreach (var vf in valueFields)
        {
            var rel = ResolveFieldIndex(vf.Column, headers, srcBounds.StartCol);
            if (rel < 0)
            {
                throw new ArgumentException($"Value field '{vf.Column}' not found in headers: [{string.Join(", ", headers)}].");
            }
            var func = NormalizePivotFunc(vf.Func);
            var label = string.IsNullOrWhiteSpace(vf.Label)
                ? $"{headers[rel]} ({func.ToUpperInvariant()})"
                : vf.Label.Trim();
            resolvedValues.Add((rel, srcBounds.StartCol + rel, headers[rel], func, label));
        }

        // Extract source data rows
        var dataStartRow = srcBounds.StartRow + 1;
        var dataEndRow = srcBounds.EndRow;
        var records = new List<JsonNode?[]>();
        for (var r = dataStartRow; r <= dataEndRow; r++)
        {
            var rowVals = new JsonNode?[headerCount];
            var hasAny = false;
            for (var c = 0; c < headerCount; c++)
            {
                var cell = GetCellObject(srcCellData, r, srcBounds.StartCol + c);
                rowVals[c] = cell?["v"];
                if (rowVals[c] is not null && !string.IsNullOrWhiteSpace(ExtractValueText(rowVals[c])))
                {
                    hasAny = true;
                }
            }
            if (hasAny)
            {
                records.Add(rowVals);
            }
        }

        var rowKeys = records
            .Select(rec => ExtractValueText(rec[rowFieldRelCol]) ?? "(空白)")
            .Distinct(StringComparer.Ordinal)
            .OrderBy(k => k, StringComparer.Ordinal)
            .ToList();

        var colKeys = colFieldRelCol >= 0
            ? records
                .Select(rec => ExtractValueText(rec[colFieldRelCol]) ?? "(空白)")
                .Distinct(StringComparer.Ordinal)
                .OrderBy(k => k, StringComparer.Ordinal)
                .ToList()
            : [];

        // Guard against unsafe formula injection in dimension keys
        foreach (var k in rowKeys.Concat(colKeys))
        {
            if (UnsafeFormulaRegex.IsMatch(k))
            {
                throw new InvalidOperationException($"Blocked unsafe formula content in pivot key '{k}'.");
            }
        }

        // Resolve or create target sheet
        var resolvedTargetName = string.IsNullOrWhiteSpace(targetSheetName)
            ? $"{actualSrcName}_透视汇总"
            : targetSheetName.Trim();
        if (resolvedTargetName.Length > 31) resolvedTargetName = resolvedTargetName[..31];

        var targetSheet = EnsureWorksheet(root, sheetsObj, resolvedTargetName);
        var targetCellData = targetSheet["cellData"]?.AsObject() ?? new JsonObject();
        targetSheet["cellData"] = targetCellData;
        var targetColData = targetSheet["columnData"]?.AsObject() ?? new JsonObject();
        targetSheet["columnData"] = targetColData;

        var startCoord = TryParseCellA1(targetStartA1) ?? new CellCoordinate(0, 0);
        var startR = startCoord.Row;
        var startC = startCoord.Col;

        var srcPrefix = FormatSheetPrefix(actualSrcName);
        var srcRowColLetter = IndexToColumnLetters(srcBounds.StartCol + rowFieldRelCol);
        var srcRowRange = $"{srcPrefix}${srcRowColLetter}${dataStartRow + 1}:${srcRowColLetter}${Math.Max(dataStartRow + 1, dataEndRow + 1)}";
        var srcColRange = colFieldRelCol >= 0
            ? $"{srcPrefix}${IndexToColumnLetters(srcBounds.StartCol + colFieldRelCol)}${dataStartRow + 1}:${IndexToColumnLetters(srcBounds.StartCol + colFieldRelCol)}${Math.Max(dataStartRow + 1, dataEndRow + 1)}"
            : null;

        // Build output columns layout
        var outColumns = new List<(string Header, string? ColKey, (int RelCol, int AbsCol, string Header, string Func, string Label) ValueSpec)>();
        if (colFieldRelCol >= 0)
        {
            foreach (var ck in colKeys)
            {
                foreach (var vs in resolvedValues)
                {
                    var colHeader = resolvedValues.Count == 1 ? ck : $"{ck} · {vs.Label}";
                    outColumns.Add((colHeader, ck, vs));
                }
            }
        }
        else
        {
            foreach (var vs in resolvedValues)
            {
                outColumns.Add((vs.Label, null, vs));
            }
        }

        var addGrandTotalCol = includeGrandTotalColumn && colFieldRelCol >= 0 && outColumns.Count > 1 && resolvedValues.Count == 1;
        var totalCols = 1 + outColumns.Count + (addGrandTotalCol ? 1 : 0);

        var headerStyle = new JsonObject
        {
            ["bl"] = 1,
            ["bg"] = new JsonObject { ["rgb"] = "#E2E8F0" },
            ["cl"] = new JsonObject { ["rgb"] = "#0F172A" },
            ["ht"] = 2
        };
        var rowDimStyle = new JsonObject
        {
            ["bl"] = 1,
            ["bg"] = new JsonObject { ["rgb"] = "#F8FAFC" },
            ["cl"] = new JsonObject { ["rgb"] = "#1E293B" }
        };
        var totalStyle = new JsonObject
        {
            ["bl"] = 1,
            ["bg"] = new JsonObject { ["rgb"] = "#EEF2FF" },
            ["cl"] = new JsonObject { ["rgb"] = "#1E3A8A" },
            ["n"] = new JsonObject { ["pattern"] = "#,##0.##" }
        };
        var totalLabelStyle = new JsonObject
        {
            ["bl"] = 1,
            ["bg"] = new JsonObject { ["rgb"] = "#EEF2FF" },
            ["cl"] = new JsonObject { ["rgb"] = "#1E3A8A" }
        };
        var numberStyle = new JsonObject
        {
            ["n"] = new JsonObject { ["pattern"] = "#,##0.##" }
        };

        var colWidthUnits = new int[totalCols];
        var previewRows = new JsonArray();
        var formulaCount = 0;

        // 1. Write header row
        var headerTitle = colFieldRelCol >= 0 ? $"{headers[rowFieldRelCol]} / {headers[colFieldRelCol]}" : headers[rowFieldRelCol];
        SetCell(targetCellData, startR, startC, headerTitle, null, headerStyle);
        colWidthUnits[0] = Math.Max(colWidthUnits[0], DisplayWidth(headerTitle));

        var previewHeader = new JsonArray { headerTitle };
        for (var i = 0; i < outColumns.Count; i++)
        {
            SetCell(targetCellData, startR, startC + 1 + i, outColumns[i].Header, null, headerStyle);
            colWidthUnits[1 + i] = Math.Max(colWidthUnits[1 + i], DisplayWidth(outColumns[i].Header));
            previewHeader.Add(outColumns[i].Header);
        }
        if (addGrandTotalCol)
        {
            SetCell(targetCellData, startR, startC + totalCols - 1, "总计", null, headerStyle);
            colWidthUnits[totalCols - 1] = Math.Max(colWidthUnits[totalCols - 1], DisplayWidth("总计"));
            previewHeader.Add("总计");
        }
        previewRows.Add(previewHeader);

        // 2. Write pivot data rows
        var rowKeyColLetter = IndexToColumnLetters(startC);
        for (var rIdx = 0; rIdx < rowKeys.Count; rIdx++)
        {
            var rk = rowKeys[rIdx];
            var outRow = startR + 1 + rIdx;
            var outRow1 = outRow + 1;
            SetCell(targetCellData, outRow, startC, rk, null, rowDimStyle);
            colWidthUnits[0] = Math.Max(colWidthUnits[0], DisplayWidth(rk));

            var previewRow = new JsonArray { rk };
            var rowSum = 0.0;

            for (var cIdx = 0; cIdx < outColumns.Count; cIdx++)
            {
                var spec = outColumns[cIdx];
                var outCol = startC + 1 + cIdx;
                var matching = records.Where(rec =>
                    string.Equals(ExtractValueText(rec[rowFieldRelCol]) ?? "(空白)", rk, StringComparison.Ordinal) &&
                    (spec.ColKey is null || string.Equals(ExtractValueText(rec[colFieldRelCol]) ?? "(空白)", spec.ColKey, StringComparison.Ordinal)))
                    .ToList();

                var computed = ComputeAggregate(matching, spec.ValueSpec.RelCol, spec.ValueSpec.Func);
                rowSum += computed;

                string? formula = null;
                if (useDynamicFormulas)
                {
                    var valColLetter = IndexToColumnLetters(spec.ValueSpec.AbsCol);
                    var valRange = $"{srcPrefix}${valColLetter}${dataStartRow + 1}:${valColLetter}${Math.Max(dataStartRow + 1, dataEndRow + 1)}";
                    var rowCritCell = $"${rowKeyColLetter}{outRow1}";
                    var colCritExpr = spec.ColKey is not null
                        ? (resolvedValues.Count == 1
                            ? $"{IndexToColumnLetters(outCol)}${startR + 1}"
                            : $"\"{spec.ColKey.Replace("\"", "\"\"")}\"")
                        : null;

                    formula = BuildPivotFormula(spec.ValueSpec.Func, valRange, srcRowRange, rowCritCell, srcColRange, colCritExpr);
                    formulaCount++;
                }

                SetCell(targetCellData, outRow, outCol, computed, formula, numberStyle);
                colWidthUnits[1 + cIdx] = Math.Max(colWidthUnits[1 + cIdx], DisplayWidth(computed.ToString("N2", CultureInfo.InvariantCulture)));
                previewRow.Add(computed);
            }

            if (addGrandTotalCol)
            {
                var totalColIdx = startC + totalCols - 1;
                var firstDataColLetter = IndexToColumnLetters(startC + 1);
                var lastDataColLetter = IndexToColumnLetters(startC + outColumns.Count);
                var rowTotalFormula = useDynamicFormulas ? $"=SUM({firstDataColLetter}{outRow1}:{lastDataColLetter}{outRow1})" : null;
                if (rowTotalFormula is not null) formulaCount++;
                var roundedRowSum = Math.Round(rowSum, 6);
                SetCell(targetCellData, outRow, totalColIdx, roundedRowSum, rowTotalFormula, totalStyle);
                colWidthUnits[totalCols - 1] = Math.Max(colWidthUnits[totalCols - 1], DisplayWidth(roundedRowSum.ToString("N2", CultureInfo.InvariantCulture)));
                previewRow.Add(roundedRowSum);
            }

            if (previewRows.Count < 25) previewRows.Add(previewRow);
        }

        // 3. Optional grand total row
        var lastRow = startR + rowKeys.Count;
        if (includeGrandTotalRow && rowKeys.Count > 0)
        {
            var totalRow = startR + 1 + rowKeys.Count;
            lastRow = totalRow;
            var firstDataRow1 = startR + 2;
            var lastDataRow1 = startR + 1 + rowKeys.Count;

            SetCell(targetCellData, totalRow, startC, "总计", null, totalLabelStyle);
            var totalPreview = new JsonArray { "总计" };

            for (var cIdx = 0; cIdx < outColumns.Count; cIdx++)
            {
                var spec = outColumns[cIdx];
                var outCol = startC + 1 + cIdx;
                var colLetter = IndexToColumnLetters(outCol);
                var colRange = $"{colLetter}{firstDataRow1}:{colLetter}{lastDataRow1}";
                var matchingAll = records.Where(rec =>
                    spec.ColKey is null || string.Equals(ExtractValueText(rec[colFieldRelCol]) ?? "(空白)", spec.ColKey, StringComparison.Ordinal))
                    .ToList();
                var grandVal = ComputeAggregate(matchingAll, spec.ValueSpec.RelCol, spec.ValueSpec.Func);
                var aggFn = spec.ValueSpec.Func switch
                {
                    "average" => "AVERAGE",
                    "min" => "MIN",
                    "max" => "MAX",
                    _ => "SUM"
                };
                var formula = useDynamicFormulas ? $"={aggFn}({colRange})" : null;
                if (formula is not null) formulaCount++;
                SetCell(targetCellData, totalRow, outCol, grandVal, formula, totalStyle);
                totalPreview.Add(grandVal);
            }

            if (addGrandTotalCol)
            {
                var totalColIdx = startC + totalCols - 1;
                var colLetter = IndexToColumnLetters(totalColIdx);
                var grandAll = ComputeAggregate(records, resolvedValues[0].RelCol, resolvedValues[0].Func);
                var formula = useDynamicFormulas ? $"=SUM({colLetter}{firstDataRow1}:{colLetter}{lastDataRow1})" : null;
                if (formula is not null) formulaCount++;
                SetCell(targetCellData, totalRow, totalColIdx, grandAll, formula, totalStyle);
                totalPreview.Add(grandAll);
            }

            previewRows.Add(totalPreview);
        }

        // Auto-fit column widths
        for (var i = 0; i < totalCols; i++)
        {
            var px = Math.Clamp((int)Math.Round(colWidthUnits[i] * 8.8 + 26), 76, 320);
            targetColData[(startC + i).ToString(CultureInfo.InvariantCulture)] = new JsonObject { ["w"] = px };
        }

        // Ensure sheet dimensions cover pivot table
        targetSheet["rowCount"] = Math.Max(targetSheet["rowCount"]?.GetValue<int?>() ?? 100, lastRow + 25);
        targetSheet["columnCount"] = Math.Max(targetSheet["columnCount"]?.GetValue<int?>() ?? 26, startC + totalCols + 8);

        var writtenRange = new RangeBounds(startR, startC, lastRow, startC + totalCols - 1).ToA1();
        var highlightRegions = new JsonArray
        {
            new JsonObject
            {
                ["sheet_name"] = actualSrcName,
                ["range_a1"] = srcBounds.ToA1(),
                ["role"] = "source",
                ["label"] = $"源数据 {actualSrcName}!{srcBounds.ToA1()}"
            },
            new JsonObject
            {
                ["sheet_name"] = resolvedTargetName,
                ["range_a1"] = writtenRange,
                ["role"] = "pivot",
                ["label"] = $"动态透视表 {writtenRange}"
            }
        };

        return new JsonObject
        {
            ["status"] = "ok",
            ["source_sheet_name"] = actualSrcName,
            ["source_range_a1"] = srcBounds.ToA1(),
            ["target_sheet_name"] = resolvedTargetName,
            ["written_range_a1"] = writtenRange,
            ["row_field"] = headers[rowFieldRelCol],
            ["column_field"] = colFieldRelCol >= 0 ? headers[colFieldRelCol] : null,
            ["row_keys"] = ToJsonArray(rowKeys),
            ["column_keys"] = ToJsonArray(colKeys),
            ["row_count"] = rowKeys.Count,
            ["col_count"] = totalCols,
            ["formula_count"] = formulaCount,
            ["use_dynamic_formulas"] = useDynamicFormulas,
            ["preview_rows"] = previewRows,
            ["highlight_regions"] = highlightRegions,
            ["snapshot_json"] = root.ToJsonString()
        };
    }

    public sealed record PivotValueFieldSpec(string Column, string Func = "sum", string? Label = null);

    private static string BuildPivotFormula(
        string func,
        string valRange,
        string rowRange,
        string rowCritCell,
        string? colRange,
        string? colCritExpr)
    {
        var hasCol = !string.IsNullOrEmpty(colRange) && !string.IsNullOrEmpty(colCritExpr);
        return func switch
        {
            "count" => hasCol
                ? $"=COUNTIFS({rowRange},{rowCritCell},{colRange},{colCritExpr})"
                : $"=COUNTIFS({rowRange},{rowCritCell})",
            "average" => hasCol
                ? $"=IFERROR(AVERAGEIFS({valRange},{rowRange},{rowCritCell},{colRange},{colCritExpr}),0)"
                : $"=IFERROR(AVERAGEIFS({valRange},{rowRange},{rowCritCell}),0)",
            "min" => hasCol
                ? $"=MINIFS({valRange},{rowRange},{rowCritCell},{colRange},{colCritExpr})"
                : $"=MINIFS({valRange},{rowRange},{rowCritCell})",
            "max" => hasCol
                ? $"=MAXIFS({valRange},{rowRange},{rowCritCell},{colRange},{colCritExpr})"
                : $"=MAXIFS({valRange},{rowRange},{rowCritCell})",
            _ => hasCol
                ? $"=SUMIFS({valRange},{rowRange},{rowCritCell},{colRange},{colCritExpr})"
                : $"=SUMIFS({valRange},{rowRange},{rowCritCell})"
        };
    }

    private static double ComputeAggregate(List<JsonNode?[]> rows, int relCol, string func)
    {
        if (func == "count")
        {
            return rows.Count(r => r[relCol] is not null && !string.IsNullOrWhiteSpace(ExtractValueText(r[relCol])));
        }

        var nums = new List<double>();
        foreach (var r in rows)
        {
            if (TryExtractNumber(r[relCol], out var n)) nums.Add(n);
        }
        if (nums.Count == 0) return 0;

        var raw = func switch
        {
            "average" => nums.Average(),
            "min" => nums.Min(),
            "max" => nums.Max(),
            _ => nums.Sum()
        };
        return Math.Round(raw, 6);
    }

    private static string NormalizePivotFunc(string? func) =>
        (func ?? "sum").Trim().ToLowerInvariant() switch
        {
            "avg" or "average" => "average",
            "count" or "cnt" => "count",
            "min" => "min",
            "max" => "max",
            _ => "sum"
        };

    private static RangeBounds ResolveSourceBounds(JsonObject srcSheet, string? sourceRangeA1)
    {
        if (!string.IsNullOrWhiteSpace(sourceRangeA1))
        {
            return TryParseRangeA1(sourceRangeA1)
                ?? throw new ArgumentException($"Invalid source_range_a1 '{sourceRangeA1}'.");
        }

        var cellData = srcSheet["cellData"]?.AsObject();
        if (cellData is null || cellData.Count == 0)
        {
            throw new InvalidOperationException("Source worksheet contains no data.");
        }

        var minR = int.MaxValue;
        var maxR = 0;
        var minC = int.MaxValue;
        var maxC = 0;
        foreach (var (rk, rv) in cellData)
        {
            if (!int.TryParse(rk, out var r) || rv is not JsonObject rowObj) continue;
            foreach (var (ck, cv) in rowObj)
            {
                if (!int.TryParse(ck, out var c) || cv is not JsonObject) continue;
                minR = Math.Min(minR, r);
                maxR = Math.Max(maxR, r);
                minC = Math.Min(minC, c);
                maxC = Math.Max(maxC, c);
            }
        }

        if (minR == int.MaxValue)
        {
            throw new InvalidOperationException("Source worksheet contains no cells.");
        }
        return new RangeBounds(minR, minC, maxR, maxC);
    }

    private static int ResolveFieldIndex(string spec, string[] headers, int startCol)
    {
        var trimmed = spec.Trim();
        for (var i = 0; i < headers.Length; i++)
        {
            if (string.Equals(headers[i], trimmed, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }

        if (Regex.IsMatch(trimmed, "^[A-Za-z]{1,3}$"))
        {
            var absCol = ColumnLettersToIndex(trimmed);
            var rel = absCol - startCol;
            if (rel >= 0 && rel < headers.Length) return rel;
        }

        return -1;
    }

    private static JsonObject EnsureWorksheet(JsonObject root, JsonObject sheetsObj, string targetName)
    {
        foreach (var kv in sheetsObj)
        {
            if (kv.Value is JsonObject existing &&
                string.Equals(existing["name"]?.GetValue<string>(), targetName, StringComparison.OrdinalIgnoreCase))
            {
                return existing;
            }
        }

        var newId = $"sheet-pivot-{Guid.NewGuid().ToString("N")[..6]}";
        var sheetObj = new JsonObject
        {
            ["id"] = newId,
            ["name"] = targetName,
            ["rowCount"] = 100,
            ["columnCount"] = 26,
            ["cellData"] = new JsonObject(),
            ["columnData"] = new JsonObject()
        };
        sheetsObj[newId] = sheetObj;
        var sheetOrder = root["sheetOrder"]?.AsArray();
        if (sheetOrder is null)
        {
            sheetOrder = new JsonArray();
            root["sheetOrder"] = sheetOrder;
        }
        sheetOrder.Add(newId);
        return sheetObj;
    }

    private static void SetCell(JsonObject cellData, int row, int col, object? value, string? formula, JsonObject? style)
    {
        var rKey = row.ToString(CultureInfo.InvariantCulture);
        var cKey = col.ToString(CultureInfo.InvariantCulture);
        var rowObj = cellData[rKey]?.AsObject();
        if (rowObj is null)
        {
            rowObj = new JsonObject();
            cellData[rKey] = rowObj;
        }

        var cellObj = new JsonObject();
        if (value is string sv) cellObj["v"] = sv;
        else if (value is double dv) cellObj["v"] = dv;
        else if (value is int iv) cellObj["v"] = iv;
        else if (value is bool bv) cellObj["v"] = bv;

        if (!string.IsNullOrWhiteSpace(formula))
        {
            cellObj["f"] = formula;
        }
        if (style is not null)
        {
            cellObj["s"] = style.DeepClone();
        }
        rowObj[cKey] = cellObj;
    }

    private static JsonObject? GetCellObject(JsonObject cellData, int row, int col) =>
        cellData[row.ToString(CultureInfo.InvariantCulture)]?[col.ToString(CultureInfo.InvariantCulture)] as JsonObject;

    private static string? GetCellRawValueText(JsonObject cellData, int row, int col)
    {
        var cell = GetCellObject(cellData, row, col);
        return ExtractValueText(cell?["v"]);
    }

    private static string? ExtractValueText(JsonNode? node)
    {
        if (node is null) return null;
        if (node is JsonValue jv)
        {
            if (jv.TryGetValue<string>(out var s)) return s;
            if (jv.TryGetValue<double>(out var d)) return d.ToString(CultureInfo.InvariantCulture);
            if (jv.TryGetValue<bool>(out var b)) return b ? "TRUE" : "FALSE";
        }
        return node.ToJsonString();
    }

    private static bool TryExtractNumber(JsonNode? node, out double number)
    {
        number = 0;
        if (node is not JsonValue jv) return false;
        if (jv.TryGetValue<double>(out var d) && double.IsFinite(d))
        {
            number = d;
            return true;
        }
        if (jv.TryGetValue<int>(out var i))
        {
            number = i;
            return true;
        }
        if (jv.TryGetValue<string>(out var s) &&
            double.TryParse(s.Trim(), NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out var parsed) &&
            double.IsFinite(parsed))
        {
            number = parsed;
            return true;
        }
        return false;
    }

    private static int DisplayWidth(string? text)
    {
        if (string.IsNullOrEmpty(text)) return 0;
        var w = 0;
        foreach (var ch in text) w += ch > 255 ? 2 : 1;
        return w;
    }

    private static WorkbookGraph BuildWorkbookGraph(string snapshotJson)
    {
        var root = JsonNode.Parse(snapshotJson)?.AsObject()
            ?? throw new ArgumentException("Invalid Univer workbook JSON.", nameof(snapshotJson));
        var sheetsObj = root["sheets"]?.AsObject() ?? new JsonObject();

        var sheetNames = new List<string>();
        var canonical = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var cells = new Dictionary<string, CellRecord>(StringComparer.OrdinalIgnoreCase);

        foreach (var (sheetId, sheetNode) in sheetsObj)
        {
            if (sheetNode is not JsonObject sheetObj) continue;
            var name = sheetObj["name"]?.GetValue<string>();
            if (string.IsNullOrWhiteSpace(name)) name = sheetId;
            sheetNames.Add(name);
            canonical.TryAdd(name, name);

            if (sheetObj["cellData"] is not JsonObject cellData) continue;
            foreach (var (rKey, rowNode) in cellData)
            {
                if (!int.TryParse(rKey, out var r) || rowNode is not JsonObject rowObj) continue;
                foreach (var (cKey, cellNode) in rowObj)
                {
                    if (!int.TryParse(cKey, out var c) || cellNode is not JsonObject cellObj) continue;
                    var a1 = $"{IndexToColumnLetters(c)}{r + 1}";
                    var key = $"{name}!{a1}";
                    var vNode = cellObj["v"];
                    var vText = ExtractValueText(vNode);
                    var num = TryExtractNumber(vNode, out var parsedNum) ? parsedNum : (double?)null;
                    var formula = cellObj["f"]?.GetValue<string>();
                    cells[key] = new CellRecord(sheetId, name, r, c, a1, key, vNode, vText, num, formula);
                }
            }
        }

        var formulaTokens = new Dictionary<string, List<FormulaReferenceToken>>(StringComparer.OrdinalIgnoreCase);
        var precedents = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        var dependents = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        var brokenRefs = new List<JsonObject>();

        foreach (var cell in cells.Values)
        {
            if (string.IsNullOrWhiteSpace(cell.Formula) || !cell.Formula.TrimStart().StartsWith('='))
            {
                continue;
            }

            if (cell.Formula.Contains("#REF!", StringComparison.OrdinalIgnoreCase))
            {
                brokenRefs.Add(new JsonObject
                {
                    ["sheet_name"] = cell.SheetName,
                    ["a1"] = cell.A1,
                    ["formula"] = cell.Formula,
                    ["missing_sheet"] = null,
                    ["reason"] = "Formula contains #REF! broken cell or sheet reference."
                });
            }

            var tokens = ExtractFormulaReferenceTokens(cell.Formula, cell.SheetName);
            formulaTokens[cell.Key] = tokens;

            var depKeys = new List<string>();
            var seenDep = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var tok in tokens)
            {
                if (tok.ExplicitSheet && !canonical.ContainsKey(tok.SheetName))
                {
                    brokenRefs.Add(new JsonObject
                    {
                        ["sheet_name"] = cell.SheetName,
                        ["a1"] = cell.A1,
                        ["formula"] = cell.Formula,
                        ["missing_sheet"] = tok.SheetName,
                        ["reason"] = $"Referenced worksheet '{tok.SheetName}' does not exist in workbook."
                    });
                    continue;
                }

                var targetSheet = canonical.TryGetValue(tok.SheetName, out var canon) ? canon : tok.SheetName;
                var expanded = 0;
                for (var r = tok.Bounds.StartRow; r <= tok.Bounds.EndRow && expanded < 500; r++)
                {
                    for (var c = tok.Bounds.StartCol; c <= tok.Bounds.EndCol && expanded < 500; c++)
                    {
                        var depKey = $"{targetSheet}!{IndexToColumnLetters(c)}{r + 1}";
                        if (seenDep.Add(depKey))
                        {
                            depKeys.Add(depKey);
                            if (!dependents.TryGetValue(depKey, out var depList))
                            {
                                depList = [];
                                dependents[depKey] = depList;
                            }
                            depList.Add(cell.Key);
                        }
                        expanded++;
                    }
                }
            }

            precedents[cell.Key] = depKeys;
        }

        return new WorkbookGraph
        {
            Root = root,
            SheetNames = sheetNames,
            SheetNameCanonical = canonical,
            Cells = cells,
            FormulaTokens = formulaTokens,
            Precedents = precedents,
            Dependents = dependents,
            BrokenReferences = brokenRefs
        };
    }

    private static string? ResolveCanonicalSheetName(WorkbookGraph graph, string? sheetName)
    {
        if (string.IsNullOrWhiteSpace(sheetName)) return null;
        return graph.SheetNameCanonical.TryGetValue(sheetName.Trim(), out var canon) ? canon : sheetName.Trim();
    }

    private static List<List<string>> DetectCircularReferences(WorkbookGraph graph)
    {
        var cycles = new List<List<string>>();
        var seenSigs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var state = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var stack = new List<string>();

        void Dfs(string node)
        {
            state[node] = 1;
            stack.Add(node);
            if (graph.Precedents.TryGetValue(node, out var nexts))
            {
                foreach (var next in nexts)
                {
                    var st = state.GetValueOrDefault(next, 0);
                    if (st == 1)
                    {
                        var startIdx = stack.FindIndex(x => string.Equals(x, next, StringComparison.OrdinalIgnoreCase));
                        if (startIdx >= 0)
                        {
                            var cyc = stack.Skip(startIdx).Append(next).ToList();
                            var sig = string.Join("|", cyc.Take(cyc.Count - 1).OrderBy(x => x, StringComparer.OrdinalIgnoreCase));
                            if (seenSigs.Add(sig) && cycles.Count < 25)
                            {
                                cycles.Add(cyc);
                            }
                        }
                    }
                    else if (st == 0 && graph.Precedents.ContainsKey(next))
                    {
                        Dfs(next);
                    }
                }
            }
            stack.RemoveAt(stack.Count - 1);
            state[node] = 2;
        }

        foreach (var node in graph.Precedents.Keys)
        {
            if (state.GetValueOrDefault(node, 0) == 0) Dfs(node);
        }

        return cycles;
    }

    private static List<string> CollectTransitive(string startKey, Dictionary<string, List<string>> adj, int maxCount)
    {
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var queue = new Queue<string>();
        if (adj.TryGetValue(startKey, out var initial))
        {
            foreach (var item in initial) queue.Enqueue(item);
        }

        var ordered = new List<string>();
        while (queue.Count > 0 && ordered.Count < maxCount)
        {
            var curr = queue.Dequeue();
            if (curr.Equals(startKey, StringComparison.OrdinalIgnoreCase) || !visited.Add(curr)) continue;
            ordered.Add(curr);
            if (adj.TryGetValue(curr, out var nexts))
            {
                foreach (var nxt in nexts)
                {
                    if (!visited.Contains(nxt) && !nxt.Equals(startKey, StringComparison.OrdinalIgnoreCase))
                    {
                        queue.Enqueue(nxt);
                    }
                }
            }
        }
        return ordered;
    }

    private static JsonArray BuildVisualTraceEdges(string focusKey, WorkbookGraph graph, bool includeDependents)
    {
        var edges = new JsonArray();
        var (fs, fa) = SplitCellKey(focusKey);

        if (graph.Precedents.TryGetValue(focusKey, out var directPrec))
        {
            foreach (var p in directPrec.Take(20))
            {
                var (ps, pa) = SplitCellKey(p);
                edges.Add(new JsonObject
                {
                    ["from_sheet"] = ps,
                    ["from_a1"] = pa,
                    ["to_sheet"] = fs,
                    ["to_a1"] = fa,
                    ["kind"] = "precedent"
                });
            }
        }

        if (includeDependents && graph.Dependents.TryGetValue(focusKey, out var directDep))
        {
            foreach (var d in directDep.Take(20))
            {
                var (ds, da) = SplitCellKey(d);
                edges.Add(new JsonObject
                {
                    ["from_sheet"] = fs,
                    ["from_a1"] = fa,
                    ["to_sheet"] = ds,
                    ["to_a1"] = da,
                    ["kind"] = "dependent"
                });
            }
        }

        return edges;
    }

    private static JsonArray BuildCrossSheetJumps(string currentSheet, IEnumerable<string> keys)
    {
        var jumps = new JsonArray();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var k in keys)
        {
            var (s, a1) = SplitCellKey(k);
            if (string.Equals(s, currentSheet, StringComparison.OrdinalIgnoreCase)) continue;
            if (seen.Add(k) && jumps.Count < 12)
            {
                jumps.Add(new JsonObject
                {
                    ["sheet_name"] = s,
                    ["a1"] = a1,
                    ["cell"] = k
                });
            }
        }
        return jumps;
    }

    private static string DiagnoseSpecificCause(CellRecord? cell, string errorCode, string defaultReason, WorkbookGraph graph)
    {
        if (cell?.Formula is null) return defaultReason;

        if (errorCode == "#DIV/0!")
        {
            if (graph.Precedents.TryGetValue(cell.Key, out var precs))
            {
                var zeroCells = precs
                    .Where(p => !graph.Cells.TryGetValue(p, out var pc) || pc.NumericValue is 0 or null)
                    .Take(3)
                    .ToList();
                if (zeroCells.Count > 0)
                {
                    return $"Division by zero or empty cell(s): {string.Join(", ", zeroCells)}.";
                }
            }
            return "Formula divides by zero (0 or blank denominator).";
        }

        if (errorCode == "#VALUE!")
        {
            if (graph.Precedents.TryGetValue(cell.Key, out var precs))
            {
                var textCells = precs
                    .Where(p => graph.Cells.TryGetValue(p, out var pc) && pc.NumericValue is null && !string.IsNullOrWhiteSpace(pc.ValueText))
                    .Take(3)
                    .ToList();
                if (textCells.Count > 0)
                {
                    return $"Non-numeric text value used in arithmetic/function: {string.Join(", ", textCells)}.";
                }
            }
            return "Formula received an argument of the wrong data type (e.g., text in a numeric operation).";
        }

        return defaultReason;
    }

    private static List<string> BuildFixSuggestions(
        CellRecord? targetCell,
        string errorCode,
        List<JsonObject> rootCauses,
        List<string>? cyclePath)
    {
        var list = new List<string>();
        var formula = targetCell?.Formula ?? string.Empty;

        switch (errorCode)
        {
            case "#DIV/0!":
                list.Add("检查除数单元格是否为 0 或空值，先补全分母数据。");
                if (formula.StartsWith('='))
                {
                    list.Add($"使用 IFERROR 防护公式：=IFERROR({formula[1..]}, 0)");
                }
                break;
            case "#REF!":
                list.Add("检查被引用的工作表或行列是否已被删除/重命名，修正失效的单元格或跨表引用。");
                list.Add("如需恢复误删数据，可通过右侧 LayerFS 版本线回滚至删除前的快照层。");
                break;
            case "#NAME?":
                list.Add("检查公式中的函数名拼写（例如 SUM / AVERAGE / VLOOKUP / SUMIFS）及未加双引号的文本常量。");
                break;
            case "#VALUE!":
                list.Add("检查参与数值运算的前驱单元格是否混入了带单位或符号的文本（如 \"¥120\"、\"180+\"），清洗为纯数值后再计算。");
                break;
            case "#N/A":
                list.Add("检查 VLOOKUP/XLOOKUP/MATCH 的查找值是否存在多余空格或类型不一致（文本 vs 数字）。");
                if (formula.StartsWith('='))
                {
                    list.Add($"使用 IFNA/IFERROR 指定默认返回值：=IFNA({formula[1..]}, \"未匹配\")");
                }
                break;
            case "#NUM!":
                list.Add("检查数学函数输入值是否越界（如负数开平方、对数非正数或迭代不收敛）。");
                break;
            case "CIRCULAR_REF":
                if (cyclePath is { Count: > 1 })
                {
                    list.Add($"检测到循环引用环路：{string.Join(" → ", cyclePath)}，请断开环路中的自引用或反向依赖。");
                }
                else
                {
                    list.Add("断开单元格之间的循环引用依赖，避免公式直接或间接引用自身。");
                }
                break;
            case "OK":
                list.Add("当前单元格未检测到公式错误。");
                break;
            default:
                list.Add($"检查公式 {formula} 及其前驱依赖单元格的数据有效性。");
                break;
        }

        if (rootCauses.Count > 0 && targetCell is not null)
        {
            var upstream = rootCauses
                .Select(r => $"{r["sheet_name"]?.GetValue<string>()}!{r["a1"]?.GetValue<string>()}")
                .Where(k => !string.Equals(k, targetCell.Key, StringComparison.OrdinalIgnoreCase))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (upstream.Count > 0)
            {
                list.Insert(0, $"优先修复上游根因单元格：{string.Join("、", upstream)}，下游错误将自动解除。");
            }
        }

        return list;
    }

    private static (string Sheet, string A1) SplitCellKey(string key)
    {
        var idx = key.LastIndexOf('!');
        return idx >= 0 ? (key[..idx], key[(idx + 1)..]) : ("Sheet1", key);
    }

    private static JsonArray ToJsonArray(IEnumerable<string> items)
    {
        var arr = new JsonArray();
        foreach (var item in items) arr.Add(item);
        return arr;
    }
}

using System.Globalization;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using Studio.Host.Adapters.Pdf;
using A = DocumentFormat.OpenXml.Drawing;
using C = DocumentFormat.OpenXml.Drawing.Charts;
using P = DocumentFormat.OpenXml.Presentation;

namespace Studio.Host.Adapters.Ppt;

public static class PptChartTableEngine
{
    private const uint CatAxisId = 111111111U;
    private const uint ValAxisId = 222222222U;
    private const string ChartUri = "http://schemas.openxmlformats.org/drawingml/2006/chart";
    private const string TableUri = "http://schemas.openxmlformats.org/drawingml/2006/table";

    private static readonly string[] DefaultSeriesColors =
    [
        "2563EB", "059669", "D97706", "7C3AED", "0891B2", "DC2626"
    ];

    public static PptManageTableOrChartResult Execute(
        SlidePart slidePart,
        string slideId,
        int slideNumber,
        long slideCx,
        long slideCy,
        PptManageTableOrChartRequest req)
    {
        var shapeTree = slidePart.Slide?.CommonSlideData?.ShapeTree
            ?? throw new InvalidDataException($"Slide {slideNumber} is missing ShapeTree.");
        var action = req.Action?.Trim().ToLowerInvariant()
            ?? throw new ArgumentException("Action is required.", nameof(req));

        switch (action)
        {
            case "create_table":
            {
                var headers = req.Headers ?? [];
                var bodyRows = req.Rows ?? [];
                if (headers.Count == 0 && bodyRows.Count == 0)
                {
                    throw new ArgumentException("create_table requires Headers or Rows.");
                }

                var colCount = Math.Max(headers.Count, bodyRows.Count > 0 ? bodyRows.Max(r => r.Count) : 0);
                if (colCount == 0)
                {
                    throw new ArgumentException("Table must have at least one column.");
                }

                var allRows = new List<IReadOnlyList<string>>();
                if (headers.Count > 0) allRows.Add(PadRow(headers, colCount));
                foreach (var r in bodyRows) allRows.Add(PadRow(r, colCount));

                var (x, y, w, h) = ToEmuBox(req.BBox, slideCx, slideCy, 0.08, 0.25, 0.92, 0.78);
                var nextXmlId = NextDrawingId(shapeTree);
                var existingTableCount = shapeTree.Descendants<A.Table>().Count();
                var name = string.IsNullOrWhiteSpace(req.Name) ? $"Table {existingTableCount + 1}" : req.Name!.Trim();
                var headerFill = PptStyleResolver.StripHash(req.HeaderFillHex);
                if (headerFill.Length != 6) headerFill = "2563EB";

                var gf = CreateStyledTableGraphicFrame(nextXmlId, name, x, y, w, h, allRows, headerFill);
                shapeTree.AppendChild(gf);
                slidePart.Slide!.Save();

                var targetId = $"{slideId}_tbl{existingTableCount + 1:D3}";
                return new PptManageTableOrChartResult(action, slideId, slideNumber, targetId, TableRows: allRows, Chart: null);
            }
            case "set_table_cell":
            {
                var table = ResolveTable(shapeTree, req.TargetId, out var tblId);
                var rIdx = req.RowIndex ?? throw new ArgumentException("RowIndex (1-based) is required.");
                var cIdx = req.ColumnIndex ?? throw new ArgumentException("ColumnIndex (1-based) is required.");
                var rows = table.Elements<A.TableRow>().ToList();
                if (rIdx < 1 || rIdx > rows.Count) throw new ArgumentOutOfRangeException(nameof(req.RowIndex), $"RowIndex {rIdx} out of range (1..{rows.Count}).");
                var cells = rows[rIdx - 1].Elements<A.TableCell>().ToList();
                if (cIdx < 1 || cIdx > cells.Count) throw new ArgumentOutOfRangeException(nameof(req.ColumnIndex), $"ColumnIndex {cIdx} out of range (1..{cells.Count}).");

                SetCellText(cells[cIdx - 1], req.CellText ?? string.Empty);
                slidePart.Slide!.Save();
                return new PptManageTableOrChartResult(action, slideId, slideNumber, tblId, TableRows: ReadTableRows(table), Chart: null);
            }
            case "add_table_row":
            {
                var table = ResolveTable(shapeTree, req.TargetId, out var tblId);
                var colCount = table.TableGrid?.Elements<A.GridColumn>().Count()
                    ?? table.Elements<A.TableRow>().FirstOrDefault()?.Elements<A.TableCell>().Count()
                    ?? 1;
                var rowValues = PadRow(req.RowValues ?? [], colCount);
                var templateRow = table.Elements<A.TableRow>().LastOrDefault();
                var rowHeight = templateRow?.Height?.Value ?? 400_000L;

                var newRow = new A.TableRow { Height = rowHeight };
                for (var c = 0; c < colCount; c++)
                {
                    newRow.AppendChild(CreateTableCell(rowValues[c], isHeader: false, headerFillHex: null));
                }

                var rows = table.Elements<A.TableRow>().ToList();
                if (req.RowIndex is int insertAt && insertAt >= 1 && insertAt <= rows.Count)
                {
                    table.InsertBefore(newRow, rows[insertAt - 1]);
                }
                else
                {
                    table.AppendChild(newRow);
                }

                slidePart.Slide!.Save();
                return new PptManageTableOrChartResult(action, slideId, slideNumber, tblId, TableRows: ReadTableRows(table), Chart: null);
            }
            case "delete_table_row":
            {
                var table = ResolveTable(shapeTree, req.TargetId, out var tblId);
                var rows = table.Elements<A.TableRow>().ToList();
                if (rows.Count <= 1) throw new InvalidOperationException("Cannot delete the last remaining row of a table.");
                var rIdx = req.RowIndex ?? throw new ArgumentException("RowIndex (1-based) is required.");
                if (rIdx < 1 || rIdx > rows.Count) throw new ArgumentOutOfRangeException(nameof(req.RowIndex), $"RowIndex {rIdx} out of range (1..{rows.Count}).");
                rows[rIdx - 1].Remove();
                slidePart.Slide!.Save();
                return new PptManageTableOrChartResult(action, slideId, slideNumber, tblId, TableRows: ReadTableRows(table), Chart: null);
            }
            case "add_table_column":
            {
                var table = ResolveTable(shapeTree, req.TargetId, out var tblId);
                var grid = table.TableGrid ?? throw new InvalidDataException("Table is missing TableGrid.");
                var cols = grid.Elements<A.GridColumn>().ToList();
                var newColCount = cols.Count + 1;
                var totalWidth = cols.Sum(c => c.Width?.Value ?? 1_500_000L);
                var newColWidth = Math.Max(300_000L, totalWidth / newColCount);

                var insertIdx = req.ColumnIndex is int ci ? Math.Clamp(ci - 1, 0, cols.Count) : cols.Count;
                var newGridCol = new A.GridColumn { Width = newColWidth };
                if (insertIdx < cols.Count)
                {
                    grid.InsertBefore(newGridCol, cols[insertIdx]);
                }
                else
                {
                    grid.AppendChild(newGridCol);
                }
                foreach (var gc in grid.Elements<A.GridColumn>())
                {
                    gc.Width = newColWidth;
                }

                var colValues = req.ColumnValues ?? [];
                var rows = table.Elements<A.TableRow>().ToList();
                for (var r = 0; r < rows.Count; r++)
                {
                    var text = r < colValues.Count ? colValues[r] : string.Empty;
                    var cell = CreateTableCell(text, isHeader: r == 0, headerFillHex: r == 0 ? "2563EB" : null);
                    var existingCells = rows[r].Elements<A.TableCell>().ToList();
                    if (insertIdx < existingCells.Count)
                    {
                        rows[r].InsertBefore(cell, existingCells[insertIdx]);
                    }
                    else
                    {
                        rows[r].AppendChild(cell);
                    }
                }

                slidePart.Slide!.Save();
                return new PptManageTableOrChartResult(action, slideId, slideNumber, tblId, TableRows: ReadTableRows(table), Chart: null);
            }
            case "delete_table_column":
            {
                var table = ResolveTable(shapeTree, req.TargetId, out var tblId);
                var grid = table.TableGrid ?? throw new InvalidDataException("Table is missing TableGrid.");
                var cols = grid.Elements<A.GridColumn>().ToList();
                if (cols.Count <= 1) throw new InvalidOperationException("Cannot delete the last remaining column of a table.");
                var cIdx = req.ColumnIndex ?? throw new ArgumentException("ColumnIndex (1-based) is required.");
                if (cIdx < 1 || cIdx > cols.Count) throw new ArgumentOutOfRangeException(nameof(req.ColumnIndex), $"ColumnIndex {cIdx} out of range (1..{cols.Count}).");

                var totalWidth = cols.Sum(c => c.Width?.Value ?? 1_500_000L);
                cols[cIdx - 1].Remove();
                var remainingCols = grid.Elements<A.GridColumn>().ToList();
                var eachWidth = Math.Max(300_000L, totalWidth / remainingCols.Count);
                foreach (var gc in remainingCols) gc.Width = eachWidth;

                foreach (var row in table.Elements<A.TableRow>())
                {
                    var cells = row.Elements<A.TableCell>().ToList();
                    if (cIdx - 1 < cells.Count) cells[cIdx - 1].Remove();
                }

                slidePart.Slide!.Save();
                return new PptManageTableOrChartResult(action, slideId, slideNumber, tblId, TableRows: ReadTableRows(table), Chart: null);
            }
            case "create_chart":
            {
                var chartType = NormalizeChartType(req.ChartType);
                var categories = req.Categories ?? [];
                var series = req.Series ?? [];
                if (categories.Count == 0 || series.Count == 0)
                {
                    throw new ArgumentException("create_chart requires non-empty Categories and Series.");
                }

                var chartPart = slidePart.AddNewPart<ChartPart>();
                var chartSpace = BuildChartSpace(chartType, req.ChartTitle, categories, series);
                chartPart.ChartSpace = chartSpace;
                chartPart.ChartSpace.Save();

                var relId = slidePart.GetIdOfPart(chartPart);
                var (x, y, w, h) = ToEmuBox(req.BBox, slideCx, slideCy, 0.08, 0.22, 0.92, 0.85);
                var nextXmlId = NextDrawingId(shapeTree);
                var existingChartCount = shapeTree.Descendants<C.ChartReference>().Count();
                var name = string.IsNullOrWhiteSpace(req.Name) ? $"Chart {existingChartCount + 1}" : req.Name!.Trim();

                var gf = CreateChartGraphicFrame(nextXmlId, name, x, y, w, h, relId);
                shapeTree.AppendChild(gf);
                slidePart.Slide!.Save();

                var targetId = $"{slideId}_cht{existingChartCount + 1:D3}";
                var readBack = ReadChartData(chartPart);
                return new PptManageTableOrChartResult(action, slideId, slideNumber, targetId, TableRows: null, Chart: readBack);
            }
            case "read_chart":
            {
                var (chartPart, chartId) = ResolveChartPart(slidePart, shapeTree, slideId, req.TargetId);
                var data = ReadChartData(chartPart);
                return new PptManageTableOrChartResult(action, slideId, slideNumber, chartId, TableRows: null, Chart: data);
            }
            case "update_chart_data":
            {
                var (chartPart, chartId) = ResolveChartPart(slidePart, shapeTree, slideId, req.TargetId);
                var existing = ReadChartData(chartPart);
                var chartType = !string.IsNullOrWhiteSpace(req.ChartType)
                    ? NormalizeChartType(req.ChartType)
                    : existing.ChartType;
                var title = req.ChartTitle ?? existing.Title;
                var categories = req.Categories is { Count: > 0 } ? req.Categories : existing.Categories;
                var series = req.Series is { Count: > 0 } ? req.Series : existing.Series;

                chartPart.ChartSpace = BuildChartSpace(chartType, title, categories, series);
                chartPart.ChartSpace.Save();

                var updated = ReadChartData(chartPart);
                return new PptManageTableOrChartResult(action, slideId, slideNumber, chartId, TableRows: null, Chart: updated);
            }
            default:
                throw new ArgumentException($"Unsupported table/chart action '{req.Action}'.");
        }
    }

    public static PptChartData? TryReadChartDataFromFrame(SlidePart slidePart, P.GraphicFrame gf)
    {
        var chartRef = gf.Descendants<C.ChartReference>().FirstOrDefault();
        var relId = chartRef?.Id?.Value;
        if (string.IsNullOrWhiteSpace(relId)) return null;

        try
        {
            if (slidePart.TryGetPartById(relId, out var part) && part is ChartPart chartPart)
            {
                return ReadChartData(chartPart);
            }
        }
        catch
        {
            // Ignore broken chart relationships
        }
        return null;
    }

    public static PptChartData ReadChartData(ChartPart chartPart)
    {
        var chart = chartPart.ChartSpace?.GetFirstChild<C.Chart>()
            ?? throw new InvalidDataException("ChartPart is missing c:chart.");
        var plotArea = chart.PlotArea
            ?? throw new InvalidDataException("ChartPart is missing c:plotArea.");

        var titleText = chart.Title?.ChartText?.RichText is { } rt
            ? string.Concat(rt.Descendants<A.Text>().Select(t => t.Text)).Trim()
            : null;
        if (string.IsNullOrWhiteSpace(titleText)) titleText = null;

        if (plotArea.GetFirstChild<C.BarChart>() is { } bar)
        {
            var isHorizontal = bar.BarDirection?.Val?.Value == C.BarDirectionValues.Bar;
            var (cats, series) = ReadSeriesList(bar.Elements<C.BarChartSeries>());
            return new PptChartData(isHorizontal ? "bar" : "column", titleText, cats, series);
        }

        if (plotArea.GetFirstChild<C.LineChart>() is { } line)
        {
            var (cats, series) = ReadSeriesList(line.Elements<C.LineChartSeries>());
            return new PptChartData("line", titleText, cats, series);
        }

        if (plotArea.GetFirstChild<C.PieChart>() is { } pie)
        {
            var (cats, series) = ReadSeriesList(pie.Elements<C.PieChartSeries>());
            return new PptChartData("pie", titleText, cats, series);
        }

        return new PptChartData("unknown", titleText, [], []);
    }

    private static (List<string> Categories, List<PptChartSeriesData> Series) ReadSeriesList(IEnumerable<OpenXmlElement> seriesElements)
    {
        var categories = new List<string>();
        var series = new List<PptChartSeriesData>();

        foreach (var ser in seriesElements)
        {
            var serName = ser.GetFirstChild<C.SeriesText>()?.GetFirstChild<C.NumericValue>()?.Text
                ?? ser.GetFirstChild<C.SeriesText>()?.StringReference?.StringCache?.GetFirstChild<C.StringPoint>()?.NumericValue?.Text
                ?? $"Series {series.Count + 1}";

            if (categories.Count == 0)
            {
                var catData = ser.GetFirstChild<C.CategoryAxisData>();
                var strLit = catData?.StringLiteral;
                var strCache = catData?.StringReference?.StringCache;
                IEnumerable<C.StringPoint> pts = strLit?.Elements<C.StringPoint>()
                    ?? strCache?.Elements<C.StringPoint>()
                    ?? Enumerable.Empty<C.StringPoint>();
                foreach (var pt in pts.OrderBy(p => p.Index?.Value ?? 0U))
                {
                    categories.Add(pt.NumericValue?.Text ?? string.Empty);
                }
            }

            var values = new List<double>();
            var valData = ser.GetFirstChild<C.Values>();
            var numLit = valData?.NumberLiteral;
            var numCache = valData?.NumberReference?.NumberingCache;
            IEnumerable<C.NumericPoint> npts = numLit?.Elements<C.NumericPoint>()
                ?? numCache?.Elements<C.NumericPoint>()
                ?? Enumerable.Empty<C.NumericPoint>();
            foreach (var pt in npts.OrderBy(p => p.Index?.Value ?? 0U))
            {
                var raw = pt.NumericValue?.Text;
                if (double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var num))
                {
                    values.Add(num);
                }
                else
                {
                    values.Add(0.0);
                }
            }

            var colorHex = ser.GetFirstChild<C.ChartShapeProperties>()?.GetFirstChild<A.SolidFill>()?.RgbColorModelHex?.Val?.Value;
            series.Add(new PptChartSeriesData(serName, values, string.IsNullOrWhiteSpace(colorHex) ? null : $"#{colorHex}"));
        }

        return (categories, series);
    }

    private static C.ChartSpace BuildChartSpace(
        string chartType,
        string? title,
        IReadOnlyList<string> categories,
        IReadOnlyList<PptChartSeriesData> series)
    {
        var plotArea = new C.PlotArea(new C.Layout());

        if (chartType is "bar" or "column")
        {
            var barChart = new C.BarChart(
                new C.BarDirection
                {
                    Val = chartType == "bar" ? C.BarDirectionValues.Bar : C.BarDirectionValues.Column
                },
                new C.BarGrouping { Val = C.BarGroupingValues.Clustered },
                new C.VaryColors { Val = false });

            for (var i = 0; i < series.Count; i++)
            {
                var s = series[i];
                var color = ResolveSeriesHex(s.ColorHex, i);
                barChart.AppendChild(new C.BarChartSeries(
                    new C.Index { Val = (uint)i },
                    new C.Order { Val = (uint)i },
                    new C.SeriesText(new C.NumericValue(s.Name)),
                    new C.ChartShapeProperties(new A.SolidFill(new A.RgbColorModelHex { Val = color })),
                    new C.InvertIfNegative { Val = false },
                    BuildCategoryAxisData(categories),
                    BuildNumericValues(s.Values, categories.Count)));
            }

            barChart.AppendChild(BuildDataLabels(showValue: false, showPercent: false));
            barChart.AppendChild(new C.GapWidth { Val = 150 });
            barChart.AppendChild(new C.AxisId { Val = CatAxisId });
            barChart.AppendChild(new C.AxisId { Val = ValAxisId });

            plotArea.AppendChild(barChart);
            plotArea.AppendChild(BuildCategoryAxis());
            plotArea.AppendChild(BuildValueAxis());
        }
        else if (chartType == "line")
        {
            var lineChart = new C.LineChart(
                new C.Grouping { Val = C.GroupingValues.Standard },
                new C.VaryColors { Val = false });

            for (var i = 0; i < series.Count; i++)
            {
                var s = series[i];
                var color = ResolveSeriesHex(s.ColorHex, i);
                lineChart.AppendChild(new C.LineChartSeries(
                    new C.Index { Val = (uint)i },
                    new C.Order { Val = (uint)i },
                    new C.SeriesText(new C.NumericValue(s.Name)),
                    new C.ChartShapeProperties(
                        new A.Outline(new A.SolidFill(new A.RgbColorModelHex { Val = color })) { Width = 28_575 }),
                    new C.Marker(new C.Symbol { Val = C.MarkerStyleValues.Circle }),
                    BuildCategoryAxisData(categories),
                    BuildNumericValues(s.Values, categories.Count),
                    new C.Smooth { Val = false }));
            }

            lineChart.AppendChild(BuildDataLabels(showValue: false, showPercent: false));
            lineChart.AppendChild(new C.ShowMarker { Val = true });
            lineChart.AppendChild(new C.Smooth { Val = false });
            lineChart.AppendChild(new C.AxisId { Val = CatAxisId });
            lineChart.AppendChild(new C.AxisId { Val = ValAxisId });

            plotArea.AppendChild(lineChart);
            plotArea.AppendChild(BuildCategoryAxis());
            plotArea.AppendChild(BuildValueAxis());
        }
        else if (chartType == "pie")
        {
            var pieChart = new C.PieChart(new C.VaryColors { Val = true });
            var s = series[0];
            var pieSer = new C.PieChartSeries(
                new C.Index { Val = 0U },
                new C.Order { Val = 0U },
                new C.SeriesText(new C.NumericValue(s.Name)));

            for (var p = 0; p < categories.Count; p++)
            {
                var sliceColor = DefaultSeriesColors[p % DefaultSeriesColors.Length];
                pieSer.AppendChild(new C.DataPoint(
                    new C.Index { Val = (uint)p },
                    new C.Bubble3D { Val = false },
                    new C.ChartShapeProperties(new A.SolidFill(new A.RgbColorModelHex { Val = sliceColor }))));
            }

            pieSer.AppendChild(BuildCategoryAxisData(categories));
            pieSer.AppendChild(BuildNumericValues(s.Values, categories.Count));
            pieChart.AppendChild(pieSer);
            pieChart.AppendChild(BuildDataLabels(showValue: false, showPercent: true));

            plotArea.AppendChild(pieChart);
        }
        else
        {
            throw new ArgumentException($"Unsupported chart type '{chartType}'. Supported: column, bar, line, pie.");
        }

        var chart = new C.Chart();
        if (!string.IsNullOrWhiteSpace(title))
        {
            chart.AppendChild(new C.Title(
                new C.ChartText(
                    new C.RichText(
                        new A.BodyProperties(),
                        new A.ListStyle(),
                        new A.Paragraph(
                            new A.Run(
                                new A.RunProperties { Language = "en-US", FontSize = 1400, Bold = true },
                                new A.Text(title.Trim()))))),
                new C.Layout(),
                new C.Overlay { Val = false }));
        }
        chart.AppendChild(new C.AutoTitleDeleted { Val = string.IsNullOrWhiteSpace(title) });
        chart.AppendChild(plotArea);
        chart.AppendChild(new C.Legend(
            new C.LegendPosition { Val = C.LegendPositionValues.Bottom },
            new C.Layout(),
            new C.Overlay { Val = false }));
        chart.AppendChild(new C.PlotVisibleOnly { Val = true });
        chart.AppendChild(new C.DisplayBlanksAs { Val = C.DisplayBlanksAsValues.Gap });

        return new C.ChartSpace(
            new C.EditingLanguage { Val = "en-US" },
            new C.RoundedCorners { Val = false },
            chart);
    }

    private static C.CategoryAxisData BuildCategoryAxisData(IReadOnlyList<string> categories)
    {
        var lit = new C.StringLiteral(new C.PointCount { Val = (uint)categories.Count });
        for (var i = 0; i < categories.Count; i++)
        {
            lit.AppendChild(new C.StringPoint(new C.NumericValue(categories[i] ?? string.Empty)) { Index = (uint)i });
        }
        return new C.CategoryAxisData(lit);
    }

    private static C.Values BuildNumericValues(IReadOnlyList<double> values, int expectedCount)
    {
        var count = Math.Max(expectedCount, values.Count);
        var lit = new C.NumberLiteral(
            new C.FormatCode("General"),
            new C.PointCount { Val = (uint)count });
        for (var i = 0; i < count; i++)
        {
            var v = i < values.Count ? values[i] : 0.0;
            lit.AppendChild(new C.NumericPoint(new C.NumericValue(v.ToString("G", CultureInfo.InvariantCulture))) { Index = (uint)i });
        }
        return new C.Values(lit);
    }

    private static C.DataLabels BuildDataLabels(bool showValue, bool showPercent) =>
        new(
            new C.ShowLegendKey { Val = false },
            new C.ShowValue { Val = showValue },
            new C.ShowCategoryName { Val = false },
            new C.ShowSeriesName { Val = false },
            new C.ShowPercent { Val = showPercent },
            new C.ShowBubbleSize { Val = false });

    private static C.CategoryAxis BuildCategoryAxis() =>
        new(
            new C.AxisId { Val = CatAxisId },
            new C.Scaling(new C.Orientation { Val = C.OrientationValues.MinMax }),
            new C.Delete { Val = false },
            new C.AxisPosition { Val = C.AxisPositionValues.Bottom },
            new C.MajorTickMark { Val = C.TickMarkValues.Outside },
            new C.MinorTickMark { Val = C.TickMarkValues.None },
            new C.TickLabelPosition { Val = C.TickLabelPositionValues.NextTo },
            new C.CrossingAxis { Val = ValAxisId },
            new C.Crosses { Val = C.CrossesValues.AutoZero },
            new C.AutoLabeled { Val = true },
            new C.LabelAlignment { Val = C.LabelAlignmentValues.Center },
            new C.LabelOffset { Val = 100 });

    private static C.ValueAxis BuildValueAxis() =>
        new(
            new C.AxisId { Val = ValAxisId },
            new C.Scaling(new C.Orientation { Val = C.OrientationValues.MinMax }),
            new C.Delete { Val = false },
            new C.AxisPosition { Val = C.AxisPositionValues.Left },
            new C.MajorGridlines(),
            new C.NumberingFormat { FormatCode = "General", SourceLinked = true },
            new C.MajorTickMark { Val = C.TickMarkValues.Outside },
            new C.MinorTickMark { Val = C.TickMarkValues.None },
            new C.TickLabelPosition { Val = C.TickLabelPositionValues.NextTo },
            new C.CrossingAxis { Val = CatAxisId },
            new C.Crosses { Val = C.CrossesValues.AutoZero },
            new C.CrossBetween { Val = C.CrossBetweenValues.Between });

    private static P.GraphicFrame CreateChartGraphicFrame(uint id, string name, long x, long y, long cx, long cy, string chartRelId) =>
        new(
            new P.NonVisualGraphicFrameProperties(
                new P.NonVisualDrawingProperties { Id = id, Name = name },
                new P.NonVisualGraphicFrameDrawingProperties(new A.GraphicFrameLocks { NoGrouping = true }),
                new P.ApplicationNonVisualDrawingProperties()),
            new P.Transform(
                new A.Offset { X = x, Y = y },
                new A.Extents { Cx = cx, Cy = cy }),
            new A.Graphic(
                new A.GraphicData(new C.ChartReference { Id = chartRelId })
                {
                    Uri = ChartUri
                }));

    private static P.GraphicFrame CreateStyledTableGraphicFrame(
        uint id,
        string name,
        long x,
        long y,
        long cx,
        long cy,
        IReadOnlyList<IReadOnlyList<string>> rows,
        string headerFillHex)
    {
        var colCount = rows.Count > 0 ? Math.Max(1, rows[0].Count) : 1;
        var colWidth = cx / colCount;
        var rowHeight = cy / Math.Max(1, rows.Count);

        var tableGrid = new A.TableGrid();
        for (var c = 0; c < colCount; c++)
        {
            tableGrid.AppendChild(new A.GridColumn { Width = colWidth });
        }

        var table = new A.Table(new A.TableProperties { FirstRow = true, BandRow = true }, tableGrid);
        for (var r = 0; r < rows.Count; r++)
        {
            var tr = new A.TableRow { Height = rowHeight };
            for (var c = 0; c < colCount; c++)
            {
                var text = c < rows[r].Count ? rows[r][c] : string.Empty;
                tr.AppendChild(CreateTableCell(text, isHeader: r == 0, headerFillHex: r == 0 ? headerFillHex : null));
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
                    Uri = TableUri
                }));
    }

    private static A.TableCell CreateTableCell(string text, bool isHeader, string? headerFillHex)
    {
        var rPr = new A.RunProperties
        {
            Language = "en-US",
            FontSize = 1300,
            Bold = isHeader
        };
        if (isHeader && !string.IsNullOrWhiteSpace(headerFillHex))
        {
            rPr.AppendChild(new A.SolidFill(new A.RgbColorModelHex { Val = "FFFFFF" }));
        }

        var tcPr = new A.TableCellProperties(
            CreateThinBorder<A.LeftBorderLineProperties>(),
            CreateThinBorder<A.RightBorderLineProperties>(),
            CreateThinBorder<A.TopBorderLineProperties>(),
            CreateThinBorder<A.BottomBorderLineProperties>());

        if (isHeader && !string.IsNullOrWhiteSpace(headerFillHex))
        {
            tcPr.AppendChild(new A.SolidFill(new A.RgbColorModelHex { Val = PptStyleResolver.StripHash(headerFillHex) }));
        }

        return new A.TableCell(
            new A.TextBody(
                new A.BodyProperties(),
                new A.ListStyle(),
                new A.Paragraph(new A.Run(rPr, new A.Text(text ?? string.Empty)))),
            tcPr);
    }

    private static T CreateThinBorder<T>() where T : A.LinePropertiesType, new()
    {
        var border = new T
        {
            Width = 12_700,
            CapType = A.LineCapValues.Flat,
            CompoundLineType = A.CompoundLineValues.Single,
            Alignment = A.PenAlignmentValues.Center
        };
        border.AppendChild(new A.SolidFill(new A.RgbColorModelHex { Val = "CBD5E1" }));
        return border;
    }

    private static void SetCellText(A.TableCell cell, string text)
    {
        var tb = cell.TextBody ?? cell.AppendChild(new A.TextBody(new A.BodyProperties(), new A.ListStyle()));
        var templateRPr = tb.Descendants<A.RunProperties>().FirstOrDefault()?.CloneNode(true) as A.RunProperties;
        tb.RemoveAllChildren<A.Paragraph>();
        foreach (var line in text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
        {
            var rPr = templateRPr?.CloneNode(true) as A.RunProperties ?? new A.RunProperties { Language = "en-US", FontSize = 1200 };
            tb.AppendChild(new A.Paragraph(new A.Run(rPr, new A.Text(line))));
        }
    }

    private static A.Table ResolveTable(P.ShapeTree shapeTree, string? targetId, out string resolvedId)
    {
        var tables = shapeTree.Descendants<P.GraphicFrame>()
            .Select(gf => gf.Descendants<A.Table>().FirstOrDefault())
            .Where(t => t is not null)
            .Cast<A.Table>()
            .ToList();

        if (tables.Count == 0)
        {
            throw new KeyNotFoundException("No table found on this slide.");
        }

        var idx = 1;
        if (!string.IsNullOrWhiteSpace(targetId))
        {
            var m = System.Text.RegularExpressions.Regex.Match(targetId, @"_tbl(\d+)$");
            if (m.Success)
            {
                idx = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            }
        }

        if (idx < 1 || idx > tables.Count)
        {
            throw new KeyNotFoundException($"Table '{targetId}' not found on slide (available: {tables.Count}).");
        }

        resolvedId = string.IsNullOrWhiteSpace(targetId) ? $"tbl{idx:D3}" : targetId;
        return tables[idx - 1];
    }

    private static (ChartPart Part, string ChartId) ResolveChartPart(
        SlidePart slidePart,
        P.ShapeTree shapeTree,
        string slideId,
        string? targetId)
    {
        var chartRefs = shapeTree.Descendants<P.GraphicFrame>()
            .Select(gf => gf.Descendants<C.ChartReference>().FirstOrDefault())
            .Where(cr => cr?.Id?.Value is not null)
            .ToList();

        if (chartRefs.Count == 0)
        {
            throw new KeyNotFoundException("No chart found on this slide.");
        }

        var idx = 1;
        if (!string.IsNullOrWhiteSpace(targetId))
        {
            var m = System.Text.RegularExpressions.Regex.Match(targetId, @"_cht(\d+)$");
            if (m.Success)
            {
                idx = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            }
        }

        if (idx < 1 || idx > chartRefs.Count)
        {
            throw new KeyNotFoundException($"Chart '{targetId}' not found on slide (available: {chartRefs.Count}).");
        }

        var relId = chartRefs[idx - 1]!.Id!.Value!;
        var part = (ChartPart)slidePart.GetPartById(relId);
        return (part, $"{slideId}_cht{idx:D3}");
    }

    private static IReadOnlyList<IReadOnlyList<string>> ReadTableRows(A.Table table)
    {
        var rows = new List<IReadOnlyList<string>>();
        foreach (var tr in table.Elements<A.TableRow>())
        {
            rows.Add(tr.Elements<A.TableCell>()
                .Select(tc => tc.TextBody is null
                    ? string.Empty
                    : string.Join('\n', tc.TextBody.Elements<A.Paragraph>()
                        .Select(p => string.Concat(p.Descendants<A.Text>().Select(t => t.Text)))))
                .ToList());
        }
        return rows;
    }

    private static string[] PadRow(IReadOnlyList<string> row, int colCount)
    {
        var arr = new string[colCount];
        for (var i = 0; i < colCount; i++)
        {
            arr[i] = i < row.Count ? row[i] ?? string.Empty : string.Empty;
        }
        return arr;
    }

    private static string NormalizeChartType(string? raw)
    {
        var t = (raw ?? "column").Trim().ToLowerInvariant();
        return t switch
        {
            "bar" => "bar",
            "column" or "col" => "column",
            "line" => "line",
            "pie" => "pie",
            _ => throw new ArgumentException($"Unsupported chart type '{raw}'. Use column, bar, line, or pie.")
        };
    }

    private static string ResolveSeriesHex(string? rawHex, int index)
    {
        var cleaned = PptStyleResolver.StripHash(rawHex);
        return cleaned.Length == 6 ? cleaned : DefaultSeriesColors[index % DefaultSeriesColors.Length];
    }

    private static uint NextDrawingId(P.ShapeTree shapeTree) =>
        shapeTree.Descendants<P.NonVisualDrawingProperties>()
            .Select(n => n.Id?.Value ?? 0U)
            .DefaultIfEmpty(1U)
            .Max() + 1U;

    private static (long X, long Y, long W, long H) ToEmuBox(
        NormalizedBBox? bbox,
        long slideCx,
        long slideCy,
        double defX0,
        double defY0,
        double defX1,
        double defY1)
    {
        var x0 = Math.Clamp(bbox?.X0 ?? defX0, 0, 1);
        var y0 = Math.Clamp(bbox?.Y0 ?? defY0, 0, 1);
        var x1 = Math.Clamp(bbox?.X1 ?? defX1, 0, 1);
        var y1 = Math.Clamp(bbox?.Y1 ?? defY1, 0, 1);
        var minX = Math.Min(x0, x1);
        var maxX = Math.Max(x0, x1);
        var minY = Math.Min(y0, y1);
        var maxY = Math.Max(y0, y1);
        return (
            (long)Math.Round(minX * slideCx),
            (long)Math.Round(minY * slideCy),
            Math.Max(254_000L, (long)Math.Round(Math.Max(0.05, maxX - minX) * slideCx)),
            Math.Max(254_000L, (long)Math.Round(Math.Max(0.05, maxY - minY) * slideCy)));
    }
}

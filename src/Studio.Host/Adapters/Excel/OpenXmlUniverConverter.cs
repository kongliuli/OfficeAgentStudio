using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;

namespace Studio.Host.Adapters.Excel;

public sealed class OpenXmlUniverConverter
{
    public string ImportXlsxToUniverJson(string xlsxPath, string documentId, string? displayName = null)
    {
        if (!File.Exists(xlsxPath))
        {
            throw new FileNotFoundException("Excel workbook not found.", xlsxPath);
        }

        using var doc = SpreadsheetDocument.Open(xlsxPath, isEditable: false);
        var wbPart = doc.WorkbookPart
            ?? throw new InvalidDataException("Invalid .xlsx: missing WorkbookPart.");

        var sharedStrings = wbPart.SharedStringTablePart?.SharedStringTable?
            .Elements<SharedStringItem>()
            .Select(ExtractSharedStringText)
            .ToArray() ?? [];

        var sheetOrder = new JsonArray();
        var sheetsObj = new JsonObject();

        var sheets = wbPart.Workbook?.Sheets?.Elements<Sheet>().ToList() ?? [];
        var sheetIdx = 0;

        foreach (var sheet in sheets)
        {
            sheetIdx++;
            var relId = sheet.Id?.Value;
            if (string.IsNullOrEmpty(relId)) continue;
            if (wbPart.GetPartById(relId) is not WorksheetPart wsPart) continue;

            var sheetId = $"sheet-{sheetIdx}";
            var sheetName = string.IsNullOrWhiteSpace(sheet.Name?.Value) ? $"Sheet{sheetIdx}" : sheet.Name!.Value!;
            sheetOrder.Add(sheetId);

            var cellData = new JsonObject();
            var maxRow = 0;
            var maxCol = 0;

            var sheetData = wsPart.Worksheet?.GetFirstChild<SheetData>();
            if (sheetData is not null)
            {
                var nextRowIndex = 0;
                foreach (var row in sheetData.Elements<Row>())
                {
                    var rowIndex = row.RowIndex is not null ? (int)row.RowIndex.Value - 1 : nextRowIndex;
                    if (rowIndex < 0) rowIndex = 0;
                    nextRowIndex = rowIndex + 1;
                    if (rowIndex > maxRow) maxRow = rowIndex;

                    var rowObj = new JsonObject();
                    var fallbackCol = 0;

                    foreach (var cell in row.Elements<Cell>())
                    {
                        var colIndex = TryParseColumnIndex(cell.CellReference?.Value, out var parsedCol)
                            ? parsedCol
                            : fallbackCol;
                        fallbackCol = colIndex + 1;
                        if (colIndex > maxCol) maxCol = colIndex;

                        var cellObj = ConvertOpenXmlCell(cell, sharedStrings);
                        if (cellObj is not null)
                        {
                            rowObj[colIndex.ToString(CultureInfo.InvariantCulture)] = cellObj;
                        }
                    }

                    if (rowObj.Count > 0)
                    {
                        cellData[rowIndex.ToString(CultureInfo.InvariantCulture)] = rowObj;
                    }
                }
            }

            var columnData = new JsonObject();
            var colsElement = wsPart.Worksheet?.GetFirstChild<Columns>();
            if (colsElement is not null)
            {
                foreach (var col in colsElement.Elements<Column>())
                {
                    if (col.Min is null || col.Max is null || col.Width is null) continue;
                    var px = Math.Clamp((int)Math.Round(col.Width.Value * 7.5), 24, 600);
                    var start = (int)col.Min.Value - 1;
                    var end = Math.Min((int)col.Max.Value - 1, start + 200);
                    for (var c = Math.Max(0, start); c <= end; c++)
                    {
                        columnData[c.ToString(CultureInfo.InvariantCulture)] = new JsonObject { ["w"] = px };
                    }
                }
            }

            var sheetObj = new JsonObject
            {
                ["id"] = sheetId,
                ["name"] = sheetName,
                ["rowCount"] = Math.Max(100, maxRow + 20),
                ["columnCount"] = Math.Max(26, maxCol + 10),
                ["cellData"] = cellData
            };
            if (columnData.Count > 0)
            {
                sheetObj["columnData"] = columnData;
            }

            sheetsObj[sheetId] = sheetObj;
        }

        if (sheetOrder.Count == 0)
        {
            sheetOrder.Add("sheet-1");
            sheetsObj["sheet-1"] = new JsonObject
            {
                ["id"] = "sheet-1",
                ["name"] = "Sheet1",
                ["rowCount"] = 100,
                ["columnCount"] = 26,
                ["cellData"] = new JsonObject()
            };
        }

        var workbookObj = new JsonObject
        {
            ["id"] = documentId,
            ["name"] = string.IsNullOrWhiteSpace(displayName) ? Path.GetFileNameWithoutExtension(xlsxPath) : displayName,
            ["sheetOrder"] = sheetOrder,
            ["sheets"] = sheetsObj
        };

        return workbookObj.ToJsonString();
    }

    public void ExportUniverJsonToXlsx(string univerJson, string outputXlsxPath)
    {
        var root = JsonNode.Parse(univerJson)?.AsObject()
            ?? throw new ArgumentException("Invalid Univer workbook JSON.", nameof(univerJson));

        var fullOutPath = Path.GetFullPath(outputXlsxPath);
        var dir = Path.GetDirectoryName(fullOutPath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var tempOutPath = $"{fullOutPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            using (var doc = SpreadsheetDocument.Create(tempOutPath, SpreadsheetDocumentType.Workbook))
            {
                var wbPart = doc.AddWorkbookPart();
                wbPart.Workbook = new Workbook();
                var sheetsEl = wbPart.Workbook.AppendChild(new Sheets());

                var sheetsObj = root["sheets"]?.AsObject() ?? new JsonObject();
                var orderIds = root["sheetOrder"]?.AsArray()?
                    .Select(n => n?.GetValue<string>())
                    .Where(s => !string.IsNullOrWhiteSpace(s))
                    .Cast<string>()
                    .ToList() ?? [];

                if (orderIds.Count == 0)
                {
                    orderIds = sheetsObj.Select(kv => kv.Key).ToList();
                }

                var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                uint sheetNum = 0;
                foreach (var sheetId in orderIds)
                {
                    if (sheetsObj[sheetId] is not JsonObject sheetNode) continue;
                    sheetNum++;

                    var wsPart = wbPart.AddNewPart<WorksheetPart>();
                    var worksheet = new Worksheet();

                    if (sheetNode["columnData"] is JsonObject colData && colData.Count > 0)
                    {
                        var columns = new Columns();
                        foreach (var kv in colData.OrderBy(k => int.TryParse(k.Key, out var n) ? n : int.MaxValue))
                        {
                            if (!int.TryParse(kv.Key, out var colIdx) || colIdx < 0) continue;
                            var wPx = kv.Value?["w"]?.GetValue<double?>();
                            if (wPx is null or <= 0) continue;
                            var excelWidth = Math.Round(wPx.Value / 7.5, 2);
                            uint oneBased = (uint)(colIdx + 1);
                            columns.Append(new Column
                            {
                                Min = oneBased,
                                Max = oneBased,
                                Width = excelWidth,
                                CustomWidth = true
                            });
                        }
                        if (columns.HasChildren)
                        {
                            worksheet.AppendChild(columns);
                        }
                    }

                    var sheetData = worksheet.AppendChild(new SheetData());
                    if (sheetNode["cellData"] is JsonObject cellData)
                    {
                        var sortedRows = cellData
                            .Select(kv => (Ok: int.TryParse(kv.Key, out var r), RowIdx: r, Obj: kv.Value as JsonObject))
                            .Where(x => x.Ok && x.RowIdx >= 0 && x.Obj is not null)
                            .OrderBy(x => x.RowIdx);

                        foreach (var (_, rowIdx, rowObj) in sortedRows)
                        {
                            var row = new Row { RowIndex = (uint)(rowIdx + 1) };
                            var sortedCols = rowObj!
                                .Select(kv => (Ok: int.TryParse(kv.Key, out var c), ColIdx: c, Obj: kv.Value as JsonObject))
                                .Where(x => x.Ok && x.ColIdx >= 0 && x.Obj is not null)
                                .OrderBy(x => x.ColIdx);

                            foreach (var (_, colIdx, cellObj) in sortedCols)
                            {
                                var cellRef = $"{IndexToColumnLetters(colIdx)}{rowIdx + 1}";
                                var oxCell = BuildOpenXmlCell(cellRef, cellObj!);
                                if (oxCell is not null)
                                {
                                    row.AppendChild(oxCell);
                                }
                            }

                            if (row.HasChildren)
                            {
                                sheetData.AppendChild(row);
                            }
                        }
                    }

                    wsPart.Worksheet = worksheet;
                    wsPart.Worksheet.Save();

                    var rawName = sheetNode["name"]?.GetValue<string>();
                    var safeName = MakeUniqueSheetName(SanitizeSheetName(string.IsNullOrWhiteSpace(rawName) ? $"Sheet{sheetNum}" : rawName!), usedNames);
                    sheetsEl.Append(new Sheet
                    {
                        Id = wbPart.GetIdOfPart(wsPart),
                        SheetId = sheetNum,
                        Name = safeName
                    });
                }

                if (sheetNum == 0)
                {
                    var wsPart = wbPart.AddNewPart<WorksheetPart>();
                    wsPart.Worksheet = new Worksheet(new SheetData());
                    wsPart.Worksheet.Save();
                    sheetsEl.Append(new Sheet
                    {
                        Id = wbPart.GetIdOfPart(wsPart),
                        SheetId = 1,
                        Name = "Sheet1"
                    });
                }

                wbPart.Workbook.Save();
            }

            File.Move(tempOutPath, fullOutPath, overwrite: true);
        }
        catch
        {
            try { if (File.Exists(tempOutPath)) File.Delete(tempOutPath); } catch { /* ignore cleanup */ }
            throw;
        }
    }

    private static string ExtractSharedStringText(SharedStringItem item)
    {
        if (item.Text is not null) return item.Text.Text ?? string.Empty;
        return string.Concat(item.Elements<Run>().Select(r => r.Text?.Text ?? string.Empty));
    }

    private static string MakeUniqueSheetName(string candidate, HashSet<string> usedNames)
    {
        if (usedNames.Add(candidate)) return candidate;
        for (var i = 2; i < 1000; i++)
        {
            var suffix = $"_{i}";
            var maxBase = Math.Max(1, 31 - suffix.Length);
            var trimmed = candidate.Length > maxBase ? candidate[..maxBase] : candidate;
            var next = trimmed + suffix;
            if (usedNames.Add(next)) return next;
        }
        var fallback = $"Sheet_{Guid.NewGuid():N}"[..16];
        usedNames.Add(fallback);
        return fallback;
    }

    private static JsonObject? ConvertOpenXmlCell(Cell cell, string[] sharedStrings)
    {
        var obj = new JsonObject();
        var hasContent = false;

        if (cell.CellFormula is not null && !string.IsNullOrWhiteSpace(cell.CellFormula.Text))
        {
            var rawF = cell.CellFormula.Text.Trim();
            obj["f"] = rawF.StartsWith('=') ? rawF : "=" + rawF;
            hasContent = true;
        }

        var dataType = cell.DataType?.Value;
        var rawVal = cell.CellValue?.Text;

        if (dataType == CellValues.SharedString &&
            int.TryParse(rawVal, NumberStyles.Integer, CultureInfo.InvariantCulture, out var sstIdx) &&
            sstIdx >= 0 && sstIdx < sharedStrings.Length)
        {
            obj["v"] = sharedStrings[sstIdx];
            hasContent = true;
        }
        else if (dataType == CellValues.InlineString)
        {
            var inline = cell.InlineString?.InnerText ?? string.Empty;
            obj["v"] = inline;
            hasContent = true;
        }
        else if (dataType == CellValues.Boolean && rawVal is not null)
        {
            obj["v"] = rawVal == "1" || rawVal.Equals("true", StringComparison.OrdinalIgnoreCase);
            hasContent = true;
        }
        else if (dataType == CellValues.String || dataType == CellValues.Error)
        {
            if (rawVal is not null)
            {
                obj["v"] = rawVal;
                hasContent = true;
            }
        }
        else if (!string.IsNullOrEmpty(rawVal))
        {
            if (double.TryParse(rawVal, NumberStyles.Float, CultureInfo.InvariantCulture, out var num))
            {
                obj["v"] = num;
            }
            else
            {
                obj["v"] = rawVal;
            }
            hasContent = true;
        }

        return hasContent ? obj : null;
    }

    private static Cell? BuildOpenXmlCell(string cellRef, JsonObject cellObj)
    {
        var formula = cellObj["f"]?.GetValue<string>();
        var hasValue = cellObj.TryGetPropertyValue("v", out var valNode) && valNode is not null;
        if (string.IsNullOrWhiteSpace(formula) && !hasValue)
        {
            return null;
        }

        var cell = new Cell { CellReference = cellRef };

        if (!string.IsNullOrWhiteSpace(formula))
        {
            var normalized = formula.Trim();
            cell.CellFormula = new CellFormula(normalized.StartsWith('=') ? normalized[1..] : normalized);
        }

        if (hasValue && valNode is JsonValue jv)
        {
            if (jv.TryGetValue<double>(out var num))
            {
                cell.CellValue = new CellValue(num.ToString(CultureInfo.InvariantCulture));
            }
            else if (jv.TryGetValue<bool>(out var b))
            {
                cell.DataType = CellValues.Boolean;
                cell.CellValue = new CellValue(b ? "1" : "0");
            }
            else if (jv.TryGetValue<string>(out var str))
            {
                if (string.IsNullOrWhiteSpace(formula))
                {
                    cell.DataType = CellValues.InlineString;
                    cell.InlineString = new InlineString(new Text(str));
                }
                else
                {
                    cell.DataType = str.StartsWith('#') ? CellValues.Error : CellValues.String;
                    cell.CellValue = new CellValue(str);
                }
            }
        }

        return cell;
    }

    private static bool TryParseColumnIndex(string? cellRef, out int colIndex)
    {
        colIndex = 0;
        if (string.IsNullOrWhiteSpace(cellRef)) return false;

        var idx = 0;
        var foundLetters = false;
        foreach (var ch in cellRef)
        {
            if (char.IsAsciiLetter(ch))
            {
                idx = idx * 26 + (char.ToUpperInvariant(ch) - 'A' + 1);
                foundLetters = true;
            }
            else
            {
                break;
            }
        }

        if (!foundLetters || idx <= 0) return false;
        colIndex = idx - 1;
        return true;
    }

    private static string IndexToColumnLetters(int index)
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

    private static string SanitizeSheetName(string name)
    {
        var cleaned = name
            .Replace(':', '_')
            .Replace('\\', '_')
            .Replace('/', '_')
            .Replace('?', '_')
            .Replace('*', '_')
            .Replace('[', '_')
            .Replace(']', '_')
            .Trim();
        if (cleaned.Length == 0) cleaned = "Sheet1";
        return cleaned.Length > 31 ? cleaned[..31] : cleaned;
    }
}

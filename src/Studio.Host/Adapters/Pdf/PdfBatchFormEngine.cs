using System.Text;
using Studio.Core.Security;

namespace Studio.Host.Adapters.Pdf;

/// <summary>
/// 批量 AcroForm 表单自动填报引擎：
/// 支持 JSON 记录数组或 RFC-4180 CSV 文本输入，执行自动/显式字段映射与必填/只读/候选项校验，
/// 批量生成填报后的 PDF（支持可选扁平化 flatten 与 Linux/Windows 跨平台中文字体渲染）。
/// </summary>
public sealed class PdfBatchFormEngine
{
    public const int MaxBatchRecords = 200;

    private readonly PdfPhysicalWriter _writer;

    public PdfBatchFormEngine(PdfPhysicalWriter? writer = null)
    {
        _writer = writer ?? new PdfPhysicalWriter();
    }

    public PdfBatchFillFormsResult ExecuteBatchFill(
        string templateDocumentId,
        string templatePdfPath,
        string outputRootDir,
        PdfBatchFillFormsRequest request)
    {
        if (!File.Exists(templatePdfPath))
        {
            throw new FileNotFoundException("Template PDF file not found.", templatePdfPath);
        }

        var records = ResolveRecords(request);
        if (records.Count == 0)
        {
            throw new ArgumentException("At least one record (via records or csvContent) is required for batch form fill.");
        }
        if (records.Count > MaxBatchRecords)
        {
            throw new ArgumentException($"Batch size {records.Count} exceeds maximum limit of {MaxBatchRecords} records.");
        }

        var detectedFields = _writer.InspectAcroForms(templatePdfPath);
        var fieldsByName = detectedFields.ToDictionary(f => f.Name, StringComparer.Ordinal);
        var fieldsByNameIgnoreCase = detectedFields
            .GroupBy(f => f.Name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First().Name, StringComparer.OrdinalIgnoreCase);

        // Compute effective mapping across all observed columns
        var allColumns = records
            .SelectMany(r => r.Keys)
            .Distinct(StringComparer.Ordinal)
            .ToList();

        var effectiveMapping = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var col in allColumns)
        {
            if (request.FieldMapping is not null &&
                request.FieldMapping.TryGetValue(col, out var mappedTarget) &&
                !string.IsNullOrWhiteSpace(mappedTarget))
            {
                effectiveMapping[col] = mappedTarget.Trim();
            }
            else if (fieldsByName.ContainsKey(col))
            {
                effectiveMapping[col] = col;
            }
            else if (fieldsByNameIgnoreCase.TryGetValue(col, out var matchedCaseInsensitive))
            {
                effectiveMapping[col] = matchedCaseInsensitive;
            }
        }

        var basePrefix = !string.IsNullOrWhiteSpace(request.OutputPrefix)
            ? DocumentIdGuard.Sanitize(request.OutputPrefix.Trim())
            : DocumentIdGuard.Sanitize($"{templateDocumentId}-filled");

        var items = new List<PdfBatchFillRecordResult>(records.Count);
        var usedDocIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var succeeded = 0;
        var failed = 0;

        for (var i = 0; i < records.Count; i++)
        {
            var record = records[i];
            var recordIndex = i + 1;
            var suffix = ResolveRecordSuffix(record, request.FileNameField, recordIndex);
            var candidateDocId = DocumentIdGuard.Sanitize($"{basePrefix}-{suffix}");
            if (!usedDocIds.Add(candidateDocId))
            {
                candidateDocId = DocumentIdGuard.Sanitize($"{basePrefix}-{suffix}-{recordIndex:D3}");
                usedDocIds.Add(candidateDocId);
            }

            DocumentIdGuard.Validate(candidateDocId, nameof(candidateDocId));
            var outPath = DocumentIdGuard.ResolveSafePath(outputRootDir, $"{candidateDocId}.pdf");

            var mappedValues = new Dictionary<string, string>(StringComparer.Ordinal);
            var unmappedColumns = new List<string>();
            var skippedReadOnly = new List<string>();
            var warnings = new List<string>();

            foreach (var kv in record)
            {
                if (!effectiveMapping.TryGetValue(kv.Key, out var targetField))
                {
                    unmappedColumns.Add(kv.Key);
                    continue;
                }

                if (!fieldsByName.TryGetValue(targetField, out var fieldInfo))
                {
                    unmappedColumns.Add(kv.Key);
                    continue;
                }

                if (fieldInfo.ReadOnly)
                {
                    skippedReadOnly.Add(targetField);
                    continue;
                }

                if (fieldInfo.Options.Count > 0 &&
                    !string.IsNullOrWhiteSpace(kv.Value) &&
                    !fieldInfo.Options.Contains(kv.Value, StringComparer.OrdinalIgnoreCase))
                {
                    warnings.Add($"Field '{targetField}' value '{kv.Value}' is not in declared options [{string.Join(", ", fieldInfo.Options)}].");
                }

                mappedValues[targetField] = kv.Value ?? string.Empty;
            }

            var missingRequired = detectedFields
                .Where(f => f.Required && !f.ReadOnly)
                .Where(f => !mappedValues.TryGetValue(f.Name, out var v) || string.IsNullOrWhiteSpace(v))
                .Select(f => f.Name)
                .ToList();

            if (detectedFields.Count == 0)
            {
                warnings.Add("Template PDF contains no interactive AcroForm fields; output PDF was copied unchanged.");
            }
            if (missingRequired.Count > 0)
            {
                warnings.Add($"Missing required field(s): {string.Join(", ", missingRequired)}.");
            }

            try
            {
                var applied = _writer.FillAcroForms(templatePdfPath, outPath, mappedValues, flatten: request.Flatten);
                succeeded++;
                var status = warnings.Count > 0 || missingRequired.Count > 0 ? "completed_with_warnings" : "ok";
                items.Add(new PdfBatchFillRecordResult(
                    RecordIndex: recordIndex,
                    OutputDocumentId: candidateDocId,
                    OutputPath: outPath,
                    DownloadUrl: $"/api/pdf/file?documentId={Uri.EscapeDataString(candidateDocId)}",
                    AppliedFieldCount: applied,
                    Status: status,
                    MissingRequiredFields: missingRequired,
                    UnmappedColumns: unmappedColumns,
                    SkippedReadOnlyFields: skippedReadOnly,
                    Warnings: warnings));
            }
            catch (Exception ex)
            {
                failed++;
                items.Add(new PdfBatchFillRecordResult(
                    RecordIndex: recordIndex,
                    OutputDocumentId: candidateDocId,
                    OutputPath: outPath,
                    DownloadUrl: $"/api/pdf/file?documentId={Uri.EscapeDataString(candidateDocId)}",
                    AppliedFieldCount: 0,
                    Status: "error",
                    MissingRequiredFields: missingRequired,
                    UnmappedColumns: unmappedColumns,
                    SkippedReadOnlyFields: skippedReadOnly,
                    Warnings: warnings,
                    Error: ex.Message));
            }
        }

        return new PdfBatchFillFormsResult(
            TemplateDocumentId: templateDocumentId,
            TotalRecords: records.Count,
            SucceededCount: succeeded,
            FailedCount: failed,
            Flattened: request.Flatten,
            DetectedFields: detectedFields,
            EffectiveFieldMapping: effectiveMapping,
            Items: items,
            HotCommitId: null);
    }

    public static List<Dictionary<string, string>> ParseCsvRecords(string csvContent)
    {
        if (string.IsNullOrWhiteSpace(csvContent))
        {
            return [];
        }

        // Strip UTF-8 BOM if present
        var text = csvContent.StartsWith('\uFEFF') ? csvContent[1..] : csvContent;
        var rows = new List<List<string>>();
        var currentRow = new List<string>();
        var field = new StringBuilder();
        var inQuotes = false;

        for (var i = 0; i < text.Length; i++)
        {
            var ch = text[i];
            if (inQuotes)
            {
                if (ch == '"')
                {
                    if (i + 1 < text.Length && text[i + 1] == '"')
                    {
                        field.Append('"');
                        i++;
                    }
                    else
                    {
                        inQuotes = false;
                    }
                }
                else
                {
                    field.Append(ch);
                }
            }
            else
            {
                if (ch == '"')
                {
                    inQuotes = true;
                }
                else if (ch == ',')
                {
                    currentRow.Add(field.ToString().Trim());
                    field.Clear();
                }
                else if (ch == '\r' || ch == '\n')
                {
                    if (ch == '\r' && i + 1 < text.Length && text[i + 1] == '\n')
                    {
                        i++;
                    }
                    currentRow.Add(field.ToString().Trim());
                    field.Clear();
                    if (currentRow.Any(c => !string.IsNullOrEmpty(c)))
                    {
                        rows.Add(currentRow);
                    }
                    currentRow = [];
                }
                else
                {
                    field.Append(ch);
                }
            }
        }

        if (field.Length > 0 || currentRow.Count > 0)
        {
            currentRow.Add(field.ToString().Trim());
            if (currentRow.Any(c => !string.IsNullOrEmpty(c)))
            {
                rows.Add(currentRow);
            }
        }

        if (rows.Count < 2)
        {
            return [];
        }

        var headers = rows[0];
        var records = new List<Dictionary<string, string>>(rows.Count - 1);
        for (var r = 1; r < rows.Count; r++)
        {
            var row = rows[r];
            var dict = new Dictionary<string, string>(StringComparer.Ordinal);
            for (var c = 0; c < headers.Count; c++)
            {
                var header = headers[c];
                if (string.IsNullOrWhiteSpace(header)) continue;
                dict[header] = c < row.Count ? row[c] : string.Empty;
            }
            if (dict.Count > 0)
            {
                records.Add(dict);
            }
        }

        return records;
    }

    private static List<IReadOnlyDictionary<string, string>> ResolveRecords(PdfBatchFillFormsRequest request)
    {
        var list = new List<IReadOnlyDictionary<string, string>>();
        if (request.Records is { Count: > 0 })
        {
            list.AddRange(request.Records);
        }
        if (!string.IsNullOrWhiteSpace(request.CsvContent))
        {
            foreach (var csvRow in ParseCsvRecords(request.CsvContent))
            {
                list.Add(csvRow);
            }
        }
        return list;
    }

    private static string ResolveRecordSuffix(IReadOnlyDictionary<string, string> record, string? fileNameField, int index)
    {
        if (!string.IsNullOrWhiteSpace(fileNameField) &&
            record.TryGetValue(fileNameField.Trim(), out var raw) &&
            !string.IsNullOrWhiteSpace(raw))
        {
            var sanitized = DocumentIdGuard.Sanitize(raw.Trim());
            if (!string.IsNullOrWhiteSpace(sanitized) && sanitized != "doc")
            {
                return sanitized.Length > 32 ? sanitized[..32] : sanitized;
            }
        }
        return $"{index:D3}";
    }
}

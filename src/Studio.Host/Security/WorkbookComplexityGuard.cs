using System.IO.Compression;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;
using Studio.Core.Security;

namespace Studio.Host.Security;

public sealed record ComplexityGuardOptions(
    int NamedRangeWarnThreshold = 10,
    int NamedRangeLockThreshold = 40,
    bool LockOnMacros = true,
    bool LockOnExternalLinks = true,
    bool LockOnPivotTables = true);

public sealed record WorkbookComplexityMetrics(
    bool HasVbaMacros,
    int NamedRangeCount,
    int PivotTableCount,
    int ExternalLinkCount,
    bool HasDataConnections,
    int CustomXmlPartCount);

public sealed record ComplexityAssessment(
    CircuitBreakerDecision Decision,
    WorkbookComplexityMetrics Metrics,
    IReadOnlyList<string> Reasons);

public sealed class WorkbookComplexityGuard : IDocumentComplexityGuard
{
    private readonly ComplexityGuardOptions _options;

    public WorkbookComplexityGuard(ComplexityGuardOptions? options = null)
    {
        _options = options ?? new ComplexityGuardOptions();
    }

    public DocumentComplexityAssessment InspectDocument(string filePath)
    {
        var assessment = Inspect(filePath);
        return new DocumentComplexityAssessment(assessment.Decision, assessment.Reasons);
    }

    public ComplexityAssessment Inspect(string filePath)
    {
        if (!File.Exists(filePath))
        {
            throw new FileNotFoundException("Workbook file not found.", filePath);
        }

        var ext = Path.GetExtension(filePath);
        var isMacroExtension = ext.Equals(".xlsm", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".xltm", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".xlam", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".xlsb", StringComparison.OrdinalIgnoreCase);

        using (var zipStream = File.OpenRead(filePath))
        using (var archive = new ZipArchive(zipStream, ZipArchiveMode.Read))
        {
            ArchiveSafetyGuard.ValidateArchiveLimits(archive);
        }

        var openSettings = new OpenSettings
        {
            MaxCharactersInPart = ArchiveSafetyGuard.DefaultMaxEntryBytes
        };

        using var document = SpreadsheetDocument.Open(filePath, isEditable: false, openSettings);
        var workbookPart = document.WorkbookPart
            ?? throw new InvalidDataException("Invalid OOXML workbook: missing WorkbookPart.");

        var hasVbaMacros = isMacroExtension
            || workbookPart.VbaProjectPart is not null
            || workbookPart.MacroSheetParts.Any();
        var namedRangeCount = workbookPart.Workbook?.DefinedNames?
            .Elements<DefinedName>()
            .Count() ?? 0;

        var pivotTableCount = workbookPart.WorksheetParts
            .Sum(ws => ws.PivotTableParts.Count());

        var externalLinkCount = workbookPart.ExternalWorkbookParts.Count();
        var hasDataConnections = workbookPart.ConnectionsPart is not null;
        var customXmlPartCount = workbookPart.CustomXmlParts.Count();

        var metrics = new WorkbookComplexityMetrics(
            hasVbaMacros,
            namedRangeCount,
            pivotTableCount,
            externalLinkCount,
            hasDataConnections,
            customXmlPartCount);

        var reasons = new List<string>();
        var decision = CircuitBreakerDecision.Allow;

        if (hasVbaMacros)
        {
            reasons.Add("Contains VBA macros (.xlsm / vbaProject.bin).");
            decision = Escalate(decision, _options.LockOnMacros
                ? CircuitBreakerDecision.LockReadOnly
                : CircuitBreakerDecision.Warn);
        }

        if (externalLinkCount > 0)
        {
            reasons.Add($"Contains {externalLinkCount} external workbook link(s).");
            decision = Escalate(decision, _options.LockOnExternalLinks
                ? CircuitBreakerDecision.LockReadOnly
                : CircuitBreakerDecision.Warn);
        }

        if (pivotTableCount > 0)
        {
            reasons.Add($"Contains {pivotTableCount} PivotTable part(s).");
            decision = Escalate(decision, _options.LockOnPivotTables
                ? CircuitBreakerDecision.LockReadOnly
                : CircuitBreakerDecision.Warn);
        }

        if (namedRangeCount >= _options.NamedRangeLockThreshold)
        {
            reasons.Add($"Named ranges ({namedRangeCount}) exceed lock threshold ({_options.NamedRangeLockThreshold}).");
            decision = Escalate(decision, CircuitBreakerDecision.LockReadOnly);
        }
        else if (namedRangeCount >= _options.NamedRangeWarnThreshold)
        {
            reasons.Add($"Named ranges ({namedRangeCount}) exceed warn threshold ({_options.NamedRangeWarnThreshold}).");
            decision = Escalate(decision, CircuitBreakerDecision.Warn);
        }

        if (hasDataConnections)
        {
            reasons.Add("Contains external data connections (xl/connections.xml).");
            decision = Escalate(decision, CircuitBreakerDecision.Warn);
        }

        if (customXmlPartCount > 0)
        {
            reasons.Add($"Contains {customXmlPartCount} CustomXml part(s); inspect for hidden prompt payloads.");
            decision = Escalate(decision, CircuitBreakerDecision.Warn);
        }

        return new ComplexityAssessment(decision, metrics, reasons);
    }

    private static CircuitBreakerDecision Escalate(
        CircuitBreakerDecision current,
        CircuitBreakerDecision incoming) =>
        incoming > current ? incoming : current;
}

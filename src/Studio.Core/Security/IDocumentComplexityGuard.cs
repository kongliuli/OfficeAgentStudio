namespace Studio.Core.Security;

public enum CircuitBreakerDecision
{
    Allow,
    Warn,
    LockReadOnly
}

public sealed record DocumentComplexityAssessment(
    CircuitBreakerDecision Decision,
    IReadOnlyList<string> Reasons);

/// <summary>
/// Format-agnostic complexity guard interface so Studio.Core has zero dependencies
/// on OpenXML or other document format SDKs.
/// </summary>
public interface IDocumentComplexityGuard
{
    DocumentComplexityAssessment InspectDocument(string filePath);
}

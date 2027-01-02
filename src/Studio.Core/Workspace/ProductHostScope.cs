namespace Studio.Core.Workspace;

/// <summary>
/// Marker registered in DI only on isolated single-product hosts (ExcelAgent, WordAgent, PdfAgent, PptAgent).
/// </summary>
public sealed record ProductHostScope(string Kind);

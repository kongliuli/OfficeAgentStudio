namespace Studio.Host.Products;

/// <summary>
/// Marker registered in DI only on isolated single-product hosts (ExcelAgent, WordAgent, PdfAgent, PptAgent).
/// </summary>
public sealed record ProductHostScope(string Kind);

public sealed record ProductHostProfile(
    string Kind,
    string AssemblyName,
    int DefaultPort,
    string McpRoute,
    string DataDirName,
    string DefaultWorkspaceId,
    string DefaultDocumentId,
    string ServerName,
    string ServerTitle,
    string ServerDescription,
    string EnvUrlKey,
    IReadOnlyList<string> BuiltinSkillNames)
{
    public string DefaultUrl => $"http://127.0.0.1:{DefaultPort}";

    public static ProductHostProfile Excel { get; } = new(
        Kind: "excel",
        AssemblyName: "ExcelAgent",
        DefaultPort: 5181,
        McpRoute: "/mcp/excel",
        DataDirName: ".officegit-excel",
        DefaultWorkspaceId: "excel-main",
        DefaultDocumentId: "fin-model-01",
        ServerName: "office-agent-excel",
        ServerTitle: "Office Agent — Excel",
        ServerDescription: "Isolated Excel Agent backend host with Office-Git time machine, SEP-2322 approvals, and MCP /mcp/excel.",
        EnvUrlKey: "EXCEL_AGENT_URL",
        BuiltinSkillNames: ["excel-sheet-organizer"]);

    public static ProductHostProfile Word { get; } = new(
        Kind: "word",
        AssemblyName: "WordAgent",
        DefaultPort: 5182,
        McpRoute: "/mcp/word",
        DataDirName: ".officegit-word",
        DefaultWorkspaceId: "word-main",
        DefaultDocumentId: "report-q4-01",
        ServerName: "office-agent-word",
        ServerTitle: "Office Agent — Word",
        ServerDescription: "Isolated Word Agent backend host (with WordDeepEngine) with Office-Git time machine, SEP-2322 approvals, and MCP /mcp/word.",
        EnvUrlKey: "WORD_AGENT_URL",
        BuiltinSkillNames: ["word-contract-redline", "word-report-formatter"]);

    public static ProductHostProfile Pdf { get; } = new(
        Kind: "pdf",
        AssemblyName: "PdfAgent",
        DefaultPort: 5183,
        McpRoute: "/mcp/pdf",
        DataDirName: ".officegit-pdf",
        DefaultWorkspaceId: "pdf-main",
        DefaultDocumentId: "filing-q4-01",
        ServerName: "office-agent-pdf",
        ServerTitle: "Office Agent — PDF",
        ServerDescription: "Isolated PDF Agent backend host with physical PDF writing, Office-Git time machine, SEP-2322 approvals, and MCP /mcp/pdf.",
        EnvUrlKey: "PDF_AGENT_URL",
        BuiltinSkillNames: ["pdf-contract-review", "pdf-deep-analysis"]);

    public static ProductHostProfile Ppt { get; } = new(
        Kind: "ppt",
        AssemblyName: "PptAgent",
        DefaultPort: 5184,
        McpRoute: "/mcp/ppt",
        DataDirName: ".officegit-ppt",
        DefaultWorkspaceId: "ppt-main",
        DefaultDocumentId: "deck-q4-01",
        ServerName: "office-agent-ppt",
        ServerTitle: "Office Agent — PPT",
        ServerDescription: "Isolated PPT Agent backend host with deep OOXML slide/chart/table authoring, Office-Git time machine, and MCP /mcp/ppt.",
        EnvUrlKey: "PPT_AGENT_URL",
        BuiltinSkillNames: ["ppt-deck-builder", "ppt-polish-and-audit"]);

    public static IReadOnlyList<ProductHostProfile> All { get; } = [Excel, Word, Pdf, Ppt];

    public static ProductHostProfile FromKind(string kind) =>
        kind.Trim().ToLowerInvariant() switch
        {
            "excel" or "xlsx" or "sheets" => Excel,
            "word" or "docx" => Word,
            "pdf" => Pdf,
            "ppt" or "pptx" or "slides" => Ppt,
            _ => throw new ArgumentException($"Unsupported product kind '{kind}'.", nameof(kind))
        };
}

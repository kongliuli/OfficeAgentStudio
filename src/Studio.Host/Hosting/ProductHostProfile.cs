namespace Studio.Host.Hosting;

/// <summary>
/// Describes a standalone single-product backend host (Excel, Word, PDF, or PPT).
/// </summary>
public sealed record ProductHostProfile(
    string Kind,
    string ProductName,
    string ServiceName,
    string DisplayTitle,
    string Description,
    string McpRoute,
    int DefaultPort,
    string EndpointEnvVar,
    string DefaultWorkspaceId,
    string DefaultDocumentId)
{
    public string DefaultUrl => $"http://127.0.0.1:{DefaultPort}";

    public static ProductHostProfile Excel { get; } = new(
        Kind: "excel",
        ProductName: "ExcelAgent",
        ServiceName: "office-agent-excel",
        DisplayTitle: "Excel Agent",
        Description: "Independent Excel Agent backend host with Office-Git time machine, SEP-2322 approvals, and dedicated /mcp/excel endpoint.",
        McpRoute: "/mcp/excel",
        DefaultPort: 5181,
        EndpointEnvVar: "EXCEL_AGENT_URL",
        DefaultWorkspaceId: "excel-main",
        DefaultDocumentId: "fin-model-01");

    public static ProductHostProfile Word { get; } = new(
        Kind: "word",
        ProductName: "WordAgent",
        ServiceName: "office-agent-word",
        DisplayTitle: "Word Agent",
        Description: "Independent Word Agent backend host with native OOXML tracked changes, Office-Git time machine, and dedicated /mcp/word endpoint.",
        McpRoute: "/mcp/word",
        DefaultPort: 5182,
        EndpointEnvVar: "WORD_AGENT_URL",
        DefaultWorkspaceId: "word-main",
        DefaultDocumentId: "report-q4-01");

    public static ProductHostProfile Pdf { get; } = new(
        Kind: "pdf",
        ProductName: "PdfAgent",
        ServiceName: "office-agent-pdf",
        DisplayTitle: "PDF Agent",
        Description: "Independent PDF Agent backend host with physical PDF read/write, layout/table extraction, Office-Git time machine, and dedicated /mcp/pdf endpoint.",
        McpRoute: "/mcp/pdf",
        DefaultPort: 5183,
        EndpointEnvVar: "PDF_AGENT_URL",
        DefaultWorkspaceId: "pdf-main",
        DefaultDocumentId: "filing-q4-01");

    public static ProductHostProfile Ppt { get; } = new(
        Kind: "ppt",
        ProductName: "PptAgent",
        ServiceName: "office-agent-ppt",
        DisplayTitle: "PPT Agent",
        Description: "Independent PPT Agent backend host with OOXML slide/shape/chart authoring, Office-Git time machine, and dedicated /mcp/ppt endpoint.",
        McpRoute: "/mcp/ppt",
        DefaultPort: 5184,
        EndpointEnvVar: "PPT_AGENT_URL",
        DefaultWorkspaceId: "ppt-main",
        DefaultDocumentId: "deck-q4-01");

    public static IReadOnlyList<ProductHostProfile> All { get; } = [Excel, Word, Pdf, Ppt];
}

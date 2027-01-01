using Studio.Core;
using Studio.Core.GitEngine;
using Studio.Core.Security;
using Studio.Host.Adapters.Excel;
using Studio.Host.Adapters.Pdf;
using Studio.Host.Adapters.Ppt;
using Studio.Host.Adapters.Word;
using Studio.Host.Mcp.Modules;
using Studio.Host.Workspace;

namespace Studio.Host;

/// <summary>
/// Registers the full multi-product suite (Excel, Word, PDF, PPT) and their <see cref="Studio.Core.Mcp.IMcpToolModule"/>
/// plugins onto a <c>Studio.Core</c> host. Future standalone product hosts can register only their own adapter and module(s).
/// </summary>
public static class StudioHostServiceCollectionExtensions
{
    public static IServiceCollection AddStudioHostProducts(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddSingleton<OpenXmlWordEngine>();
        services.AddSingleton(sp => new WordDocumentStore(
            Path.Combine(sp.GetRequiredService<StudioCoreOptions>().DataDir, "word-docs"),
            sp.GetRequiredService<OpenXmlWordEngine>(),
            sp.GetRequiredService<SqliteHotSnapshotEngine>(),
            sp.GetRequiredService<NativeGitColdRepository>()));

        services.AddSingleton<PdfPigInspector>();
        services.AddSingleton<PdfPhysicalWriter>();
        services.AddSingleton(sp => new PdfDocumentStore(
            Path.Combine(sp.GetRequiredService<StudioCoreOptions>().DataDir, "pdf-docs"),
            sp.GetRequiredService<PdfPigInspector>(),
            sp.GetRequiredService<SqliteHotSnapshotEngine>(),
            coldRepo: sp.GetRequiredService<NativeGitColdRepository>(),
            physicalWriter: sp.GetRequiredService<PdfPhysicalWriter>()));

        services.AddSingleton<OpenXmlPptEngine>();
        services.AddSingleton(sp => new PptDocumentStore(
            Path.Combine(sp.GetRequiredService<StudioCoreOptions>().DataDir, "ppt-docs"),
            sp.GetRequiredService<OpenXmlPptEngine>(),
            sp.GetRequiredService<SqliteHotSnapshotEngine>(),
            sp.GetRequiredService<NativeGitColdRepository>()));

        services.AddSingleton<OpenXmlUniverConverter>();
        services.AddSingleton(sp => new WorkspaceDocumentCatalog(
            sp.GetRequiredService<StudioCoreOptions>().DataDir,
            sp.GetRequiredService<OpenXmlUniverConverter>(),
            sp.GetRequiredService<WorkbookComplexityGuard>(),
            sp.GetRequiredService<SqliteHotSnapshotEngine>(),
            sp.GetRequiredService<NativeGitColdRepository>()));

        // Register all host MCP tool modules via pluggable IMcpToolModule discovery
        services.AddMcpToolModule<WorkspaceGitMcpToolModule>();
        services.AddMcpToolModule<ExcelMcpToolModule>();
        services.AddMcpToolModule<WordMcpToolModule>();
        services.AddMcpToolModule<PdfMcpToolModule>();
        services.AddMcpToolModule<PptMcpToolModule>();

        return services;
    }
}

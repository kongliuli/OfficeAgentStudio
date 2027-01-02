using System.Text;
using Studio.Core.Skills;
using Studio.Host.Mcp;
using Xunit;

namespace Studio.Host.Tests;

public sealed class SkillsEngineTests : IDisposable
{
    private readonly string _tempRoot;

    public SkillsEngineTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"oas-skills-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempRoot))
            {
                Directory.Delete(_tempRoot, recursive: true);
            }
        }
        catch
        {
            // Ignore cleanup race in temp directory
        }
    }

    [Fact]
    public void FrontmatterParser_ParsesInlineArraysYamlListsCrlfQuotesAndClampsMaxRounds()
    {
        var md = "---\r\n" +
                 "name: \"demo-skill\"\r\n" +
                 "description: 'Handle \"quoted\" decks'\r\n" +
                 "apps: [ppt, \"pdf\"] # inline comment\r\n" +
                 "triggers:\r\n" +
                 "  - \"汇报PPT\"\r\n" +
                 "  - 'deck builder'\r\n" +
                 "max_rounds: 99 # should clamp to 20\r\n" +
                 "recommended_tools:\r\n" +
                 "  - ppt_inspect_deck\r\n" +
                 "  - ppt_audit_layout\r\n" +
                 "---\r\n" +
                 "# Body Title\r\nLine two";

        var (meta, body) = SkillFrontmatterParser.Parse(md, "fallback-name");

        Assert.Equal("demo-skill", meta.Name);
        Assert.Equal("Handle \"quoted\" decks", meta.Description);
        Assert.Equal<string>(["ppt", "pdf"], meta.Apps);
        Assert.Equal<string>(["汇报PPT", "deck builder"], meta.Triggers);
        Assert.Equal(20, meta.MaxRounds);
        Assert.Equal<string>(["ppt_inspect_deck", "ppt_audit_layout"], meta.RecommendedTools);
        Assert.Equal("# Body Title\nLine two", body);
    }

    [Fact]
    public void FrontmatterParser_ClampsLowMaxRoundsAndHandlesMissingFrontmatter()
    {
        var lowRounds = "---\nname: low\nmax_rounds: 0\n---\nbody";
        var (lowMeta, lowBody) = SkillFrontmatterParser.Parse(lowRounds, "fallback");
        Assert.Equal(1, lowMeta.MaxRounds);
        Assert.Equal("body", lowBody);

        var plain = "# Plain Markdown\nNo frontmatter here.";
        var (plainMeta, plainBody) = SkillFrontmatterParser.Parse(plain, "plain-skill");
        Assert.Equal("plain-skill", plainMeta.Name);
        Assert.Equal(8, plainMeta.MaxRounds);
        Assert.Equal(plain, plainBody);
    }

    [Fact]
    public void CatalogService_EnforcesSourcePrecedence_BuiltinLtWorkspaceLtExternal()
    {
        var builtin = Path.Combine(_tempRoot, "builtin");
        var workspace = Path.Combine(_tempRoot, "workspace");
        var external1 = Path.Combine(_tempRoot, "external1");
        var external2 = Path.Combine(_tempRoot, "external2");
        var stateFile = Path.Combine(_tempRoot, "state.json");

        WriteSkill(builtin, "shared", "from builtin");
        WriteSkill(builtin, "only-builtin", "builtin only");
        WriteSkill(workspace, "shared", "from workspace");
        WriteSkill(workspace, "ws-only", "workspace only");
        WriteSkill(external1, "shared", "from external1");
        WriteSkill(external2, "Shared", "from external2");

        var catalog = new SkillCatalogService(builtin, workspace, stateFile, [external1, external2]);
        var all = catalog.ListSkills();

        Assert.Equal(3, all.Count);
        var shared = Assert.Single(all, s => string.Equals(s.Metadata.Name, "shared", StringComparison.OrdinalIgnoreCase));
        Assert.Equal("external", shared.Source);
        Assert.Equal("from external2", shared.Metadata.Description);

        var wsOnly = Assert.Single(all, s => s.Metadata.Name == "ws-only");
        Assert.Equal("workspace", wsOnly.Source);

        var builtinOnly = Assert.Single(all, s => s.Metadata.Name == "only-builtin");
        Assert.Equal("builtin", builtinOnly.Source);
    }

    [Fact]
    public void CatalogService_RejectsInvalidNamesAndPathTraversal()
    {
        var builtin = Path.Combine(_tempRoot, "builtin");
        var workspace = Path.Combine(_tempRoot, "workspace");
        var stateFile = Path.Combine(_tempRoot, "state.json");
        var outsideFile = Path.Combine(_tempRoot, "secret.txt");
        File.WriteAllText(outsideFile, "TOP_SECRET");

        WriteSkill(builtin, "safe-skill", "safe skill");
        var catalog = new SkillCatalogService(builtin, workspace, stateFile);

        Assert.Throws<ArgumentException>(() => catalog.LoadSkill("../escape"));
        Assert.Throws<ArgumentException>(() => catalog.LoadSkill("sub/dir"));
        Assert.Throws<ArgumentException>(() => catalog.LoadSkill("CON"));

        Assert.Throws<ArgumentException>(() => catalog.LoadSkill("safe-skill", "../../secret.txt"));
        Assert.Throws<ArgumentException>(() => catalog.LoadSkill("safe-skill", "..\\..\\secret.txt"));
        Assert.Throws<ArgumentException>(() => catalog.LoadSkill("safe-skill", outsideFile));
        Assert.Throws<ArgumentException>(() => catalog.LoadSkill("safe-skill", "/etc/passwd"));
    }

    [Fact]
    public void CatalogService_TruncatesContentBeyond64KbWithoutBrokenUtf8()
    {
        var builtin = Path.Combine(_tempRoot, "builtin");
        var workspace = Path.Combine(_tempRoot, "workspace");
        var stateFile = Path.Combine(_tempRoot, "state.json");

        var skillDir = Path.Combine(builtin, "huge-skill");
        Directory.CreateDirectory(skillDir);
        // Repeat a 3-byte CJK char so byte 65536 splits inside a UTF-8 sequence unless trimmed.
        var body = new string('测', 25_000);
        var content = $"---\nname: huge-skill\ndescription: large skill\napps: [pdf]\n---\n{body}";
        File.WriteAllText(Path.Combine(skillDir, "SKILL.md"), content, new UTF8Encoding(false));

        var catalog = new SkillCatalogService(builtin, workspace, stateFile);
        var loaded = catalog.LoadSkill("huge-skill");

        Assert.True(loaded.Truncated);
        Assert.True(loaded.TotalBytes > SkillCatalogService.MaxReadBytes);
        Assert.True(Encoding.UTF8.GetByteCount(loaded.Content) <= SkillCatalogService.MaxReadBytes);
        Assert.DoesNotContain('\uFFFD', loaded.Content);
    }

    [Fact]
    public void CatalogService_PersistsToggleStateAndImportsWorkspaceSkill()
    {
        var builtin = Path.Combine(_tempRoot, "builtin");
        var workspace = Path.Combine(_tempRoot, "workspace");
        var stateFile = Path.Combine(_tempRoot, "state.json");

        WriteSkill(builtin, "alpha-skill", "alpha");
        var catalog = new SkillCatalogService(builtin, workspace, stateFile);

        var disabled = catalog.SetEnabled("alpha-skill", false);
        Assert.False(disabled.Enabled);
        Assert.Empty(catalog.ListSkills(includeDisabled: false));

        var imported = catalog.ImportSkill(
            "custom-sop",
            "---\nname: custom-sop\ndescription: Custom SOP\napps: [word]\nmax_rounds: 12\n---\n# Steps");
        Assert.Equal("workspace", imported.Source);
        Assert.True(imported.Enabled);
        Assert.Equal(12, imported.Metadata.MaxRounds);

        // Reload via fresh instance to verify state & workspace file persistence
        var reloaded = new SkillCatalogService(builtin, workspace, stateFile);
        var alphaReloaded = Assert.Single(reloaded.ListSkills(includeDisabled: true), s => s.Metadata.Name == "alpha-skill");
        Assert.False(alphaReloaded.Enabled);

        var customReloaded = Assert.Single(reloaded.ListSkills(activeKinds: ["word"], includeDisabled: false));
        Assert.Equal("custom-sop", customReloaded.Metadata.Name);
        var loadedContent = reloaded.LoadSkill("custom-sop");
        Assert.Contains("# Steps", loadedContent.Content);
    }

    [Fact]
    public void BuiltinSkills_AllFourLoadCleanlyWithExpectedMetadataAndReference()
    {
        var builtinDir = ResolveBuiltinSkillsDir();
        Assert.True(Directory.Exists(builtinDir), $"Builtin skills dir not found: {builtinDir}");

        var workspace = Path.Combine(_tempRoot, "workspace");
        var stateFile = Path.Combine(_tempRoot, "state.json");
        var catalog = new SkillCatalogService(builtinDir, workspace, stateFile);
        var all = catalog.ListSkills(includeDisabled: true);

        var names = all.Select(s => s.Metadata.Name).OrderBy(n => n, StringComparer.Ordinal).ToList();
        Assert.Equal<string>(
            ["excel-formula-and-pivot-analyst", "excel-sheet-organizer", "pdf-contract-review", "pdf-deep-analysis", "ppt-deck-builder", "ppt-outline-to-deck", "ppt-polish-and-audit", "word-contract-redline", "word-report-formatter"],
            names);

        var pdfAnalysis = catalog.LoadSkill("pdf-deep-analysis");
        Assert.Equal("builtin", pdfAnalysis.Source);
        Assert.Equal(14, pdfAnalysis.Metadata.MaxRounds);
        Assert.Contains("pdf", pdfAnalysis.Metadata.Apps);
        Assert.False(pdfAnalysis.Truncated);

        var guide = catalog.LoadSkill("pdf-deep-analysis", "references/citation-and-table-guide.md");
        Assert.Equal("references/citation-and-table-guide.md", guide.ReferencePath);
        Assert.Contains("页码", guide.Content);

        var contract = catalog.LoadSkill("pdf-contract-review");
        Assert.Equal(14, contract.Metadata.MaxRounds);
        Assert.Contains("redact", contract.Content);

        var deckBuilder = catalog.LoadSkill("ppt-deck-builder");
        Assert.Equal(16, deckBuilder.Metadata.MaxRounds);
        Assert.Contains("ppt_audit_layout", deckBuilder.Metadata.RecommendedTools);

        var outlineToDeck = catalog.LoadSkill("ppt-outline-to-deck");
        Assert.Equal("builtin", outlineToDeck.Source);
        Assert.Equal(16, outlineToDeck.Metadata.MaxRounds);
        Assert.Contains("ppt_generate_deck_from_outline", outlineToDeck.Metadata.RecommendedTools);
        Assert.Contains("ppt_manage_theme", outlineToDeck.Metadata.RecommendedTools);

        var polish = catalog.LoadSkill("ppt-polish-and-audit");
        Assert.Equal(14, polish.Metadata.MaxRounds);
        Assert.Contains("ppt_read_slides_batch", polish.Metadata.RecommendedTools);
    }

    [Fact]
    public void CommunityExternalSkills_MountCleanlyWithReferencesAndAppInference()
    {
        var builtinDir = ResolveBuiltinSkillsDir();
        var communityDir = Path.Combine(AppContext.BaseDirectory, "skills", "community");
        Assert.True(Directory.Exists(communityDir), $"Community skills dir not found: {communityDir}");

        var workspace = Path.Combine(_tempRoot, "workspace-ext");
        var stateFile = Path.Combine(_tempRoot, "state-ext.json");
        var catalog = new SkillCatalogService(builtinDir, workspace, stateFile, [communityDir]);

        var all = catalog.ListSkills(includeDisabled: true);
        var externalNames = all.Where(s => s.Source == "external")
            .Select(s => s.Metadata.Name)
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToList();

        Assert.Equal<string>(
            ["doc-coauthoring", "docx", "invoice-organizer", "pdf", "pptx", "xlsx"],
            externalNames);

        var pdf = catalog.LoadSkill("pdf");
        Assert.Equal("external", pdf.Source);
        var pdfEntry = all.Single(s => s.Metadata.Name == "pdf");
        Assert.Contains("references/FORMS.md", pdfEntry.References);
        Assert.Contains("references/REFERENCE.md", pdfEntry.References);

        var pdfForms = catalog.LoadSkill("pdf", "references/FORMS.md");
        Assert.False(string.IsNullOrWhiteSpace(pdfForms.Content));

        var excelFiltered = catalog.ListSkills(["excel"], includeDisabled: false)
            .Select(s => s.Metadata.Name)
            .ToHashSet(StringComparer.Ordinal);
        Assert.Contains("excel-sheet-organizer", excelFiltered);
        Assert.Contains("xlsx", excelFiltered);
        Assert.Contains("invoice-organizer", excelFiltered);
        Assert.DoesNotContain("docx", excelFiltered);
        Assert.DoesNotContain("pptx", excelFiltered);
        Assert.DoesNotContain("pdf", excelFiltered);
    }

    [Theory]
    [InlineData("excel")]
    [InlineData("word")]
    [InlineData("pdf")]
    [InlineData("ppt")]
    [InlineData("all")]
    public void McpToolRegistry_IncludesSkillToolsForEverySuite(string kind)
    {
        var tools = StudioHostMcpExtensions.CreateFullSuiteSchemaRegistry().GetToolsForKinds(kind == "all" ? null : [kind]);
        var names = tools
            .Select(node => node?["name"]?.GetValue<string>())
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .ToHashSet(StringComparer.Ordinal);

        Assert.Contains("skill_list", names);
        Assert.Contains("skill_load", names);
    }

    private static void WriteSkill(string sourceRoot, string name, string description, string apps = "all")
    {
        var dir = Path.Combine(sourceRoot, name);
        Directory.CreateDirectory(dir);
        var md = $"---\nname: {name}\ndescription: {description}\napps: [{apps}]\n---\n# {name}\n{description}";
        File.WriteAllText(Path.Combine(dir, "SKILL.md"), md, new UTF8Encoding(false));
    }

    private static string ResolveBuiltinSkillsDir()
    {
        var copied = SkillCatalogService.ResolveDefaultBuiltinDir();
        if (Directory.Exists(copied))
        {
            return copied;
        }

        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null)
        {
            var candidate = Path.Combine(current.FullName, "src", "Studio.Host", "skills", "builtin");
            if (Directory.Exists(candidate))
            {
                return candidate;
            }
            current = current.Parent;
        }

        return copied;
    }
}

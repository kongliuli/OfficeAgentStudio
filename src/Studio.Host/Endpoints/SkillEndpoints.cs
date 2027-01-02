using Studio.Core.Skills;
using Studio.Core.Workspace;

namespace Studio.Host.Endpoints;

public static class SkillEndpoints
{
    public static IEndpointRouteBuilder MapSkillEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/skills", (
            string? appKind,
            bool? includeDisabled,
            SkillCatalogService skillCatalog,
            IServiceProvider serviceProvider) =>
        {
            var productScope = serviceProvider.GetService<ProductHostScope>();
            var resolvedKind = productScope?.Kind ?? appKind;
            var activeKinds = string.IsNullOrWhiteSpace(resolvedKind) ? null : new[] { resolvedKind };
            var skills = skillCatalog.ListSkills(activeKinds, includeDisabled ?? true);
            return Results.Ok(new { count = skills.Count, skills });
        });

        app.MapGet("/api/skills/{name}", (
            string name,
            string? referencePath,
            SkillCatalogService skillCatalog) =>
        {
            try
            {
                var result = skillCatalog.LoadSkill(name, referencePath);
                return Results.Ok(result);
            }
            catch (ArgumentException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
            catch (Exception ex) when (ex is KeyNotFoundException or FileNotFoundException)
            {
                return Results.NotFound(new { error = ex.Message });
            }
        });

        app.MapPost("/api/skills/{name}/toggle", (
            string name,
            SkillToggleRequest req,
            SkillCatalogService skillCatalog) =>
        {
            try
            {
                var updated = skillCatalog.SetEnabled(name, req.Enabled);
                return Results.Ok(updated);
            }
            catch (ArgumentException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
            catch (KeyNotFoundException ex)
            {
                return Results.NotFound(new { error = ex.Message });
            }
        });

        app.MapPost("/api/skills/import", (
            SkillImportRequest req,
            SkillCatalogService skillCatalog) =>
        {
            try
            {
                var entry = skillCatalog.ImportSkill(req.Name, req.MarkdownContent);
                return Results.Ok(entry);
            }
            catch (ArgumentException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
            catch (InvalidOperationException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        return app;
    }
}

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Studio.Core.Skills;
using Studio.Core.Workspace;

namespace Studio.Core.Endpoints;

public static class StudioCoreSkillEndpoints
{
    public static IEndpointRouteBuilder MapStudioCoreSkillEndpoints(this IEndpointRouteBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);

        app.MapGet("/api/skills", (
            string? appKind,
            bool? includeDisabled,
            bool? mcpOnly,
            bool? quickTriggerOnly,
            SkillCatalogService skillCatalog,
            IServiceProvider serviceProvider) =>
        {
            var productScope = serviceProvider.GetService<ProductHostScope>();
            var resolvedKind = productScope?.Kind ?? appKind;
            var activeKinds = string.IsNullOrWhiteSpace(resolvedKind) ? null : new[] { resolvedKind };
            var skills = skillCatalog.ListSkills(
                activeKinds,
                includeDisabled ?? true,
                mcpOnly ?? false,
                quickTriggerOnly ?? false);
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

        app.MapPost("/api/skills", (
            SkillSaveRequest req,
            SkillCatalogService skillCatalog) =>
        {
            try
            {
                var created = skillCatalog.CreateLocalSkill(req);
                return Results.Created($"/api/skills/{Uri.EscapeDataString(created.Metadata.Name)}", created);
            }
            catch (ArgumentException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
            catch (UnauthorizedAccessException ex)
            {
                return Results.Json(new { error = ex.Message }, statusCode: StatusCodes.Status403Forbidden);
            }
            catch (InvalidOperationException ex)
            {
                return Results.Conflict(new { error = ex.Message });
            }
        });

        app.MapPut("/api/skills/{name}", (
            string name,
            SkillSaveRequest req,
            SkillCatalogService skillCatalog) =>
        {
            try
            {
                var updated = skillCatalog.UpdateLocalSkill(name, req);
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
            catch (UnauthorizedAccessException ex)
            {
                return Results.Json(new { error = ex.Message }, statusCode: StatusCodes.Status403Forbidden);
            }
            catch (InvalidOperationException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        app.MapDelete("/api/skills/{name}", (
            string name,
            SkillCatalogService skillCatalog) =>
        {
            try
            {
                skillCatalog.DeleteLocalSkill(name);
                return Results.Ok(new { deleted = true, name = name.Trim() });
            }
            catch (ArgumentException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
            catch (KeyNotFoundException ex)
            {
                return Results.NotFound(new { error = ex.Message });
            }
            catch (UnauthorizedAccessException ex)
            {
                return Results.Json(new { error = ex.Message }, statusCode: StatusCodes.Status403Forbidden);
            }
            catch (InvalidOperationException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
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

        static IResult HandleConfigUpdate(
            string name,
            SkillConfigUpdateRequest req,
            SkillCatalogService skillCatalog)
        {
            try
            {
                var updated = skillCatalog.UpdateSkillConfig(
                    name,
                    enabled: req.Enabled,
                    quickTrigger: req.QuickTrigger,
                    mcpExposed: req.McpExposed);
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
        }

        app.MapPost("/api/skills/{name}/config", HandleConfigUpdate);
        app.MapPatch("/api/skills/{name}/config", HandleConfigUpdate);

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

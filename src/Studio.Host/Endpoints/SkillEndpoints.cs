using Studio.Core.Endpoints;

namespace Studio.Host.Endpoints;

public static class SkillEndpoints
{
    public static IEndpointRouteBuilder MapSkillEndpoints(this IEndpointRouteBuilder app) =>
        app.MapStudioCoreSkillEndpoints();
}

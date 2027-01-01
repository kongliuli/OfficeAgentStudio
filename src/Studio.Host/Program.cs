using Studio.Core;
using Studio.Core.Mcp;
using Studio.Host;
using Studio.Host.Endpoints;

if (args.Contains("--stdio", StringComparer.OrdinalIgnoreCase))
{
    var endpoint = ResolveEndpointArg(args)
        ?? Environment.GetEnvironmentVariable("STUDIO_HOST_URL")
        ?? "http://localhost:5080";

    using var cts = new CancellationTokenSource();
    Console.CancelKeyPress += (_, e) =>
    {
        e.Cancel = true;
        cts.Cancel();
    };

    using var proxy = new StdioMcpProxy(endpoint);
    await proxy.RunAsync(Console.OpenStandardInput(), Console.OpenStandardOutput(), cts.Token);
    return;
}

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.ConfigureKestrel(options =>
{
    options.Limits.MaxRequestBodySize = 100L * 1024 * 1024;
});
builder.Services.Configure<Microsoft.AspNetCore.Http.Features.FormOptions>(options =>
{
    options.MultipartBodyLengthLimit = 100L * 1024 * 1024;
});

builder.Services.AddStudioCore(builder.Configuration, builder.Environment.ContentRootPath);
builder.Services.AddStudioHostProducts();

var app = builder.Build();

await app.Services.InitializeStudioCoreAsync();

app.Use(async (ctx, next) =>
{
    ctx.Response.Headers["X-Frame-Options"] = "DENY";
    ctx.Response.Headers["X-Content-Type-Options"] = "nosniff";
    ctx.Response.Headers["Referrer-Policy"] = "no-referrer";
    await next();
});

app.UseDefaultFiles();
app.UseStaticFiles();
app.MapFallbackToFile("index.html");
app.UseWebSockets();

app.MapStudioMcpEndpoints();
app.MapWorkspaceAndGitEndpoints();
app.MapOfficeFormatEndpoints();
app.MapSkillEndpoints();
app.MapPptDeepEndpoints();
app.MapPdfDeepEndpoints();

app.Run();

static string? ResolveEndpointArg(string[] cliArgs)
{
    for (var i = 0; i < cliArgs.Length - 1; i++)
    {
        if (cliArgs[i].Equals("--endpoint", StringComparison.OrdinalIgnoreCase))
        {
            return cliArgs[i + 1];
        }
    }
    return null;
}

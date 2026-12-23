namespace Custodia.Api.Http;

/// <summary>Serves the web app from the same address as the API, so there is nothing extra to host and no cross-site access to allow.</summary>
public static class WebApp
{
    // Only our own files may run. blob: is for photos, which the page fetches with the user's sign-in.
    private const string Policy = "default-src 'none'; script-src 'self'; style-src 'self'; connect-src 'self'; img-src 'self' blob:; "
        + "base-uri 'none'; form-action 'self'; frame-ancestors 'none'";

    private static void Protect(HttpContext context, string cache)
    {
        var headers = context.Response.Headers;
        headers.ContentSecurityPolicy = Policy;
        headers.XContentTypeOptions = "nosniff";
        headers["Referrer-Policy"] = "no-referrer";
        headers.CacheControl = cache;
    }

    // Built files have a hash in their name. The page itself must be checked each time, or an upgrade would not show.
    public static void UseWebApp(this IApplicationBuilder app) => app.UseStaticFiles(new StaticFileOptions
    {
        OnPrepareResponse = file => Protect(file.Context,
            file.Context.Request.Path.StartsWithSegments("/assets") ? "public, max-age=31536000, immutable" : "no-cache"),
    });

    /// <summary>Addresses the web app handles itself. Printed labels open /a/{id}. Anything else stays a plain 404.</summary>
    public static void MapWebApp(this IEndpointRouteBuilder app)
    {
        app.MapGet("/", Page).AllowAnonymous().ExcludeFromDescription();
        app.MapGet("/a/{id}", Page).AllowAnonymous().ExcludeFromDescription();
        app.MapGet("/reports", Page).AllowAnonymous().ExcludeFromDescription();
        app.MapGet("/reports/{slug}", Page).AllowAnonymous().ExcludeFromDescription();
    }

    private static IResult Page(HttpContext context, IWebHostEnvironment environment)
    {
        var page = environment.WebRootFileProvider.GetFileInfo("index.html");
        if (!page.Exists) return Results.NotFound();
        Protect(context, "no-cache");
        return Results.File(page.PhysicalPath!, "text/html; charset=utf-8");
    }
}

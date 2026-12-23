using System.Reflection;
using Custodia.Contracts;

namespace Custodia.Api.Http;

/// <summary>Dated contracts, independent of the server build. See docs/api-contract.md.</summary>
public static class ApiVersioning
{
    public const string VersionHeader = "X-API-Version", ClientBuildHeader = "X-Client-Build";
    public const string CapabilitiesPath = "/api/system/capabilities";
    public const int BuildNumber = 1;
    public static readonly string[] Supported = ["2026-12"];

    public static IApplicationBuilder UseApiVersioning(this IApplicationBuilder app) => app.Use(async (context, next) =>
    {
        // Capabilities must answer any client, because that is how a client learns what is supported.
        if (context.Request.Path.StartsWithSegments("/api") && !context.Request.Path.Equals(CapabilitiesPath))
        {
            var version = context.Request.Headers[VersionHeader].ToString();
            if (version.Length == 0)
                throw new ApiException(400, "api_version_required", $"Send the {VersionHeader} header, for example {Supported[^1]}.");
            if (!Supported.Contains(version))
                throw new ApiException(409, "api_version_unsupported",
                    $"This server does not support API version {version}. Supported: {string.Join(", ", Supported)}.");

            var minimum = MinimumClientBuild(context.RequestServices.GetRequiredService<IConfiguration>());
            // Integrations may omit the build. RePass Cloud apps always send it.
            if (int.TryParse(context.Request.Headers[ClientBuildHeader], out var build) && build < minimum)
                throw new ApiException(426, "client_too_old",
                    $"This app (build {build}) is too old for the server. Update to build {minimum} or later.");
            context.Response.Headers[VersionHeader] = version;
        }
        await next(context);
    });

    public static void MapCapabilities(this IEndpointRouteBuilder app) =>
        app.MapGet(CapabilitiesPath, (IConfiguration configuration) => new Capabilities(
            typeof(ApiVersioning).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!
                .InformationalVersion.Split('+')[0],
            BuildNumber, MinimumClientBuild(configuration), Supported)).AllowAnonymous().WithTags("System");

    private static int MinimumClientBuild(IConfiguration configuration) => configuration.GetValue("Api:MinimumClientBuild", 1);
}

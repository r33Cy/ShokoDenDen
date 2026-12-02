using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace ShokoDenDen.Web;

/// <summary>
/// Maps the embedded HTML configuration view endpoint for ShokoDenDen.
/// </summary>
internal static class SettingsPageEndpoints
{
    /// <summary>
    /// Literal route serving the embedded ShokoDenDen Settings page.
    /// </summary>
    internal const string SettingsRoute = "/api/v3/Plugin/ShokoDenDen/Settings";

    private const string ResourceName = "ShokoDenDen.Web.settings.html";

    private const string ContentSecurityPolicy =
        "default-src 'none'; script-src 'unsafe-inline'; style-src 'unsafe-inline'; connect-src 'self'; img-src 'self' data:; frame-ancestors 'self'";

    private static readonly Lazy<string> CachedHtml = new(LoadEmbeddedHtml);

    /// <summary>
    /// Cached UTF-8 HTML payload for the embedded Settings page.
    /// </summary>
    internal static string HtmlContent => CachedHtml.Value;

    /// <summary>
    /// Registers the embedded Settings page route on the Shoko Server request pipeline.
    /// </summary>
    /// <param name="application">Application builder supplied by Shoko Server.</param>
    internal static void Map(IApplicationBuilder application)
    {
        ArgumentNullException.ThrowIfNull(application);

        application.UseEndpoints(endpoints =>
        {
            endpoints.MapGet(SettingsRoute, WriteSettingsPageAsync)
                .ExcludeFromDescription();
        });
    }

    private static Task WriteSettingsPageAsync(HttpContext context)
    {
        var response = context.Response;
        response.StatusCode = StatusCodes.Status200OK;
        response.ContentType = "text/html; charset=utf-8";
        response.Headers.CacheControl = "no-store";
        response.Headers.XContentTypeOptions = "nosniff";
        response.Headers.ContentSecurityPolicy = ContentSecurityPolicy;

        return response.WriteAsync(HtmlContent, context.RequestAborted);
    }

    private static string LoadEmbeddedHtml()
    {
        using var stream = typeof(SettingsPageEndpoints).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException($"Embedded resource '{ResourceName}' was not found.");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }
}

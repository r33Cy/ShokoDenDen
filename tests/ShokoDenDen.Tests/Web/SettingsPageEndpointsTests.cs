using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using ShokoDenDen.Web;

namespace ShokoDenDen.Tests.Web;

public class SettingsPageEndpointsTests
{
    private const string ExpectedRoute = "/api/v3/Plugin/ShokoDenDen/Settings";
    private const string ExpectedCsp =
        "default-src 'none'; script-src 'unsafe-inline'; style-src 'unsafe-inline'; connect-src 'self'; img-src 'self' data:; frame-ancestors 'self'";

    [Fact]
    public void EmbeddedSettingsHtml_LoadsAsNonEmptyResource()
    {
        using var stream = typeof(ShokoDenDenPlugin).Assembly
            .GetManifestResourceStream("ShokoDenDen.Web.settings.html");

        Assert.NotNull(stream);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        var html = reader.ReadToEnd();
        Assert.False(string.IsNullOrWhiteSpace(html));
        Assert.Contains("<!DOCTYPE html>", html, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task RegisterServices_MapsSettingsPageEndpointWithSecurityHeaders()
    {
        var builder = WebApplication.CreateBuilder();
        await using var app = builder.Build();
        app.UseRouting();

        ShokoDenDenPlugin.RegisterServices(app, null!);

        var dataSources = app.Services.GetRequiredService<IEnumerable<EndpointDataSource>>();
        var endpoint = dataSources
            .SelectMany(source => source.Endpoints)
            .OfType<RouteEndpoint>()
            .Single(ep => ep.RoutePattern.RawText == ExpectedRoute);

        var httpMethods = endpoint.Metadata.GetMetadata<IHttpMethodMetadata>();
        Assert.NotNull(httpMethods);
        Assert.Contains(HttpMethods.Get, httpMethods.HttpMethods);
        Assert.NotNull(endpoint.Metadata.GetMetadata<IExcludeFromDescriptionMetadata>());

        var context = new DefaultHttpContext();
        await using var bodyStream = new MemoryStream();
        context.Response.Body = bodyStream;

        await endpoint.RequestDelegate!(context);

        Assert.Equal(StatusCodes.Status200OK, context.Response.StatusCode);
        Assert.Equal("text/html; charset=utf-8", context.Response.ContentType);
        Assert.Equal("no-store", context.Response.Headers.CacheControl.ToString());
        Assert.Equal("nosniff", context.Response.Headers.XContentTypeOptions.ToString());
        Assert.Equal(ExpectedCsp, context.Response.Headers.ContentSecurityPolicy.ToString());

        bodyStream.Position = 0;
        using var reader = new StreamReader(bodyStream, Encoding.UTF8);
        var body = await reader.ReadToEndAsync();
        Assert.Equal(SettingsPageEndpoints.HtmlContent, body);
    }
}

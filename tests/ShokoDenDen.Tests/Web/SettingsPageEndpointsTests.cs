using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Infrastructure;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Shoko.Abstractions.Config;
using Shoko.Abstractions.Config.Services;
using Shoko.Abstractions.Metadata.Enums;
using ShokoDenDen.Configuration;
using ShokoDenDen.Discord;
using ShokoDenDen.Notifications;
using ShokoDenDen.Templates;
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
    public void EmbeddedSettingsHtml_ContainsConfigurationIntegrationContract()
    {
        var html = SettingsPageEndpoints.HtmlContent;

        Assert.Contains("7e4c8d1b-3f5a-4b92-8e61-2d0a9f3c5b74", html, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("/Plugin/ShokoDenDen/Settings", html);
        Assert.Contains("/Configuration", html);
        Assert.Contains("***SECRET-UNCHANGED", html);

        string[] requiredFieldKeys =
        [
            "Targets",
            "WebhookUrl",
            "SeriesTitleLanguageOverride",
            "EpisodeTitleLanguageOverride",
            "ShokoWebUiBaseUrl",
            "InstanceName",
            "EnabledEvents",
            "ReleaseSaved",
            "MappingFailed",
            "VideoFileDetected",
            "VideoFileHashed",
            "VideoFileRelocated",
            "VideoFileDeleted",
            "SeriesAdded",
            "ReleaseDeleted",
            "SeriesRemoved",
        ];

        foreach (var key in requiredFieldKeys)
        {
            Assert.Contains(key, html);
        }

        Assert.Contains("/Plugin/ShokoDenDen/Targets/Metadata", html);
        Assert.Contains("/Plugin/ShokoDenDen/Targets/Test", html);
        Assert.Contains("PerformAction", html);
        Assert.Contains("TestAllTargets", html);
        Assert.Contains("ResetTemplates", html);
        Assert.Contains("sessionStorage", html);
        Assert.Contains("localStorage", html);
        Assert.Contains("apikey", html);
        Assert.Contains("403", html);
    }

    [Fact]
    public void EmbeddedSettingsHtml_HasNoBlockedModalsOrExternalAssets()
    {
        var html = SettingsPageEndpoints.HtmlContent;

        Assert.DoesNotContain("window.confirm", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<script src=", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<link ", html, StringComparison.OrdinalIgnoreCase);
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

    [Theory]
    [InlineData("GET")]
    [InlineData("PUT")]
    public async Task RegisterServices_MapsTemplatesEndpointRequiringAdminOrInitRole(string method)
    {
        await using var fixture = new TemplatesFixture();
        var endpoint = fixture.FindEndpoint(method);

        Assert.NotNull(endpoint.Metadata.GetMetadata<IExcludeFromDescriptionMetadata>());
        var roles = endpoint.Metadata
            .GetOrderedMetadata<AuthorizationPolicy>()
            .SelectMany(policy => policy.Requirements.OfType<RolesAuthorizationRequirement>())
            .SelectMany(requirement => requirement.AllowedRoles)
            .ToArray();
        Assert.Equal(["admin", "init"], roles.Order());
    }

    [Fact]
    public async Task GetTemplates_ReturnsTemplatesDefaultsAndSampleTokensForAllCards()
    {
        await using var fixture = new TemplatesFixture();

        var response = await fixture.SendAsync("GET");

        Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
        Assert.StartsWith("application/json", response.ContentType);
        var root = response.Json!.RootElement;
        foreach (var section in new[] { "Templates", "Defaults", "SampleTokens" })
        {
            var cards = root.GetProperty(section);
            foreach (var card in CardNames)
                Assert.True(cards.TryGetProperty(card, out _), $"{section}.{card} missing");
        }

        Assert.Equal(
            "https://shoko.example/webui/collection/series/1",
            root.GetProperty("SampleTokens").GetProperty("EpisodeMatched").GetProperty("embed.url").GetString());
    }

    [Fact]
    public async Task PutTemplates_ValidSet_PersistsAndReturnsSavedTemplates()
    {
        await using var fixture = new TemplatesFixture();
        var edited = NotificationTemplateSet.CreateDefaults();
        edited.EpisodeMatched.Title = "Edited: {series.title}";

        var response = await fixture.SendAsync("PUT", JsonSerializer.SerializeToUtf8Bytes(edited));

        Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
        Assert.Equal(
            "Edited: {series.title}",
            response.Json!.RootElement.GetProperty("Templates").GetProperty("EpisodeMatched").GetProperty("Title").GetString());
        Assert.Contains("Edited: {series.title}", File.ReadAllText(fixture.TemplatesFilePath));
    }

    [Theory]
    [InlineData("badColour", "EpisodeMatched.Color")]
    [InlineData("malformed", "Body")]
    [InlineData("missingCard", "Body")]
    [InlineData("nullCard", "MovieMatched")]
    [InlineData("null", "Body")]
    public async Task PutTemplates_InvalidBody_Returns400WithKeyedErrorsAndLeavesFileUntouched(string scenario, string expectedErrorKey)
    {
        await using var fixture = new TemplatesFixture();
        fixture.Provider.GetTemplates();
        var before = File.ReadAllText(fixture.TemplatesFilePath);

        byte[] body;
        if (scenario == "badColour")
        {
            var invalid = NotificationTemplateSet.CreateDefaults();
            invalid.EpisodeMatched.Color = "not-a-colour";
            body = JsonSerializer.SerializeToUtf8Bytes(invalid);
        }
        else if (scenario == "nullCard")
        {
            var json = JsonSerializer.SerializeToNode(NotificationTemplateSet.CreateDefaults())!.AsObject();
            json["MovieMatched"] = null;
            body = Encoding.UTF8.GetBytes(json.ToJsonString());
        }
        else
        {
            body = Encoding.UTF8.GetBytes(scenario switch
            {
                "malformed" => "{ not json",
                "missingCard" => """{ "EpisodeMatched": { "Title": "Only me", "Fields": [] } }""",
                _ => "null",
            });
        }

        var response = await fixture.SendAsync("PUT", body);

        Assert.Equal(StatusCodes.Status400BadRequest, response.StatusCode);
        Assert.NotEmpty(response.Json!.RootElement.GetProperty("Errors").GetProperty(expectedErrorKey).EnumerateArray());
        Assert.Equal(before, File.ReadAllText(fixture.TemplatesFilePath));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PutTemplates_BodyOver64KiB_Returns413AndLeavesFileUntouched(bool declareContentLength)
    {
        await using var fixture = new TemplatesFixture();
        fixture.Provider.GetTemplates();
        var before = File.ReadAllText(fixture.TemplatesFilePath);
        var oversized = new byte[SettingsPageEndpoints.MaxTemplatesBodyBytes + 1];
        Array.Fill(oversized, (byte)' ');

        var response = await fixture.SendAsync("PUT", oversized, declareContentLength);

        Assert.Equal(StatusCodes.Status413PayloadTooLarge, response.StatusCode);
        Assert.NotEmpty(response.Json!.RootElement.GetProperty("Errors").GetProperty("Body").EnumerateArray());
        Assert.Equal(before, File.ReadAllText(fixture.TemplatesFilePath));
    }

    [Fact]
    public async Task PutTemplates_WhenWriteFails_Returns500()
    {
        await using var fixture = new TemplatesFixture();
        Directory.CreateDirectory(fixture.TemplatesFilePath);

        var response = await fixture.SendAsync("PUT", JsonSerializer.SerializeToUtf8Bytes(NotificationTemplateSet.CreateDefaults()));

        Assert.Equal(StatusCodes.Status500InternalServerError, response.StatusCode);
        Assert.NotEmpty(response.Json!.RootElement.GetProperty("Errors").GetProperty("Templates").EnumerateArray());
    }

    [Theory]
    [InlineData("POST", SettingsPageEndpoints.TargetTestRoute)]
    [InlineData("GET", SettingsPageEndpoints.TargetsMetadataRoute)]
    public async Task RegisterServices_MapsTargetsEndpointsRequiringAdminOrInitRole(string method, string route)
    {
        await using var fixture = new TemplatesFixture();
        var endpoint = fixture.FindEndpoint(route, method);

        Assert.NotNull(endpoint.Metadata.GetMetadata<IExcludeFromDescriptionMetadata>());
        var roles = endpoint.Metadata
            .GetOrderedMetadata<AuthorizationPolicy>()
            .SelectMany(policy => policy.Requirements.OfType<RolesAuthorizationRequirement>())
            .SelectMany(requirement => requirement.AllowedRoles)
            .ToArray();
        Assert.Equal(["admin", "init"], roles.Order());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PostTargetTest_BodyOver64KiB_Returns413(bool declareContentLength)
    {
        await using var fixture = new TemplatesFixture();
        var oversized = new byte[SettingsPageEndpoints.MaxTemplatesBodyBytes + 1];
        Array.Fill(oversized, (byte)' ');

        var response = await fixture.SendAsync(SettingsPageEndpoints.TargetTestRoute, "POST", oversized, declareContentLength);

        Assert.Equal(StatusCodes.Status413PayloadTooLarge, response.StatusCode);
        Assert.NotEmpty(response.Json!.RootElement.GetProperty("Errors").GetProperty("Body").EnumerateArray());
    }

    [Theory]
    [InlineData("malformed")]
    [InlineData("null")]
    public async Task PostTargetTest_InvalidBody_Returns400WithoutLeakingSecrets(string scenario)
    {
        await using var fixture = new TemplatesFixture();
        const string secret = "https://discord.com/api/webhooks/123456/secret-token-value";
        var body = Encoding.UTF8.GetBytes(scenario == "malformed" ? $"{{ \"WebhookUrl\": \"{secret}\"" : "null");

        var response = await fixture.SendAsync(SettingsPageEndpoints.TargetTestRoute, "POST", body);

        Assert.Equal(StatusCodes.Status400BadRequest, response.StatusCode);
        Assert.NotEmpty(response.Json!.RootElement.GetProperty("Errors").GetProperty("Body").EnumerateArray());
        Assert.DoesNotContain(secret, response.RawBody, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PostTargetTest_SavedTargetWithMaskedSecret_ResolvesStoredSecretAndAppliesOverrides()
    {
        const string storedUrl = "https://discord.com/api/webhooks/111111/stored-secret";
        var savedConfig = new ShokoDenDenConfiguration
        {
            ShokoWebUiBaseUrl = "https://shoko.example",
            InstanceName = "Global Instance",
            Targets =
            [
                new NotificationTargetConfiguration
                {
                    Id = "target-saved-1",
                    Name = "Saved Discord",
                    Type = "Discord",
                    Enabled = true,
                    Discord = new DiscordTargetSettings { WebhookUrl = storedUrl },
                },
            ],
        };

        await using var fixture = new TemplatesFixture(savedConfig);
        var incoming = JsonSerializer.SerializeToUtf8Bytes(new
        {
            Id = "target-saved-1",
            Name = "Saved Discord",
            Type = "Discord",
            Enabled = true,
            SeriesTitleLanguageOverride = "Romaji",
            EpisodeTitleLanguageOverride = "Japanese",
            InstanceName = "Custom Instance",
            Discord = new { WebhookUrl = "***SECRET-UNCHANGED:abc123***" },
        });

        var response = await fixture.SendAsync(SettingsPageEndpoints.TargetTestRoute, "POST", incoming);

        Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
        Assert.True(response.Json!.RootElement.GetProperty("Success").GetBoolean());
        Assert.Equal("Test notification sent successfully.", response.Json.RootElement.GetProperty("Message").GetString());
        Assert.Equal(storedUrl, fixture.FakeProvider.LastTarget?.Discord.WebhookUrl);
        Assert.Equal("Custom Instance", fixture.FakeProvider.LastNotification?.AuthorName);
        Assert.Equal("Sousou no Frieren", fixture.FakeProvider.LastNotification?.Tokens["series.title"]);
        Assert.Equal("おとぎ話のようなもの", fixture.FakeProvider.LastNotification?.Tokens["episode.title"]);
    }

    [Fact]
    public async Task PostTargetTest_UnsavedDraftWithExplicitWebhook_UsesDraftUrlAndFallsBackToGlobalInstanceName()
    {
        const string draftUrl = "https://discord.com/api/webhooks/222222/draft-secret";
        var savedConfig = new ShokoDenDenConfiguration
        {
            ShokoWebUiBaseUrl = "https://shoko.example",
            InstanceName = "Global Instance",
        };

        await using var fixture = new TemplatesFixture(savedConfig);
        var incoming = JsonSerializer.SerializeToUtf8Bytes(new
        {
            Id = "unsaved-draft-1",
            Name = "Draft Discord",
            Type = "Discord",
            Enabled = false,
            SeriesTitleLanguageOverride = "English",
            Discord = new { WebhookUrl = draftUrl },
        });

        var response = await fixture.SendAsync(SettingsPageEndpoints.TargetTestRoute, "POST", incoming);

        Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
        Assert.True(response.Json!.RootElement.GetProperty("Success").GetBoolean());
        Assert.Equal(draftUrl, fixture.FakeProvider.LastTarget?.Discord.WebhookUrl);
        Assert.Equal("Global Instance", fixture.FakeProvider.LastNotification?.AuthorName);
    }

    [Fact]
    public async Task PostTargetTest_DisabledDraftWithBlankWebhook_Returns400AndSkipsSend()
    {
        await using var fixture = new TemplatesFixture();
        var incoming = JsonSerializer.SerializeToUtf8Bytes(new
        {
            Id = "disabled-draft",
            Name = "Blank Draft",
            Type = "Discord",
            Enabled = false,
            Discord = new { WebhookUrl = "" },
        });

        var response = await fixture.SendAsync(SettingsPageEndpoints.TargetTestRoute, "POST", incoming);

        Assert.Equal(StatusCodes.Status400BadRequest, response.StatusCode);
        Assert.NotEmpty(response.Json!.RootElement.GetProperty("Errors").GetProperty("Discord.WebhookUrl").EnumerateArray());
        Assert.Equal(0, fixture.FakeProvider.SendCalls);
    }

    [Fact]
    public async Task PostTargetTest_UnsupportedType_Returns400()
    {
        await using var fixture = new TemplatesFixture();
        var incoming = JsonSerializer.SerializeToUtf8Bytes(new
        {
            Id = "unknown-type",
            Name = "Unknown",
            Type = "CarrierPigeon",
            Enabled = true,
        });

        var response = await fixture.SendAsync(SettingsPageEndpoints.TargetTestRoute, "POST", incoming);

        Assert.Equal(StatusCodes.Status400BadRequest, response.StatusCode);
        Assert.NotEmpty(response.Json!.RootElement.GetProperty("Errors").GetProperty("Type").EnumerateArray());
        Assert.Equal(0, fixture.FakeProvider.SendCalls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PostTargetTest_ProviderFailure_Returns502WithoutLeakingWebhookUrl(bool throwException)
    {
        const string webhookUrl = "https://discord.com/api/webhooks/333333/do-not-leak";
        await using var fixture = new TemplatesFixture();
        fixture.FakeProvider.SendHandler = (_, _, _) =>
            throwException
                ? throw new HttpRequestException($"Failed calling {webhookUrl}")
                : Task.FromResult(false);

        var incoming = JsonSerializer.SerializeToUtf8Bytes(new
        {
            Id = "fail-target",
            Name = "Fail",
            Type = "Discord",
            Enabled = true,
            Discord = new { WebhookUrl = webhookUrl },
        });

        var response = await fixture.SendAsync(SettingsPageEndpoints.TargetTestRoute, "POST", incoming);

        Assert.Equal(StatusCodes.Status502BadGateway, response.StatusCode);
        Assert.False(response.Json!.RootElement.GetProperty("Success").GetBoolean());
        Assert.DoesNotContain(webhookUrl, response.RawBody, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PostTargetTest_WhenProviderExceedsTimeout_Returns504()
    {
        const string webhookUrl = "https://discord.com/api/webhooks/444444/slow-target";
        await using var fixture = new TemplatesFixture();
        fixture.FakeProvider.SendHandler = async (_, _, ct) =>
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            return true;
        };

        var incoming = JsonSerializer.SerializeToUtf8Bytes(new
        {
            Id = "slow-target",
            Name = "Slow",
            Type = "Discord",
            Enabled = true,
            Discord = new { WebhookUrl = webhookUrl },
        });

        var response = await fixture.SendTargetTestWithTimeoutAsync(incoming, TimeSpan.FromMilliseconds(50));

        Assert.Equal(StatusCodes.Status504GatewayTimeout, response.StatusCode);
        Assert.False(response.Json!.RootElement.GetProperty("Success").GetBoolean());
        Assert.DoesNotContain(webhookUrl, response.RawBody, StringComparison.Ordinal);
    }

    [Fact]
    public async Task GetTargetsMetadata_ReturnsRegisteredProvidersAndPinnedAlphabeticalLanguages()
    {
        await using var fixture = new TemplatesFixture();

        var response = await fixture.SendAsync(SettingsPageEndpoints.TargetsMetadataRoute, "GET");

        Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
        Assert.StartsWith("application/json", response.ContentType);

        var root = response.Json!.RootElement;
        var providers = root.GetProperty("Providers").EnumerateArray().ToArray();
        var provider = Assert.Single(providers);
        Assert.Equal("Discord", provider.GetProperty("Id").GetString());
        Assert.Equal("Discord", provider.GetProperty("DisplayName").GetString());

        var languages = root.GetProperty("TitleLanguages").EnumerateArray()
            .Select(element => (
                Value: element.GetProperty("Value").ValueKind == JsonValueKind.Null ? null : element.GetProperty("Value").GetString(),
                Label: element.GetProperty("Label").GetString()!,
                Pinned: element.GetProperty("Pinned").GetBoolean()))
            .ToArray();

        Assert.Equal(
            [
                (null, "Follow Shoko Server", true),
                ("English", "English", true),
                ("Romaji", "Romaji", true),
                ("Japanese", "Japanese", true),
                ("Main", "Main (Source Default)", true),
            ],
            languages.Take(5).ToArray());

        var unpinned = languages.Skip(5).ToArray();
        Assert.NotEmpty(unpinned);
        Assert.All(unpinned, option => Assert.False(option.Pinned));
        Assert.Equal(
            unpinned.OrderBy(option => option.Label, StringComparer.OrdinalIgnoreCase).ThenBy(option => option.Value, StringComparer.Ordinal).ToArray(),
            unpinned);

        var values = languages.Select(option => option.Value).ToHashSet(StringComparer.Ordinal);
        Assert.DoesNotContain(nameof(TitleLanguage.None), values);
        Assert.DoesNotContain(nameof(TitleLanguage.Unknown), values);
#pragma warning disable CS0618
        Assert.DoesNotContain(nameof(TitleLanguage.Bangladeshi), values);
#pragma warning restore CS0618
    }

    private static readonly string[] CardNames =
    [
        nameof(NotificationTemplateSet.EpisodeMatched),
        nameof(NotificationTemplateSet.MovieMatched),
        nameof(NotificationTemplateSet.EpisodesBatched),
        nameof(NotificationTemplateSet.SeriesAdded),
        nameof(NotificationTemplateSet.ManualInteractionNeeded),
    ];

    private sealed record TemplatesResponse(int StatusCode, string ContentType, JsonDocument? Json, string RawBody);

    private sealed class TemplatesFixture : IAsyncDisposable
    {
        private readonly WebApplication _app;
        private readonly ServiceProvider _services;
        private readonly string _tempDir = Directory.CreateTempSubdirectory("shokodenden-endpoints-").FullName;

        public TemplatesFixture(ShokoDenDenConfiguration? configuration = null)
        {
            var builder = WebApplication.CreateBuilder();
            _app = builder.Build();
            _app.UseRouting();
            ShokoDenDenPlugin.RegisterServices(_app, null!);

            TemplatesFilePath = Path.Combine(_tempDir, "templates.json");
            Provider = new NotificationTemplateProvider(TemplatesFilePath, NullLogger<NotificationTemplateProvider>.Instance);
            FakeProvider = new FakeNotificationProvider();

            var configService = DispatchProxy.Create<IConfigurationService, ConfigServiceProxy>();
            ((ConfigServiceProxy)(object)configService).Config = configuration ?? new ShokoDenDenConfiguration { ShokoWebUiBaseUrl = "https://shoko.example" };

            _services = new ServiceCollection()
                .AddSingleton(Provider)
                .AddSingleton<INotificationProvider>(FakeProvider)
                .AddSingleton(new ConfigurationProvider<ShokoDenDenConfiguration>(configService))
                .BuildServiceProvider();
        }

        public string TemplatesFilePath { get; }

        public NotificationTemplateProvider Provider { get; }

        public FakeNotificationProvider FakeProvider { get; }

        public RouteEndpoint FindEndpoint(string method) =>
            FindEndpoint(SettingsPageEndpoints.TemplatesRoute, method);

        public RouteEndpoint FindEndpoint(string route, string method) =>
            _app.Services.GetRequiredService<IEnumerable<EndpointDataSource>>()
                .SelectMany(source => source.Endpoints)
                .OfType<RouteEndpoint>()
                .Single(ep => ep.RoutePattern.RawText == route
                    && ep.Metadata.GetMetadata<IHttpMethodMetadata>()!.HttpMethods.Contains(method));

        public Task<TemplatesResponse> SendAsync(string method, byte[]? body = null, bool declareContentLength = true) =>
            SendAsync(SettingsPageEndpoints.TemplatesRoute, method, body, declareContentLength);

        public async Task<TemplatesResponse> SendAsync(string route, string method, byte[]? body = null, bool declareContentLength = true)
        {
            var context = CreateContext(method, body, declareContentLength);
            await using var responseBody = new MemoryStream();
            context.Response.Body = responseBody;

            await FindEndpoint(route, method).RequestDelegate!(context);

            return await ReadResponseAsync(context, responseBody);
        }

        public async Task<TemplatesResponse> SendTargetTestWithTimeoutAsync(byte[] body, TimeSpan timeout)
        {
            var context = CreateContext("POST", body, declareContentLength: true);
            await using var responseBody = new MemoryStream();
            context.Response.Body = responseBody;

            await SettingsPageEndpoints.TestTargetAsync(context, timeout);

            return await ReadResponseAsync(context, responseBody);
        }

        private DefaultHttpContext CreateContext(string method, byte[]? body, bool declareContentLength)
        {
            var context = new DefaultHttpContext { RequestServices = _services };
            context.Request.Method = method;
            if (body is not null)
            {
                context.Request.Body = new MemoryStream(body);
                if (declareContentLength)
                    context.Request.ContentLength = body.Length;
            }

            return context;
        }

        private static async Task<TemplatesResponse> ReadResponseAsync(HttpContext context, MemoryStream responseBody)
        {
            Assert.Equal("no-store", context.Response.Headers.CacheControl.ToString());
            Assert.Equal("nosniff", context.Response.Headers.XContentTypeOptions.ToString());
            responseBody.Position = 0;
            var rawBody = Encoding.UTF8.GetString(responseBody.ToArray());
            responseBody.Position = 0;
            return new TemplatesResponse(
                context.Response.StatusCode,
                context.Response.ContentType ?? string.Empty,
                responseBody.Length > 0 ? await JsonDocument.ParseAsync(responseBody) : null,
                rawBody);
        }

        public async ValueTask DisposeAsync()
        {
            await _services.DisposeAsync();
            await _app.DisposeAsync();
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    private sealed class FakeNotificationProvider : INotificationProvider
    {
        public string Id => DiscordNotificationProvider.ProviderId;

        public string DisplayName => "Discord";

        public int SendCalls { get; private set; }

        public NotificationTargetConfiguration? LastTarget { get; private set; }

        public RenderedNotification? LastNotification { get; private set; }

        public Func<NotificationTargetConfiguration, RenderedNotification, CancellationToken, Task<bool>>? SendHandler { get; set; }

        public void Validate(
            NotificationTargetConfiguration target,
            string propertyPrefix,
            IDictionary<string, IReadOnlyList<string>> errors) =>
            DiscordNotificationProvider.ValidateTarget(target, propertyPrefix, errors);

        public Task<bool> SendAsync(
            NotificationTargetConfiguration target,
            RenderedNotification notification,
            CancellationToken cancellationToken = default)
        {
            SendCalls++;
            LastTarget = target;
            LastNotification = notification;
            return SendHandler is not null
                ? SendHandler(target, notification, cancellationToken)
                : Task.FromResult(true);
        }
    }

    private class ConfigServiceProxy : DispatchProxy
    {
        private static readonly ConfigurationInfo DummyInfo =
            (ConfigurationInfo)RuntimeHelpers.GetUninitializedObject(typeof(ConfigurationInfo));

        public ShokoDenDenConfiguration Config { get; set; } = new();

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
            targetMethod?.Name switch
            {
                nameof(IConfigurationService.GetConfigurationInfo) => DummyInfo,
                nameof(IConfigurationService.Load) => Config,
                _ => null,
            };
    }
}

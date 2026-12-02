using System.Collections.Concurrent;
using System.ComponentModel.DataAnnotations;
using System.Net;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Namotion.Reflection;
using NJsonSchema;
using Shoko.Abstractions.Config;
using Shoko.Abstractions.Config.Enums;
using Shoko.Abstractions.Config.Services;
using Shoko.Abstractions.Plugin;
using Shoko.Abstractions.UI.Attributes;
using Shoko.Abstractions.UI.Enums;
using ShokoDenDen.Configuration;
using ShokoDenDen.Discord;

namespace ShokoDenDen.Tests.Configuration;

public class ShokoDenDenConfigurationTests
{
    private const string ValidWebhookUrl = "https://discord.com/api/webhooks/123456789012345678/secret-token-value";

    [Fact]
    public void NewInstance_HasNoiseFreeDefaults()
    {
        var config = new ShokoDenDenConfiguration();

        Assert.Null(config.DiscordWebhookUrl);
        Assert.NotNull(config.EnabledEvents);
        Assert.True(config.EnabledEvents.ReleaseSaved);
        Assert.True(config.EnabledEvents.MappingFailed);
        Assert.False(config.EnabledEvents.VideoFileDetected);
        Assert.False(config.EnabledEvents.VideoFileHashed);
        Assert.False(config.EnabledEvents.VideoFileRelocated);
        Assert.False(config.EnabledEvents.VideoFileDeleted);
        Assert.False(config.EnabledEvents.SeriesAdded);
    }

    [Fact]
    public void Configuration_ImplementsRequiredInterfacesAndUiMetadata()
    {
        var type = typeof(ShokoDenDenConfiguration);

        Assert.True(type.IsPublic);
        Assert.True(typeof(IPluginConfiguration).IsAssignableFrom(type));
        Assert.True(typeof(IVisibleConfiguration).IsAssignableFrom(type));

        var display = type.GetCustomAttribute<DisplayAttribute>();
        Assert.NotNull(display);
        Assert.Equal("ShokoDenDen", display.Name);

        var section = type.GetCustomAttribute<SectionAttribute>();
        Assert.NotNull(section);
        Assert.Equal(DisplaySectionType.FieldSet, section.SectionType);
        Assert.Equal("Discord Webhook", section.DefaultSectionName);
    }

    [Fact]
    public void DiscordWebhookUrl_IsMaskedAsPasswordAndNotRequired()
    {
        var property = typeof(ShokoDenDenConfiguration).GetProperty(nameof(ShokoDenDenConfiguration.DiscordWebhookUrl));
        Assert.NotNull(property);

        var dataType = property.GetCustomAttribute<DataTypeAttribute>();
        Assert.NotNull(dataType);
        Assert.Equal(DataType.Password, dataType.DataType);

        Assert.Null(property.GetCustomAttribute<RequiredAttribute>());
    }

    [Fact]
    public void TestWebhook_HasExpectedCustomActionAndDisplayAttributes()
    {
        var method = typeof(ShokoDenDenConfiguration).GetMethod(nameof(ShokoDenDenConfiguration.TestWebhook));
        Assert.NotNull(method);

        var display = method.GetCustomAttribute<DisplayAttribute>();
        Assert.NotNull(display);
        Assert.Equal("Test Webhook", display.Name);
        Assert.False(string.IsNullOrWhiteSpace(display.Description));

        var action = method.GetCustomAttribute<CustomActionAttribute>();
        Assert.NotNull(action);
        Assert.Equal(DisplayColorTheme.Primary, action.Theme);
        Assert.Equal(DisplayButtonPosition.End, action.Position);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void TestWebhook_WithMissingUrl_ReturnsWarningWithoutResolvingClient(string? url)
    {
        var config = new ShokoDenDenConfiguration { DiscordWebhookUrl = url };
        var (context, handler, _) = CreateContext(config, resolveClient: () => throw new InvalidOperationException("Should not resolve client."));

        var result = config.TestWebhook(context);

        var message = Assert.Single(result.Messages);
        Assert.Equal(DisplayColorTheme.Warning, message.Theme);
        Assert.Empty(handler.Requests);
    }

    [Theory]
    [InlineData("not-a-url")]
    [InlineData("http://127.0.0.1/api/webhooks/123/secret-token")]
    [InlineData("https://example.com/api/webhooks/123/secret-token")]
    public void TestWebhook_WithInvalidUrl_ReturnsWarningWithoutHttpCallOrLeakingUrl(string invalidUrl)
    {
        var config = new ShokoDenDenConfiguration { DiscordWebhookUrl = invalidUrl };
        var (context, handler, _) = CreateContext(config, resolveClient: () => throw new InvalidOperationException("Should not resolve client."));

        var result = config.TestWebhook(context);

        var message = Assert.Single(result.Messages);
        Assert.Equal(DisplayColorTheme.Warning, message.Theme);
        Assert.DoesNotContain(invalidUrl, message.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("secret-token", message.Message, StringComparison.Ordinal);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public void TestWebhook_WithValidUrlAndSuccessResponse_SendsTestEmbedAndReturnsImportant()
    {
        var config = new ShokoDenDenConfiguration { DiscordWebhookUrl = ValidWebhookUrl };
        var (context, handler, _) = CreateContext(config);

        var result = config.TestWebhook(context);

        var message = Assert.Single(result.Messages);
        Assert.Equal(DisplayColorTheme.Important, message.Theme);

        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal(ValidWebhookUrl, request.Uri?.AbsoluteUri);

        using var doc = JsonDocument.Parse(request.Body!);
        var embed = doc.RootElement.GetProperty("embeds")[0];
        Assert.Equal("ShokoDenDen Test Notification", embed.GetProperty("title").GetString());
    }

    [Fact]
    public void TestWebhook_WhenDiscordRejectsRequest_ReturnsDanger()
    {
        var config = new ShokoDenDenConfiguration { DiscordWebhookUrl = ValidWebhookUrl };
        var (context, _, _) = CreateContext(
            config,
            responder: (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError)));

        var result = config.TestWebhook(context);

        var message = Assert.Single(result.Messages);
        Assert.Equal(DisplayColorTheme.Danger, message.Theme);
    }

    [Fact]
    public void SendTestWebhook_WhenRequestTimesOut_ReturnsDanger()
    {
        var config = new ShokoDenDenConfiguration { DiscordWebhookUrl = ValidWebhookUrl };
        var (context, _, _) = CreateContext(
            config,
            responder: async (_, ct) =>
            {
                await Task.Delay(TimeSpan.FromSeconds(10), ct);
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            });

        var result = config.SendTestWebhook(context, TimeSpan.FromMilliseconds(50));

        var message = Assert.Single(result.Messages);
        Assert.Equal(DisplayColorTheme.Danger, message.Theme);
        Assert.Contains("Timed out", message.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void TestWebhook_WhenUnexpectedExceptionOccurs_LogsErrorAndReturnsDanger()
    {
        var config = new ShokoDenDenConfiguration { DiscordWebhookUrl = ValidWebhookUrl };
        var (context, _, logger) = CreateContext(
            config,
            resolveClient: () => throw new InvalidOperationException("DI resolution failed"));

        var result = config.TestWebhook(context);

        var message = Assert.Single(result.Messages);
        Assert.Equal(DisplayColorTheme.Danger, message.Theme);
        Assert.Contains(logger.Entries, e => e.Level == LogLevel.Error && e.Exception is InvalidOperationException);
    }

    [Fact]
    public void TestWebhook_WithNullContext_ThrowsArgumentNullException()
    {
        var config = new ShokoDenDenConfiguration();

        Assert.Throws<ArgumentNullException>(() => config.TestWebhook(null!));
    }

    private static (
        ConfigurationActionContext<ShokoDenDenConfiguration> Context,
        StubHttpMessageHandler Handler,
        CapturingLogger Logger) CreateContext(
        ShokoDenDenConfiguration config,
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? responder = null,
        Func<DiscordWebhookClient>? resolveClient = null)
    {
        var handler = new StubHttpMessageHandler(responder ?? ((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent))));
        var logger = new CapturingLogger();

        var configService = DispatchProxy.Create<IConfigurationService, ConfigServiceProxy>();
        ((ConfigServiceProxy)(object)configService).GetConfig = () => config;
        var provider = new ConfigurationProvider<ShokoDenDenConfiguration>(configService);
        var client = new DiscordWebhookClient(new HttpClient(handler), provider, new CapturingLogger<DiscordWebhookClient>());

        var pluginManager = DispatchProxy.Create<IPluginManager, PluginManagerProxy>();
        ((PluginManagerProxy)(object)pluginManager).Resolver = resolveClient ?? (() => client);

        var context = new ConfigurationActionContext<ShokoDenDenConfiguration>
        {
            Logger = logger,
            Configuration = config,
            Info = (ConfigurationInfo)RuntimeHelpers.GetUninitializedObject(typeof(ConfigurationInfo)),
            ConfigurationService = configService,
            PluginManager = pluginManager,
            Path = string.Empty,
            ReactiveEventType = ReactiveEventType.Clicked,
            Schema = new JsonSchema(),
            Type = typeof(ShokoDenDenConfiguration).ToContextualType(),
        };

        return (context, handler, logger);
    }

    private sealed record RecordedRequest(HttpMethod Method, Uri? Uri, string? Body);

    private sealed class StubHttpMessageHandler(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder) : HttpMessageHandler
    {
        public List<RecordedRequest> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var body = request.Content is not null
                ? await request.Content.ReadAsStringAsync(cancellationToken)
                : null;
            Requests.Add(new RecordedRequest(request.Method, request.RequestUri, body));
            return await responder(request, cancellationToken);
        }
    }

    private class PluginManagerProxy : DispatchProxy
    {
        public Func<DiscordWebhookClient>? Resolver { get; set; }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod?.Name == nameof(IPluginManager.GetRequiredService))
                return Resolver?.Invoke();

            return null;
        }
    }

    private class ConfigServiceProxy : DispatchProxy
    {
        private static readonly ConfigurationInfo DummyInfo =
            (ConfigurationInfo)RuntimeHelpers.GetUninitializedObject(typeof(ConfigurationInfo));

        public Func<ShokoDenDenConfiguration>? GetConfig { get; set; }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            return targetMethod?.Name switch
            {
                nameof(IConfigurationService.GetConfigurationInfo) => DummyInfo,
                nameof(IConfigurationService.Load) => GetConfig?.Invoke() ?? new ShokoDenDenConfiguration(),
                _ => null,
            };
        }
    }

    private class CapturingLogger : ILogger
    {
        public ConcurrentQueue<LogEntry> Entries { get; } = new();

        public IDisposable BeginScope<TState>(TState state) where TState : notnull => NullScope.Instance;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            Entries.Enqueue(new LogEntry(logLevel, formatter(state, exception), exception));
        }

        public sealed record LogEntry(LogLevel Level, string Message, Exception? Exception);

        private sealed class NullScope : IDisposable
        {
            public static readonly NullScope Instance = new();
            public void Dispose() { }
        }
    }

    private sealed class CapturingLogger<T> : CapturingLogger, ILogger<T>;
}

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
using ShokoDenDen.Templates;

namespace ShokoDenDen.Tests.Configuration;

public class ShokoDenDenConfigurationTests : IDisposable
{
    private const string ValidWebhookUrl = "https://discord.com/api/webhooks/123456789012345678/secret-token-value";
    private readonly List<string> _tempDirs = [];

    public void Dispose()
    {
        foreach (var dir in _tempDirs)
        {
            if (Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void NewInstance_HasNoiseFreeDefaults()
    {
        var config = new ShokoDenDenConfiguration();

        Assert.Null(config.DiscordWebhookUrl);
        Assert.Null(config.ShokoWebUiBaseUrl);
        Assert.Null(config.InstanceName);
        Assert.NotNull(config.EnabledEvents);
        Assert.True(config.EnabledEvents.ReleaseSaved);
        Assert.True(config.EnabledEvents.MappingFailed);
        Assert.False(config.EnabledEvents.VideoFileDetected);
        Assert.False(config.EnabledEvents.VideoFileHashed);
        Assert.False(config.EnabledEvents.VideoFileRelocated);
        Assert.False(config.EnabledEvents.VideoFileDeleted);
        Assert.False(config.EnabledEvents.SeriesAdded);
        Assert.NotNull(config.Batching);
        Assert.False(config.Batching.Enabled);
        Assert.Equal(30, config.Batching.WindowSeconds);
        Assert.Equal(120, config.Batching.MaxWaitSeconds);
        Assert.Equal(2, config.Batching.MinimumBatchSize);
    }

    [Theory]
    [InlineData(5, 5, 2)]
    [InlineData(15, 60, 2)]
    [InlineData(300, 600, 50)]
    public void Validate_BatchingWithinBounds_ReturnsNoErrors(int windowSeconds, int maxWaitSeconds, int minimumBatchSize)
    {
        var config = new ShokoDenDenConfiguration
        {
            Batching = new ShokoDenDenConfiguration.BatchingConfiguration
            {
                Enabled = true,
                WindowSeconds = windowSeconds,
                MaxWaitSeconds = maxWaitSeconds,
                MinimumBatchSize = minimumBatchSize,
            },
        };

        var errors = ShokoDenDenConfiguration.Validate(config, null!, null!);

        Assert.Empty(errors);
    }

    [Theory]
    [InlineData(4, 60, 2, "Batching.WindowSeconds")]
    [InlineData(301, 600, 2, "Batching.WindowSeconds")]
    [InlineData(15, 4, 2, "Batching.MaxWaitSeconds")]
    [InlineData(15, 601, 2, "Batching.MaxWaitSeconds")]
    [InlineData(30, 20, 2, "Batching.MaxWaitSeconds")]
    [InlineData(15, 60, 1, "Batching.MinimumBatchSize")]
    [InlineData(15, 60, 51, "Batching.MinimumBatchSize")]
    public void Validate_BatchingOutOfRange_ReturnsExpectedFieldError(
        int windowSeconds,
        int maxWaitSeconds,
        int minimumBatchSize,
        string expectedKey)
    {
        var config = new ShokoDenDenConfiguration
        {
            Batching = new ShokoDenDenConfiguration.BatchingConfiguration
            {
                Enabled = true,
                WindowSeconds = windowSeconds,
                MaxWaitSeconds = maxWaitSeconds,
                MinimumBatchSize = minimumBatchSize,
            },
        };

        var errors = ShokoDenDenConfiguration.Validate(config, null!, null!);

        Assert.True(errors.ContainsKey(expectedKey));
    }

    [Fact]
    public void Deserialize_LegacyV1ConfigurationWithoutBatching_PopulatesDefaultsAndValidates()
    {
        const string legacyJson = """
            {
              "DiscordWebhookUrl": "https://discord.com/api/webhooks/123456789012345678/secret-token-value",
              "ShokoWebUiBaseUrl": "https://shoko.example.com",
              "InstanceName": "My Shoko",
              "EnabledEvents": {
                "ReleaseSaved": true,
                "MappingFailed": true
              }
            }
            """;

        var config = JsonSerializer.Deserialize<ShokoDenDenConfiguration>(legacyJson);

        Assert.NotNull(config);
        Assert.NotNull(config.Batching);
        Assert.False(config.Batching.Enabled);
        Assert.Equal(30, config.Batching.WindowSeconds);
        Assert.Equal(120, config.Batching.MaxWaitSeconds);
        Assert.Equal(2, config.Batching.MinimumBatchSize);
        Assert.Empty(ShokoDenDenConfiguration.Validate(config, null!, null!));
    }

    [Fact]
    public void Validate_BlankOrValidUrls_ReturnsNoErrors()
    {
        var blank = new ShokoDenDenConfiguration();
        var valid = new ShokoDenDenConfiguration
        {
            DiscordWebhookUrl = ValidWebhookUrl,
            ShokoWebUiBaseUrl = "https://shoko.example.com/webui",
        };

        Assert.Empty(ShokoDenDenConfiguration.Validate(blank, null!, null!));
        Assert.Empty(ShokoDenDenConfiguration.Validate(valid, null!, null!));
    }

    [Theory]
    [InlineData("http://discord.com/api/webhooks/123/abc")]
    [InlineData("https://example.com/api/webhooks/123/abc")]
    [InlineData("not-a-url")]
    public void Validate_InvalidWebhookUrl_ReturnsFieldError(string invalidWebhookUrl)
    {
        var config = new ShokoDenDenConfiguration { DiscordWebhookUrl = invalidWebhookUrl };

        var errors = ShokoDenDenConfiguration.Validate(config, null!, null!);

        Assert.True(errors.ContainsKey(nameof(ShokoDenDenConfiguration.DiscordWebhookUrl)));
        Assert.False(errors.ContainsKey(nameof(ShokoDenDenConfiguration.ShokoWebUiBaseUrl)));
    }

    [Theory]
    [InlineData("shoko.example.com")]
    [InlineData("ftp://shoko.example.com")]
    [InlineData("/webui")]
    public void Validate_InvalidWebUiBaseUrl_ReturnsFieldError(string invalidWebUiUrl)
    {
        var config = new ShokoDenDenConfiguration
        {
            DiscordWebhookUrl = ValidWebhookUrl,
            ShokoWebUiBaseUrl = invalidWebUiUrl,
        };

        var errors = ShokoDenDenConfiguration.Validate(config, null!, null!);

        Assert.True(errors.ContainsKey(nameof(ShokoDenDenConfiguration.ShokoWebUiBaseUrl)));
        Assert.False(errors.ContainsKey(nameof(ShokoDenDenConfiguration.DiscordWebhookUrl)));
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
    public void OptionalRichNotificationSettings_HaveDisplayAttributesAndAreNotRequired()
    {
        var webUiProp = typeof(ShokoDenDenConfiguration).GetProperty(nameof(ShokoDenDenConfiguration.ShokoWebUiBaseUrl));
        Assert.NotNull(webUiProp);
        Assert.NotNull(webUiProp.GetCustomAttribute<DisplayAttribute>());
        Assert.Null(webUiProp.GetCustomAttribute<RequiredAttribute>());

        var instanceProp = typeof(ShokoDenDenConfiguration).GetProperty(nameof(ShokoDenDenConfiguration.InstanceName));
        Assert.NotNull(instanceProp);
        Assert.NotNull(instanceProp.GetCustomAttribute<DisplayAttribute>());
        Assert.Null(instanceProp.GetCustomAttribute<RequiredAttribute>());

        var mappingFailedProp = typeof(ShokoDenDenConfiguration.EnabledEventsConfiguration)
            .GetProperty(nameof(ShokoDenDenConfiguration.EnabledEventsConfiguration.MappingFailed));
        Assert.NotNull(mappingFailedProp);
        var mappingDisplay = mappingFailedProp.GetCustomAttribute<DisplayAttribute>();
        Assert.NotNull(mappingDisplay);
        Assert.Equal("Manual Interaction Needed (Mapping Failed)", mappingDisplay.Name);
    }

    [Fact]
    public void LegacyJsonConfiguration_WithoutNewFields_DeserializesCleanly()
    {
        const string legacyJson = """
            {
              "DiscordWebhookUrl": "https://discord.com/api/webhooks/123456789012345678/secret-token-value",
              "EnabledEvents": {
                "ReleaseSaved": true,
                "MappingFailed": true
              }
            }
            """;

        var config = JsonSerializer.Deserialize<ShokoDenDenConfiguration>(legacyJson);

        Assert.NotNull(config);
        Assert.Equal(ValidWebhookUrl, config.DiscordWebhookUrl);
        Assert.Null(config.ShokoWebUiBaseUrl);
        Assert.Null(config.InstanceName);
        Assert.True(config.EnabledEvents.ReleaseSaved);
        Assert.True(config.EnabledEvents.MappingFailed);
        Assert.False(config.EnabledEvents.ReleaseDeleted);
        Assert.False(config.EnabledEvents.SeriesRemoved);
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
        var (context, handler, _, _) = CreateContext(config, resolveClient: () => throw new InvalidOperationException("Should not resolve client."));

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
        var (context, handler, _, _) = CreateContext(config, resolveClient: () => throw new InvalidOperationException("Should not resolve client."));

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
        var (context, handler, _, _) = CreateContext(config);

        var result = config.TestWebhook(context);

        var message = Assert.Single(result.Messages);
        Assert.Equal(DisplayColorTheme.Important, message.Theme);

        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal(ValidWebhookUrl, request.Uri?.AbsoluteUri);

        using var doc = JsonDocument.Parse(request.Body!);
        var embed = doc.RootElement.GetProperty("embeds")[0];
        Assert.Equal("Frieren: Beyond Journey's End - Episode 7 - Like a Fairy Tale", embed.GetProperty("title").GetString());
        Assert.Equal("Episode Matched", embed.GetProperty("description").GetString());
        Assert.Equal(0x57F287, embed.GetProperty("color").GetInt32());
        Assert.Equal("ShokoDenDen", embed.GetProperty("author").GetProperty("name").GetString());
        Assert.False(embed.TryGetProperty("url", out _));
    }

    [Fact]
    public void TestWebhook_WithCustomTemplateInstanceNameAndWebUiUrl_RendersLivePreview()
    {
        var config = new ShokoDenDenConfiguration
        {
            DiscordWebhookUrl = ValidWebhookUrl,
            InstanceName = "Living Room Shoko",
            ShokoWebUiBaseUrl = "https://shoko.example.com",
        };
        var (context, handler, _, templateProvider) = CreateContext(config);

        Directory.CreateDirectory(Path.GetDirectoryName(templateProvider.TemplatesFilePath)!);
        File.WriteAllText(
            templateProvider.TemplatesFilePath,
            """{"EpisodeMatched":{"Title":"Preview: {series.title}","Description":"{embed.status}","Color":"#3498DB","Fields":[{"Name":"Rating","Value":"{series.rating}","Inline":true}]}}""");

        var result = config.TestWebhook(context);

        var message = Assert.Single(result.Messages);
        Assert.Equal(DisplayColorTheme.Important, message.Theme);

        var request = Assert.Single(handler.Requests);
        using var doc = JsonDocument.Parse(request.Body!);
        var embed = doc.RootElement.GetProperty("embeds")[0];
        Assert.Equal("Preview: Frieren: Beyond Journey's End", embed.GetProperty("title").GetString());
        Assert.Equal("Episode Matched", embed.GetProperty("description").GetString());
        Assert.Equal(0x3498DB, embed.GetProperty("color").GetInt32());
        Assert.Equal("Living Room Shoko", embed.GetProperty("author").GetProperty("name").GetString());
        Assert.Equal("https://shoko.example.com/webui/collection/series/1", embed.GetProperty("url").GetString());
        var field = Assert.Single(embed.GetProperty("fields").EnumerateArray());
        Assert.Equal("Rating", field.GetProperty("name").GetString());
        Assert.Equal("9.1", field.GetProperty("value").GetString());
    }

    [Fact]
    public void TestWebhook_WhenDiscordRejectsRequest_ReturnsDanger()
    {
        var config = new ShokoDenDenConfiguration { DiscordWebhookUrl = ValidWebhookUrl };
        var (context, _, _, _) = CreateContext(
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
        var (context, _, _, _) = CreateContext(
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
        var (context, _, logger, _) = CreateContext(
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

    [Fact]
    public void ResetTemplates_HasExpectedCustomActionAndDisplayAttributes()
    {
        var method = typeof(ShokoDenDenConfiguration).GetMethod(nameof(ShokoDenDenConfiguration.ResetTemplates));
        Assert.NotNull(method);

        var display = method.GetCustomAttribute<DisplayAttribute>();
        Assert.NotNull(display);
        Assert.Equal("Reset Templates to Defaults", display.Name);
        Assert.False(string.IsNullOrWhiteSpace(display.Description));

        var action = method.GetCustomAttribute<CustomActionAttribute>();
        Assert.NotNull(action);
        Assert.Equal(DisplayColorTheme.Warning, action.Theme);
        Assert.Equal(DisplayButtonPosition.End, action.Position);
    }

    [Fact]
    public void ResetTemplates_RestoresDefaultTemplatesFileAndReturnsImportant()
    {
        var config = new ShokoDenDenConfiguration();
        var (context, _, _, templateProvider) = CreateContext(config);

        Directory.CreateDirectory(Path.GetDirectoryName(templateProvider.TemplatesFilePath)!);
        File.WriteAllText(
            templateProvider.TemplatesFilePath,
            """{"EpisodeMatched":{"Title":"Custom Title","Color":"#000000"}}""");

        Assert.Equal("Custom Title", templateProvider.GetTemplates().EpisodeMatched.Title);

        var result = config.ResetTemplates(context);

        var message = Assert.Single(result.Messages);
        Assert.Equal(DisplayColorTheme.Important, message.Theme);

        var defaults = NotificationTemplateSet.CreateDefaults();
        var reloaded = templateProvider.GetTemplates();
        Assert.Equal(defaults.EpisodeMatched.Title, reloaded.EpisodeMatched.Title);
        Assert.Equal(defaults.EpisodeMatched.Color, reloaded.EpisodeMatched.Color);
    }

    [Fact]
    public void ResetTemplates_WithNullContext_ThrowsArgumentNullException()
    {
        var config = new ShokoDenDenConfiguration();

        Assert.Throws<ArgumentNullException>(() => config.ResetTemplates(null!));
    }

    [Fact]
    public void ResetTemplates_WhenResolutionThrows_LogsErrorAndReturnsDanger()
    {
        var config = new ShokoDenDenConfiguration();
        var (context, _, logger, _) = CreateContext(
            config,
            resolveService: _ => throw new InvalidOperationException("DI resolution failed"));

        var result = config.ResetTemplates(context);

        var message = Assert.Single(result.Messages);
        Assert.Equal(DisplayColorTheme.Danger, message.Theme);
        Assert.Contains(logger.Entries, e => e.Level == LogLevel.Error && e.Exception is InvalidOperationException);
    }

    [Fact]
    public void ResetTemplates_WhenWriteFails_ReturnsDanger()
    {
        var config = new ShokoDenDenConfiguration();
        var (context, _, _, templateProvider) = CreateContext(config);

        // Creating a directory at TemplatesFilePath causes File.Move(..., overwrite: true) to fail with IOException/UnauthorizedAccessException.
        Directory.CreateDirectory(templateProvider.TemplatesFilePath);

        var result = config.ResetTemplates(context);

        var message = Assert.Single(result.Messages);
        Assert.Equal(DisplayColorTheme.Danger, message.Theme);
    }

    private (
        ConfigurationActionContext<ShokoDenDenConfiguration> Context,
        StubHttpMessageHandler Handler,
        CapturingLogger Logger,
        NotificationTemplateProvider TemplateProvider) CreateContext(
        ShokoDenDenConfiguration config,
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? responder = null,
        Func<DiscordWebhookClient>? resolveClient = null,
        Func<Type, object>? resolveService = null)
    {
        var handler = new StubHttpMessageHandler(responder ?? ((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent))));
        var logger = new CapturingLogger();

        var tempDir = Path.Combine(Path.GetTempPath(), $"shokodenden-tests-{Guid.NewGuid():N}");
        _tempDirs.Add(tempDir);
        var templatesPath = Path.Combine(tempDir, "templates.json");
        var templateProvider = new NotificationTemplateProvider(templatesPath, new CapturingLogger<NotificationTemplateProvider>());

        var configService = DispatchProxy.Create<IConfigurationService, ConfigServiceProxy>();
        ((ConfigServiceProxy)(object)configService).GetConfig = () => config;
        var provider = new ConfigurationProvider<ShokoDenDenConfiguration>(configService);
        var client = new DiscordWebhookClient(new HttpClient(handler), provider, new CapturingLogger<DiscordWebhookClient>());

        var pluginManager = DispatchProxy.Create<IPluginManager, PluginManagerProxy>();
        ((PluginManagerProxy)(object)pluginManager).Resolver = resolveService ?? (serviceType =>
        {
            if (serviceType == typeof(DiscordWebhookClient))
                return resolveClient is not null ? resolveClient() : client;
            if (serviceType == typeof(NotificationTemplateProvider))
                return templateProvider;
            throw new InvalidOperationException($"Unexpected service type: {serviceType}");
        });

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

        return (context, handler, logger, templateProvider);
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
        public Func<Type, object>? Resolver { get; set; }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod?.Name == nameof(IPluginManager.GetRequiredService))
            {
                var serviceType = targetMethod.IsGenericMethod
                    ? targetMethod.GetGenericArguments()[0]
                    : args?.FirstOrDefault() as Type;
                if (serviceType is not null && Resolver is not null)
                    return Resolver(serviceType);
            }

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

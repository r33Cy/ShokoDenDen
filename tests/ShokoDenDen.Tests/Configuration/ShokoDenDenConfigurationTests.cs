using System.Collections.Concurrent;
using System.ComponentModel.DataAnnotations;
using System.Net;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Namotion.Reflection;
using NJsonSchema;
using Shoko.Abstractions.Config;
using Shoko.Abstractions.Config.Enums;
using Shoko.Abstractions.Config.Services;
using Shoko.Abstractions.Metadata.Enums;
using Shoko.Abstractions.Plugin;
using Shoko.Abstractions.UI.Attributes;
using Shoko.Abstractions.UI.Enums;
using ShokoDenDen.Configuration;
using ShokoDenDen.Discord;
using ShokoDenDen.Notifications;
using ShokoDenDen.Templates;

namespace ShokoDenDen.Tests.Configuration;

public class ShokoDenDenConfigurationTests : IDisposable
{
    private const string ValidWebhookUrl = "https://discord.com/api/webhooks/123456789012345678/secret-token-value";
    private const string SecondWebhookUrl = "https://discord.com/api/webhooks/987654321098765432/second-secret-token";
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
    public void NewInstance_HasV2Defaults()
    {
        var config = new ShokoDenDenConfiguration();

        Assert.Equal(2, config.SchemaVersion);
        Assert.Null(config.ShokoWebUiBaseUrl);
        Assert.Null(config.InstanceName);
        Assert.NotNull(config.Targets);
        Assert.Empty(config.Targets);
        Assert.NotNull(config.Batching);
        Assert.False(config.Batching.Enabled);
        Assert.Equal(30, config.Batching.WindowSeconds);
        Assert.Equal(120, config.Batching.MaxWaitSeconds);
        Assert.Equal(2, config.Batching.MinimumBatchSize);

        var target = new NotificationTargetConfiguration();
        Assert.False(string.IsNullOrWhiteSpace(target.Id));
        Assert.Equal(32, target.Id.Length);
        Assert.Equal("Discord", target.Type);
        Assert.True(target.Enabled);
        Assert.True(target.EnabledEvents.ReleaseSaved);
        Assert.True(target.EnabledEvents.MappingFailed);
        Assert.False(target.EnabledEvents.VideoFileDetected);
        Assert.False(target.EnabledEvents.VideoFileHashed);
        Assert.False(target.EnabledEvents.VideoFileRelocated);
        Assert.False(target.EnabledEvents.VideoFileDeleted);
        Assert.False(target.EnabledEvents.SeriesAdded);
        Assert.False(target.EnabledEvents.ReleaseDeleted);
        Assert.False(target.EnabledEvents.SeriesRemoved);
        Assert.Null(target.SeriesTitleLanguageOverride);
        Assert.Null(target.EpisodeTitleLanguageOverride);
    }

    [Fact]
    public void Configuration_ImplementsRequiredInterfacesAndUiMetadata()
    {
        var type = typeof(ShokoDenDenConfiguration);

        Assert.True(type.IsPublic);
        Assert.True(typeof(IPluginConfiguration).IsAssignableFrom(type));
        Assert.True(typeof(IVisibleConfiguration).IsAssignableFrom(type));
        Assert.True(typeof(IConfigurationWithMigrations).IsAssignableFrom(type));
        Assert.True(typeof(IConfigurationWithCustomValidation<ShokoDenDenConfiguration>).IsAssignableFrom(type));
        Assert.Null(type.GetProperty("DiscordWebhookUrl"));
        Assert.Null(type.GetProperty("EnabledEvents"));

        var display = type.GetCustomAttribute<DisplayAttribute>();
        Assert.NotNull(display);
        Assert.Equal("ShokoDenDen", display.Name);

        var section = type.GetCustomAttribute<SectionAttribute>();
        Assert.NotNull(section);
        Assert.Equal(DisplaySectionType.FieldSet, section.SectionType);
        Assert.Equal("General", section.DefaultSectionName);

        var schemaVersionProp = type.GetProperty(nameof(ShokoDenDenConfiguration.SchemaVersion));
        Assert.NotNull(schemaVersionProp);
        var schemaVisibility = schemaVersionProp.GetCustomAttribute<VisibilityAttribute>();
        Assert.NotNull(schemaVisibility);
        Assert.Equal(DisplayVisibility.Hidden, schemaVisibility.Visibility);
    }

    [Fact]
    public void TargetProperties_HaveExpectedSecretMaskingAndEnumConverterAttributes()
    {
        var idProp = typeof(NotificationTargetConfiguration).GetProperty(nameof(NotificationTargetConfiguration.Id));
        Assert.NotNull(idProp);
        Assert.NotNull(idProp.GetCustomAttribute<KeyAttribute>());

        var webhookProp = typeof(DiscordTargetSettings).GetProperty(nameof(DiscordTargetSettings.WebhookUrl));
        Assert.NotNull(webhookProp);
        var dataType = webhookProp.GetCustomAttribute<DataTypeAttribute>();
        Assert.NotNull(dataType);
        Assert.Equal(DataType.Password, dataType.DataType);
        Assert.Null(webhookProp.GetCustomAttribute<RequiredAttribute>());

        var seriesLangProp = typeof(NotificationTargetConfiguration).GetProperty(nameof(NotificationTargetConfiguration.SeriesTitleLanguageOverride));
        Assert.NotNull(seriesLangProp);
        var seriesConverter = seriesLangProp.GetCustomAttribute<JsonConverterAttribute>();
        Assert.NotNull(seriesConverter);
        Assert.Equal(typeof(JsonStringEnumConverter), seriesConverter.ConverterType);

        var episodeLangProp = typeof(NotificationTargetConfiguration).GetProperty(nameof(NotificationTargetConfiguration.EpisodeTitleLanguageOverride));
        Assert.NotNull(episodeLangProp);
        var episodeConverter = episodeLangProp.GetCustomAttribute<JsonConverterAttribute>();
        Assert.NotNull(episodeConverter);
        Assert.Equal(typeof(JsonStringEnumConverter), episodeConverter.ConverterType);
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
    public void ApplyMigrations_LegacyConfigWithWebhook_CreatesDefaultDiscordTargetAndRemovesLegacyKeys()
    {
        const string legacyJson = """
            {
              "DiscordWebhookUrl": "https://discord.com/api/webhooks/123456789012345678/secret-token-value",
              "ShokoWebUiBaseUrl": "https://shoko.example.com",
              "InstanceName": "My Shoko",
              "EnabledEvents": {
                "ReleaseSaved": false,
                "MappingFailed": true,
                "SeriesAdded": true
              }
            }
            """;

        var migrated = ShokoDenDenConfiguration.ApplyMigrations(legacyJson, null!);

        using var doc = JsonDocument.Parse(migrated);
        var root = doc.RootElement;
        Assert.Equal(2, root.GetProperty("SchemaVersion").GetInt32());
        Assert.False(root.TryGetProperty("DiscordWebhookUrl", out _));
        Assert.False(root.TryGetProperty("EnabledEvents", out _));

        var config = JsonSerializer.Deserialize<ShokoDenDenConfiguration>(migrated);
        Assert.NotNull(config);
        Assert.Equal(2, config.SchemaVersion);
        Assert.Equal("https://shoko.example.com", config.ShokoWebUiBaseUrl);
        Assert.Equal("My Shoko", config.InstanceName);

        var target = Assert.Single(config.Targets);
        Assert.False(string.IsNullOrWhiteSpace(target.Id));
        Assert.Equal("Default Discord", target.Name);
        Assert.Equal("Discord", target.Type);
        Assert.True(target.Enabled);
        Assert.Equal(ValidWebhookUrl, target.Discord.WebhookUrl);
        Assert.False(target.EnabledEvents.ReleaseSaved);
        Assert.True(target.EnabledEvents.MappingFailed);
        Assert.True(target.EnabledEvents.SeriesAdded);
        Assert.Empty(ShokoDenDenConfiguration.Validate(config, null!, null!));
    }

    [Theory]
    [InlineData("""{"ShokoWebUiBaseUrl":"https://shoko.example.com"}""")]
    [InlineData("""{"DiscordWebhookUrl":null,"EnabledEvents":{"ReleaseSaved":true}}""")]
    [InlineData("""{"DiscordWebhookUrl":"   ","EnabledEvents":{"ReleaseSaved":true}}""")]
    public void ApplyMigrations_LegacyConfigWithoutWebhook_CreatesEmptyTargetsAndSetsSchemaVersion(string legacyJson)
    {
        var migrated = ShokoDenDenConfiguration.ApplyMigrations(legacyJson, null!);

        var node = JsonNode.Parse(migrated)!.AsObject();
        Assert.Equal(2, node["SchemaVersion"]!.GetValue<int>());
        Assert.False(node.ContainsKey("DiscordWebhookUrl"));
        Assert.False(node.ContainsKey("EnabledEvents"));
        Assert.Empty(node["Targets"]!.AsArray());

        var config = JsonSerializer.Deserialize<ShokoDenDenConfiguration>(migrated);
        Assert.NotNull(config);
        Assert.Empty(config.Targets);
        Assert.Empty(ShokoDenDenConfiguration.Validate(config, null!, null!));
    }

    [Theory]
    [InlineData("""{"SchemaVersion":2,"Targets":[]}""")]
    [InlineData("""{ "SchemaVersion" : 3 , "Targets" : [ ] }""")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("{not-valid-json")]
    [InlineData("[1,2,3]")]
    public void ApplyMigrations_AlreadyMigratedOrMalformed_ReturnsExactInputReferenceUnchanged(string input)
    {
        var result = ShokoDenDenConfiguration.ApplyMigrations(input, null!);

        Assert.Same(input, result);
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

    [Theory]
    [InlineData("shoko.example.com")]
    [InlineData("ftp://shoko.example.com")]
    [InlineData("/webui")]
    public void Validate_InvalidWebUiBaseUrl_ReturnsFieldError(string invalidWebUiUrl)
    {
        var config = new ShokoDenDenConfiguration
        {
            ShokoWebUiBaseUrl = invalidWebUiUrl,
            Targets = [CreateDiscordTarget("Main", ValidWebhookUrl)],
        };

        var errors = ShokoDenDenConfiguration.Validate(config, null!, null!);

        Assert.True(errors.ContainsKey(nameof(ShokoDenDenConfiguration.ShokoWebUiBaseUrl)));
        Assert.False(errors.ContainsKey("Targets[0].Discord.WebhookUrl"));
    }

    [Fact]
    public void Validate_TargetRules_EnforcesIdsNamesTypesEnabledUrlDraftsAndAllowsDuplicateWebhookUrls()
    {
        var config = new ShokoDenDenConfiguration
        {
            ShokoWebUiBaseUrl = "https://shoko.example.com/webui",
            Targets =
            [
                CreateDiscordTarget("Primary", ValidWebhookUrl, id: "t1", enabled: true),
                CreateDiscordTarget("Duplicate URL", ValidWebhookUrl, id: "t2", enabled: true),
                CreateDiscordTarget("Draft Blank URL", null, id: "t3", enabled: false),
            ],
        };

        Assert.Empty(ShokoDenDenConfiguration.Validate(config, null!, null!));

        var invalid = new ShokoDenDenConfiguration
        {
            Targets =
            [
                CreateDiscordTarget("  ", ValidWebhookUrl, id: " ", enabled: true),
                CreateDiscordTarget("Duplicate Id A", ValidWebhookUrl, id: "dup", enabled: true),
                CreateDiscordTarget("Duplicate Id B", "", id: "dup", enabled: true),
                CreateDiscordTarget("Disabled Invalid URL", "http://discord.com/api/webhooks/1/2", id: "t4", enabled: false),
                new NotificationTargetConfiguration { Id = "t5", Name = "Unknown Type", Type = "CarrierPigeon" },
                new NotificationTargetConfiguration { Id = "t6", Name = "Blank Type", Type = " " },
            ],
        };

        var errors = ShokoDenDenConfiguration.Validate(invalid, null!, null!);

        Assert.True(errors.ContainsKey("Targets[0].Id"));
        Assert.True(errors.ContainsKey("Targets[0].Name"));
        Assert.True(errors.ContainsKey("Targets[2].Id"));
        Assert.True(errors.ContainsKey("Targets[2].Discord.WebhookUrl"));
        Assert.True(errors.ContainsKey("Targets[3].Discord.WebhookUrl"));
        Assert.True(errors.ContainsKey("Targets[4].Type"));
        Assert.True(errors.ContainsKey("Targets[5].Type"));
    }

    [Fact]
    public void Validate_WithRegisteredProviderInPluginManager_DelegatesToProvider()
    {
        var config = new ShokoDenDenConfiguration
        {
            Targets = [new NotificationTargetConfiguration { Id = "p1", Name = "Custom", Type = "custom" }],
        };
        var stubProvider = new StubNotificationProvider("CUSTOM", "Custom Provider", (t, prefix, errs) =>
        {
            errs[$"{prefix}.CustomField"] = ["Custom error"];
        });
        var pluginManager = DispatchProxy.Create<IPluginManager, PluginManagerProxy>();
        ((PluginManagerProxy)(object)pluginManager).Resolver = serviceType =>
            serviceType == typeof(IEnumerable<INotificationProvider>)
                ? new INotificationProvider[] { stubProvider }
                : null;

        var errors = ShokoDenDenConfiguration.Validate(config, null!, pluginManager);

        Assert.True(errors.ContainsKey("Targets[0].CustomField"));
        Assert.False(errors.ContainsKey("Targets[0].Type"));
    }

    [Fact]
    public void TestAllTargets_HasExpectedCustomActionAndDisplayAttributes()
    {
        var method = typeof(ShokoDenDenConfiguration).GetMethod(nameof(ShokoDenDenConfiguration.TestAllTargets));
        Assert.NotNull(method);

        var display = method.GetCustomAttribute<DisplayAttribute>();
        Assert.NotNull(display);
        Assert.Equal("Test All Targets", display.Name);
        Assert.False(string.IsNullOrWhiteSpace(display.Description));

        var action = method.GetCustomAttribute<CustomActionAttribute>();
        Assert.NotNull(action);
        Assert.Equal(DisplayColorTheme.Primary, action.Theme);
        Assert.Equal(DisplayButtonPosition.End, action.Position);
    }

    [Fact]
    public void TestAllTargets_WhenNoEnabledTargetsExist_ReturnsWarningWithoutHttpCall()
    {
        var config = new ShokoDenDenConfiguration
        {
            Targets = [CreateDiscordTarget("Disabled", ValidWebhookUrl, enabled: false)],
        };
        var (context, handler, _, _) = CreateContext(config);

        var result = config.TestAllTargets(context);

        var message = Assert.Single(result.Messages);
        Assert.Equal(DisplayColorTheme.Warning, message.Theme);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public void TestAllTargets_DispatchesEnabledTargetsInParallelWithOverridesAndSkipsDisabled()
    {
        var config = new ShokoDenDenConfiguration
        {
            InstanceName = "Global Shoko",
            ShokoWebUiBaseUrl = "https://shoko.example.com",
            Targets =
            [
                new NotificationTargetConfiguration
                {
                    Id = "t1",
                    Name = "Romaji Channel",
                    Enabled = true,
                    SeriesTitleLanguageOverride = TitleLanguage.Romaji,
                    EpisodeTitleLanguageOverride = TitleLanguage.English,
                    InstanceName = "Target One",
                    Discord = new DiscordTargetSettings { WebhookUrl = ValidWebhookUrl },
                },
                new NotificationTargetConfiguration
                {
                    Id = "t2",
                    Name = "Japanese Channel",
                    Enabled = true,
                    SeriesTitleLanguageOverride = TitleLanguage.Japanese,
                    EpisodeTitleLanguageOverride = TitleLanguage.Japanese,
                    Discord = new DiscordTargetSettings { WebhookUrl = SecondWebhookUrl },
                },
                CreateDiscordTarget("Disabled Channel", "https://discord.com/api/webhooks/111/disabled", id: "t3", enabled: false),
            ],
        };

        var enteredCount = 0;
        var bothEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var (context, handler, _, _) = CreateContext(
            config,
            responder: async (_, ct) =>
            {
                if (Interlocked.Increment(ref enteredCount) == 2)
                    bothEntered.TrySetResult();

                await bothEntered.Task.WaitAsync(TimeSpan.FromSeconds(2), ct);
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            });

        var result = config.TestAllTargets(context);

        var message = Assert.Single(result.Messages);
        Assert.Equal(DisplayColorTheme.Important, message.Theme);
        Assert.Contains("2", message.Message, StringComparison.Ordinal);
        Assert.Equal(2, handler.Requests.Count);

        var firstReq = Assert.Single(handler.Requests, r => r.Uri?.AbsoluteUri == ValidWebhookUrl);
        using (var doc = JsonDocument.Parse(firstReq.Body!))
        {
            var embed = doc.RootElement.GetProperty("embeds")[0];
            Assert.Equal("Sousou no Frieren - Episode 7 - Like a Fairy Tale", embed.GetProperty("title").GetString());
            Assert.Equal("Target One", embed.GetProperty("author").GetProperty("name").GetString());
            Assert.Equal("https://shoko.example.com/webui/collection/series/1", embed.GetProperty("url").GetString());
        }

        var secondReq = Assert.Single(handler.Requests, r => r.Uri?.AbsoluteUri == SecondWebhookUrl);
        using (var doc = JsonDocument.Parse(secondReq.Body!))
        {
            var embed = doc.RootElement.GetProperty("embeds")[0];
            Assert.Equal("葬送のフリーレン - Episode 7 - おとぎ話のようなもの", embed.GetProperty("title").GetString());
            Assert.Equal("Global Shoko", embed.GetProperty("author").GetProperty("name").GetString());
        }
    }

    [Fact]
    public void TestAllTargets_WhenOnePassesAndOneFailsOrIsInvalid_ReturnsWarningWithoutLeakingSecrets()
    {
        const string invalidUrl = "http://127.0.0.1/api/webhooks/123/secret-token-leak";
        var config = new ShokoDenDenConfiguration
        {
            Targets =
            [
                CreateDiscordTarget("Good", ValidWebhookUrl, id: "t1", enabled: true),
                CreateDiscordTarget("Bad URL", invalidUrl, id: "t2", enabled: true),
            ],
        };
        var (context, handler, _, _) = CreateContext(config);

        var result = config.TestAllTargets(context);

        var message = Assert.Single(result.Messages);
        Assert.Equal(DisplayColorTheme.Warning, message.Theme);
        Assert.Contains("1 of 2", message.Message, StringComparison.Ordinal);
        Assert.Contains("Bad URL", message.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(invalidUrl, message.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("secret-token-leak", message.Message, StringComparison.Ordinal);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public void TestAllTargets_WhenAllFail_ReturnsDanger()
    {
        var config = new ShokoDenDenConfiguration
        {
            Targets = [CreateDiscordTarget("Failing", ValidWebhookUrl)],
        };
        var (context, _, _, _) = CreateContext(
            config,
            responder: (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError)));

        var result = config.TestAllTargets(context);

        var message = Assert.Single(result.Messages);
        Assert.Equal(DisplayColorTheme.Danger, message.Theme);
        Assert.Contains("Failing", message.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void SendTestAllTargets_WhenRequestTimesOut_ReturnsDangerWithTimeoutMessage()
    {
        var config = new ShokoDenDenConfiguration
        {
            Targets = [CreateDiscordTarget("Slow", ValidWebhookUrl)],
        };
        var (context, _, _, _) = CreateContext(
            config,
            responder: async (_, ct) =>
            {
                await Task.Delay(TimeSpan.FromSeconds(10), ct);
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            });

        var result = config.SendTestAllTargets(context, TimeSpan.FromMilliseconds(50));

        var message = Assert.Single(result.Messages);
        Assert.Equal(DisplayColorTheme.Danger, message.Theme);
        Assert.Contains("Timed out", message.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void TestAllTargets_WhenProviderThrows_LogsErrorAndReturnsDanger()
    {
        var config = new ShokoDenDenConfiguration
        {
            Targets = [new NotificationTargetConfiguration { Id = "t1", Name = "Throwing", Type = "Boom" }],
        };
        var stubProvider = new StubNotificationProvider(
            "Boom",
            "Boom Provider",
            sendAsync: (_, _, _) => throw new InvalidOperationException("Provider exploded"));
        var (context, _, logger, _) = CreateContext(config, providers: [stubProvider]);

        var result = config.TestAllTargets(context);

        var message = Assert.Single(result.Messages);
        Assert.Equal(DisplayColorTheme.Danger, message.Theme);
        Assert.Contains(logger.Entries, e => e.Level == LogLevel.Error && e.Exception is InvalidOperationException);
    }

    [Fact]
    public void TestAllTargets_WithNullContext_ThrowsArgumentNullException()
    {
        var config = new ShokoDenDenConfiguration();

        Assert.Throws<ArgumentNullException>(() => config.TestAllTargets(null!));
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

    private static NotificationTargetConfiguration CreateDiscordTarget(
        string name,
        string? webhookUrl,
        string? id = null,
        bool enabled = true) => new()
    {
        Id = id ?? Guid.NewGuid().ToString("N"),
        Name = name,
        Type = DiscordNotificationProvider.ProviderId,
        Enabled = enabled,
        Discord = new DiscordTargetSettings { WebhookUrl = webhookUrl },
    };

    private (
        ConfigurationActionContext<ShokoDenDenConfiguration> Context,
        StubHttpMessageHandler Handler,
        CapturingLogger Logger,
        NotificationTemplateProvider TemplateProvider) CreateContext(
        ShokoDenDenConfiguration config,
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? responder = null,
        IEnumerable<INotificationProvider>? providers = null,
        Func<Type, object?>? resolveService = null)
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
        var client = new DiscordWebhookClient(new HttpClient(handler), new CapturingLogger<DiscordWebhookClient>());
        var discordProvider = new DiscordNotificationProvider(client);
        var registeredProviders = providers?.ToArray() ?? [discordProvider];

        var pluginManager = DispatchProxy.Create<IPluginManager, PluginManagerProxy>();
        ((PluginManagerProxy)(object)pluginManager).Resolver = resolveService ?? (serviceType =>
        {
            if (serviceType == typeof(DiscordWebhookClient))
                return client;
            if (serviceType == typeof(DiscordNotificationProvider))
                return discordProvider;
            if (serviceType == typeof(IEnumerable<INotificationProvider>))
                return registeredProviders;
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

    private sealed class StubNotificationProvider(
        string id,
        string displayName,
        Action<NotificationTargetConfiguration, string, IDictionary<string, IReadOnlyList<string>>>? validate = null,
        Func<NotificationTargetConfiguration, RenderedNotification, CancellationToken, Task<bool>>? sendAsync = null)
        : INotificationProvider
    {
        public string Id => id;
        public string DisplayName => displayName;

        public void Validate(
            NotificationTargetConfiguration target,
            string propertyPrefix,
            IDictionary<string, IReadOnlyList<string>> errors) =>
            validate?.Invoke(target, propertyPrefix, errors);

        public Task<bool> SendAsync(
            NotificationTargetConfiguration target,
            RenderedNotification notification,
            CancellationToken cancellationToken = default) =>
            sendAsync is not null ? sendAsync(target, notification, cancellationToken) : Task.FromResult(true);
    }

    private sealed record RecordedRequest(HttpMethod Method, Uri? Uri, string? Body);

    private sealed class StubHttpMessageHandler(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder) : HttpMessageHandler
    {
        public ConcurrentQueue<RecordedRequest> Requests { get; } = new();

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var body = request.Content is not null
                ? await request.Content.ReadAsStringAsync(cancellationToken)
                : null;
            Requests.Enqueue(new RecordedRequest(request.Method, request.RequestUri, body));
            return await responder(request, cancellationToken);
        }
    }

    private class PluginManagerProxy : DispatchProxy
    {
        public Func<Type, object?>? Resolver { get; set; }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod?.Name is nameof(IPluginManager.GetRequiredService) or nameof(IPluginManager.GetService))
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

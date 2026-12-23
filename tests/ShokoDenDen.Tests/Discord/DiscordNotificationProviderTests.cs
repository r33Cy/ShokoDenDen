using System.Net;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Shoko.Abstractions.Config;
using Shoko.Abstractions.Config.Services;
using Shoko.Abstractions.Metadata;
using Shoko.Abstractions.Metadata.Image;
using Shoko.Abstractions.Metadata.Services;
using Shoko.Abstractions.Plugin;
using ShokoDenDen.Configuration;
using ShokoDenDen.Discord;
using ShokoDenDen.Notifications;
using ShokoDenDen.Templates;

namespace ShokoDenDen.Tests.Discord;

public class DiscordNotificationProviderTests
{
    private const string ValidWebhookUrl = "https://discord.com/api/webhooks/123456789012345678/secret-token-value";

    [Fact]
    public void ProviderMetadata_ExposesDiscordIdAndDisplayName()
    {
        var provider = CreateProvider(new StubHttpMessageHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent))));

        Assert.Equal("Discord", provider.Id);
        Assert.Equal("Discord", provider.DisplayName);
    }

    [Fact]
    public void Validate_EnabledTargetWithBlankWebhookUrl_AddsKeyedError()
    {
        var provider = CreateProvider();
        var target = new NotificationTargetConfiguration
        {
            Enabled = true,
            Discord = new DiscordTargetSettings { WebhookUrl = "   " },
        };
        var errors = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);

        provider.Validate(target, "Targets[0]", errors);

        var messages = Assert.Single(errors, kvp => kvp.Key == "Targets[0].Discord.WebhookUrl").Value;
        Assert.NotEmpty(messages);
    }

    [Fact]
    public void Validate_DisabledDraftTargetWithBlankWebhookUrl_AllowsTarget()
    {
        var provider = CreateProvider();
        var target = new NotificationTargetConfiguration
        {
            Enabled = false,
            Discord = new DiscordTargetSettings { WebhookUrl = null },
        };
        var errors = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);

        provider.Validate(target, "Targets[1]", errors);

        Assert.Empty(errors);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Validate_NonBlankInvalidWebhookUrl_AddsErrorRegardlessOfEnabled(bool enabled)
    {
        var provider = CreateProvider();
        var target = new NotificationTargetConfiguration
        {
            Enabled = enabled,
            Discord = new DiscordTargetSettings { WebhookUrl = "http://example.com/hook" },
        };
        var errors = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);

        provider.Validate(target, "Targets[2]", errors);

        var messages = Assert.Single(errors, kvp => kvp.Key == "Targets[2].Discord.WebhookUrl").Value;
        Assert.NotEmpty(messages);
    }

    [Fact]
    public void Validate_ValidWebhookUrl_RecordsNoErrors()
    {
        var provider = CreateProvider();
        var target = new NotificationTargetConfiguration
        {
            Enabled = true,
            Discord = new DiscordTargetSettings { WebhookUrl = ValidWebhookUrl },
        };
        var errors = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);

        provider.Validate(target, "Targets[0]", errors);

        Assert.Empty(errors);
    }

    [Fact]
    public void FromRenderedNotification_MapsCoreFieldsOmitsBlanksAndCapsAt25Fields()
    {
        var timestamp = new DateTimeOffset(2026, 12, 23, 12, 0, 0, TimeSpan.Zero);
        var fields = new List<NotificationField>
        {
            new("", "Skipped blank name"),
            new("Skipped blank value", "   "),
        };
        for (var i = 1; i <= 30; i++)
            fields.Add(new($"Field {i}", $"Value {i}", Inline: i % 2 == 0));

        var notification = new RenderedNotification
        {
            EventType = "ReleaseSaved",
            Title = "Episode Matched",
            Description = "Matched a new episode.",
            Url = "https://shoko.example.com/webui/collection/series/1",
            Color = 0x57F287,
            AuthorName = "  Anime Channel  ",
            FooterText = "Custom Footer",
            Timestamp = timestamp,
            Fields = fields,
        };

        var envelope = DiscordEmbedFormatter.FromRenderedNotification(notification);

        Assert.Empty(envelope.Attachments);
        var embed = Assert.Single(envelope.Payload.Embeds!);
        Assert.Equal("Episode Matched", embed.Title);
        Assert.Equal("Matched a new episode.", embed.Description);
        Assert.Equal("https://shoko.example.com/webui/collection/series/1", embed.Url);
        Assert.Equal(0x57F287, embed.Color);
        Assert.Equal("Anime Channel", embed.Author?.Name);
        Assert.Equal(DiscordEmbedFormatter.DefaultAuthorIconUrl, embed.Author?.IconUrl);
        Assert.Equal("Custom Footer", embed.Footer?.Text);
        Assert.Equal(timestamp, embed.Timestamp);
        Assert.NotNull(embed.Fields);
        Assert.Equal(25, embed.Fields.Count);
        Assert.Equal("Field 1", embed.Fields[0].Name);
        Assert.Equal("Field 25", embed.Fields[24].Name);
        Assert.True(embed.Fields[1].Inline);
    }

    [Fact]
    public void FromRenderedNotification_TruncatesTitleDescriptionAndFieldsWithoutSplittingSurrogates()
    {
        // Place supplementary-plane characters (🎬 U+1F3AC, 𠮷 U+20BB7) right on the cut boundary (limit - 3).
        var title = new string('a', 252) + "🎬" + "tail";
        var description = new string('b', 4092) + "𠮷" + "tail";
        var fieldValue = new string('c', 1020) + "🎬" + "tail";

        var notification = new RenderedNotification
        {
            EventType = "ReleaseSaved",
            Title = title,
            Description = description,
            Fields = [new NotificationField("Summary", fieldValue)],
        };

        var envelope = DiscordEmbedFormatter.FromRenderedNotification(notification);

        var embed = Assert.Single(envelope.Payload.Embeds!);
        Assert.NotNull(embed.Title);
        Assert.True(embed.Title.Length <= 256);
        Assert.EndsWith("...", embed.Title, StringComparison.Ordinal);
        AssertValidUtf16(embed.Title);

        Assert.NotNull(embed.Description);
        Assert.True(embed.Description.Length <= 4096);
        Assert.EndsWith("...", embed.Description, StringComparison.Ordinal);
        AssertValidUtf16(embed.Description);

        var field = Assert.Single(embed.Fields!);
        Assert.True(field.Value.Length <= 1024);
        Assert.EndsWith("...", field.Value, StringComparison.Ordinal);
        AssertValidUtf16(field.Value);
    }

    [Fact]
    public void FromRenderedNotification_EnforcesTotal6000CharacterEmbedBudget()
    {
        var fields = Enumerable.Range(1, 10)
            .Select(i => new NotificationField($"F{i}", new string('x', 900)))
            .ToList();

        var notification = new RenderedNotification
        {
            EventType = "ReleaseSaved",
            Title = "Title",
            Description = new string('d', 3000),
            AuthorName = "Author",
            FooterText = "Footer",
            Fields = fields,
        };

        var envelope = DiscordEmbedFormatter.FromRenderedNotification(notification);

        var embed = Assert.Single(envelope.Payload.Embeds!);
        var totalLength = (embed.Title?.Length ?? 0)
            + (embed.Description?.Length ?? 0)
            + (embed.Author?.Name.Length ?? 0)
            + (embed.Footer?.Text.Length ?? 0)
            + (embed.Fields?.Sum(f => f.Name.Length + f.Value.Length) ?? 0);

        Assert.True(totalLength <= TemplateRenderer.MaxTotalEmbedCharacters);
        Assert.NotEmpty(embed.Fields!);
        Assert.True(embed.Fields!.Count < 10);
    }

    [Fact]
    public void FromRenderedNotification_ResolvesLocalArtworkLazilyAndRemoteUrlsViaImageManager()
    {
        var localPosterPath = Path.Combine(Path.GetTempPath(), $"shoko-denden-test-{Guid.NewGuid():N}.png");
        // Intentionally do not create the file to confirm FromRenderedNotification never reads disk bytes.
        var posterImage = Stub<IImage>(new Dictionary<string, object?>
        {
            [nameof(IImage.IsAvailable)] = true,
            [nameof(IImage.LocalPath)] = localPosterPath,
            [nameof(IImage.ContentType)] = "image/png",
        });

        var backdropImage = Stub<IImage>(new Dictionary<string, object?>
        {
            [nameof(IImage.Source)] = MetadataSource.TMDB,
            [nameof(IImage.ResourceID)] = "abc123",
            [nameof(IImage.IsAvailable)] = false,
        });
        var imageManager = Stub<IImageManager>(new Dictionary<string, object?>
        {
            [nameof(IImageManager.GetTemplateUrlForSource)] = "https://cdn.example.com/images/{0}.jpg",
        });

        var notification = new RenderedNotification
        {
            EventType = "ReleaseSaved",
            Title = "Episode Matched",
            PosterImage = posterImage,
            BackdropImage = backdropImage,
        };

        var envelope = DiscordEmbedFormatter.FromRenderedNotification(notification, imageManager);

        var embed = Assert.Single(envelope.Payload.Embeds!);
        Assert.Equal("attachment://poster.png", embed.Thumbnail?.Url);
        Assert.Equal("https://cdn.example.com/images/abc123.jpg", embed.Image?.Url);
        var attachment = Assert.Single(envelope.Attachments);
        Assert.Equal("poster.png", attachment.FileName);
        Assert.Equal(localPosterPath, attachment.LocalPath);
        Assert.Equal("image/png", attachment.ContentType);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("http://discord.com/api/webhooks/123/abc")]
    public async Task SendAsync_InvalidOrMissingWebhookUrl_ReturnsFalseWithoutHttpOrImageAccess(string? webhookUrl)
    {
        var handler = new StubHttpMessageHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent)));
        var provider = CreateProvider(handler);
        var imageAccessed = false;
        var posterImage = CallbackStub<IImage>(_ =>
        {
            imageAccessed = true;
            return null;
        });

        var target = new NotificationTargetConfiguration
        {
            Enabled = true,
            Discord = new DiscordTargetSettings { WebhookUrl = webhookUrl },
        };
        var notification = new RenderedNotification
        {
            EventType = "ReleaseSaved",
            Title = "Episode Matched",
            PosterImage = posterImage,
        };

        var result = await provider.SendAsync(target, notification);

        Assert.False(result);
        Assert.Empty(handler.Requests);
        Assert.False(imageAccessed);
    }

    [Fact]
    public async Task SendAsync_ValidTarget_PostsMappedJsonAndMultipartArtwork()
    {
        var tempPoster = Path.Combine(Path.GetTempPath(), $"shoko-denden-poster-{Guid.NewGuid():N}.png");
        var posterBytes = new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 };
        await File.WriteAllBytesAsync(tempPoster, posterBytes);
        try
        {
            var handler = new StubHttpMessageHandler((_, _) =>
                Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent)));
            var provider = CreateProvider(handler);
            var target = new NotificationTargetConfiguration
            {
                Name = "Releases",
                InstanceName = "MyShoko",
                Discord = new DiscordTargetSettings { WebhookUrl = ValidWebhookUrl },
            };
            var posterImage = Stub<IImage>(new Dictionary<string, object?>
            {
                [nameof(IImage.IsAvailable)] = true,
                [nameof(IImage.LocalPath)] = tempPoster,
                [nameof(IImage.ContentType)] = "image/png",
            });
            var notification = new RenderedNotification
            {
                EventType = "ReleaseSaved",
                Title = "Sousou no Frieren - 01",
                Description = "Episode matched successfully.",
                Color = 0x57F287,
                PosterImage = posterImage,
                Fields = [new NotificationField("Group", "SubsPlease", Inline: true)],
            };

            var result = await provider.SendAsync(target, notification);

            Assert.True(result);
            var request = Assert.Single(handler.Requests);
            Assert.Equal("multipart/form-data", request.ContentType);
            Assert.Equal(ValidWebhookUrl, request.Uri?.AbsoluteUri);

            var payloadPart = Assert.Single(request.Parts, p => p.Name == "payload_json");
            using var doc = JsonDocument.Parse(Encoding.UTF8.GetString(payloadPart.Bytes));
            var embed = doc.RootElement.GetProperty("embeds")[0];
            Assert.Equal("Sousou no Frieren - 01", embed.GetProperty("title").GetString());
            Assert.Equal("MyShoko", embed.GetProperty("author").GetProperty("name").GetString());
            Assert.Equal("attachment://poster.png", embed.GetProperty("thumbnail").GetProperty("url").GetString());

            var filePart = Assert.Single(request.Parts, p => p.Name == "files[0]");
            Assert.Equal("poster.png", filePart.FileName);
            Assert.Equal(posterBytes, filePart.Bytes);
        }
        finally
        {
            if (File.Exists(tempPoster))
                File.Delete(tempPoster);
        }
    }

    [Fact]
    public async Task SendAsync_RateLimitedThenAccepted_RetriesAndReturnsTrue()
    {
        var attempt = 0;
        var handler = new StubHttpMessageHandler((_, _) =>
        {
            attempt++;
            if (attempt == 1)
            {
                var rateLimited = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
                rateLimited.Headers.TryAddWithoutValidation("Retry-After", "0.01");
                return Task.FromResult(rateLimited);
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent));
        });
        var provider = CreateProvider(handler);
        var target = new NotificationTargetConfiguration
        {
            Discord = new DiscordTargetSettings { WebhookUrl = ValidWebhookUrl },
        };
        var notification = new RenderedNotification
        {
            EventType = "ReleaseSaved",
            Title = "Episode Matched",
        };

        var result = await provider.SendAsync(target, notification);

        Assert.True(result);
        Assert.Equal(2, handler.Requests.Count);
    }

    [Fact]
    public async Task SendAsync_TransientHttpFailure_ReturnsFalseWithoutThrowing()
    {
        var handler = new StubHttpMessageHandler((_, _) =>
            throw new HttpRequestException("Simulated network outage"));
        var provider = CreateProvider(handler);
        var target = new NotificationTargetConfiguration
        {
            Discord = new DiscordTargetSettings { WebhookUrl = ValidWebhookUrl },
        };
        var notification = new RenderedNotification
        {
            EventType = "ReleaseSaved",
            Title = "Episode Matched",
        };

        var result = await provider.SendAsync(target, notification);

        Assert.False(result);
    }

    private static DiscordNotificationProvider CreateProvider(
        StubHttpMessageHandler? handler = null,
        IImageManager? imageManager = null)
    {
        handler ??= new StubHttpMessageHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent)));
        var configService = DispatchProxy.Create<IConfigurationService, StubConfigServiceProxy>();
        var configProvider = new ConfigurationProvider<ShokoDenDenConfiguration>(configService);
        var client = new DiscordWebhookClient(
            new HttpClient(handler),
            configProvider,
            NullLogger<DiscordWebhookClient>.Instance);
        return new DiscordNotificationProvider(client, imageManager);
    }

    private static void AssertValidUtf16(string text)
    {
        var span = text.AsSpan();
        while (!span.IsEmpty)
        {
            var status = Rune.DecodeFromUtf16(span, out _, out var charsConsumed);
            Assert.Equal(System.Buffers.OperationStatus.Done, status);
            span = span[charsConsumed..];
        }
    }

    private static T Stub<T>(IReadOnlyDictionary<string, object?>? properties = null) where T : class
    {
        var proxy = DispatchProxy.Create<T, PropertyStubProxy>();
        ((PropertyStubProxy)(object)proxy).Properties = properties ?? new Dictionary<string, object?>();
        return proxy;
    }

    private static T CallbackStub<T>(Func<MethodInfo?, object?> handler) where T : class
    {
        var proxy = DispatchProxy.Create<T, CallbackStubProxy>();
        ((CallbackStubProxy)(object)proxy).Handler = handler;
        return proxy;
    }

    private sealed record RecordedPart(string? Name, string? FileName, byte[] Bytes);

    private sealed record RecordedRequest(
        Uri? Uri,
        string? ContentType,
        IReadOnlyList<RecordedPart> Parts);

    private sealed class StubHttpMessageHandler(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder) : HttpMessageHandler
    {
        public List<RecordedRequest> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            List<RecordedPart> parts = [];
            if (request.Content is MultipartContent multipart)
            {
                foreach (var part in multipart)
                {
                    var disposition = part.Headers.ContentDisposition;
                    var bytes = await part.ReadAsByteArrayAsync(cancellationToken);
                    parts.Add(new RecordedPart(
                        disposition?.Name?.Trim('"'),
                        disposition?.FileName?.Trim('"'),
                        bytes));
                }
            }

            Requests.Add(new RecordedRequest(
                request.RequestUri,
                request.Content?.Headers.ContentType?.MediaType,
                parts));

            return await responder(request, cancellationToken);
        }
    }

    private class StubConfigServiceProxy : DispatchProxy
    {
        private static readonly ConfigurationInfo DummyInfo =
            (ConfigurationInfo)RuntimeHelpers.GetUninitializedObject(typeof(ConfigurationInfo));

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
            targetMethod?.Name switch
            {
                nameof(IConfigurationService.GetConfigurationInfo) => DummyInfo,
                nameof(IConfigurationService.Load) => new ShokoDenDenConfiguration(),
                _ => null,
            };
    }

    private class PropertyStubProxy : DispatchProxy
    {
        public IReadOnlyDictionary<string, object?> Properties { get; set; } = new Dictionary<string, object?>();

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod is null)
                return null;

            var name = targetMethod.Name.StartsWith("get_", StringComparison.Ordinal)
                ? targetMethod.Name[4..]
                : targetMethod.Name;

            if (Properties.TryGetValue(name, out var value))
                return value;

            return targetMethod.ReturnType.IsValueType
                ? Activator.CreateInstance(targetMethod.ReturnType)
                : null;
        }
    }

    private class CallbackStubProxy : DispatchProxy
    {
        public Func<MethodInfo?, object?>? Handler { get; set; }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
            Handler?.Invoke(targetMethod);
    }
}

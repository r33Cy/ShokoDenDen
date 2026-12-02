using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Shoko.Abstractions.Config;
using Shoko.Abstractions.Config.Services;

namespace ShokoDenDen.Tests;

public class DiscordWebhookClientTests
{
    private const string ValidWebhookUrl = "https://discord.com/api/webhooks/123456789012345678/secret-token-value";

    [Theory]
    [InlineData("https://discord.com/api/webhooks/123/abc")]
    [InlineData("https://discordapp.com/api/webhooks/123/abc")]
    [InlineData("https://ptb.discord.com/api/webhooks/123/abc")]
    [InlineData("https://canary.discord.com/api/webhooks/123/abc")]
    [InlineData("HTTPS://DISCORD.COM/API/WEBHOOKS/123/abc")]
    public void IsValidWebhookUrl_ValidDiscordUrls_ReturnsTrue(string url)
    {
        Assert.True(DiscordWebhookClient.IsValidWebhookUrl(url));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not-a-url")]
    [InlineData("/api/webhooks/123/abc")]
    [InlineData("http://discord.com/api/webhooks/123/abc")]
    [InlineData("https://localhost/api/webhooks/123/abc")]
    [InlineData("https://127.0.0.1/api/webhooks/123/abc")]
    [InlineData("https://169.254.169.254/api/webhooks/123/abc")]
    [InlineData("https://evil.com/api/webhooks/123/abc")]
    [InlineData("https://discord.com.evil.com/api/webhooks/123/abc")]
    [InlineData("https://discord.com:8443/api/webhooks/123/abc")]
    [InlineData("https://user:pass@discord.com/api/webhooks/123/abc")]
    [InlineData("https://discord.com/api/v10/users/@me")]
    [InlineData("https://discord.com/api/webhooks")]
    [InlineData("https://discord.com/api/webhooks/")]
    [InlineData("https://discord.com/api/webhooks/../users/@me")]
    public void IsValidWebhookUrl_InvalidOrSsrfUrls_ReturnsFalse(string? url)
    {
        Assert.False(DiscordWebhookClient.IsValidWebhookUrl(url));
    }

    [Fact]
    public async Task SendPayloadAsync_ValidUrlAndPayload_PostsExpectedDiscordJsonAndReturnsTrue()
    {
        var handler = new StubHttpMessageHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent)));
        var config = new ShokoDenDenConfiguration { DiscordWebhookUrl = ValidWebhookUrl };
        var (client, _) = CreateClient(handler, () => config);

        var timestamp = new DateTimeOffset(2026, 12, 2, 1, 0, 0, TimeSpan.Zero);
        var payload = new DiscordWebhookPayload
        {
            Content = "Hello",
            Embeds =
            [
                new DiscordEmbed
                {
                    Title = "Episode Matched",
                    Description = "One Piece - 01",
                    Color = 0x57F287,
                    Fields =
                    [
                        new DiscordEmbedField { Name = "Group", Value = "SubsPlease", Inline = true },
                    ],
                    Footer = new DiscordEmbedFooter { Text = "ShokoDenDen" },
                    Timestamp = timestamp,
                },
            ],
        };

        var result = await client.SendPayloadAsync(payload);

        Assert.True(result);
        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal(ValidWebhookUrl, request.Uri?.AbsoluteUri);
        Assert.Equal("application/json", request.ContentType);

        using var json = JsonDocument.Parse(request.Body!);
        var root = json.RootElement;
        Assert.Equal("Hello", root.GetProperty("content").GetString());
        var embed = root.GetProperty("embeds")[0];
        Assert.Equal("Episode Matched", embed.GetProperty("title").GetString());
        Assert.Equal("One Piece - 01", embed.GetProperty("description").GetString());
        Assert.Equal(0x57F287, embed.GetProperty("color").GetInt32());
        Assert.Equal("SubsPlease", embed.GetProperty("fields")[0].GetProperty("value").GetString());
        Assert.True(embed.GetProperty("fields")[0].GetProperty("inline").GetBoolean());
        Assert.Equal("ShokoDenDen", embed.GetProperty("footer").GetProperty("text").GetString());
        Assert.Equal(timestamp, embed.GetProperty("timestamp").GetDateTimeOffset());
    }

    [Fact]
    public async Task SendPayloadAsync_InvalidUrl_SkipsHttpRequestLogsWarningWithoutLeakingUrlAndReturnsFalse()
    {
        const string invalidUrl = "http://127.0.0.1/api/webhooks/123/super-secret-token";
        var handler = new StubHttpMessageHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent)));
        var (client, logger) = CreateClient(handler, () => new ShokoDenDenConfiguration());

        var result = await client.SendPayloadAsync(invalidUrl, new DiscordWebhookPayload { Content = "Test" });

        Assert.False(result);
        Assert.Empty(handler.Requests);
        Assert.Contains(logger.Entries, e =>
            e.Level == LogLevel.Warning &&
            !e.Message.Contains("super-secret-token", StringComparison.Ordinal) &&
            !e.Message.Contains("127.0.0.1", StringComparison.Ordinal));
    }

    [Fact]
    public async Task SendPayloadAsync_ReadsWebhookUrlAtPointOfUseFromConfigurationProvider()
    {
        var handler = new StubHttpMessageHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent)));
        var config = new ShokoDenDenConfiguration { DiscordWebhookUrl = null };
        var (client, _) = CreateClient(handler, () => config);

        var firstResult = await client.SendPayloadAsync(new DiscordWebhookPayload { Content = "First" });
        Assert.False(firstResult);
        Assert.Empty(handler.Requests);

        config.DiscordWebhookUrl = ValidWebhookUrl;
        var secondResult = await client.SendPayloadAsync(new DiscordWebhookPayload { Content = "Second" });
        Assert.True(secondResult);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task SendPayloadAsync_On429WithRetryAfter_DelaysAndRetriesOnce()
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
        var (client, _) = CreateClient(handler, () => new ShokoDenDenConfiguration { DiscordWebhookUrl = ValidWebhookUrl });

        var result = await client.SendPayloadAsync(new DiscordWebhookPayload { Content = "Burst" });

        Assert.True(result);
        Assert.Equal(2, handler.Requests.Count);
    }

    [Fact]
    public async Task SendPayloadAsync_On429WhenCancelledDuringDelay_ReturnsFalseWithoutRetrying()
    {
        using var cts = new CancellationTokenSource();
        var handler = new StubHttpMessageHandler((_, _) =>
        {
            var rateLimited = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
            rateLimited.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(30));
            cts.CancelAfter(20);
            return Task.FromResult(rateLimited);
        });
        var (client, _) = CreateClient(handler, () => new ShokoDenDenConfiguration { DiscordWebhookUrl = ValidWebhookUrl });

        var result = await client.SendPayloadAsync(new DiscordWebhookPayload { Content = "Cancelled" }, cts.Token);

        Assert.False(result);
        Assert.Single(handler.Requests);
    }

    [Theory]
    [InlineData("NaN")]
    [InlineData("Infinity")]
    [InlineData("1e20")]
    public async Task SendPayloadAsync_On429WithNonFiniteOrHugeRetryAfter_DoesNotThrow(string rawRetryAfter)
    {
        var attempt = 0;
        var handler = new StubHttpMessageHandler((_, _) =>
        {
            attempt++;
            if (attempt == 1)
            {
                var rateLimited = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
                rateLimited.Headers.TryAddWithoutValidation("Retry-After", rawRetryAfter);
                return Task.FromResult(rateLimited);
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent));
        });
        var (client, _) = CreateClient(handler, () => new ShokoDenDenConfiguration { DiscordWebhookUrl = ValidWebhookUrl });
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(20));

        var result = await client.SendPayloadAsync(new DiscordWebhookPayload { Content = "HugeRetryAfter" }, cts.Token);

        Assert.False(result);
        Assert.Single(handler.Requests);
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task SendPayloadAsync_OnHttpError_LogsAndReturnsFalseWithoutThrowing(HttpStatusCode statusCode)
    {
        var handler = new StubHttpMessageHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(statusCode)));
        var (client, logger) = CreateClient(handler, () => new ShokoDenDenConfiguration { DiscordWebhookUrl = ValidWebhookUrl });

        var result = await client.SendPayloadAsync(new DiscordWebhookPayload { Content = "Error" });

        Assert.False(result);
        Assert.Contains(logger.Entries, e => e.Level >= LogLevel.Warning);
    }

    [Fact]
    public async Task SendPayloadAsync_OnNetworkException_LogsAndReturnsFalseWithoutThrowing()
    {
        var handler = new StubHttpMessageHandler((_, _) =>
            throw new HttpRequestException("Simulated network failure"));
        var (client, logger) = CreateClient(handler, () => new ShokoDenDenConfiguration { DiscordWebhookUrl = ValidWebhookUrl });

        var result = await client.SendPayloadAsync(new DiscordWebhookPayload { Content = "NetworkError" });

        Assert.False(result);
        Assert.Contains(logger.Entries, e => e.Level == LogLevel.Error && e.Exception is HttpRequestException);
    }

    private static (DiscordWebhookClient Client, CapturingLogger<DiscordWebhookClient> Logger) CreateClient(
        HttpMessageHandler handler,
        Func<ShokoDenDenConfiguration> getConfig)
    {
        var configService = DispatchProxy.Create<IConfigurationService, ConfigServiceProxy>();
        ((ConfigServiceProxy)(object)configService).GetConfig = getConfig;

        var provider = new ConfigurationProvider<ShokoDenDenConfiguration>(configService);
        var logger = new CapturingLogger<DiscordWebhookClient>();
        var httpClient = new HttpClient(handler);
        var client = new DiscordWebhookClient(httpClient, provider, logger);
        return (client, logger);
    }

    private sealed record RecordedRequest(HttpMethod Method, Uri? Uri, string? ContentType, string? Body);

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
            Requests.Add(new RecordedRequest(
                request.Method,
                request.RequestUri,
                request.Content?.Headers.ContentType?.MediaType,
                body));

            return await responder(request, cancellationToken);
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

    private sealed class CapturingLogger<T> : ILogger<T>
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
}

using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Shoko.Abstractions.Config;

namespace ShokoDenDen;

/// <summary>
/// Validates Discord webhook URLs and dispatches Rich Embed payloads with rate-limit handling.
/// </summary>
public sealed class DiscordWebhookClient
{
    private const string WebhookPathPrefix = "/api/webhooks/";
    private static readonly TimeSpan DefaultRetryDelay = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan MaxRetryDelay = TimeSpan.FromSeconds(30);
    private static readonly HashSet<string> AllowedHosts = new(StringComparer.OrdinalIgnoreCase)
    {
        "discord.com",
        "discordapp.com",
        "ptb.discord.com",
        "canary.discord.com",
    };
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly HttpClient _httpClient;
    private readonly ConfigurationProvider<ShokoDenDenConfiguration> _configurationProvider;
    private readonly ILogger<DiscordWebhookClient> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="DiscordWebhookClient"/> class.
    /// </summary>
    /// <param name="httpClient">Configured HTTP client instance.</param>
    /// <param name="configurationProvider">Shoko configuration provider for <see cref="ShokoDenDenConfiguration"/>.</param>
    /// <param name="logger">Logger instance.</param>
    public DiscordWebhookClient(
        HttpClient httpClient,
        ConfigurationProvider<ShokoDenDenConfiguration> configurationProvider,
        ILogger<DiscordWebhookClient> logger)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentNullException.ThrowIfNull(configurationProvider);
        ArgumentNullException.ThrowIfNull(logger);

        _httpClient = httpClient;
        _configurationProvider = configurationProvider;
        _logger = logger;
    }

    /// <summary>
    /// Validates that <paramref name="url"/> is an HTTPS Discord webhook endpoint.
    /// </summary>
    /// <param name="url">Candidate webhook URL.</param>
    /// <returns><c>true</c> if the URL targets an allowed Discord webhook path over HTTPS; otherwise <c>false</c>.</returns>
    public static bool IsValidWebhookUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
            return false;

        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
            return false;

        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            return false;

        if (!uri.IsDefaultPort || !string.IsNullOrEmpty(uri.UserInfo))
            return false;

        if (!AllowedHosts.Contains(uri.Host))
            return false;

        return uri.AbsolutePath.StartsWith(WebhookPathPrefix, StringComparison.OrdinalIgnoreCase)
            && !string.IsNullOrWhiteSpace(uri.AbsolutePath[WebhookPathPrefix.Length..]);
    }

    /// <summary>
    /// Sends <paramref name="payload"/> to the webhook URL configured in <see cref="ShokoDenDenConfiguration"/>.
    /// </summary>
    /// <param name="payload">Discord webhook payload to send.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns><c>true</c> if Discord accepted the payload; otherwise <c>false</c>.</returns>
    public Task<bool> SendPayloadAsync(DiscordWebhookPayload payload, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(payload);
        var webhookUrl = _configurationProvider.Load().DiscordWebhookUrl;
        return SendPayloadAsync(webhookUrl, payload, cancellationToken);
    }

    /// <summary>
    /// Sends <paramref name="payload"/> to an explicit <paramref name="webhookUrl"/>.
    /// </summary>
    /// <param name="webhookUrl">Target Discord webhook URL.</param>
    /// <param name="payload">Discord webhook payload to send.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns><c>true</c> if Discord accepted the payload; otherwise <c>false</c>.</returns>
    public async Task<bool> SendPayloadAsync(
        string? webhookUrl,
        DiscordWebhookPayload payload,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(payload);

        if (string.IsNullOrWhiteSpace(webhookUrl))
            return false;

        if (!IsValidWebhookUrl(webhookUrl))
        {
            _logger.LogWarning("Skipping Discord webhook delivery because the configured URL failed validation.");
            return false;
        }

        var json = JsonSerializer.Serialize(payload, SerializerOptions);

        try
        {
            using var response = await PostJsonAsync(webhookUrl, json, cancellationToken).ConfigureAwait(false);
            if (response.IsSuccessStatusCode)
                return true;

            if (response.StatusCode == HttpStatusCode.TooManyRequests)
            {
                var delay = GetRetryAfterDelay(response);
                _logger.LogWarning("Discord webhook rate limited (429); retrying after {DelayMs} ms.", delay.TotalMilliseconds);
                await Task.Delay(delay, cancellationToken).ConfigureAwait(false);

                using var retryResponse = await PostJsonAsync(webhookUrl, json, cancellationToken).ConfigureAwait(false);
                if (retryResponse.IsSuccessStatusCode)
                    return true;

                _logger.LogWarning(
                    "Discord webhook retry failed with HTTP status {StatusCode}.",
                    (int)retryResponse.StatusCode);
                return false;
            }

            _logger.LogWarning("Discord webhook delivery failed with HTTP status {StatusCode}.", (int)response.StatusCode);
            return false;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            _logger.LogDebug("Discord webhook delivery was cancelled.");
            return false;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            _logger.LogError(ex, "Discord webhook delivery failed due to a network or timeout error.");
            return false;
        }
    }

    private async Task<HttpResponseMessage> PostJsonAsync(string webhookUrl, string json, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, webhookUrl)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };

        return await _httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
    }

    private static TimeSpan GetRetryAfterDelay(HttpResponseMessage response)
    {
        var retryAfter = response.Headers.RetryAfter;
        TimeSpan? parsed = retryAfter?.Delta;

        if (parsed is null && retryAfter?.Date is { } date)
            parsed = date - DateTimeOffset.UtcNow;

        if (parsed is null
            && response.Headers.TryGetValues("Retry-After", out var values)
            && double.TryParse(values.FirstOrDefault(), NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds)
            && double.IsFinite(seconds)
            && seconds > 0)
        {
            parsed = TimeSpan.FromSeconds(Math.Min(seconds, MaxRetryDelay.TotalSeconds));
        }

        if (parsed is null || parsed <= TimeSpan.Zero)
            return DefaultRetryDelay;

        return parsed.Value > MaxRetryDelay ? MaxRetryDelay : parsed.Value;
    }
}

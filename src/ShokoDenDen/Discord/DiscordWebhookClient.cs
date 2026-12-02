using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Shoko.Abstractions.Config;
using ShokoDenDen.Configuration;

namespace ShokoDenDen.Discord;

/// <summary>
/// Validates Discord webhook URLs and dispatches Rich Embed payloads with rate-limit handling.
/// </summary>
public sealed class DiscordWebhookClient
{
    private const string WebhookPathPrefix = "/api/webhooks/";
    private const string AttachmentUrlPrefix = "attachment://";
    private const long MaxAttachmentBytes = 4 * 1024 * 1024;
    private static readonly TimeSpan DefaultRetryDelay = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan MaxRetryDelay = TimeSpan.FromSeconds(30);
    private static readonly IReadOnlySet<string> EmptyAttachmentUrls = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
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
        return SendNotificationAsync(new NotificationEnvelope(payload), cancellationToken);
    }

    /// <summary>
    /// Sends <paramref name="payload"/> to an explicit <paramref name="webhookUrl"/>.
    /// </summary>
    /// <param name="webhookUrl">Target Discord webhook URL.</param>
    /// <param name="payload">Discord webhook payload to send.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns><c>true</c> if Discord accepted the payload; otherwise <c>false</c>.</returns>
    public Task<bool> SendPayloadAsync(
        string? webhookUrl,
        DiscordWebhookPayload payload,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(payload);
        return SendNotificationAsync(webhookUrl, new NotificationEnvelope(payload), cancellationToken);
    }

    /// <summary>
    /// Sends <paramref name="envelope"/> (including any local artwork attachments) to the webhook URL
    /// configured in <see cref="ShokoDenDenConfiguration"/>.
    /// </summary>
    /// <param name="envelope">Notification envelope containing the payload and optional lazy attachment descriptors.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns><c>true</c> if Discord accepted the notification; otherwise <c>false</c>.</returns>
    public Task<bool> SendNotificationAsync(NotificationEnvelope envelope, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        var webhookUrl = _configurationProvider.Load().DiscordWebhookUrl;
        return SendNotificationAsync(webhookUrl, envelope, cancellationToken);
    }

    /// <summary>
    /// Sends <paramref name="envelope"/> (including any local artwork attachments) to an explicit <paramref name="webhookUrl"/>.
    /// </summary>
    /// <param name="webhookUrl">Target Discord webhook URL.</param>
    /// <param name="envelope">Notification envelope containing the payload and optional lazy attachment descriptors.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns><c>true</c> if Discord accepted the notification; otherwise <c>false</c>.</returns>
    public async Task<bool> SendNotificationAsync(
        string? webhookUrl,
        NotificationEnvelope envelope,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        ArgumentNullException.ThrowIfNull(envelope.Payload);

        if (string.IsNullOrWhiteSpace(webhookUrl))
            return false;

        if (!IsValidWebhookUrl(webhookUrl))
        {
            _logger.LogWarning("Skipping Discord webhook delivery because the configured URL failed validation.");
            return false;
        }

        try
        {
            var payloadToSend = envelope.Payload;
            List<LoadedAttachment> loadedAttachments = [];

            if (envelope.Attachments.Count > 0)
            {
                loadedAttachments = await LoadAttachmentsAsync(envelope.Attachments, cancellationToken).ConfigureAwait(false);
                var attachedUrls = loadedAttachments
                    .Select(a => $"{AttachmentUrlPrefix}{a.Descriptor.FileName}")
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                payloadToSend = StripUnattachedMedia(envelope.Payload, attachedUrls);
            }

            var json = JsonSerializer.Serialize(payloadToSend, SerializerOptions);

            var response = await PostAsync(webhookUrl, json, loadedAttachments, cancellationToken).ConfigureAwait(false);
            try
            {
                if (response.IsSuccessStatusCode)
                    return true;

                if (response.StatusCode == HttpStatusCode.TooManyRequests)
                {
                    var delay = GetRetryAfterDelay(response);
                    _logger.LogWarning("Discord webhook rate limited (429); retrying after {DelayMs} ms.", delay.TotalMilliseconds);
                    await Task.Delay(delay, cancellationToken).ConfigureAwait(false);

                    response.Dispose();
                    response = await PostAsync(webhookUrl, json, loadedAttachments, cancellationToken).ConfigureAwait(false);
                    if (response.IsSuccessStatusCode)
                        return true;
                }

                if (loadedAttachments.Count > 0 && response.StatusCode != HttpStatusCode.TooManyRequests)
                {
                    _logger.LogWarning(
                        "Discord multipart webhook delivery failed with HTTP status {StatusCode}; falling back to plain JSON without attachments.",
                        (int)response.StatusCode);

                    var fallbackPayload = StripUnattachedMedia(payloadToSend, EmptyAttachmentUrls);
                    var fallbackJson = JsonSerializer.Serialize(fallbackPayload, SerializerOptions);

                    using var fallbackResponse = await PostJsonAsync(webhookUrl, fallbackJson, cancellationToken).ConfigureAwait(false);
                    if (fallbackResponse.IsSuccessStatusCode)
                        return true;

                    _logger.LogWarning(
                        "Discord webhook plain-JSON fallback failed with HTTP status {StatusCode}.",
                        (int)fallbackResponse.StatusCode);
                    return false;
                }

                _logger.LogWarning("Discord webhook delivery failed with HTTP status {StatusCode}.", (int)response.StatusCode);
                return false;
            }
            finally
            {
                response.Dispose();
            }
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

    private Task<HttpResponseMessage> PostAsync(
        string webhookUrl,
        string json,
        IReadOnlyList<LoadedAttachment> loadedAttachments,
        CancellationToken cancellationToken) =>
        loadedAttachments.Count > 0
            ? PostMultipartAsync(webhookUrl, json, loadedAttachments, cancellationToken)
            : PostJsonAsync(webhookUrl, json, cancellationToken);

    private async Task<HttpResponseMessage> PostJsonAsync(string webhookUrl, string json, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, webhookUrl)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };

        return await _httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
    }

    private async Task<HttpResponseMessage> PostMultipartAsync(
        string webhookUrl,
        string json,
        IReadOnlyList<LoadedAttachment> attachments,
        CancellationToken cancellationToken)
    {
        using var multipart = new MultipartFormDataContent();
        multipart.Add(new StringContent(json, Encoding.UTF8, "application/json"), "payload_json");

        for (var i = 0; i < attachments.Count; i++)
        {
            var attachment = attachments[i];
            var fileContent = new ByteArrayContent(attachment.Bytes);
            fileContent.Headers.ContentType = MediaTypeHeaderValue.TryParse(attachment.Descriptor.ContentType, out var mediaType)
                ? mediaType
                : new MediaTypeHeaderValue("application/octet-stream");
            multipart.Add(fileContent, $"files[{i}]", attachment.Descriptor.FileName);
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, webhookUrl)
        {
            Content = multipart,
        };

        return await _httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
    }

    private async Task<List<LoadedAttachment>> LoadAttachmentsAsync(
        IReadOnlyList<EmbedAttachment> attachments,
        CancellationToken cancellationToken)
    {
        var loaded = new List<LoadedAttachment>(attachments.Count);
        foreach (var attachment in attachments)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (string.IsNullOrWhiteSpace(attachment.FileName)
                || attachment.FileName.IndexOfAny(['\r', '\n', '"']) >= 0)
            {
                _logger.LogWarning("Skipping Discord attachment with invalid filename.");
                continue;
            }

            if (string.IsNullOrWhiteSpace(attachment.LocalPath) || !File.Exists(attachment.LocalPath))
            {
                _logger.LogWarning("Skipping missing Discord attachment {FileName}.", attachment.FileName);
                continue;
            }

            try
            {
                await using var stream = new FileStream(
                    attachment.LocalPath,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.ReadWrite,
                    bufferSize: 81920,
                    useAsync: true);

                if (stream.Length == 0 || stream.Length > MaxAttachmentBytes)
                {
                    _logger.LogWarning(
                        "Skipping Discord attachment {FileName} with invalid size ({ByteLength} bytes).",
                        attachment.FileName,
                        stream.Length);
                    continue;
                }

                var bytes = new byte[stream.Length];
                await stream.ReadExactlyAsync(bytes, cancellationToken).ConfigureAwait(false);
                loaded.Add(new LoadedAttachment(attachment, bytes));
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                _logger.LogWarning(ex, "Skipping unreadable Discord attachment {FileName}.", attachment.FileName);
            }
        }

        return loaded;
    }

    private static DiscordWebhookPayload StripUnattachedMedia(
        DiscordWebhookPayload payload,
        IReadOnlySet<string> attachedUrls)
    {
        if (payload.Embeds is null or { Count: 0 })
            return payload;

        var changed = false;
        var updatedEmbeds = new DiscordEmbed[payload.Embeds.Count];
        for (var i = 0; i < payload.Embeds.Count; i++)
        {
            var embed = payload.Embeds[i];
            var keepThumbnail = !IsUnattachedReference(embed.Thumbnail, attachedUrls);
            var keepImage = !IsUnattachedReference(embed.Image, attachedUrls);

            if (keepThumbnail && keepImage)
            {
                updatedEmbeds[i] = embed;
                continue;
            }

            changed = true;
            updatedEmbeds[i] = embed with
            {
                Thumbnail = keepThumbnail ? embed.Thumbnail : null,
                Image = keepImage ? embed.Image : null,
            };
        }

        return changed ? payload with { Embeds = updatedEmbeds } : payload;
    }

    private static bool IsUnattachedReference(DiscordEmbedMedia? media, IReadOnlySet<string> attachedUrls) =>
        media is not null
        && media.Url.StartsWith(AttachmentUrlPrefix, StringComparison.OrdinalIgnoreCase)
        && !attachedUrls.Contains(media.Url);

    private sealed record LoadedAttachment(EmbedAttachment Descriptor, byte[] Bytes);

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

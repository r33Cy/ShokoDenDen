using Shoko.Abstractions.Metadata.Services;
using ShokoDenDen.Configuration;
using ShokoDenDen.Notifications;

namespace ShokoDenDen.Discord;

/// <summary>
/// Built-in <see cref="INotificationProvider"/> that validates Discord webhook targets and delivers
/// <see cref="RenderedNotification"/> payloads as Discord Rich Embeds.
/// </summary>
public sealed class DiscordNotificationProvider : INotificationProvider
{
    /// <summary>
    /// Canonical provider identifier for Discord targets.
    /// </summary>
    public const string ProviderId = "Discord";

    private readonly DiscordWebhookClient _webhookClient;
    private readonly IImageManager? _imageManager;

    /// <summary>
    /// Initializes a new instance of the <see cref="DiscordNotificationProvider"/> class.
    /// </summary>
    /// <param name="webhookClient">Discord webhook HTTP client.</param>
    /// <param name="imageManager">Optional Shoko image manager used to resolve public remote artwork URLs.</param>
    /// <exception cref="ArgumentNullException"><paramref name="webhookClient"/> is <c>null</c>.</exception>
    public DiscordNotificationProvider(DiscordWebhookClient webhookClient, IImageManager? imageManager = null)
    {
        ArgumentNullException.ThrowIfNull(webhookClient);

        _webhookClient = webhookClient;
        _imageManager = imageManager;
    }

    /// <inheritdoc />
    public string Id => ProviderId;

    /// <inheritdoc />
    public string DisplayName => "Discord";

    /// <inheritdoc />
    /// <exception cref="ArgumentNullException"><paramref name="target"/> or <paramref name="errors"/> is <c>null</c>.</exception>
    public void Validate(
        NotificationTargetConfiguration target,
        string propertyPrefix,
        IDictionary<string, IReadOnlyList<string>> errors) =>
        ValidateTarget(target, propertyPrefix, errors);

    /// <summary>
    /// Validates Discord-specific settings for <paramref name="target"/> without requiring a DI container instance.
    /// </summary>
    /// <param name="target">Target configuration being validated.</param>
    /// <param name="propertyPrefix">Configuration path prefix for the target (for example <c>Targets[0]</c>).</param>
    /// <param name="errors">Error dictionary populated with keyed validation messages.</param>
    /// <exception cref="ArgumentNullException"><paramref name="target"/> or <paramref name="errors"/> is <c>null</c>.</exception>
    public static void ValidateTarget(
        NotificationTargetConfiguration target,
        string propertyPrefix,
        IDictionary<string, IReadOnlyList<string>> errors)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(errors);

        const string relativeKey = $"{nameof(NotificationTargetConfiguration.Discord)}.{nameof(DiscordTargetSettings.WebhookUrl)}";
        var errorKey = string.IsNullOrWhiteSpace(propertyPrefix)
            ? relativeKey
            : $"{propertyPrefix}.{relativeKey}";

        var webhookUrl = target.Discord?.WebhookUrl;
        if (target.Enabled && string.IsNullOrWhiteSpace(webhookUrl))
        {
            errors[errorKey] = ["A Discord Webhook URL is required for an enabled target."];
        }
        else if (!string.IsNullOrWhiteSpace(webhookUrl) && !DiscordWebhookClient.IsValidWebhookUrl(webhookUrl))
        {
            errors[errorKey] = ["The Discord Webhook URL must be a valid HTTPS Discord webhook endpoint."];
        }
    }

    /// <inheritdoc />
    /// <exception cref="ArgumentNullException"><paramref name="target"/> or <paramref name="notification"/> is <c>null</c>.</exception>
    public Task<bool> SendAsync(
        NotificationTargetConfiguration target,
        RenderedNotification notification,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(notification);

        var webhookUrl = target.Discord?.WebhookUrl;
        if (!DiscordWebhookClient.IsValidWebhookUrl(webhookUrl))
            return Task.FromResult(false);

        var envelope = DiscordEmbedFormatter.FromRenderedNotification(notification, _imageManager, target.InstanceName);
        return _webhookClient.SendNotificationAsync(webhookUrl, envelope, cancellationToken);
    }
}

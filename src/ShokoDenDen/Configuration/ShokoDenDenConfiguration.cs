using System.ComponentModel.DataAnnotations;
using Microsoft.Extensions.Logging;
using Shoko.Abstractions.Config;
using Shoko.Abstractions.UI.Attributes;
using Shoko.Abstractions.UI.Enums;
using ShokoDenDen.Discord;

namespace ShokoDenDen.Configuration;

/// <summary>
/// Configuration for the ShokoDenDen notification plugin.
/// </summary>
[Display(Name = "ShokoDenDen", Description = "Configure Discord Webhook notifications for Shoko Server events.")]
[Section(DisplaySectionType.FieldSet, DefaultSectionName = "Discord Webhook")]
public class ShokoDenDenConfiguration : IPluginConfiguration, IVisibleConfiguration
{
    /// <summary>
    /// Discord channel webhook URL used to send notifications.
    /// </summary>
    [Display(
        Name = "Discord Webhook URL",
        Description = "HTTPS webhook URL from Discord (Server Settings → Integrations → Webhooks).")]
    [DataType(DataType.Password)]
    public string? DiscordWebhookUrl { get; set; }

    /// <summary>
    /// Controls which Shoko Server events trigger Discord notifications.
    /// </summary>
    [Display(
        Name = "Enabled Events",
        Description = "Choose which Shoko Server events trigger Discord notifications.")]
    public EnabledEventsConfiguration EnabledEvents { get; set; } = new();

    /// <summary>
    /// Sends a test notification to the currently configured Discord Webhook URL.
    /// </summary>
    /// <param name="context">Configuration action context supplied by Shoko Server.</param>
    /// <returns>Inline UI action result indicating success, validation warning, or failure.</returns>
    [Display(Name = "Test Webhook", Description = "Send a test notification to the configured Discord Webhook URL.")]
    [CustomAction(Theme = DisplayColorTheme.Primary, Position = DisplayButtonPosition.End)]
    public ConfigurationActionResult TestWebhook(ConfigurationActionContext<ShokoDenDenConfiguration> context) =>
        SendTestWebhook(context, TimeSpan.FromSeconds(10));

    internal ConfigurationActionResult SendTestWebhook(
        ConfigurationActionContext<ShokoDenDenConfiguration> context,
        TimeSpan timeout)
    {
        ArgumentNullException.ThrowIfNull(context);

        var webhookUrl = context.Configuration?.DiscordWebhookUrl;
        if (string.IsNullOrWhiteSpace(webhookUrl))
            return new("Please enter a Discord Webhook URL first.", DisplayColorTheme.Warning);

        if (!DiscordWebhookClient.IsValidWebhookUrl(webhookUrl))
            return new("The Discord Webhook URL must be a valid HTTPS Discord webhook endpoint.", DisplayColorTheme.Warning);

        try
        {
            var client = context.PluginManager.GetRequiredService<DiscordWebhookClient>();
            using var cts = new CancellationTokenSource(timeout);
            var sent = client.SendPayloadAsync(webhookUrl, DiscordEmbedFormatter.TestNotification(), cts.Token)
                .GetAwaiter()
                .GetResult();

            if (sent)
                return new("Test notification sent successfully.", DisplayColorTheme.Important);

            if (cts.IsCancellationRequested)
                return new("Timed out while sending the test notification to Discord.", DisplayColorTheme.Danger);

            return new("Failed to send the test notification. Check the Shoko Server logs for details.", DisplayColorTheme.Danger);
        }
        catch (Exception ex)
        {
            context.Logger.LogError(ex, "Unexpected error while sending Discord test notification.");
            return new("An unexpected error occurred while sending the test notification.", DisplayColorTheme.Danger);
        }
    }

    /// <summary>
    /// Per-event notification toggles.
    /// </summary>
    public class EnabledEventsConfiguration
    {
        /// <summary>
        /// Send a notification when a video file is matched to an episode release.
        /// </summary>
        [Display(Name = "Episode Matched (Release Saved)", Description = "Notify when a video file is matched to an episode release.")]
        public bool ReleaseSaved { get; set; } = true;

        /// <summary>
        /// Send a notification when release matching fails.
        /// </summary>
        [Display(Name = "Mapping Failed", Description = "Notify when a release search fails without being cancelled.")]
        public bool MappingFailed { get; set; } = true;

        /// <summary>
        /// Send a notification when a new video file is detected.
        /// </summary>
        [Display(Name = "Video File Detected", Description = "Notify when a new video file is detected on disk.")]
        public bool VideoFileDetected { get; set; } = false;

        /// <summary>
        /// Send a notification when a new video file finishes hashing.
        /// </summary>
        [Display(Name = "Video File Hashed", Description = "Notify when a new video file finishes hashing.")]
        public bool VideoFileHashed { get; set; } = false;

        /// <summary>
        /// Send a notification when a video file is moved or renamed.
        /// </summary>
        [Display(Name = "Video File Relocated", Description = "Notify when a video file is moved or renamed.")]
        public bool VideoFileRelocated { get; set; } = false;

        /// <summary>
        /// Send a notification when a video file is deleted.
        /// </summary>
        [Display(Name = "Video File Deleted", Description = "Notify when a video file is deleted.")]
        public bool VideoFileDeleted { get; set; } = false;

        /// <summary>
        /// Send a notification when a new series is added to the library.
        /// </summary>
        [Display(Name = "Series Added", Description = "Notify when a new series is added to the library.")]
        public bool SeriesAdded { get; set; } = false;
    }
}

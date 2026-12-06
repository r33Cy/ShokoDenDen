using System.ComponentModel.DataAnnotations;
using Microsoft.Extensions.Logging;
using Shoko.Abstractions.Config;
using Shoko.Abstractions.Config.Services;
using Shoko.Abstractions.Plugin;
using Shoko.Abstractions.UI.Attributes;
using Shoko.Abstractions.UI.Enums;
using ShokoDenDen.Discord;
using ShokoDenDen.Templates;

namespace ShokoDenDen.Configuration;

/// <summary>
/// Configuration for the ShokoDenDen notification plugin.
/// </summary>
[Display(Name = "ShokoDenDen", Description = "Configure Discord Webhook notifications for Shoko Server events.")]
[Section(DisplaySectionType.FieldSet, DefaultSectionName = "Discord Webhook")]
public class ShokoDenDenConfiguration : IPluginConfiguration, IVisibleConfiguration, IConfigurationWithCustomValidation<ShokoDenDenConfiguration>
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
    /// Optional base URL of the Shoko Server Web UI used to build clickable embed title links.
    /// </summary>
    [Display(
        Name = "Shoko Web UI Base URL",
        Description = "Optional base URL of your Shoko Server Web UI (e.g. https://shoko.example.com) for clickable embed titles.")]
    public string? ShokoWebUiBaseUrl { get; set; }

    /// <summary>
    /// Optional author label displayed at the top of Discord embeds.
    /// </summary>
    [Display(
        Name = "Instance Name",
        Description = "Optional author label displayed at the top of Discord embeds (defaults to ShokoDenDen).")]
    public string? InstanceName { get; set; }

    /// <summary>
    /// Controls which Shoko Server events trigger Discord notifications.
    /// </summary>
    [Display(
        Name = "Enabled Events",
        Description = "Choose which Shoko Server events trigger Discord notifications.")]
    public EnabledEventsConfiguration EnabledEvents { get; set; } = new();

    /// <summary>
    /// Controls per-series debounced batching for matched episodes and per-event-type batching for file, failed-match, and release-deletion notifications.
    /// </summary>
    [Display(
        Name = "Episode Batching",
        Description = "Debounce bursts of matched episodes (per series) and of video file events, failed matches, and release deletions (per event type) into summary notifications.")]
    public BatchingConfiguration Batching { get; set; } = new();

    /// <inheritdoc />
    public static IReadOnlyDictionary<string, IReadOnlyList<string>> Validate(
        ShokoDenDenConfiguration config,
        IConfigurationService configurationService,
        IPluginManager pluginManager)
    {
        ArgumentNullException.ThrowIfNull(config);

        var errors = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);

        if (!string.IsNullOrWhiteSpace(config.DiscordWebhookUrl)
            && !DiscordWebhookClient.IsValidWebhookUrl(config.DiscordWebhookUrl))
        {
            errors[nameof(DiscordWebhookUrl)] =
                ["The Discord Webhook URL must be a valid HTTPS Discord webhook endpoint."];
        }

        if (!string.IsNullOrWhiteSpace(config.ShokoWebUiBaseUrl)
            && !TokenMapBuilder.TryParseBaseUri(config.ShokoWebUiBaseUrl, out _))
        {
            errors[nameof(ShokoWebUiBaseUrl)] =
                ["The Shoko Web UI Base URL must be an absolute HTTP or HTTPS URL."];
        }

        if (config.Batching is { } batching)
        {
            if (batching.WindowSeconds is < 5 or > 300)
            {
                errors[$"{nameof(Batching)}.{nameof(BatchingConfiguration.WindowSeconds)}"] =
                    ["The batch debounce window must be between 5 and 300 seconds."];
            }

            if (batching.MaxWaitSeconds is < 5 or > 600)
            {
                errors[$"{nameof(Batching)}.{nameof(BatchingConfiguration.MaxWaitSeconds)}"] =
                    ["The batch max wait ceiling must be between 5 and 600 seconds."];
            }
            else if (batching.MaxWaitSeconds < batching.WindowSeconds)
            {
                errors[$"{nameof(Batching)}.{nameof(BatchingConfiguration.MaxWaitSeconds)}"] =
                    ["The batch max wait ceiling must be greater than or equal to the debounce window."];
            }

            if (batching.MinimumBatchSize is < 2 or > 50)
            {
                errors[$"{nameof(Batching)}.{nameof(BatchingConfiguration.MinimumBatchSize)}"] =
                    ["The minimum batch size must be between 2 and 50."];
            }
        }

        return errors;
    }

    /// <summary>
    /// Sends a test notification to the currently configured Discord Webhook URL.
    /// </summary>
    /// <param name="context">Configuration action context supplied by Shoko Server.</param>
    /// <returns>Inline UI action result indicating success, validation warning, or failure.</returns>
    [Display(Name = "Test Webhook", Description = "Send a test notification to the configured Discord Webhook URL.")]
    [CustomAction(Theme = DisplayColorTheme.Primary, Position = DisplayButtonPosition.End)]
    public ConfigurationActionResult TestWebhook(ConfigurationActionContext<ShokoDenDenConfiguration> context) =>
        SendTestWebhook(context, TimeSpan.FromSeconds(10));

    /// <summary>
    /// Restores <c>templates.json</c> to the built-in default notification card templates.
    /// </summary>
    /// <param name="context">Configuration action context supplied by Shoko Server.</param>
    /// <returns>Inline UI action result indicating success or failure.</returns>
    [Display(
        Name = "Reset Templates to Defaults",
        Description = "Restore templates.json to the built-in default Discord notification card layouts.")]
    [CustomAction(Theme = DisplayColorTheme.Warning, Position = DisplayButtonPosition.End)]
    public ConfigurationActionResult ResetTemplates(ConfigurationActionContext<ShokoDenDenConfiguration> context)
    {
        ArgumentNullException.ThrowIfNull(context);

        try
        {
            var templateProvider = context.PluginManager.GetRequiredService<NotificationTemplateProvider>();
            if (templateProvider.TryResetToDefaults(out _))
                return new("Notification templates reset to defaults.", DisplayColorTheme.Important);

            return new("Failed to reset notification templates. Check the Shoko Server logs for details.", DisplayColorTheme.Danger);
        }
        catch (Exception ex)
        {
            context.Logger.LogError(ex, "Unexpected error while resetting notification templates.");
            return new("An unexpected error occurred while resetting notification templates.", DisplayColorTheme.Danger);
        }
    }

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
            var templateProvider = context.PluginManager.GetRequiredService<NotificationTemplateProvider>();
            var templates = templateProvider.GetTemplates();
            var sampleTokens = TokenMapBuilder.CreateSampleTokenMap(context.Configuration?.ShokoWebUiBaseUrl);
            var envelope = DiscordEmbedFormatter.TestNotification(
                templates,
                sampleTokens,
                context.Configuration?.InstanceName);

            using var cts = new CancellationTokenSource(timeout);
            var sent = client.SendNotificationAsync(webhookUrl, envelope, cts.Token)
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
        /// Send a notification when release matching fails and requires manual intervention.
        /// </summary>
        [Display(
            Name = "Manual Interaction Needed (Mapping Failed)",
            Description = "Notify when automatic release matching fails without being cancelled.")]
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

        /// <summary>
        /// Send a notification when a matched release is removed from a video file.
        /// </summary>
        [Display(Name = "Release Deleted", Description = "Notify when a matched release is removed from a video file.")]
        public bool ReleaseDeleted { get; set; } = false;

        /// <summary>
        /// Send a notification when a series is removed from the library.
        /// </summary>
        [Display(Name = "Series Removed", Description = "Notify when a series is removed from the library.")]
        public bool SeriesRemoved { get; set; } = false;
    }

    /// <summary>
    /// Episode notification batching settings.
    /// </summary>
    public class BatchingConfiguration
    {
        /// <summary>
        /// Enable debounced batching for matched episodes (per series) and for video file events, failed matches, and release deletions (per event type).
        /// </summary>
        [Display(
            Name = "Enable Episode Batching",
            Description = "Combine bursts of matched episodes, video file events, failed matches, and release deletions into summary embeds.")]
        public bool Enabled { get; set; } = false;

        /// <summary>
        /// Sliding debounce window in seconds after the last item before flushing a pending batch.
        /// </summary>
        [Display(
            Name = "Debounce Window (Seconds)",
            Description = "Wait this many seconds after the last matched episode or file event before sending (5–300).")]
        public int WindowSeconds { get; set; } = 30;

        /// <summary>
        /// Maximum seconds from the first item in a batch before forcing a flush.
        /// </summary>
        [Display(
            Name = "Max Wait (Seconds)",
            Description = "Maximum seconds from the first item in a batch before sending (5–600, >= Debounce Window).")]
        public int MaxWaitSeconds { get; set; } = 120;

        /// <summary>
        /// Minimum number of items in a batch before it is sent as one summary card instead of single cards.
        /// </summary>
        [Display(
            Name = "Minimum Batch Size",
            Description = "Smallest batch sent as one summary card; smaller batches are sent as single cards (2–50).")]
        public int MinimumBatchSize { get; set; } = 2;
    }
}

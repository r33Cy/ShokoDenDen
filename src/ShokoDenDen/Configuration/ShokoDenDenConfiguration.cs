using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using Shoko.Abstractions.Config;
using Shoko.Abstractions.Config.Services;
using Shoko.Abstractions.Plugin;
using Shoko.Abstractions.UI.Attributes;
using Shoko.Abstractions.UI.Enums;
using ShokoDenDen.Discord;
using ShokoDenDen.Notifications;
using ShokoDenDen.Templates;

namespace ShokoDenDen.Configuration;

/// <summary>
/// Configuration for the ShokoDenDen notification plugin.
/// </summary>
[Display(Name = "ShokoDenDen", Description = "Configure multi-target notifications for Shoko Server events.")]
[Section(DisplaySectionType.FieldSet, DefaultSectionName = "General")]
public class ShokoDenDenConfiguration : IPluginConfiguration, IVisibleConfiguration, IConfigurationWithCustomValidation<ShokoDenDenConfiguration>, IConfigurationWithMigrations
{
    private const int CurrentSchemaVersion = 2;
    private static readonly JsonSerializerOptions MigrationJsonOptions = new() { WriteIndented = true };

    /// <summary>
    /// Internal schema version used to guard one-time <c>v1.x</c> to <c>v2.0</c> migrations.
    /// </summary>
    [Visibility(DisplayVisibility.Hidden)]
    public int SchemaVersion { get; set; } = CurrentSchemaVersion;

    /// <summary>
    /// Optional base URL of the Shoko Server Web UI used to build clickable notification title links.
    /// </summary>
    [Display(
        Name = "Shoko Web UI Base URL",
        Description = "Optional base URL of your Shoko Server Web UI (e.g. https://shoko.example.com) for clickable notification titles.")]
    public string? ShokoWebUiBaseUrl { get; set; }

    /// <summary>
    /// Optional default author label displayed on notifications when a target does not set an override.
    /// </summary>
    [Display(
        Name = "Instance Name",
        Description = "Optional default author label displayed on notifications (defaults to ShokoDenDen).")]
    public string? InstanceName { get; set; }

    /// <summary>
    /// Controls per-series debounced batching for matched episodes and per-event-type batching for file, failed-match, and release-deletion notifications.
    /// </summary>
    [Display(
        Name = "Episode Batching",
        Description = "Debounce bursts of matched episodes (per series) and of video file events, failed matches, and release deletions (per event type) into summary notifications.")]
    public BatchingConfiguration Batching { get; set; } = new();

    /// <summary>
    /// Configured notification targets receiving Shoko Server event notifications.
    /// </summary>
    [Display(
        Name = "Notification Targets",
        Description = "Configure one or more named notification destinations, event subscriptions, and title language overrides.")]
    public List<NotificationTargetConfiguration> Targets { get; set; } = [];

    /// <summary>
    /// Migrates legacy <c>v1.x</c> configuration JSON (top-level <c>DiscordWebhookUrl</c> and
    /// <c>EnabledEvents</c>) to the <c>v2.0</c> multi-target schema before Shoko Server loads it.
    /// </summary>
    /// <param name="config">Raw serialised configuration JSON read from disk.</param>
    /// <param name="applicationPaths">Shoko application paths.</param>
    /// <returns>
    /// The migrated JSON string when upgrading from <c>SchemaVersion &lt; 2</c>, or the exact
    /// input <paramref name="config"/> reference unchanged when blank, malformed, or already migrated.
    /// </returns>
    public static string ApplyMigrations(string config, IApplicationPaths applicationPaths)
    {
        if (string.IsNullOrWhiteSpace(config))
            return config;

        JsonNode? parsed;
        try
        {
            parsed = JsonNode.Parse(config);
        }
        catch (JsonException)
        {
            return config;
        }

        if (parsed is not JsonObject root)
            return config;

        if (root.TryGetPropertyValue(nameof(SchemaVersion), out var versionNode)
            && versionNode is JsonValue versionValue
            && versionValue.TryGetValue<int>(out var schemaVersion)
            && schemaVersion >= CurrentSchemaVersion)
        {
            return config;
        }

        if (!root.TryGetPropertyValue(nameof(Targets), out var targetsNode) || targetsNode is null)
        {
            string? legacyWebhookUrl = null;
            if (root.TryGetPropertyValue("DiscordWebhookUrl", out var webhookNode)
                && webhookNode is JsonValue webhookValue)
            {
                webhookValue.TryGetValue(out legacyWebhookUrl);
            }

            if (!string.IsNullOrWhiteSpace(legacyWebhookUrl))
            {
                var enabledEventsNode = root.TryGetPropertyValue("EnabledEvents", out var existingEvents)
                    && existingEvents is JsonObject eventsObject
                        ? eventsObject.DeepClone()
                        : JsonSerializer.SerializeToNode(new EnabledEventsConfiguration());

                root[nameof(Targets)] = new JsonArray
                {
                    new JsonObject
                    {
                        [nameof(NotificationTargetConfiguration.Id)] = Guid.NewGuid().ToString("N"),
                        [nameof(NotificationTargetConfiguration.Name)] = "Default Discord",
                        [nameof(NotificationTargetConfiguration.Type)] = DiscordNotificationProvider.ProviderId,
                        [nameof(NotificationTargetConfiguration.Enabled)] = true,
                        [nameof(NotificationTargetConfiguration.EnabledEvents)] = enabledEventsNode,
                        [nameof(NotificationTargetConfiguration.Discord)] = new JsonObject
                        {
                            [nameof(DiscordTargetSettings.WebhookUrl)] = legacyWebhookUrl,
                        },
                    },
                };
            }
            else
            {
                root[nameof(Targets)] = new JsonArray();
            }
        }

        root.Remove("DiscordWebhookUrl");
        root.Remove("EnabledEvents");
        root[nameof(SchemaVersion)] = CurrentSchemaVersion;

        return root.ToJsonString(MigrationJsonOptions);
    }

    /// <inheritdoc />
    public static IReadOnlyDictionary<string, IReadOnlyList<string>> Validate(
        ShokoDenDenConfiguration config,
        IConfigurationService configurationService,
        IPluginManager pluginManager)
    {
        ArgumentNullException.ThrowIfNull(config);

        var errors = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);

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

        if (config.Targets is { Count: > 0 } targets)
        {
            var providersById = ResolveProviders(pluginManager, includeSingleDiscordFallback: false);
            var seenIds = new HashSet<string>(StringComparer.Ordinal);

            for (var i = 0; i < targets.Count; i++)
            {
                var prefix = $"{nameof(Targets)}[{i.ToString(CultureInfo.InvariantCulture)}]";
                var target = targets[i];
                if (target is null)
                {
                    errors[prefix] = ["Notification target cannot be null."];
                    continue;
                }

                if (string.IsNullOrWhiteSpace(target.Id))
                {
                    errors[$"{prefix}.{nameof(NotificationTargetConfiguration.Id)}"] =
                        ["A notification target ID is required."];
                }
                else if (!seenIds.Add(target.Id.Trim()))
                {
                    errors[$"{prefix}.{nameof(NotificationTargetConfiguration.Id)}"] =
                        ["Notification target IDs must be unique."];
                }

                if (string.IsNullOrWhiteSpace(target.Name))
                {
                    errors[$"{prefix}.{nameof(NotificationTargetConfiguration.Name)}"] =
                        ["A notification target name is required."];
                }

                if (string.IsNullOrWhiteSpace(target.Type))
                {
                    errors[$"{prefix}.{nameof(NotificationTargetConfiguration.Type)}"] =
                        ["A notification target type is required."];
                    continue;
                }

                var targetType = target.Type.Trim();
                if (providersById.TryGetValue(targetType, out var provider))
                {
                    provider.Validate(target, prefix, errors);
                }
                else if (providersById.Count == 0
                    && string.Equals(targetType, DiscordNotificationProvider.ProviderId, StringComparison.OrdinalIgnoreCase))
                {
                    DiscordNotificationProvider.ValidateTarget(target, prefix, errors);
                }
                else
                {
                    errors[$"{prefix}.{nameof(NotificationTargetConfiguration.Type)}"] =
                        [$"Unsupported notification target type '{targetType}'."];
                }
            }
        }

        return errors;
    }

    /// <summary>
    /// Sends a test notification concurrently to all enabled notification targets.
    /// </summary>
    /// <param name="context">Configuration action context supplied by Shoko Server.</param>
    /// <returns>Inline UI action result summarising per-target test outcomes.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="context"/> is <c>null</c>.</exception>
    [Display(Name = "Test All Targets", Description = "Send a test notification to all enabled notification targets.")]
    [CustomAction(Theme = DisplayColorTheme.Primary, Position = DisplayButtonPosition.End)]
    public ConfigurationActionResult TestAllTargets(ConfigurationActionContext<ShokoDenDenConfiguration> context) =>
        SendTestAllTargets(context, TimeSpan.FromSeconds(10));

    /// <summary>
    /// Restores <c>templates.json</c> to the built-in default notification card templates.
    /// </summary>
    /// <param name="context">Configuration action context supplied by Shoko Server.</param>
    /// <returns>Inline UI action result indicating success or failure.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="context"/> is <c>null</c>.</exception>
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

    internal ConfigurationActionResult SendTestAllTargets(
        ConfigurationActionContext<ShokoDenDenConfiguration> context,
        TimeSpan timeout)
    {
        ArgumentNullException.ThrowIfNull(context);

        var enabledTargets = context.Configuration?.Targets?
            .Where(t => t is { Enabled: true })
            .ToList() ?? [];

        if (enabledTargets.Count == 0)
            return new("No enabled notification targets are configured.", DisplayColorTheme.Warning);

        try
        {
            var templateProvider = context.PluginManager.GetRequiredService<NotificationTemplateProvider>();
            var templates = templateProvider.GetTemplates();
            var providersById = ResolveProviders(context.PluginManager, includeSingleDiscordFallback: true);

            using var cts = new CancellationTokenSource(timeout);
            var results = Task.WhenAll(
                    enabledTargets.Select(target =>
                        TestTargetAsync(target, context, templates, providersById, cts.Token)))
                .GetAwaiter()
                .GetResult();

            var passedCount = results.Count(r => r.Success);
            var failedLabels = results.Where(r => !r.Success).Select(r => r.Label).ToList();

            if (failedLabels.Count == 0)
            {
                var noun = passedCount == 1 ? "target" : "targets";
                return new(
                    $"Test notification sent successfully to {passedCount.ToString(CultureInfo.InvariantCulture)} enabled {noun}.",
                    DisplayColorTheme.Important);
            }

            if (passedCount > 0)
            {
                return new(
                    $"Sent {passedCount.ToString(CultureInfo.InvariantCulture)} of {results.Length.ToString(CultureInfo.InvariantCulture)} test notifications. Failed: {string.Join(", ", failedLabels)}.",
                    DisplayColorTheme.Warning);
            }

            if (cts.IsCancellationRequested)
            {
                return new(
                    $"Timed out while sending test notifications ({results.Length.ToString(CultureInfo.InvariantCulture)} failed: {string.Join(", ", failedLabels)}).",
                    DisplayColorTheme.Danger);
            }

            var failedNoun = results.Length == 1 ? "target" : "targets";
            return new(
                $"Failed to send test notifications to {results.Length.ToString(CultureInfo.InvariantCulture)} {failedNoun}: {string.Join(", ", failedLabels)}.",
                DisplayColorTheme.Danger);
        }
        catch (Exception ex)
        {
            context.Logger.LogError(ex, "Unexpected error while sending test notifications.");
            return new("An unexpected error occurred while sending test notifications.", DisplayColorTheme.Danger);
        }
    }

    internal static Dictionary<string, INotificationProvider> IndexProviders(
        IEnumerable<INotificationProvider>? registered,
        DiscordNotificationProvider? discordFallback = null)
    {
        var providersById = new Dictionary<string, INotificationProvider>(StringComparer.OrdinalIgnoreCase);
        if (registered is not null)
        {
            foreach (var provider in registered)
            {
                if (provider is not null && !string.IsNullOrWhiteSpace(provider.Id))
                    providersById[provider.Id.Trim()] = provider;
            }
        }

        if (providersById.Count == 0 && discordFallback is not null && !string.IsNullOrWhiteSpace(discordFallback.Id))
            providersById[discordFallback.Id.Trim()] = discordFallback;

        return providersById;
    }

    internal static RenderedNotification CreateSampleTestNotification(
        NotificationTemplateSet templates,
        ShokoDenDenConfiguration? config,
        NotificationTargetConfiguration target)
    {
        var sampleTokens = TokenMapBuilder.CreateSampleTokenMap(
            config?.ShokoWebUiBaseUrl,
            target.SeriesTitleLanguageOverride,
            target.EpisodeTitleLanguageOverride);
        return TemplateRenderer.RenderNotification(
            nameof(NotificationTemplateSet.EpisodeMatched),
            templates.EpisodeMatched,
            sampleTokens,
            DiscordEmbedFormatter.ColorGreen,
            RenderedNotification.ResolveAuthorName(target.InstanceName, config?.InstanceName));
    }

    private static Dictionary<string, INotificationProvider> ResolveProviders(
        IPluginManager? pluginManager,
        bool includeSingleDiscordFallback) =>
        pluginManager is null
            ? new Dictionary<string, INotificationProvider>(StringComparer.OrdinalIgnoreCase)
            : IndexProviders(
                pluginManager.GetService<IEnumerable<INotificationProvider>>(),
                includeSingleDiscordFallback ? pluginManager.GetService<DiscordNotificationProvider>() : null);

    private static async Task<(string Label, bool Success)> TestTargetAsync(
        NotificationTargetConfiguration target,
        ConfigurationActionContext<ShokoDenDenConfiguration> context,
        NotificationTemplateSet templates,
        IReadOnlyDictionary<string, INotificationProvider> providersById,
        CancellationToken cancellationToken)
    {
        var label = !string.IsNullOrWhiteSpace(target.Name)
            ? target.Name.Trim()
            : !string.IsNullOrWhiteSpace(target.Id)
                ? target.Id.Trim()
                : "Unnamed target";

        if (string.IsNullOrWhiteSpace(target.Type)
            || !providersById.TryGetValue(target.Type.Trim(), out var provider))
        {
            context.Logger.LogWarning(
                "Skipping test notification for target {TargetName} ({TargetId}) due to unsupported type '{TargetType}'.",
                target.Name,
                target.Id,
                target.Type);
            return (label, false);
        }

        var targetErrors = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        provider.Validate(target, string.Empty, targetErrors);
        if (targetErrors.Count > 0)
        {
            context.Logger.LogWarning(
                "Skipping test notification for target {TargetName} ({TargetId}) because its configuration failed validation.",
                target.Name,
                target.Id);
            return (label, false);
        }

        try
        {
            var notification = CreateSampleTestNotification(templates, context.Configuration, target);

            var sent = await provider.SendAsync(target, notification, cancellationToken).ConfigureAwait(false);
            return (label, sent);
        }
        catch (Exception ex)
        {
            context.Logger.LogError(
                ex,
                "Unexpected error while sending test notification to target {TargetName} ({TargetId}).",
                target.Name,
                target.Id);
            return (label, false);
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

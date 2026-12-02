using System.Globalization;
using Shoko.Abstractions.Metadata.Enums;
using Shoko.Abstractions.Metadata.Events;
using Shoko.Abstractions.Video;
using Shoko.Abstractions.Video.Events;

namespace ShokoDenDen.Discord;

/// <summary>
/// Pure static mapper converting Shoko Server events into Discord Webhook Rich Embed payloads.
/// </summary>
public static class DiscordEmbedFormatter
{
    private const int ColorGreen = 0x57F287;
    private const int ColorRed = 0xED4245;
    private const int ColorBlue = 0x5865F2;
    private const int ColorYellow = 0xFEE75C;
    private const int ColorOrange = 0xE67E22;
    private const int MaxFieldValueLength = 1024;

    private static readonly DiscordEmbedFooter DefaultFooter = new() { Text = "ShokoDenDen" };

    /// <summary>
    /// Formats a <see cref="Shoko.Abstractions.Video.Services.IVideoReleaseService.ReleaseSaved"/> event.
    /// </summary>
    /// <param name="e">Release saved event arguments.</param>
    /// <returns>Formatted Discord webhook payload.</returns>
    public static DiscordWebhookPayload FormatReleaseSaved(VideoReleaseSavedEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);

        var fields = new List<DiscordEmbedField>();
        var seriesTitle = e.Video?.Series?.FirstOrDefault()?.Title;
        AddFieldIfNotEmpty(fields, "Series", seriesTitle);

        var episode = e.Video?.Episodes?.FirstOrDefault();
        if (episode is not null)
        {
            var prefix = episode.Type == EpisodeType.Episode
                ? $"Episode {episode.EpisodeNumber}"
                : $"{episode.Type} {episode.EpisodeNumber}";
            var episodeText = string.IsNullOrWhiteSpace(episode.Title)
                ? prefix
                : $"{prefix} - {episode.Title}";
            AddFieldIfNotEmpty(fields, "Episode", episodeText);
        }

        var group = e.ReleaseInfo?.Group;
        var groupName = FirstNonEmpty(group?.Name, group?.ShortName);
        AddFieldIfNotEmpty(fields, "Group", groupName, inline: true);
        AddFieldIfNotEmpty(fields, "Provider", e.ReleaseInfo?.ProviderName, inline: true);

        var fileName = FirstNonEmpty(e.ReleaseInfo?.OriginalFilename, ResolveFileName(null, e.Video));
        AddFieldIfNotEmpty(fields, "File", fileName);

        return BuildPayload("Episode Matched", ColorGreen, fields: fields);
    }

    /// <summary>
    /// Formats a failed <see cref="Shoko.Abstractions.Video.Services.IVideoReleaseService.SearchCompleted"/> event.
    /// </summary>
    /// <param name="e">Release search completed event arguments.</param>
    /// <returns>Formatted Discord webhook payload.</returns>
    public static DiscordWebhookPayload FormatMappingFailed(VideoReleaseSearchCompletedEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);

        var fields = new List<DiscordEmbedField>();
        var file = FirstNonEmpty(ResolveFileName(null, e.Video), e.Video?.ED2K) ?? "Unknown";
        AddFieldIfNotEmpty(fields, "File", file);
        AddFieldIfNotEmpty(fields, "Error", e.Exception?.Message);

        return BuildPayload("Mapping Failed", ColorRed, fields: fields);
    }

    /// <summary>
    /// Formats a <see cref="Shoko.Abstractions.Video.Services.IVideoService.VideoFileDetected"/> event.
    /// </summary>
    /// <param name="e">Video file detected event arguments.</param>
    /// <returns>Formatted Discord webhook payload.</returns>
    public static DiscordWebhookPayload FormatVideoFileDetected(VideoFileDetectedEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);

        var fields = new List<DiscordEmbedField>();
        var fileName = FirstNonEmpty(Path.GetFileName(e.RelativePath), e.RelativePath);
        AddFieldIfNotEmpty(fields, "File", fileName);
        AddFieldIfNotEmpty(fields, "Path", e.RelativePath);
        AddFieldIfNotEmpty(fields, "Folder", e.ManagedFolder?.Name, inline: true);

        return BuildPayload("Video File Detected", ColorBlue, fields: fields);
    }

    /// <summary>
    /// Formats a <see cref="Shoko.Abstractions.Video.Services.IVideoService.VideoFileHashed"/> event.
    /// </summary>
    /// <param name="e">Video file hashed event arguments.</param>
    /// <returns>Formatted Discord webhook payload.</returns>
    public static DiscordWebhookPayload FormatVideoFileHashed(VideoFileHashedEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);

        var fields = new List<DiscordEmbedField>();
        AddFieldIfNotEmpty(fields, "File", ResolveFileName(e.File, e.Video, e.RelativePath));

        var size = e.File?.Size > 0 ? e.File.Size : e.Video?.Size ?? 0;
        if (size > 0)
            AddFieldIfNotEmpty(fields, "Size", FormatFileSize(size), inline: true);

        AddFieldIfNotEmpty(fields, "ED2K", e.Video?.ED2K, inline: true);

        return BuildPayload("Video File Hashed", ColorBlue, fields: fields);
    }

    /// <summary>
    /// Formats a <see cref="Shoko.Abstractions.Video.Services.IVideoService.VideoFileRelocated"/> event.
    /// </summary>
    /// <param name="e">Video file relocated event arguments.</param>
    /// <returns>Formatted Discord webhook payload.</returns>
    public static DiscordWebhookPayload FormatVideoFileRelocated(VideoFileRelocatedEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);

        var fields = new List<DiscordEmbedField>();
        AddFieldIfNotEmpty(fields, "From", e.PreviousRelativePath);
        AddFieldIfNotEmpty(fields, "To", e.RelativePath);

        return BuildPayload("Video File Relocated", ColorYellow, fields: fields);
    }

    /// <summary>
    /// Formats a <see cref="Shoko.Abstractions.Video.Services.IVideoService.VideoFileDeleted"/> event.
    /// </summary>
    /// <param name="e">Video file deleted event arguments.</param>
    /// <returns>Formatted Discord webhook payload.</returns>
    public static DiscordWebhookPayload FormatVideoFileDeleted(VideoFileEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);

        var fields = new List<DiscordEmbedField>();
        AddFieldIfNotEmpty(fields, "File", ResolveFileName(e.File, e.Video, e.RelativePath));
        AddFieldIfNotEmpty(fields, "Path", e.RelativePath);

        return BuildPayload("Video File Deleted", ColorOrange, fields: fields);
    }

    /// <summary>
    /// Formats a <see cref="Shoko.Abstractions.Metadata.Services.IMetadataService.SeriesAdded"/> event.
    /// </summary>
    /// <param name="e">Series info updated event arguments.</param>
    /// <returns>Formatted Discord webhook payload.</returns>
    public static DiscordWebhookPayload FormatSeriesAdded(SeriesInfoUpdatedEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);

        var fields = new List<DiscordEmbedField>();
        AddFieldIfNotEmpty(fields, "Series", FirstNonEmpty(e.SeriesInfo?.Title) ?? "Unknown");
        if (e.SeriesInfo is not null)
            AddFieldIfNotEmpty(fields, "Type", e.SeriesInfo.Type.ToString(), inline: true);

        return BuildPayload("Series Added", ColorGreen, fields: fields);
    }

    /// <summary>
    /// Creates a sample Discord webhook payload used to verify webhook delivery.
    /// </summary>
    /// <returns>Formatted test notification payload.</returns>
    public static DiscordWebhookPayload TestNotification() =>
        BuildPayload(
            "ShokoDenDen Test Notification",
            ColorBlue,
            description: "Your Discord webhook is configured and working.");

    private static DiscordWebhookPayload BuildPayload(
        string title,
        int color,
        string? description = null,
        IReadOnlyList<DiscordEmbedField>? fields = null)
    {
        return new DiscordWebhookPayload
        {
            Embeds =
            [
                new DiscordEmbed
                {
                    Title = title,
                    Description = description,
                    Color = color,
                    Fields = fields is { Count: > 0 } ? fields : null,
                    Footer = DefaultFooter,
                    Timestamp = DateTimeOffset.UtcNow,
                },
            ],
        };
    }

    private static void AddFieldIfNotEmpty(
        List<DiscordEmbedField> fields,
        string name,
        string? value,
        bool inline = false)
    {
        if (string.IsNullOrWhiteSpace(value))
            return;

        var trimmed = value.Trim();
        if (trimmed.Length > MaxFieldValueLength)
            trimmed = string.Concat(trimmed.AsSpan(0, MaxFieldValueLength - 3), "...");

        fields.Add(new DiscordEmbedField
        {
            Name = name,
            Value = trimmed,
            Inline = inline,
        });
    }

    private static string? ResolveFileName(IVideoFile? file, IVideo? video, string? relativePath = null) =>
        FirstNonEmpty(
            file?.FileName,
            video?.Files?.FirstOrDefault()?.FileName,
            video?.EarliestKnownName,
            string.IsNullOrWhiteSpace(relativePath) ? null : Path.GetFileName(relativePath));

    private static string? FirstNonEmpty(params string?[] candidates)
    {
        foreach (var candidate in candidates)
        {
            if (!string.IsNullOrWhiteSpace(candidate))
                return candidate;
        }

        return null;
    }

    private static string FormatFileSize(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double value = bytes;
        var unitIndex = 0;

        while (value >= 1024 && unitIndex < units.Length - 1)
        {
            value /= 1024;
            unitIndex++;
        }

        return unitIndex == 0
            ? $"{bytes} B"
            : string.Create(CultureInfo.InvariantCulture, $"{value:0.##} {units[unitIndex]}");
    }
}

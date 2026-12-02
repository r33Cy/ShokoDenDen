using System.Globalization;
using Shoko.Abstractions.Metadata;
using Shoko.Abstractions.Metadata.Enums;
using Shoko.Abstractions.Metadata.Events;
using Shoko.Abstractions.Metadata.Image;
using Shoko.Abstractions.Video;
using Shoko.Abstractions.Video.Events;
using ShokoDenDen.Templates;

namespace ShokoDenDen.Discord;

/// <summary>
/// Pure static mapper converting Shoko Server events into Discord Webhook Rich Embed payloads.
/// </summary>
public static class DiscordEmbedFormatter
{
    private const string DefaultInstanceName = "ShokoDenDen";
    private const int ColorGreen = 0x57F287;
    private const int ColorRed = 0xED4245;
    private const int ColorBlue = 0x5865F2;
    private const int ColorYellow = 0xFEE75C;
    private const int ColorOrange = 0xE67E22;
    private const int MaxAuthorNameLength = 256;
    private const int MaxFieldValueLength = 1024;

    private static readonly DiscordEmbedFooter DefaultFooter = new() { Text = DefaultInstanceName };

    /// <summary>
    /// Formats a <see cref="Shoko.Abstractions.Video.Services.IVideoReleaseService.ReleaseSaved"/> event
    /// using the declarative <see cref="NotificationTemplateSet"/> and resolved <paramref name="tokens"/>.
    /// </summary>
    /// <param name="e">Release saved event arguments.</param>
    /// <param name="templates">Active notification template set.</param>
    /// <param name="tokens">Resolved token dictionary.</param>
    /// <param name="instanceName">Optional custom author label (defaults to <c>ShokoDenDen</c>).</param>
    /// <returns>Notification envelope containing the rendered payload and optional artwork descriptors.</returns>
    public static NotificationEnvelope FormatReleaseSaved(
        VideoReleaseSavedEventArgs e,
        NotificationTemplateSet templates,
        IReadOnlyDictionary<string, string?> tokens,
        string? instanceName = null)
    {
        ArgumentNullException.ThrowIfNull(e);
        ArgumentNullException.ThrowIfNull(templates);
        ArgumentNullException.ThrowIfNull(tokens);

        var series = e.Video?.Series?.FirstOrDefault();
        var isMovie = series?.Type == AnimeType.Movie;
        var template = isMovie ? templates.MovieMatched : templates.EpisodeMatched;
        ArgumentNullException.ThrowIfNull(template);

        var posterImage = template.ShowPoster ? series?.PrimaryImage : null;
        IImage? backdropImage = null;
        if (template.ShowBackdrop)
        {
            var episodes = e.Video?.Episodes;
            var singleEpisode = !isMovie && episodes is { Count: 1 } ? episodes[0] : null;
            backdropImage = IsAvailableImage(singleEpisode?.BackdropImage)
                ? singleEpisode!.BackdropImage
                : series?.BackdropImage;
        }

        return RenderTemplatedEnvelope(template, tokens, instanceName, ColorGreen, posterImage, backdropImage);
    }

    // shortcut: legacy MVP overload kept until Issue 05/06 migrates callers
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
    /// Formats a failed <see cref="Shoko.Abstractions.Video.Services.IVideoReleaseService.SearchCompleted"/> event
    /// using the <see cref="NotificationTemplateSet.ManualInteractionNeeded"/> template.
    /// </summary>
    /// <param name="e">Release search completed event arguments.</param>
    /// <param name="templates">Active notification template set.</param>
    /// <param name="tokens">Resolved token dictionary.</param>
    /// <param name="instanceName">Optional custom author label (defaults to <c>ShokoDenDen</c>).</param>
    /// <returns>Notification envelope with no artwork attachments.</returns>
    public static NotificationEnvelope FormatMappingFailed(
        VideoReleaseSearchCompletedEventArgs e,
        NotificationTemplateSet templates,
        IReadOnlyDictionary<string, string?> tokens,
        string? instanceName = null)
    {
        ArgumentNullException.ThrowIfNull(e);
        ArgumentNullException.ThrowIfNull(templates);
        ArgumentNullException.ThrowIfNull(tokens);
        ArgumentNullException.ThrowIfNull(templates.ManualInteractionNeeded);

        return RenderTemplatedEnvelope(templates.ManualInteractionNeeded, tokens, instanceName, ColorOrange);
    }

    // shortcut: legacy MVP overload kept until Issue 05/06 migrates callers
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
    /// <param name="instanceName">Optional custom author label (defaults to <c>ShokoDenDen</c>).</param>
    /// <returns>Notification envelope with empty attachments.</returns>
    public static NotificationEnvelope FormatVideoFileDetected(VideoFileDetectedEventArgs e, string? instanceName = null)
    {
        ArgumentNullException.ThrowIfNull(e);

        var fields = new List<DiscordEmbedField>();
        var fileName = FirstNonEmpty(Path.GetFileName(e.RelativePath), e.RelativePath);
        AddFieldIfNotEmpty(fields, "File", fileName);
        AddFieldIfNotEmpty(fields, "Path", e.RelativePath);
        AddFieldIfNotEmpty(fields, "Folder", e.ManagedFolder?.Name, inline: true);

        return BuildEnvelope("Video File Detected", ColorBlue, instanceName, fields: fields);
    }

    /// <summary>
    /// Formats a <see cref="Shoko.Abstractions.Video.Services.IVideoService.VideoFileHashed"/> event.
    /// </summary>
    /// <param name="e">Video file hashed event arguments.</param>
    /// <param name="instanceName">Optional custom author label (defaults to <c>ShokoDenDen</c>).</param>
    /// <returns>Notification envelope with empty attachments.</returns>
    public static NotificationEnvelope FormatVideoFileHashed(VideoFileHashedEventArgs e, string? instanceName = null)
    {
        ArgumentNullException.ThrowIfNull(e);

        var fields = new List<DiscordEmbedField>();
        AddFieldIfNotEmpty(fields, "File", ResolveFileName(e.File, e.Video, e.RelativePath));

        var size = e.File?.Size > 0 ? e.File.Size : e.Video?.Size ?? 0;
        if (size > 0)
            AddFieldIfNotEmpty(fields, "Size", FormatFileSize(size), inline: true);

        AddFieldIfNotEmpty(fields, "ED2K", e.Video?.ED2K, inline: true);

        return BuildEnvelope("Video File Hashed", ColorBlue, instanceName, fields: fields);
    }

    /// <summary>
    /// Formats a <see cref="Shoko.Abstractions.Video.Services.IVideoService.VideoFileRelocated"/> event.
    /// </summary>
    /// <param name="e">Video file relocated event arguments.</param>
    /// <param name="instanceName">Optional custom author label (defaults to <c>ShokoDenDen</c>).</param>
    /// <returns>Notification envelope with empty attachments.</returns>
    public static NotificationEnvelope FormatVideoFileRelocated(VideoFileRelocatedEventArgs e, string? instanceName = null)
    {
        ArgumentNullException.ThrowIfNull(e);

        var fields = new List<DiscordEmbedField>();
        AddFieldIfNotEmpty(fields, "From", e.PreviousRelativePath);
        AddFieldIfNotEmpty(fields, "To", e.RelativePath);

        return BuildEnvelope("Video File Relocated", ColorYellow, instanceName, fields: fields);
    }

    /// <summary>
    /// Formats a <see cref="Shoko.Abstractions.Video.Services.IVideoService.VideoFileDeleted"/> event.
    /// </summary>
    /// <param name="e">Video file deleted event arguments.</param>
    /// <param name="instanceName">Optional custom author label (defaults to <c>ShokoDenDen</c>).</param>
    /// <returns>Notification envelope with empty attachments.</returns>
    public static NotificationEnvelope FormatVideoFileDeleted(VideoFileEventArgs e, string? instanceName = null)
    {
        ArgumentNullException.ThrowIfNull(e);

        var fields = new List<DiscordEmbedField>();
        AddFieldIfNotEmpty(fields, "File", ResolveFileName(e.File, e.Video, e.RelativePath));
        AddFieldIfNotEmpty(fields, "Path", e.RelativePath);

        return BuildEnvelope("Video File Deleted", ColorRed, instanceName, fields: fields);
    }

    /// <summary>
    /// Formats a <see cref="Shoko.Abstractions.Metadata.Services.IMetadataService.SeriesAdded"/> event
    /// using the <see cref="NotificationTemplateSet.SeriesAdded"/> template.
    /// </summary>
    /// <param name="e">Series info updated event arguments.</param>
    /// <param name="templates">Active notification template set.</param>
    /// <param name="tokens">Resolved token dictionary.</param>
    /// <param name="instanceName">Optional custom author label (defaults to <c>ShokoDenDen</c>).</param>
    /// <returns>Notification envelope containing the rendered payload and optional series artwork descriptors.</returns>
    public static NotificationEnvelope FormatSeriesAdded(
        SeriesInfoUpdatedEventArgs e,
        NotificationTemplateSet templates,
        IReadOnlyDictionary<string, string?> tokens,
        string? instanceName = null)
    {
        ArgumentNullException.ThrowIfNull(e);
        ArgumentNullException.ThrowIfNull(templates);
        ArgumentNullException.ThrowIfNull(tokens);
        ArgumentNullException.ThrowIfNull(templates.SeriesAdded);

        var template = templates.SeriesAdded;
        var posterImage = template.ShowPoster ? e.SeriesInfo?.PrimaryImage : null;
        var backdropImage = template.ShowBackdrop ? e.SeriesInfo?.BackdropImage : null;
        return RenderTemplatedEnvelope(template, tokens, instanceName, ColorGreen, posterImage, backdropImage);
    }

    // shortcut: legacy MVP overload kept until Issue 05/06 migrates callers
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
    /// Renders a sample anime notification through the active <see cref="NotificationTemplateSet.EpisodeMatched"/> template.
    /// </summary>
    /// <param name="templates">Active notification template set.</param>
    /// <param name="tokens">Optional sample token dictionary (defaults to <see cref="TokenMapBuilder.CreateSampleTokenMap"/>).</param>
    /// <param name="instanceName">Optional custom author label (defaults to <c>ShokoDenDen</c>).</param>
    /// <returns>Formatted test notification envelope.</returns>
    public static NotificationEnvelope TestNotification(
        NotificationTemplateSet templates,
        IReadOnlyDictionary<string, string?>? tokens = null,
        string? instanceName = null)
    {
        ArgumentNullException.ThrowIfNull(templates);
        ArgumentNullException.ThrowIfNull(templates.EpisodeMatched);

        return RenderTemplatedEnvelope(
            templates.EpisodeMatched,
            tokens ?? TokenMapBuilder.CreateSampleTokenMap(),
            instanceName,
            ColorGreen);
    }

    // shortcut: legacy MVP overload kept until Issue 05/06 migrates callers
    /// <summary>
    /// Creates a sample Discord webhook payload used to verify webhook delivery.
    /// </summary>
    /// <returns>Formatted test notification payload.</returns>
    public static DiscordWebhookPayload TestNotification() =>
        BuildPayload(
            "ShokoDenDen Test Notification",
            ColorBlue,
            description: "Your Discord webhook is configured and working.");

    private static NotificationEnvelope RenderTemplatedEnvelope(
        NotificationTemplate template,
        IReadOnlyDictionary<string, string?> tokens,
        string? instanceName,
        int fallbackColor,
        IImage? posterImage = null,
        IImage? backdropImage = null)
    {
        var attachments = new List<EmbedAttachment>(2);

        string? TryAttach(bool enabled, IImage? image, EmbedAttachmentRole role, string baseName)
        {
            if (!enabled || !IsAvailableImage(image))
                return null;

            var attachment = CreateAttachment(image!, role, baseName);
            attachments.Add(attachment);
            return $"attachment://{attachment.FileName}";
        }

        var context = new DiscordEmbedContext(
            AuthorName: ResolveAuthorName(instanceName),
            FooterText: DefaultInstanceName,
            ThumbnailUrl: TryAttach(template.ShowPoster, posterImage, EmbedAttachmentRole.Thumbnail, "poster"),
            ImageUrl: TryAttach(template.ShowBackdrop, backdropImage, EmbedAttachmentRole.Image, "backdrop"),
            FallbackColor: fallbackColor,
            Timestamp: DateTimeOffset.UtcNow);

        var embed = TemplateRenderer.Render(template, tokens, context);
        return new NotificationEnvelope(new DiscordWebhookPayload { Embeds = [embed] }, attachments);
    }

    private static bool IsAvailableImage(IImage? image) =>
        image is { IsAvailable: true } && !string.IsNullOrWhiteSpace(image.LocalPath);

    private static EmbedAttachment CreateAttachment(IImage image, EmbedAttachmentRole role, string baseName)
    {
        var rawExtension = Path.GetExtension(image.LocalPath).TrimStart('.').ToLowerInvariant();
        var extension = !string.IsNullOrEmpty(rawExtension) && rawExtension.All(char.IsAsciiLetterOrDigit)
            ? rawExtension
            : MapContentTypeToExtension(image.ContentType);

        var rawContentType = image.ContentType?.Trim();
        var contentType = !string.IsNullOrWhiteSpace(rawContentType)
            && !string.Equals(rawContentType, "application/octet-stream", StringComparison.OrdinalIgnoreCase)
            ? rawContentType
            : MapExtensionToContentType(extension);

        return new EmbedAttachment(role, $"{baseName}.{extension}", image.LocalPath, contentType);
    }

    private static string MapContentTypeToExtension(string? contentType) =>
        contentType?.Trim().ToLowerInvariant() switch
        {
            "image/png" => "png",
            "image/webp" => "webp",
            "image/gif" => "gif",
            _ => "jpg",
        };

    private static string MapExtensionToContentType(string extension) =>
        extension switch
        {
            "jpg" or "jpeg" => "image/jpeg",
            "png" => "image/png",
            "webp" => "image/webp",
            "gif" => "image/gif",
            _ => "application/octet-stream",
        };

    private static string ResolveAuthorName(string? instanceName)
    {
        if (string.IsNullOrWhiteSpace(instanceName))
            return DefaultInstanceName;

        var trimmed = instanceName.Trim();
        return trimmed.Length <= MaxAuthorNameLength
            ? trimmed
            : string.Concat(trimmed.AsSpan(0, MaxAuthorNameLength - 3), "...");
    }

    private static NotificationEnvelope BuildEnvelope(
        string title,
        int color,
        string? instanceName = null,
        string? description = null,
        IReadOnlyList<DiscordEmbedField>? fields = null)
    {
        var payload = new DiscordWebhookPayload
        {
            Embeds =
            [
                new DiscordEmbed
                {
                    Title = title,
                    Description = description,
                    Color = color,
                    Author = new DiscordEmbedAuthor { Name = ResolveAuthorName(instanceName) },
                    Fields = fields is { Count: > 0 } ? fields : null,
                    Footer = DefaultFooter,
                    Timestamp = DateTimeOffset.UtcNow,
                },
            ],
        };

        return new NotificationEnvelope(payload);
    }

    private static DiscordWebhookPayload BuildPayload(
        string title,
        int color,
        string? description = null,
        IReadOnlyList<DiscordEmbedField>? fields = null) =>
        BuildEnvelope(title, color, description: description, fields: fields).Payload;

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

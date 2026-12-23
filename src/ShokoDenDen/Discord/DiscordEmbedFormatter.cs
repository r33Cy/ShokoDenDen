using System.Globalization;
using Shoko.Abstractions.Metadata;
using Shoko.Abstractions.Metadata.Enums;
using Shoko.Abstractions.Metadata.Events;
using Shoko.Abstractions.Metadata.Image;
using Shoko.Abstractions.Metadata.Services;
using Shoko.Abstractions.Metadata.Shoko;
using Shoko.Abstractions.Video;
using Shoko.Abstractions.Video.Events;
using Shoko.Abstractions.Video.Services;
using ShokoDenDen.Notifications;
using ShokoDenDen.Templates;

namespace ShokoDenDen.Discord;

/// <summary>
/// Pure static mapper converting Shoko Server events into Discord Webhook Rich Embed payloads.
/// </summary>
public static class DiscordEmbedFormatter
{
    private const string DefaultInstanceName = "ShokoDenDen";
    internal const string DefaultAuthorIconUrl = "https://raw.githubusercontent.com/r33Cy/ShokoDenDen/main/assets/logo.png";

    /// <summary>
    /// Batch key for <c>VideoFileDeleted</c> events where another copy of the video remains in the library.
    /// </summary>
    internal const string DuplicateFileRemovedEventName = "DuplicateFileRemoved";

    internal const int ColorGreen = 0x57F287;
    internal const int ColorRed = 0xED4245;
    internal const int ColorBlue = 0x5865F2;
    internal const int ColorYellow = 0xFEE75C;
    internal const int ColorOrange = 0xE67E22;

    /// <summary>
    /// Builds a platform-agnostic <see cref="RenderedNotification"/> for a <see cref="IVideoService.VideoFileDetected"/> event.
    /// </summary>
    /// <param name="e">Video file detected event arguments.</param>
    /// <param name="instanceName">Optional custom author label (defaults to <c>ShokoDenDen</c>).</param>
    /// <returns>Platform-agnostic rendered notification.</returns>
    internal static RenderedNotification BuildVideoFileDetectedNotification(VideoFileDetectedEventArgs e, string? instanceName = null)
    {
        ArgumentNullException.ThrowIfNull(e);

        var fields = new List<NotificationField>();
        var fileName = TokenMapBuilder.FirstNonEmpty(Path.GetFileName(e.RelativePath), e.RelativePath);
        AddFieldIfNotEmpty(fields, "File", fileName);
        AddPathFieldIfDistinct(fields, e.RelativePath, fileName);
        AddFieldIfNotEmpty(fields, "Folder", e.ManagedFolder?.Name, inline: true);

        return BuildNotification(nameof(IVideoService.VideoFileDetected), "Video File Detected", ColorBlue, instanceName, fields);
    }

    /// <summary>
    /// Builds a platform-agnostic <see cref="RenderedNotification"/> for a <see cref="IVideoService.VideoFileHashed"/> event.
    /// </summary>
    /// <param name="e">Video file hashed event arguments.</param>
    /// <param name="instanceName">Optional custom author label (defaults to <c>ShokoDenDen</c>).</param>
    /// <returns>Platform-agnostic rendered notification.</returns>
    internal static RenderedNotification BuildVideoFileHashedNotification(VideoFileHashedEventArgs e, string? instanceName = null)
    {
        ArgumentNullException.ThrowIfNull(e);

        var fields = new List<NotificationField>();
        AddFieldIfNotEmpty(fields, "File", ResolveFileName(e.File, e.Video, e.RelativePath));

        var size = TokenMapBuilder.ResolveFileSize(e.File, e.Video);
        if (size > 0)
            AddFieldIfNotEmpty(fields, "Size", TokenMapBuilder.FormatFileSize(size), inline: true);

        AddFieldIfNotEmpty(fields, "ED2K", e.Video?.ED2K, inline: true);

        return BuildNotification(nameof(IVideoService.VideoFileHashed), "Video File Hashed", ColorBlue, instanceName, fields);
    }

    /// <summary>
    /// Builds a platform-agnostic <see cref="RenderedNotification"/> for a <see cref="IVideoService.VideoFileRelocated"/> event.
    /// </summary>
    /// <param name="e">Video file relocated event arguments.</param>
    /// <param name="instanceName">Optional custom author label (defaults to <c>ShokoDenDen</c>).</param>
    /// <returns>Platform-agnostic rendered notification.</returns>
    internal static RenderedNotification BuildVideoFileRelocatedNotification(VideoFileRelocatedEventArgs e, string? instanceName = null)
    {
        ArgumentNullException.ThrowIfNull(e);

        var fields = new List<NotificationField>();
        AddFieldIfNotEmpty(fields, "From", e.PreviousRelativePath);
        AddFieldIfNotEmpty(fields, "To", e.RelativePath);

        return BuildNotification(nameof(IVideoService.VideoFileRelocated), "Video File Relocated", ColorYellow, instanceName, fields);
    }

    /// <summary>
    /// Builds a platform-agnostic <see cref="RenderedNotification"/> for a <see cref="IVideoService.VideoFileDeleted"/> event.
    /// </summary>
    /// <param name="e">Video file deleted event arguments.</param>
    /// <param name="keptCopy">Another file of the same video that survives the delete (see <see cref="FindKeptCopy"/>), or <c>null</c> when the deleted file was the last copy.</param>
    /// <param name="instanceName">Optional custom author label (defaults to <c>ShokoDenDen</c>).</param>
    /// <returns>Platform-agnostic rendered notification.</returns>
    internal static RenderedNotification BuildVideoFileDeletedNotification(VideoFileEventArgs e, IVideoFile? keptCopy, string? instanceName = null)
    {
        ArgumentNullException.ThrowIfNull(e);

        var fields = new List<NotificationField>();
        var fileName = ResolveFileName(e.File, e.Video, e.RelativePath);
        AddFieldIfNotEmpty(fields, "File", fileName);

        if (keptCopy is null)
        {
            AddPathFieldIfDistinct(fields, e.RelativePath, fileName);
            return BuildNotification(nameof(IVideoService.VideoFileDeleted), "Video File Deleted", ColorRed, instanceName, fields);
        }

        AddFieldIfNotEmpty(fields, "Kept", TokenMapBuilder.FirstNonEmpty(keptCopy.RelativePath, keptCopy.FileName));
        var size = TokenMapBuilder.ResolveFileSize(e.File, e.Video);
        if (size > 0)
            AddFieldIfNotEmpty(fields, "Size", TokenMapBuilder.FormatFileSize(size), inline: true);

        return BuildNotification(DuplicateFileRemovedEventName, "Duplicate File Removed", ColorBlue, instanceName, fields);
    }

    /// <summary>
    /// Finds another file of the same video that survives a delete (Shoko raises <c>VideoFileDeleted</c> before removing the record).
    /// </summary>
    /// <param name="e">Video file event arguments.</param>
    /// <returns>The first other file of the video, or <c>null</c> when the deleted file was the last copy.</returns>
    internal static IVideoFile? FindKeptCopy(VideoFileEventArgs e) =>
        e.File is not null
            ? e.Video?.Files?.FirstOrDefault(file => file is not null && file.ID != e.File.ID)
            : null;

    /// <summary>
    /// Builds a platform-agnostic <see cref="RenderedNotification"/> for a debounced batch of video file events,
    /// failed release matches (<c>SearchCompleted</c>), or release deletions (<c>ReleaseDeleted</c>).
    /// </summary>
    /// <param name="eventName">Batch event name (for example <c>VideoFileHashed</c>, <c>SearchCompleted</c> or <c>ReleaseDeleted</c>).</param>
    /// <param name="items">Batched file snapshots; the <c>Files</c> field lists their names alphabetically.</param>
    /// <param name="instanceName">Optional custom author label (defaults to <c>ShokoDenDen</c>).</param>
    /// <returns>Platform-agnostic rendered notification.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="eventName"/> is not a supported batched event name.</exception>
    internal static RenderedNotification BuildVideoFilesBatchedNotification(
        string eventName,
        IReadOnlyList<FileEventBatchItem> items,
        string? instanceName = null)
    {
        ArgumentNullException.ThrowIfNull(eventName);
        ArgumentNullException.ThrowIfNull(items);
        if (items.Count == 0)
            throw new ArgumentException("At least one batched file is required.", nameof(items));

        var (title, color) = eventName switch
        {
            nameof(IVideoService.VideoFileDetected) => ("Video Files Detected", ColorBlue),
            nameof(IVideoService.VideoFileHashed) => ("Video Files Hashed", ColorBlue),
            nameof(IVideoService.VideoFileRelocated) => ("Video Files Relocated", ColorYellow),
            nameof(IVideoService.VideoFileDeleted) => ("Video Files Deleted", ColorRed),
            DuplicateFileRemovedEventName => ("Duplicate Files Removed", ColorBlue),
            nameof(IVideoReleaseService.SearchCompleted) => ("Manual Interaction Needed", ColorOrange),
            nameof(IVideoReleaseService.ReleaseDeleted) => ("Releases Deleted", ColorOrange),
            _ => throw new ArgumentOutOfRangeException(nameof(eventName), eventName, "Unsupported batched event name."),
        };

        var fields = new List<NotificationField>();
        var names = items
            .Where(item => !string.IsNullOrWhiteSpace(item.FileName))
            .Select(item => item.FileName!.Trim())
            .Order(StringComparer.InvariantCultureIgnoreCase)
            .ToList();
        AddFieldIfNotEmpty(fields, "Files", JoinNamesWithinFieldLimit(names));

        var totalSize = items.Where(item => item.FileSizeBytes > 0).Sum(item => item.FileSizeBytes);
        if (totalSize > 0)
            AddFieldIfNotEmpty(fields, "Total Size", TokenMapBuilder.FormatFileSize(totalSize), inline: true);

        if (eventName == DuplicateFileRemovedEventName)
        {
            var keptSuffix = items.Count == 1 ? "original still" : "originals still";
            AddFieldIfNotEmpty(fields, "Kept", $"{items.Count.ToString(CultureInfo.InvariantCulture)} {keptSuffix} in the library");
        }

        return BuildNotification(
            eventName,
            $"{title} ({items.Count.ToString(CultureInfo.InvariantCulture)})",
            color,
            instanceName,
            fields);
    }

    private static string JoinNamesWithinFieldLimit(IReadOnlyList<string> names)
    {
        var joined = string.Join('\n', names);
        if (joined.Length <= TemplateRenderer.MaxFieldValueLength)
            return joined;

        var builder = new System.Text.StringBuilder();
        var included = 0;
        while (included < names.Count)
        {
            var remainingAfter = names.Count - included - 1;
            var separatorLength = included == 0 ? 0 : 1;
            var projectedLength = builder.Length + separatorLength + names[included].Length
                + 1 + MoreLine(remainingAfter).Length;
            if (projectedLength > TemplateRenderer.MaxFieldValueLength)
                break;

            if (included > 0)
                builder.Append('\n');

            builder.Append(names[included]);
            included++;
        }

        if (included > 0)
            builder.Append('\n');

        return builder.Append(MoreLine(names.Count - included)).ToString();
    }

    private static string MoreLine(int hiddenCount) =>
        $"(+{hiddenCount.ToString(CultureInfo.InvariantCulture)} more)";

    /// <summary>
    /// Builds a platform-agnostic <see cref="RenderedNotification"/> for a <see cref="IVideoReleaseService.ReleaseDeleted"/> event.
    /// </summary>
    /// <param name="e">Release deleted event arguments (<see cref="VideoReleaseDeletedEventArgs.Video"/> may be <c>null</c>).</param>
    /// <param name="instanceName">Optional custom author label (defaults to <c>ShokoDenDen</c>).</param>
    /// <returns>Platform-agnostic rendered notification.</returns>
    internal static RenderedNotification BuildReleaseDeletedNotification(VideoReleaseDeletedEventArgs e, string? instanceName = null)
    {
        ArgumentNullException.ThrowIfNull(e);

        var fields = new List<NotificationField>();
        var primaryFile = TokenMapBuilder.ResolvePrimaryFile(e.Video);
        var fileName = ResolveFileName(primaryFile, e.Video) ?? e.ReleaseInfo?.OriginalFilename;
        AddFieldIfNotEmpty(fields, "File", fileName);
        AddPathFieldIfDistinct(fields, primaryFile?.RelativePath, fileName);
        AddFieldIfNotEmpty(fields, "ED2K", e.Video?.ED2K, inline: true);
        if (e.Video?.Size > 0)
            AddFieldIfNotEmpty(fields, "Size", TokenMapBuilder.FormatFileSize(e.Video.Size), inline: true);

        var group = e.ReleaseInfo?.Group;
        AddFieldIfNotEmpty(fields, "Release Group", TokenMapBuilder.FirstNonEmpty(group?.Name, group?.ShortName), inline: true);
        AddFieldIfNotEmpty(fields, "Provider", e.ReleaseInfo?.ProviderName, inline: true);
        AddFieldIfNotEmpty(fields, "Release URI", e.ReleaseInfo?.ReleaseURI);

        return BuildNotification(nameof(IVideoReleaseService.ReleaseDeleted), "Release Deleted", ColorOrange, instanceName, fields);
    }

    /// <summary>
    /// Builds a platform-agnostic <see cref="RenderedNotification"/> for a <see cref="IMetadataService.SeriesRemoved"/> event
    /// from snapshotted series metadata.
    /// </summary>
    /// <param name="resolvedSeriesTitle">Resolved series title (after any per-target language override).</param>
    /// <param name="seriesYear">Optional series air year.</param>
    /// <param name="seriesType">Series anime type.</param>
    /// <param name="shokoSeriesId">Local Shoko series ID (<c>0</c> when unavailable).</param>
    /// <param name="instanceName">Optional custom author label (defaults to <c>ShokoDenDen</c>).</param>
    /// <returns>Platform-agnostic rendered notification.</returns>
    internal static RenderedNotification BuildSeriesRemovedNotification(
        string? resolvedSeriesTitle,
        int? seriesYear,
        AnimeType seriesType,
        int shokoSeriesId,
        string? instanceName = null)
    {
        var fields = new List<NotificationField>();
        var title = resolvedSeriesTitle;
        if (!string.IsNullOrWhiteSpace(title) && seriesYear is { } year)
            title = $"{title.Trim()} ({year.ToString(CultureInfo.InvariantCulture)})";

        AddFieldIfNotEmpty(fields, "Series", title);
        if (seriesType != AnimeType.Unknown)
            AddFieldIfNotEmpty(fields, "Type", seriesType.ToString(), inline: true);

        if (shokoSeriesId > 0)
            AddFieldIfNotEmpty(fields, "Shoko Series ID", shokoSeriesId.ToString(CultureInfo.InvariantCulture), inline: true);

        var tokens = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["embed.status"] = "Series Removed",
        };
        if (!string.IsNullOrWhiteSpace(resolvedSeriesTitle))
            tokens["series.title"] = resolvedSeriesTitle.Trim();
        if (seriesYear is { } tokenYear)
            tokens["series.year"] = tokenYear.ToString(CultureInfo.InvariantCulture);

        return BuildNotification(nameof(IMetadataService.SeriesRemoved), "Series Removed", ColorRed, instanceName, fields, tokens);
    }

    /// <summary>
    /// Converts a platform-agnostic <see cref="RenderedNotification"/> into a Discord <see cref="NotificationEnvelope"/>,
    /// enforcing Discord embed limits with surrogate-safe UTF-16 truncation and resolving artwork references lazily.
    /// </summary>
    /// <param name="notification">Platform-agnostic rendered notification.</param>
    /// <param name="imageManager">Optional Shoko image manager used to resolve public remote artwork URLs.</param>
    /// <param name="fallbackInstanceName">Optional fallback author name when <see cref="RenderedNotification.AuthorName"/> is blank.</param>
    /// <returns>Notification envelope containing the mapped Discord payload and optional lazy artwork descriptors.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="notification"/> is <c>null</c>.</exception>
    public static NotificationEnvelope FromRenderedNotification(
        RenderedNotification notification,
        IImageManager? imageManager = null,
        string? fallbackInstanceName = null)
    {
        ArgumentNullException.ThrowIfNull(notification);

        var remaining = TemplateRenderer.MaxTotalEmbedCharacters;
        var title = TemplateRenderer.TakeFromBudget(
            string.IsNullOrWhiteSpace(notification.Title) ? null : notification.Title.Trim(),
            TemplateRenderer.MaxTitleLength,
            ref remaining);
        var authorName = TemplateRenderer.TakeFromBudget(
            RenderedNotification.ResolveAuthorName(notification.AuthorName, fallbackInstanceName),
            TemplateRenderer.MaxAuthorNameLength,
            ref remaining);
        var footerText = TemplateRenderer.TakeFromBudget(
            string.IsNullOrWhiteSpace(notification.FooterText) ? DefaultInstanceName : notification.FooterText.Trim(),
            TemplateRenderer.MaxFooterTextLength,
            ref remaining);
        var description = TemplateRenderer.TakeFromBudget(
            string.IsNullOrWhiteSpace(notification.Description) ? null : notification.Description.Trim(),
            TemplateRenderer.MaxDescriptionLength,
            ref remaining);
        var url = string.IsNullOrWhiteSpace(notification.Url) ? null : notification.Url.Trim();

        var fields = new List<DiscordEmbedField>();
        if (notification.Fields is not null)
        {
            foreach (var field in notification.Fields)
            {
                if (field is null)
                    continue;

                if (fields.Count >= TemplateRenderer.MaxFieldCount)
                    break;

                if (string.IsNullOrWhiteSpace(field.Name) || string.IsNullOrWhiteSpace(field.Value))
                    continue;

                var clampedName = TemplateRenderer.Truncate(field.Name.Trim(), TemplateRenderer.MaxFieldNameLength);
                if (string.IsNullOrWhiteSpace(clampedName) || remaining <= clampedName.Length)
                    break;

                var fieldRemaining = remaining - clampedName.Length;
                var clampedValue = TemplateRenderer.TakeFromBudget(
                    field.Value.Trim(),
                    TemplateRenderer.MaxFieldValueLength,
                    ref fieldRemaining);
                if (clampedValue is null)
                    break;

                remaining = fieldRemaining;
                fields.Add(new DiscordEmbedField
                {
                    Name = clampedName,
                    Value = clampedValue,
                    Inline = field.Inline,
                });
            }
        }

        var attachments = new List<EmbedAttachment>(2);
        var thumbnailUrl = ResolveImageMedia(notification.PosterImage, "poster", imageManager, attachments);
        var imageUrl = ResolveImageMedia(notification.BackdropImage, "backdrop", imageManager, attachments);

        var embed = new DiscordEmbed
        {
            Title = title,
            Url = url,
            Description = description,
            Color = notification.Color,
            Author = authorName is not null
                ? new DiscordEmbedAuthor
                {
                    Name = authorName,
                    IconUrl = DefaultAuthorIconUrl,
                }
                : null,
            Thumbnail = thumbnailUrl is not null ? new DiscordEmbedMedia { Url = thumbnailUrl } : null,
            Image = imageUrl is not null ? new DiscordEmbedMedia { Url = imageUrl } : null,
            Fields = fields.Count > 0 ? fields : null,
            Footer = footerText is not null ? new DiscordEmbedFooter { Text = footerText } : null,
            Timestamp = notification.Timestamp,
        };

        return new NotificationEnvelope(new DiscordWebhookPayload { Embeds = [embed] }, attachments);
    }

    private static string? ResolveImageMedia(
        IImage? image,
        string baseName,
        IImageManager? imageManager,
        List<EmbedAttachment> attachments)
    {
        if (image is null)
            return null;

        if (TryResolveRemoteImageUrl(image, imageManager) is { } remoteUrl)
            return remoteUrl;

        if (!IsAvailableImage(image))
            return null;

        var attachment = CreateAttachment(image, baseName);
        attachments.Add(attachment);
        return $"attachment://{attachment.FileName}";
    }

    internal static bool CanResolveImage(IImage? image, IImageManager? imageManager) =>
        image is not null && (TryResolveRemoteImageUrl(image, imageManager) is not null || IsAvailableImage(image));

    private static string? TryResolveRemoteImageUrl(IImage image, IImageManager? imageManager)
    {
        if (imageManager is null || image.Source is null || image.Source.IsLocal || string.IsNullOrWhiteSpace(image.ResourceID))
            return null;

        var template = imageManager.GetTemplateUrlForSource(image.Source);
        if (string.IsNullOrWhiteSpace(template))
            return null;

        try
        {
            var formatted = string.Format(CultureInfo.InvariantCulture, template, image.ResourceID.Trim());
            if (Uri.TryCreate(formatted, UriKind.Absolute, out var uri)
                && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
            {
                return uri.AbsoluteUri;
            }
        }
        catch (FormatException)
        {
            return null;
        }

        return null;
    }

    private static bool IsAvailableImage(IImage? image) =>
        image is { IsAvailable: true } && !string.IsNullOrWhiteSpace(image.LocalPath);

    private static EmbedAttachment CreateAttachment(IImage image, string baseName)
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

        return new EmbedAttachment($"{baseName}.{extension}", image.LocalPath, contentType);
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

    private static RenderedNotification BuildNotification(
        string eventType,
        string title,
        int color,
        string? instanceName,
        IReadOnlyList<NotificationField> fields,
        IReadOnlyDictionary<string, string?>? tokens = null) =>
        new()
        {
            EventType = eventType,
            Title = title,
            Color = color,
            AuthorName = RenderedNotification.ResolveAuthorName(instanceName),
            FooterText = DefaultInstanceName,
            Timestamp = DateTimeOffset.UtcNow,
            Fields = fields,
            Tokens = tokens ?? new Dictionary<string, string?>(StringComparer.Ordinal),
        };

    private static void AddPathFieldIfDistinct(
        List<NotificationField> fields,
        string? relativePath,
        string? fileName)
    {
        var trimmedPath = relativePath?.Trim().TrimStart('/', '\\');
        if (!string.IsNullOrWhiteSpace(trimmedPath)
            && !string.Equals(trimmedPath, fileName?.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            AddFieldIfNotEmpty(fields, "Path", relativePath);
        }
    }

    private static void AddFieldIfNotEmpty(
        List<NotificationField> fields,
        string name,
        string? value,
        bool inline = false)
    {
        if (string.IsNullOrWhiteSpace(value))
            return;

        fields.Add(new NotificationField(name, value.Trim(), inline));
    }

    internal static string? ResolveFileName(IVideoFile? file, IVideo? video, string? relativePath = null) =>
        TokenMapBuilder.FirstNonEmpty(
            file?.FileName,
            video?.Files?.FirstOrDefault()?.FileName,
            video?.EarliestKnownName,
            string.IsNullOrWhiteSpace(relativePath) ? null : Path.GetFileName(relativePath));
}

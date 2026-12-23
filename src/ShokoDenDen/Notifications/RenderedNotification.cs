using Shoko.Abstractions.Metadata.Image;

namespace ShokoDenDen.Notifications;

/// <summary>
/// A single structured key-value field within a <see cref="RenderedNotification"/>.
/// </summary>
/// <param name="Name">Field heading.</param>
/// <param name="Value">Field value.</param>
/// <param name="Inline">Whether the field may be laid out inline beside adjacent fields where supported.</param>
public sealed record NotificationField(string Name, string Value, bool Inline = false);

/// <summary>
/// Platform-agnostic rendered notification handed off to an <see cref="INotificationProvider"/> for delivery.
/// </summary>
public sealed record RenderedNotification
{
    /// <summary>
    /// Default author label used when neither target nor global instance name is configured.
    /// </summary>
    public const string DefaultInstanceName = "ShokoDenDen";

    /// <summary>
    /// Logical event identifier (for example <c>ReleaseSaved</c>, <c>EpisodesBatched</c>, or <c>SeriesAdded</c>).
    /// </summary>
    public required string EventType { get; init; }

    /// <summary>
    /// Rendered notification heading.
    /// </summary>
    public required string Title { get; init; }

    /// <summary>
    /// Optional rendered notification body text.
    /// </summary>
    public string? Description { get; init; }

    /// <summary>
    /// Optional clickable destination URL for the notification title.
    /// </summary>
    public string? Url { get; init; }

    /// <summary>
    /// RGB integer accent colour (for example <c>0x57F287</c>).
    /// </summary>
    public int Color { get; init; }

    /// <summary>
    /// Optional author header label resolved from target or global instance name.
    /// </summary>
    public string? AuthorName { get; init; }

    /// <summary>
    /// Optional footer text.
    /// </summary>
    public string? FooterText { get; init; }

    /// <summary>
    /// Optional UTC timestamp associated with the notification event.
    /// </summary>
    public DateTimeOffset? Timestamp { get; init; }

    /// <summary>
    /// Ordered structured fields displayed by rich notification providers.
    /// </summary>
    public IReadOnlyList<NotificationField> Fields { get; init; } = [];

    /// <summary>
    /// Optional lazy poster artwork reference resolved only at delivery time.
    /// </summary>
    public IImage? PosterImage { get; init; }

    /// <summary>
    /// Optional lazy backdrop artwork reference resolved only at delivery time.
    /// </summary>
    public IImage? BackdropImage { get; init; }

    /// <summary>
    /// Resolved token dictionary carried for downstream providers that format compact summaries.
    /// </summary>
    public IReadOnlyDictionary<string, string?> Tokens { get; init; } = new Dictionary<string, string?>();

    /// <summary>
    /// Resolves the notification author name using per-target override, global fallback, then <see cref="DefaultInstanceName"/>.
    /// </summary>
    /// <param name="targetInstanceName">Optional target-level instance name override.</param>
    /// <param name="globalInstanceName">Optional global instance name fallback.</param>
    /// <returns>Trimmed resolved author name.</returns>
    public static string ResolveAuthorName(string? targetInstanceName, string? globalInstanceName = null)
    {
        if (!string.IsNullOrWhiteSpace(targetInstanceName))
            return targetInstanceName.Trim();

        if (!string.IsNullOrWhiteSpace(globalInstanceName))
            return globalInstanceName.Trim();

        return DefaultInstanceName;
    }
}

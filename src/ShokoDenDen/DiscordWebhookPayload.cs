using System.Text.Json.Serialization;

namespace ShokoDenDen;

/// <summary>
/// Top-level payload sent to a Discord Webhook endpoint.
/// </summary>
public sealed class DiscordWebhookPayload
{
    /// <summary>
    /// Optional plain-text message content.
    /// </summary>
    [JsonPropertyName("content")]
    public string? Content { get; init; }

    /// <summary>
    /// Rich embeds attached to the webhook message.
    /// </summary>
    [JsonPropertyName("embeds")]
    public IReadOnlyList<DiscordEmbed>? Embeds { get; init; }
}

/// <summary>
/// Discord Rich Embed object.
/// </summary>
public sealed class DiscordEmbed
{
    /// <summary>
    /// Embed title.
    /// </summary>
    [JsonPropertyName("title")]
    public string? Title { get; init; }

    /// <summary>
    /// Embed description body.
    /// </summary>
    [JsonPropertyName("description")]
    public string? Description { get; init; }

    /// <summary>
    /// RGB colour code rendered on the left border of the embed.
    /// </summary>
    [JsonPropertyName("color")]
    public int? Color { get; init; }

    /// <summary>
    /// Structured key-value fields displayed inside the embed.
    /// </summary>
    [JsonPropertyName("fields")]
    public IReadOnlyList<DiscordEmbedField>? Fields { get; init; }

    /// <summary>
    /// Footer displayed at the bottom of the embed.
    /// </summary>
    [JsonPropertyName("footer")]
    public DiscordEmbedFooter? Footer { get; init; }

    /// <summary>
    /// ISO-8601 timestamp displayed in the embed footer.
    /// </summary>
    [JsonPropertyName("timestamp")]
    public DateTimeOffset? Timestamp { get; init; }
}

/// <summary>
/// Field entry inside a <see cref="DiscordEmbed"/>.
/// </summary>
public sealed class DiscordEmbedField
{
    /// <summary>
    /// Field heading.
    /// </summary>
    [JsonPropertyName("name")]
    public required string Name { get; init; }

    /// <summary>
    /// Field value.
    /// </summary>
    [JsonPropertyName("value")]
    public required string Value { get; init; }

    /// <summary>
    /// Whether this field should render inline beside adjacent fields.
    /// </summary>
    [JsonPropertyName("inline")]
    public bool Inline { get; init; }
}

/// <summary>
/// Footer metadata inside a <see cref="DiscordEmbed"/>.
/// </summary>
public sealed class DiscordEmbedFooter
{
    /// <summary>
    /// Footer text.
    /// </summary>
    [JsonPropertyName("text")]
    public required string Text { get; init; }
}

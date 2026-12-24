using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using Shoko.Abstractions.Metadata.Enums;

namespace ShokoDenDen.Configuration;

/// <summary>
/// Configuration for a named notification destination owning its provider settings, event toggles,
/// and optional title language overrides.
/// </summary>
public sealed class NotificationTargetConfiguration
{
    /// <summary>
    /// Stable identifier for this target (32-character lowercase hexadecimal GUID by default).
    /// </summary>
    [Key]
    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    /// <summary>
    /// Human-readable name displayed for this target in the settings UI and logs.
    /// </summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// Identifier of the <see cref="Notifications.INotificationProvider"/> responsible for delivering to this target.
    /// </summary>
    public string Type { get; set; } = "Discord";

    /// <summary>
    /// Whether this target receives notifications when subscribed events fire.
    /// </summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// Controls which Shoko Server events are routed to this target.
    /// </summary>
    public ShokoDenDenConfiguration.EnabledEventsConfiguration EnabledEvents { get; set; } = new();

    /// <summary>
    /// Optional series title language override (<c>null</c> follows Shoko Server's preference).
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public TitleLanguage? SeriesTitleLanguageOverride { get; set; }

    /// <summary>
    /// Optional episode title language override (<c>null</c> follows Shoko Server's preference).
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public TitleLanguage? EpisodeTitleLanguageOverride { get; set; }

    /// <summary>
    /// Optional author label override for this target (falls back to global instance name, then <c>ShokoDenDen</c>).
    /// </summary>
    public string? InstanceName { get; set; }

    /// <summary>
    /// Discord-specific target settings.
    /// </summary>
    public DiscordTargetSettings Discord { get; set; } = new();
}

/// <summary>
/// Provider-specific settings for a Discord webhook notification target.
/// </summary>
public sealed class DiscordTargetSettings
{
    /// <summary>
    /// HTTPS webhook URL from Discord (Server Settings → Integrations → Webhooks).
    /// </summary>
    [DataType(DataType.Password)]
    public string? WebhookUrl { get; set; }
}

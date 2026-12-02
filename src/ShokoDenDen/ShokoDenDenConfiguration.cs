using System.ComponentModel.DataAnnotations;
using Shoko.Abstractions.Config;

namespace ShokoDenDen;

/// <summary>
/// Configuration for the ShokoDenDen notification plugin.
/// </summary>
[Display(Name = "ShokoDenDen")]
public class ShokoDenDenConfiguration : IPluginConfiguration, IVisibleConfiguration
{
    /// <summary>
    /// Discord channel webhook URL used to send notifications.
    /// </summary>
    [Display(Name = "Discord Webhook URL", Description = "Discord channel webhook URL used to send notifications.")]
    [DataType(DataType.Password)]
    public string? DiscordWebhookUrl { get; set; }

    /// <summary>
    /// Controls which Shoko Server events trigger Discord notifications.
    /// </summary>
    [Display(Name = "Enabled Events", Description = "Choose which Shoko Server events trigger Discord notifications.")]
    public EnabledEventsConfiguration EnabledEvents { get; set; } = new();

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

using ShokoDenDen.Configuration;

namespace ShokoDenDen.Notifications;

/// <summary>
/// Platform-specific notification provider seam that validates target settings and delivers
/// <see cref="RenderedNotification"/> payloads.
/// </summary>
public interface INotificationProvider
{
    /// <summary>
    /// Stable provider identifier matched case-insensitively against <see cref="NotificationTargetConfiguration.Type"/>.
    /// </summary>
    string Id { get; }

    /// <summary>
    /// Human-readable provider name shown in the settings UI.
    /// </summary>
    string DisplayName { get; }

    /// <summary>
    /// Validates provider-specific settings for <paramref name="target"/> and records any field errors in <paramref name="errors"/>.
    /// </summary>
    /// <param name="target">Target configuration being validated.</param>
    /// <param name="propertyPrefix">Configuration path prefix for the target (for example <c>Targets[0]</c>).</param>
    /// <param name="errors">Error dictionary populated with keyed validation messages.</param>
    void Validate(
        NotificationTargetConfiguration target,
        string propertyPrefix,
        IDictionary<string, IReadOnlyList<string>> errors);

    /// <summary>
    /// Translates and delivers <paramref name="notification"/> to <paramref name="target"/> without throwing on transient delivery failures.
    /// </summary>
    /// <param name="target">Destination target configuration.</param>
    /// <param name="notification">Platform-agnostic rendered notification.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns><c>true</c> if the provider accepted the notification; otherwise <c>false</c>.</returns>
    Task<bool> SendAsync(
        NotificationTargetConfiguration target,
        RenderedNotification notification,
        CancellationToken cancellationToken = default);
}

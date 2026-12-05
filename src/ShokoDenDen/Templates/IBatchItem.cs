using ShokoDenDen.Discord;

namespace ShokoDenDen.Templates;

/// <summary>
/// An item that <see cref="ShokoDenDen.Services.NotificationBatcher{TItem}"/> can group and debounce.
/// </summary>
public interface IBatchItem
{
    /// <summary>
    /// Gets the key items are grouped by; items sharing a key are debounced into one batch (ordinal comparison).
    /// </summary>
    string BatchKey { get; }

    /// <summary>
    /// Gets the pre-built individual envelope emitted when the batch stays below the minimum batch size.
    /// </summary>
    NotificationEnvelope SingleEnvelope { get; }
}

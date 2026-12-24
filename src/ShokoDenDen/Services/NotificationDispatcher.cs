using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using ShokoDenDen.Configuration;
using ShokoDenDen.Notifications;

namespace ShokoDenDen.Services;

/// <summary>
/// Manages independent bounded FIFO delivery lanes keyed by target <see cref="NotificationTargetConfiguration.Id"/>
/// so slow, failing, or rate-limited targets never block other targets.
/// </summary>
public sealed class NotificationDispatcher : IDisposable
{
    /// <summary>
    /// Maximum number of queued notifications buffered per target lane before dropping new writes.
    /// </summary>
    public const int ChannelCapacity = 256;

    private readonly object _sync = new();
    private readonly Dictionary<string, INotificationProvider> _providers;
    private readonly Dictionary<string, TargetLane> _lanes = new(StringComparer.Ordinal);
    private readonly HashSet<Task> _retiringTasks = [];
    private readonly CancellationTokenSource _shutdownCts = new();
    private readonly ILogger<NotificationDispatcher> _logger;
    private bool _completed;
    private bool _disposed;

    /// <summary>
    /// Initialises a new instance of the <see cref="NotificationDispatcher"/> class.
    /// </summary>
    /// <param name="providers">Registered notification providers indexed case-insensitively by <see cref="INotificationProvider.Id"/>.</param>
    /// <param name="logger">Logger instance.</param>
    /// <exception cref="ArgumentNullException"><paramref name="providers"/> or <paramref name="logger"/> is <c>null</c>.</exception>
    public NotificationDispatcher(
        IEnumerable<INotificationProvider> providers,
        ILogger<NotificationDispatcher> logger)
    {
        ArgumentNullException.ThrowIfNull(providers);
        ArgumentNullException.ThrowIfNull(logger);

        _providers = new Dictionary<string, INotificationProvider>(StringComparer.OrdinalIgnoreCase);
        foreach (var provider in providers)
        {
            if (provider is not null && !string.IsNullOrWhiteSpace(provider.Id))
                _providers[provider.Id.Trim()] = provider;
        }

        _logger = logger;
    }

    /// <summary>
    /// Gets the number of currently active per-target delivery lanes (used for diagnostics and tests).
    /// </summary>
    internal int ActiveLaneCount
    {
        get
        {
            lock (_sync)
                return _lanes.Count;
        }
    }

    /// <summary>
    /// Returns <c>true</c> if <paramref name="target"/> has a non-blank id and passes validation for its registered provider
    /// (or has an unregistered provider type so the dispatcher can still log the unknown-provider warning).
    /// </summary>
    /// <param name="target">Target configuration to check.</param>
    /// <returns><c>true</c> when the target should be batched and enqueued; otherwise <c>false</c>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="target"/> is <c>null</c>.</exception>
    internal bool IsTargetDeliverable(NotificationTargetConfiguration target)
    {
        ArgumentNullException.ThrowIfNull(target);

        if (string.IsNullOrWhiteSpace(target.Id))
            return false;

        if (!_providers.TryGetValue((target.Type ?? string.Empty).Trim(), out var provider))
            return true;

        var errors = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        provider.Validate(target, string.Empty, errors);
        return errors.Count == 0;
    }

    /// <summary>
    /// Enqueues a <paramref name="notification"/> onto the dedicated FIFO lane for <paramref name="target"/>.
    /// </summary>
    /// <param name="target">Destination target configuration.</param>
    /// <param name="notification">Rendered platform-agnostic notification.</param>
    /// <returns><c>true</c> if the notification was accepted into the lane; otherwise <c>false</c>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="target"/> or <paramref name="notification"/> is <c>null</c>.</exception>
    public bool Enqueue(NotificationTargetConfiguration target, RenderedNotification notification)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(notification);

        if (string.IsNullOrWhiteSpace(target.Id))
        {
            _logger.LogWarning("Cannot enqueue notification for target '{TargetName}' with a blank Id.", target.Name);
            return false;
        }

        TargetLane lane;
        lock (_sync)
        {
            if (_completed || _disposed)
                return false;

            if (!_lanes.TryGetValue(target.Id, out lane!))
            {
                lane = new TargetLane(target.Id, target.Name, this);
                _lanes[target.Id] = lane;
                lane.Start(_shutdownCts.Token);
            }
            else
            {
                lane.UpdateDisplayName(target.Name);
            }
        }

        return lane.Channel.Writer.TryWrite(new TargetDeliveryItem(target, notification));
    }

    /// <summary>
    /// Reconciles active lanes against <paramref name="targets"/>, completing and removing lanes for deleted or disabled targets.
    /// </summary>
    /// <param name="targets">Current configured targets.</param>
    public void ReconcileLanes(IReadOnlyCollection<NotificationTargetConfiguration>? targets)
    {
        HashSet<string>? activeIds = null;
        if (targets is { Count: > 0 })
        {
            activeIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (var target in targets)
            {
                if (target is { Enabled: true } && !string.IsNullOrWhiteSpace(target.Id))
                    activeIds.Add(target.Id);
            }
        }

        List<TargetLane>? removedLanes = null;
        lock (_sync)
        {
            if (_completed || _disposed || _lanes.Count == 0)
                return;

            foreach (var (id, lane) in _lanes)
            {
                if (activeIds is not null && activeIds.Contains(id))
                    continue;

                removedLanes ??= [];
                removedLanes.Add(lane);
            }

            if (removedLanes is null)
                return;

            foreach (var lane in removedLanes)
            {
                _lanes.Remove(lane.TargetId);
                if (lane.WorkerTask is { IsCompleted: false } task)
                    _retiringTasks.Add(task);
            }
        }

        foreach (var lane in removedLanes)
        {
            lane.Channel.Writer.TryComplete();
            TrackRetiringTask(lane.WorkerTask);
        }
    }

    /// <summary>
    /// Completes all target channels and waits up to <paramref name="timeout"/> for queued notifications to drain.
    /// </summary>
    /// <param name="timeout">Maximum duration to wait for delivery lanes to finish draining.</param>
    /// <param name="cancellationToken">Optional cancellation token.</param>
    public async Task CompleteAndDrainAsync(TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        List<Task> tasks = [];
        List<TargetLane> lanesToComplete;

        lock (_sync)
        {
            _completed = true;
            lanesToComplete = [.. _lanes.Values];
            _lanes.Clear();

            foreach (var lane in lanesToComplete)
            {
                if (lane.WorkerTask is not null)
                    tasks.Add(lane.WorkerTask);
            }

            tasks.AddRange(_retiringTasks);
            _retiringTasks.Clear();
        }

        foreach (var lane in lanesToComplete)
            lane.Channel.Writer.TryComplete();

        if (tasks.Count == 0)
            return;

        var allCompleted = Task.WhenAll(tasks);
        var finished = await Task.WhenAny(allCompleted, Task.Delay(timeout, cancellationToken)).ConfigureAwait(false);
        if (!ReferenceEquals(finished, allCompleted))
        {
            _logger.LogWarning(
                "Timed out waiting {TimeoutSeconds}s for notification delivery lanes to drain; cancelling remaining work.",
                timeout.TotalSeconds);
            await _shutdownCts.CancelAsync().ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        List<TargetLane> lanesToComplete;
        lock (_sync)
        {
            if (_disposed)
                return;

            _disposed = true;
            _completed = true;
            lanesToComplete = [.. _lanes.Values];
            _lanes.Clear();
            _retiringTasks.Clear();
        }

        _shutdownCts.Cancel();
        foreach (var lane in lanesToComplete)
            lane.Channel.Writer.TryComplete();
        _shutdownCts.Dispose();
    }

    private void TrackRetiringTask(Task? task)
    {
        if (task is null)
            return;

        _ = task.ContinueWith(
            completed =>
            {
                lock (_sync)
                    _retiringTasks.Remove(completed);
            },
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    private async Task RunLaneAsync(TargetLane lane, CancellationToken shutdownToken)
    {
        try
        {
            await foreach (var item in lane.Channel.Reader.ReadAllAsync(shutdownToken).ConfigureAwait(false))
            {
                if (!_providers.TryGetValue((item.Target.Type ?? string.Empty).Trim(), out var provider))
                {
                    _logger.LogWarning(
                        "No notification provider registered for type '{ProviderType}' (target '{TargetName}', id '{TargetId}').",
                        item.Target.Type,
                        item.Target.Name,
                        lane.TargetId);
                }
                else
                {
                    try
                    {
                        await provider.SendAsync(item.Target, item.Notification, shutdownToken).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (shutdownToken.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(
                            ex,
                            "Unhandled error while delivering {EventType} notification to target '{TargetName}' (id '{TargetId}', provider '{ProviderType}').",
                            item.Notification.EventType,
                            item.Target.Name,
                            lane.TargetId,
                            provider.Id);
                    }
                }

                if (lane.Channel.Reader.Count == 0)
                    lane.ReportDroppedNotifications(_logger);
            }
        }
        catch (OperationCanceledException) when (shutdownToken.IsCancellationRequested)
        {
        }
        finally
        {
            lane.ReportDroppedNotifications(_logger);
        }
    }

    private readonly record struct TargetDeliveryItem(NotificationTargetConfiguration Target, RenderedNotification Notification);

    private sealed class TargetLane
    {
        private readonly NotificationDispatcher _owner;
        private string _displayName;
        private int _droppedNotifications;

        public TargetLane(string targetId, string displayName, NotificationDispatcher owner)
        {
            TargetId = targetId;
            _displayName = displayName;
            _owner = owner;
            Channel = System.Threading.Channels.Channel.CreateBounded<TargetDeliveryItem>(
                new BoundedChannelOptions(ChannelCapacity)
                {
                    FullMode = BoundedChannelFullMode.DropWrite,
                    SingleReader = true,
                    SingleWriter = false,
                },
                OnDropped);
        }

        public string TargetId { get; }

        public Channel<TargetDeliveryItem> Channel { get; }

        public Task? WorkerTask { get; private set; }

        public void UpdateDisplayName(string displayName) =>
            Volatile.Write(ref _displayName, displayName);

        public void Start(CancellationToken shutdownToken) =>
            WorkerTask = Task.Run(() => _owner.RunLaneAsync(this, shutdownToken), CancellationToken.None);

        public void ReportDroppedNotifications(ILogger logger)
        {
            var dropped = Interlocked.Exchange(ref _droppedNotifications, 0);
            if (dropped > 0)
            {
                logger.LogWarning(
                    "Dropped {Count} notifications for target '{TargetName}' (id '{TargetId}') while its queue was full.",
                    dropped,
                    Volatile.Read(ref _displayName),
                    TargetId);
            }
        }

        private void OnDropped(TargetDeliveryItem item)
        {
            if (Interlocked.Increment(ref _droppedNotifications) == 1)
            {
                _owner._logger.LogWarning(
                    "Notification queue for target '{TargetName}' (id '{TargetId}') is full (capacity {Capacity}); dropping new notifications until it drains.",
                    item.Target.Name,
                    TargetId,
                    ChannelCapacity);
            }
        }
    }
}

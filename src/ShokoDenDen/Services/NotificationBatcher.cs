using Microsoft.Extensions.Logging;
using ShokoDenDen.Configuration;
using ShokoDenDen.Templates;

namespace ShokoDenDen.Services;

/// <summary>
/// Per-key debounced notification batcher backed by <see cref="TimeProvider"/> for deterministic scheduling.
/// </summary>
public sealed class NotificationBatcher<TItem> : IDisposable
    where TItem : IBatchItem
{
    /// <summary>
    /// Hard safety ceiling on items accumulated in a single batch before forcing an immediate flush.
    /// </summary>
    public const int MaxBatchSize = 50;

    private readonly object _sync = new();
    private readonly Dictionary<string, Batch> _batches = new(StringComparer.Ordinal);
    private readonly Action<TItem> _onSingle;
    private readonly Action<IReadOnlyList<TItem>> _onBatch;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger? _logger;
    private int _inFlightEmits;
    private bool _disposed;

    /// <summary>
    /// Initialises a new instance of the <see cref="NotificationBatcher{TItem}"/> class.
    /// </summary>
    /// <param name="onSingle">Callback invoked outside locks for each item when a batch flushes below <c>MinimumBatchSize</c>.</param>
    /// <param name="onBatch">Callback invoked outside locks when a batch flushes at or above <c>MinimumBatchSize</c>.</param>
    /// <param name="timeProvider">Time provider for debounce and max-wait timers (defaults to <see cref="TimeProvider.System"/>).</param>
    /// <param name="logger">Optional logger.</param>
    /// <exception cref="ArgumentNullException"><paramref name="onSingle"/> or <paramref name="onBatch"/> is <c>null</c>.</exception>
    public NotificationBatcher(
        Action<TItem> onSingle,
        Action<IReadOnlyList<TItem>> onBatch,
        TimeProvider? timeProvider = null,
        ILogger? logger = null)
    {
        ArgumentNullException.ThrowIfNull(onSingle);
        ArgumentNullException.ThrowIfNull(onBatch);

        _onSingle = onSingle;
        _onBatch = onBatch;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _logger = logger;
    }

    /// <summary>
    /// Enqueues an item into the batch for its <see cref="IBatchItem.BatchKey"/>, resetting the debounce deadline up to <c>MaxWaitSeconds</c>.
    /// </summary>
    /// <param name="item">Item to batch.</param>
    /// <param name="settings">Active batching configuration.</param>
    /// <exception cref="ArgumentNullException"><paramref name="item"/> or <paramref name="settings"/> is <c>null</c>.</exception>
    public void Add(TItem item, ShokoDenDenConfiguration.BatchingConfiguration settings)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(settings);

        var windowSeconds = Math.Clamp(settings.WindowSeconds, 5, 300);
        var maxWaitSeconds = Math.Clamp(Math.Max(settings.MaxWaitSeconds, windowSeconds), 5, 600);
        var minimumBatchSize = Math.Clamp(settings.MinimumBatchSize, 2, MaxBatchSize);

        Batch? batchToFlush = null;

        lock (_sync)
        {
            if (_disposed)
                return;

            var now = _timeProvider.GetUtcNow();
            if (!_batches.TryGetValue(item.BatchKey, out var batch))
            {
                batch = new Batch(item.BatchKey, now + TimeSpan.FromSeconds(maxWaitSeconds));
                _batches[item.BatchKey] = batch;
            }

            batch.Items.Add(item);
            batch.MinimumBatchSize = minimumBatchSize;

            if (batch.Items.Count >= MaxBatchSize)
            {
                _batches.Remove(item.BatchKey);
                batch.DisposeTimer();
                _inFlightEmits++;
                batchToFlush = batch;
            }
            else
            {
                var debounceDeadline = now + TimeSpan.FromSeconds(windowSeconds);
                batch.NextDeadline = debounceDeadline <= batch.MaxWaitDeadline
                    ? debounceDeadline
                    : batch.MaxWaitDeadline;

                var delay = batch.NextDeadline - now;
                if (delay <= TimeSpan.Zero)
                {
                    _batches.Remove(item.BatchKey);
                    batch.DisposeTimer();
                    _inFlightEmits++;
                    batchToFlush = batch;
                }
                else if (batch.Timer is null)
                {
                    batch.Timer = _timeProvider.CreateTimer(OnTimerFired, batch, delay, Timeout.InfiniteTimeSpan);
                }
                else
                {
                    batch.Timer.Change(delay, Timeout.InfiniteTimeSpan);
                }
            }
        }

        if (batchToFlush is not null)
            EmitBatch(batchToFlush);
    }

    /// <summary>
    /// Flushes all currently buffered batches immediately and waits for any in-flight timer flushes to finish.
    /// </summary>
    public void FlushAll()
    {
        List<Batch> pending;

        lock (_sync)
        {
            if (_batches.Count == 0)
            {
                while (_inFlightEmits > 0)
                    Monitor.Wait(_sync);

                return;
            }

            pending = [.. _batches.Values];
            _batches.Clear();
            _inFlightEmits += pending.Count;

            foreach (var batch in pending)
                batch.DisposeTimer();
        }

        foreach (var batch in pending)
            EmitBatch(batch);

        lock (_sync)
        {
            while (_inFlightEmits > 0)
                Monitor.Wait(_sync);
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed)
                return;

            _disposed = true;
            foreach (var batch in _batches.Values)
                batch.DisposeTimer();
            _batches.Clear();
        }
    }

    private void OnTimerFired(object? state)
    {
        if (state is not Batch batch)
            return;

        lock (_sync)
        {
            if (_disposed
                || !_batches.TryGetValue(batch.Key, out var current)
                || !ReferenceEquals(current, batch))
            {
                return;
            }

            var remaining = batch.NextDeadline - _timeProvider.GetUtcNow();
            if (remaining > TimeSpan.Zero)
            {
                batch.Timer?.Change(remaining, Timeout.InfiniteTimeSpan);
                return;
            }

            _batches.Remove(batch.Key);
            batch.DisposeTimer();
            _inFlightEmits++;
        }

        EmitBatch(batch);
    }

    private void EmitBatch(Batch batch)
    {
        try
        {
            if (batch.Items.Count < batch.MinimumBatchSize)
            {
                foreach (var item in batch.Items)
                    _onSingle(item);
                return;
            }

            _onBatch(batch.Items);
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "Unhandled error while flushing notification batch for key {BatchKey}.", batch.Key);
        }
        finally
        {
            lock (_sync)
            {
                _inFlightEmits--;
                if (_inFlightEmits == 0)
                    Monitor.PulseAll(_sync);
            }
        }
    }

    private sealed class Batch(string key, DateTimeOffset maxWaitDeadline)
    {
        public string Key { get; } = key;
        public DateTimeOffset MaxWaitDeadline { get; } = maxWaitDeadline;
        public DateTimeOffset NextDeadline { get; set; }
        public int MinimumBatchSize { get; set; } = 2;
        public List<TItem> Items { get; } = [];
        public ITimer? Timer { get; set; }

        public void DisposeTimer()
        {
            Timer?.Dispose();
            Timer = null;
        }
    }
}

using Microsoft.Extensions.Logging;
using ShokoDenDen.Configuration;
using ShokoDenDen.Discord;
using ShokoDenDen.Templates;

namespace ShokoDenDen.Services;

/// <summary>
/// Per-series debounced episode batcher backed by <see cref="TimeProvider"/> for deterministic scheduling.
/// </summary>
public sealed class NotificationBatcher : IDisposable
{
    /// <summary>
    /// Hard safety ceiling on items accumulated in a single batch before forcing an immediate flush.
    /// </summary>
    public const int MaxBatchSize = 50;

    private readonly object _sync = new();
    private readonly Dictionary<int, SeriesBatch> _batches = [];
    private readonly Action<NotificationEnvelope> _emit;
    private readonly Func<IReadOnlyList<EpisodeBatchItem>, NotificationEnvelope> _formatBatch;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger? _logger;
    private int _inFlightEmits;
    private bool _disposed;

    /// <summary>
    /// Initializes a new instance of the <see cref="NotificationBatcher"/> class.
    /// </summary>
    /// <param name="emit">Callback invoked outside locks to emit each resulting <see cref="NotificationEnvelope"/>.</param>
    /// <param name="formatBatch">Formatter invoked when a batch reaches <c>MinimumBatchSize</c>.</param>
    /// <param name="timeProvider">Time provider for debounce and max-wait timers (defaults to <see cref="TimeProvider.System"/>).</param>
    /// <param name="logger">Optional logger.</param>
    public NotificationBatcher(
        Action<NotificationEnvelope> emit,
        Func<IReadOnlyList<EpisodeBatchItem>, NotificationEnvelope> formatBatch,
        TimeProvider? timeProvider = null,
        ILogger? logger = null)
    {
        ArgumentNullException.ThrowIfNull(emit);
        ArgumentNullException.ThrowIfNull(formatBatch);

        _emit = emit;
        _formatBatch = formatBatch;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _logger = logger;
    }

    /// <summary>
    /// Enqueues an episode snapshot into the series batch, resetting the debounce deadline up to <c>MaxWaitSeconds</c>.
    /// </summary>
    /// <param name="item">Episode snapshot to batch.</param>
    /// <param name="settings">Active batching configuration.</param>
    public void Add(EpisodeBatchItem item, ShokoDenDenConfiguration.BatchingConfiguration settings)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(settings);

        var windowSeconds = Math.Clamp(settings.WindowSeconds, 5, 300);
        var maxWaitSeconds = Math.Clamp(Math.Max(settings.MaxWaitSeconds, windowSeconds), 5, 600);
        var minimumBatchSize = Math.Clamp(settings.MinimumBatchSize, 2, MaxBatchSize);

        SeriesBatch? batchToFlush = null;

        lock (_sync)
        {
            if (_disposed)
                return;

            var now = _timeProvider.GetUtcNow();
            if (!_batches.TryGetValue(item.SeriesId, out var batch))
            {
                batch = new SeriesBatch(item.SeriesId, now + TimeSpan.FromSeconds(maxWaitSeconds));
                _batches[item.SeriesId] = batch;
            }

            batch.Items.Add(item);
            batch.MinimumBatchSize = minimumBatchSize;

            if (batch.Items.Count >= MaxBatchSize)
            {
                _batches.Remove(item.SeriesId);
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
                    _batches.Remove(item.SeriesId);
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
    /// Flushes all currently buffered series batches immediately and waits for any in-flight timer flushes to finish.
    /// </summary>
    /// <returns>Number of series batches flushed or drained.</returns>
    public int FlushAll()
    {
        List<SeriesBatch> pending;
        int inFlightAtEntry;

        lock (_sync)
        {
            inFlightAtEntry = _inFlightEmits;
            if (_batches.Count == 0)
            {
                while (_inFlightEmits > 0)
                    Monitor.Wait(_sync);

                return inFlightAtEntry;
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

        return pending.Count + inFlightAtEntry;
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
        if (state is not SeriesBatch batch)
            return;

        lock (_sync)
        {
            if (_disposed
                || !_batches.TryGetValue(batch.SeriesId, out var current)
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

            _batches.Remove(batch.SeriesId);
            batch.DisposeTimer();
            _inFlightEmits++;
        }

        EmitBatch(batch);
    }

    private void EmitBatch(SeriesBatch batch)
    {
        try
        {
            if (batch.Items.Count < batch.MinimumBatchSize)
            {
                foreach (var item in batch.Items)
                    _emit(item.SingleEnvelope);
                return;
            }

            var envelope = _formatBatch(batch.Items);
            _emit(envelope);
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "Unhandled error while flushing episode batch for series {SeriesId}.", batch.SeriesId);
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

    private sealed class SeriesBatch(int seriesId, DateTimeOffset maxWaitDeadline)
    {
        public int SeriesId { get; } = seriesId;
        public DateTimeOffset MaxWaitDeadline { get; } = maxWaitDeadline;
        public DateTimeOffset NextDeadline { get; set; }
        public int MinimumBatchSize { get; set; } = 2;
        public List<EpisodeBatchItem> Items { get; } = [];
        public ITimer? Timer { get; set; }

        public void DisposeTimer()
        {
            Timer?.Dispose();
            Timer = null;
        }
    }
}

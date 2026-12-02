using System.Threading.Channels;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Shoko.Abstractions.Metadata.Events;
using Shoko.Abstractions.Metadata.Services;
using Shoko.Abstractions.Metadata.Shoko;
using Shoko.Abstractions.Video.Events;
using Shoko.Abstractions.Video.Services;

namespace ShokoDenDen;

/// <summary>
/// Subscribes to Shoko Server lifecycle and matching events and drains queued notifications sequentially.
/// </summary>
public sealed class EventSubscriberService : BackgroundService
{
    private const int ChannelCapacity = 256;

    private readonly IVideoService _videoService;
    private readonly IVideoReleaseService _videoReleaseService;
    private readonly IMetadataService _metadataService;
    private readonly ILogger<EventSubscriberService> _logger;
    private readonly Channel<string> _channel;

    /// <summary>
    /// Initializes a new instance of the <see cref="EventSubscriberService"/> class.
    /// </summary>
    /// <param name="videoService">Shoko video file service.</param>
    /// <param name="videoReleaseService">Shoko video release matching service.</param>
    /// <param name="metadataService">Shoko metadata service.</param>
    /// <param name="logger">Logger instance.</param>
    public EventSubscriberService(
        IVideoService videoService,
        IVideoReleaseService videoReleaseService,
        IMetadataService metadataService,
        ILogger<EventSubscriberService> logger)
    {
        ArgumentNullException.ThrowIfNull(videoService);
        ArgumentNullException.ThrowIfNull(videoReleaseService);
        ArgumentNullException.ThrowIfNull(metadataService);
        ArgumentNullException.ThrowIfNull(logger);

        _videoService = videoService;
        _videoReleaseService = videoReleaseService;
        _metadataService = metadataService;
        _logger = logger;
        _channel = Channel.CreateBounded<string>(
            new BoundedChannelOptions(ChannelCapacity)
            {
                FullMode = BoundedChannelFullMode.DropWrite,
                SingleReader = true,
                SingleWriter = false,
            },
            OnNotificationDropped);
    }

    /// <inheritdoc />
    public override Task StartAsync(CancellationToken cancellationToken)
    {
        // Attach handlers without touching the database; StartAsync runs before DB open in Shoko v6.
        _videoReleaseService.ReleaseSaved += OnReleaseSaved;
        _videoReleaseService.SearchCompleted += OnSearchCompleted;
        _videoService.VideoFileDetected += OnVideoFileDetected;
        _videoService.VideoFileHashed += OnVideoFileHashed;
        _videoService.VideoFileRelocated += OnVideoFileRelocated;
        _videoService.VideoFileDeleted += OnVideoFileDeleted;
        _metadataService.SeriesAdded += OnSeriesAdded;

        return base.StartAsync(cancellationToken);
    }

    /// <inheritdoc />
    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        _videoReleaseService.ReleaseSaved -= OnReleaseSaved;
        _videoReleaseService.SearchCompleted -= OnSearchCompleted;
        _videoService.VideoFileDetected -= OnVideoFileDetected;
        _videoService.VideoFileHashed -= OnVideoFileHashed;
        _videoService.VideoFileRelocated -= OnVideoFileRelocated;
        _videoService.VideoFileDeleted -= OnVideoFileDeleted;
        _metadataService.SeriesAdded -= OnSeriesAdded;

        _channel.Writer.TryComplete();

        await base.StopAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await foreach (var notification in _channel.Reader.ReadAllAsync(stoppingToken).ConfigureAwait(false))
            {
                _logger.LogInformation("Processing notification: {Notification}", notification);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    private void OnReleaseSaved(object? sender, VideoReleaseSavedEventArgs e) =>
        EnqueueSafely(nameof(IVideoReleaseService.ReleaseSaved), "ReleaseSaved", e);

    private void OnSearchCompleted(object? sender, VideoReleaseSearchCompletedEventArgs e) =>
        HandleSafely(nameof(IVideoReleaseService.SearchCompleted), () =>
        {
            ArgumentNullException.ThrowIfNull(e);
            if (e.IsSuccessful || e.IsCancelled)
                return;

            _channel.Writer.TryWrite("MappingFailed");
        });

    private void OnVideoFileDetected(object? sender, VideoFileDetectedEventArgs e) =>
        EnqueueSafely(nameof(IVideoService.VideoFileDetected), "VideoFileDetected", e);

    private void OnVideoFileHashed(object? sender, VideoFileHashedEventArgs e) =>
        HandleSafely(nameof(IVideoService.VideoFileHashed), () =>
        {
            ArgumentNullException.ThrowIfNull(e);
            if (e.SkipEvents || !e.IsNewFile)
                return;

            _channel.Writer.TryWrite("VideoFileHashed");
        });

    private void OnVideoFileRelocated(object? sender, VideoFileRelocatedEventArgs e) =>
        EnqueueSafely(nameof(IVideoService.VideoFileRelocated), "VideoFileRelocated", e);

    private void OnVideoFileDeleted(object? sender, VideoFileEventArgs e) =>
        EnqueueSafely(nameof(IVideoService.VideoFileDeleted), "VideoFileDeleted", e);

    private void OnSeriesAdded(object? sender, SeriesInfoUpdatedEventArgs e) =>
        HandleSafely(nameof(IMetadataService.SeriesAdded), () =>
        {
            ArgumentNullException.ThrowIfNull(e);
            if (e.SeriesInfo is not IShokoSeries)
                return;

            _channel.Writer.TryWrite("SeriesAdded");
        });

    private void EnqueueSafely(string eventName, string notification, EventArgs? e) =>
        HandleSafely(eventName, () =>
        {
            ArgumentNullException.ThrowIfNull(e);
            _channel.Writer.TryWrite(notification);
        });

    private void HandleSafely(string eventName, Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Unhandled error while handling {EventName} event.", eventName);
        }
    }

    private void OnNotificationDropped(string notification) =>
        _logger.LogWarning(
            "Notification channel is full (capacity {Capacity}); dropping {Notification}.",
            ChannelCapacity,
            notification);
}

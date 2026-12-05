using System.Threading.Channels;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Shoko.Abstractions.Config;
using Shoko.Abstractions.Metadata.Enums;
using Shoko.Abstractions.Metadata.Events;
using Shoko.Abstractions.Metadata.Services;
using Shoko.Abstractions.Metadata.Shoko;
using Shoko.Abstractions.Video.Events;
using Shoko.Abstractions.Video.Services;
using ShokoDenDen.Configuration;
using ShokoDenDen.Discord;
using ShokoDenDen.Templates;

namespace ShokoDenDen.Services;

/// <summary>
/// Subscribes to Shoko Server lifecycle and matching events and drains queued notifications sequentially.
/// </summary>
public sealed class EventSubscriberService : BackgroundService
{
    private const int ChannelCapacity = 256;

    private readonly IVideoService _videoService;
    private readonly IVideoReleaseService _videoReleaseService;
    private readonly IMetadataService _metadataService;
    private readonly IImageManager? _imageManager;
    private readonly ConfigurationProvider<ShokoDenDenConfiguration> _configurationProvider;
    private readonly NotificationTemplateProvider _templateProvider;
    private readonly TokenMapBuilder _tokenMapBuilder;
    private readonly DiscordWebhookClient _discordWebhookClient;
    private readonly ILogger<EventSubscriberService> _logger;
    private readonly Channel<NotificationEnvelope> _channel;
    private readonly NotificationBatcher<EpisodeBatchItem> _episodeBatcher;
    private readonly NotificationBatcher<FileEventBatchItem> _fileBatcher;

    /// <summary>
    /// Initializes a new instance of the <see cref="EventSubscriberService"/> class.
    /// </summary>
    /// <param name="videoService">Shoko video file service.</param>
    /// <param name="videoReleaseService">Shoko video release matching service.</param>
    /// <param name="metadataService">Shoko metadata service.</param>
    /// <param name="configurationProvider">Shoko configuration provider for <see cref="ShokoDenDenConfiguration"/>.</param>
    /// <param name="templateProvider">Provider for active declarative notification templates.</param>
    /// <param name="tokenMapBuilder">Token extractor for rich notification templates.</param>
    /// <param name="discordWebhookClient">Discord webhook delivery client.</param>
    /// <param name="logger">Logger instance.</param>
    /// <param name="imageManager">Optional Shoko image manager used to resolve public remote artwork URLs.</param>
    /// <param name="timeProvider">Optional time provider for batching timers (defaults to <see cref="TimeProvider.System"/>).</param>
    public EventSubscriberService(
        IVideoService videoService,
        IVideoReleaseService videoReleaseService,
        IMetadataService metadataService,
        ConfigurationProvider<ShokoDenDenConfiguration> configurationProvider,
        NotificationTemplateProvider templateProvider,
        TokenMapBuilder tokenMapBuilder,
        DiscordWebhookClient discordWebhookClient,
        ILogger<EventSubscriberService> logger,
        IImageManager? imageManager = null,
        TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(videoService);
        ArgumentNullException.ThrowIfNull(videoReleaseService);
        ArgumentNullException.ThrowIfNull(metadataService);
        ArgumentNullException.ThrowIfNull(configurationProvider);
        ArgumentNullException.ThrowIfNull(templateProvider);
        ArgumentNullException.ThrowIfNull(tokenMapBuilder);
        ArgumentNullException.ThrowIfNull(discordWebhookClient);
        ArgumentNullException.ThrowIfNull(logger);

        _videoService = videoService;
        _videoReleaseService = videoReleaseService;
        _metadataService = metadataService;
        _imageManager = imageManager;
        _configurationProvider = configurationProvider;
        _templateProvider = templateProvider;
        _tokenMapBuilder = tokenMapBuilder;
        _discordWebhookClient = discordWebhookClient;
        _logger = logger;
        _channel = Channel.CreateBounded<NotificationEnvelope>(
            new BoundedChannelOptions(ChannelCapacity)
            {
                FullMode = BoundedChannelFullMode.DropWrite,
                SingleReader = true,
                SingleWriter = false,
            },
            OnNotificationDropped);
        _episodeBatcher = new NotificationBatcher<EpisodeBatchItem>(
            envelope => _channel.Writer.TryWrite(envelope),
            FormatBatchedEnvelope,
            timeProvider,
            logger);
        _fileBatcher = new NotificationBatcher<FileEventBatchItem>(
            envelope => _channel.Writer.TryWrite(envelope),
            items => DiscordEmbedFormatter.FormatVideoFilesBatched(
                items[0].EventName,
                items,
                _configurationProvider.Load().InstanceName),
            timeProvider,
            logger);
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
        _videoReleaseService.ReleaseDeleted += OnReleaseDeleted;
        _metadataService.SeriesRemoved += OnSeriesRemoved;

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
        _videoReleaseService.ReleaseDeleted -= OnReleaseDeleted;
        _metadataService.SeriesRemoved -= OnSeriesRemoved;

        var flushed = _episodeBatcher.FlushAll() + _fileBatcher.FlushAll();
        _channel.Writer.TryComplete();

        if (flushed > 0 && ExecuteTask is not null)
            await Task.WhenAny(ExecuteTask, Task.Delay(TimeSpan.FromSeconds(5), cancellationToken)).ConfigureAwait(false);

        await base.StopAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public override void Dispose()
    {
        _episodeBatcher.Dispose();
        _fileBatcher.Dispose();
        base.Dispose();
    }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await foreach (var envelope in _channel.Reader.ReadAllAsync(stoppingToken).ConfigureAwait(false))
            {
                try
                {
                    await _discordWebhookClient.SendNotificationAsync(envelope, stoppingToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Unhandled error while delivering Discord webhook notification.");
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    private void OnReleaseSaved(object? sender, VideoReleaseSavedEventArgs e)
    {
        try
        {
            if (!TryLoadEnabledConfig(e, c => c.ReleaseSaved, out var config))
                return;

            var tokens = _tokenMapBuilder.BuildForReleaseSaved(e, config.ShokoWebUiBaseUrl);
            var singleEnvelope = DiscordEmbedFormatter.FormatReleaseSaved(
                e,
                _templateProvider.GetTemplates(),
                tokens,
                config.InstanceName,
                _imageManager);

            var series = e.Video?.Series?.FirstOrDefault();
            if (config.Batching is { Enabled: true } batchSettings
                && series is { LocalID: > 0 }
                && series.Type != AnimeType.Movie)
            {
                var episodes = e.Video?.Episodes?
                    .Where(ep => ep is not null)
                    .Select(ep => (ep.Type, ep.EpisodeNumber))
                    .ToArray() ?? [];

                var primaryFile = e.Video?.Files?.FirstOrDefault(f => f is not null && f.IsAvailable)
                    ?? e.Video?.Files?.FirstOrDefault(f => f is not null);
                var fileSizeBytes = primaryFile?.Size > 0 ? primaryFile.Size : e.Video?.Size ?? 0;

                tokens.TryGetValue("release.group", out var releaseGroup);
                tokens.TryGetValue("media.quality", out var quality);

                var item = new EpisodeBatchItem(
                    series.LocalID,
                    episodes,
                    fileSizeBytes,
                    releaseGroup,
                    quality,
                    tokens,
                    series.PrimaryImage,
                    series.BackdropImage,
                    singleEnvelope);

                _episodeBatcher.Add(item, batchSettings);
                return;
            }

            _channel.Writer.TryWrite(singleEnvelope);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Unhandled error while handling {EventName} event.", nameof(IVideoReleaseService.ReleaseSaved));
        }
    }

    private NotificationEnvelope FormatBatchedEnvelope(IReadOnlyList<EpisodeBatchItem> items)
    {
        var config = _configurationProvider.Load();
        var templates = _templateProvider.GetTemplates();
        var tokens = _tokenMapBuilder.BuildForEpisodesBatched(items, config.ShokoWebUiBaseUrl);
        var first = items[0];
        return DiscordEmbedFormatter.FormatEpisodesBatched(
            templates,
            tokens,
            config.InstanceName,
            first.PosterImage,
            first.BackdropImage,
            _imageManager);
    }

    private void OnSearchCompleted(object? sender, VideoReleaseSearchCompletedEventArgs e) =>
        TryEnqueue(
            nameof(IVideoReleaseService.SearchCompleted),
            e,
            c => c.MappingFailed,
            (args, config) => DiscordEmbedFormatter.FormatMappingFailed(
                args,
                _templateProvider.GetTemplates(),
                _tokenMapBuilder.BuildForMappingFailed(args, config.ShokoWebUiBaseUrl),
                config.InstanceName),
            args => !args.IsSuccessful && !args.IsCancelled,
            args => (DiscordEmbedFormatter.ResolveFileName(null, args.Video), args.Video?.Size ?? 0));

    private void OnVideoFileDetected(object? sender, VideoFileDetectedEventArgs e) =>
        TryEnqueue(
            nameof(IVideoService.VideoFileDetected),
            e,
            c => c.VideoFileDetected,
            (args, config) => DiscordEmbedFormatter.FormatVideoFileDetected(args, config.InstanceName),
            describeForBatch: args => (Path.GetFileName(args.RelativePath), 0L));

    private void OnVideoFileHashed(object? sender, VideoFileHashedEventArgs e) =>
        TryEnqueue(
            nameof(IVideoService.VideoFileHashed),
            e,
            c => c.VideoFileHashed,
            (args, config) => DiscordEmbedFormatter.FormatVideoFileHashed(args, config.InstanceName),
            args => !args.SkipEvents && args.IsNewFile,
            DescribeFileEvent);

    private void OnVideoFileRelocated(object? sender, VideoFileRelocatedEventArgs e) =>
        TryEnqueue(
            nameof(IVideoService.VideoFileRelocated),
            e,
            c => c.VideoFileRelocated,
            (args, config) => DiscordEmbedFormatter.FormatVideoFileRelocated(args, config.InstanceName),
            describeForBatch: args => (Path.GetFileName(args.RelativePath), ResolveFileSize(args)));

    private void OnVideoFileDeleted(object? sender, VideoFileEventArgs e) =>
        TryEnqueue(
            nameof(IVideoService.VideoFileDeleted),
            e,
            c => c.VideoFileDeleted,
            (args, config) => DiscordEmbedFormatter.FormatVideoFileDeleted(args, config.InstanceName),
            describeForBatch: DescribeFileEvent,
            resolveBatchKey: args => DiscordEmbedFormatter.FindKeptCopy(args) is null
                ? nameof(IVideoService.VideoFileDeleted)
                : DiscordEmbedFormatter.DuplicateFileRemovedEventName);

    private void OnSeriesAdded(object? sender, SeriesInfoUpdatedEventArgs e) =>
        TryEnqueue(
            nameof(IMetadataService.SeriesAdded),
            e,
            c => c.SeriesAdded,
            (args, config) => DiscordEmbedFormatter.FormatSeriesAdded(
                args,
                _templateProvider.GetTemplates(),
                _tokenMapBuilder.BuildForSeriesAdded(args, config.ShokoWebUiBaseUrl),
                config.InstanceName,
                _imageManager),
            args => args.SeriesInfo is IShokoSeries);

    // Direct replacements (NewReleaseInfo set) are skipped because Shoko raises ReleaseSaved next; other clears (e.g. AniDB refresh, purges) still notify.
    // shortcut: bulk release purges enqueue one notification each and can fill the 256-slot channel; route through NotificationBatcher if users report floods.
    private void OnReleaseDeleted(object? sender, VideoReleaseDeletedEventArgs e) =>
        TryEnqueue(
            nameof(IVideoReleaseService.ReleaseDeleted),
            e,
            c => c.ReleaseDeleted,
            (args, config) => DiscordEmbedFormatter.FormatReleaseDeleted(args, config.InstanceName),
            args => args.NewReleaseInfo is null);

    private void OnSeriesRemoved(object? sender, SeriesInfoUpdatedEventArgs e) =>
        TryEnqueue(
            nameof(IMetadataService.SeriesRemoved),
            e,
            c => c.SeriesRemoved,
            (args, config) => DiscordEmbedFormatter.FormatSeriesRemoved(args, config.InstanceName),
            args => args.SeriesInfo is IShokoSeries);

    private void TryEnqueue<TArgs>(
        string eventName,
        TArgs? e,
        Func<ShokoDenDenConfiguration.EnabledEventsConfiguration, bool> isEnabled,
        Func<TArgs, ShokoDenDenConfiguration, NotificationEnvelope> format,
        Func<TArgs, bool>? shouldHandle = null,
        Func<TArgs, (string? FileName, long FileSizeBytes)>? describeForBatch = null,
        Func<TArgs, string>? resolveBatchKey = null) where TArgs : EventArgs
    {
        try
        {
            if (!TryLoadEnabledConfig(e, isEnabled, out var config, shouldHandle))
                return;

            var envelope = format(e!, config);
            if (describeForBatch is not null && config.Batching is { Enabled: true } batchSettings)
            {
                var (fileName, fileSizeBytes) = describeForBatch(e!);
                var batchKey = resolveBatchKey?.Invoke(e!) ?? eventName;
                _fileBatcher.Add(new FileEventBatchItem(batchKey, fileName, fileSizeBytes, envelope), batchSettings);
                return;
            }

            _channel.Writer.TryWrite(envelope);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Unhandled error while handling {EventName} event.", eventName);
        }
    }

    private static (string? FileName, long FileSizeBytes) DescribeFileEvent(VideoFileEventArgs e) =>
        (DiscordEmbedFormatter.ResolveFileName(e.File, e.Video, e.RelativePath), ResolveFileSize(e));

    private static long ResolveFileSize(VideoFileEventArgs e) =>
        e.File?.Size > 0 ? e.File.Size : e.Video?.Size ?? 0;

    private bool TryLoadEnabledConfig<TArgs>(
        TArgs? e,
        Func<ShokoDenDenConfiguration.EnabledEventsConfiguration, bool> isEnabled,
        out ShokoDenDenConfiguration config,
        Func<TArgs, bool>? shouldHandle = null) where TArgs : EventArgs
    {
        ArgumentNullException.ThrowIfNull(e);

        if (shouldHandle is not null && !shouldHandle(e))
        {
            config = null!;
            return false;
        }

        config = _configurationProvider.Load();
        if (string.IsNullOrWhiteSpace(config.DiscordWebhookUrl))
            return false;

        var enabledEvents = config.EnabledEvents;
        return enabledEvents is not null && isEnabled(enabledEvents);
    }

    private void OnNotificationDropped(NotificationEnvelope envelope) =>
        _logger.LogWarning(
            "Notification channel is full (capacity {Capacity}); dropping {Notification}.",
            ChannelCapacity,
            envelope.Payload.Embeds?.FirstOrDefault()?.Title ?? "Notification");
}

using System.Threading.Channels;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Shoko.Abstractions.Config;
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
    public EventSubscriberService(
        IVideoService videoService,
        IVideoReleaseService videoReleaseService,
        IMetadataService metadataService,
        ConfigurationProvider<ShokoDenDenConfiguration> configurationProvider,
        NotificationTemplateProvider templateProvider,
        TokenMapBuilder tokenMapBuilder,
        DiscordWebhookClient discordWebhookClient,
        ILogger<EventSubscriberService> logger,
        IImageManager? imageManager = null)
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

    private void OnReleaseSaved(object? sender, VideoReleaseSavedEventArgs e) =>
        TryEnqueue(
            nameof(IVideoReleaseService.ReleaseSaved),
            e,
            c => c.ReleaseSaved,
            (args, config) => DiscordEmbedFormatter.FormatReleaseSaved(
                args,
                _templateProvider.GetTemplates(),
                _tokenMapBuilder.BuildForReleaseSaved(args, config.ShokoWebUiBaseUrl),
                config.InstanceName,
                _imageManager));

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
            args => !args.IsSuccessful && !args.IsCancelled);

    private void OnVideoFileDetected(object? sender, VideoFileDetectedEventArgs e) =>
        TryEnqueue(
            nameof(IVideoService.VideoFileDetected),
            e,
            c => c.VideoFileDetected,
            (args, config) => DiscordEmbedFormatter.FormatVideoFileDetected(args, config.InstanceName));

    private void OnVideoFileHashed(object? sender, VideoFileHashedEventArgs e) =>
        TryEnqueue(
            nameof(IVideoService.VideoFileHashed),
            e,
            c => c.VideoFileHashed,
            (args, config) => DiscordEmbedFormatter.FormatVideoFileHashed(args, config.InstanceName),
            args => !args.SkipEvents && args.IsNewFile);

    private void OnVideoFileRelocated(object? sender, VideoFileRelocatedEventArgs e) =>
        TryEnqueue(
            nameof(IVideoService.VideoFileRelocated),
            e,
            c => c.VideoFileRelocated,
            (args, config) => DiscordEmbedFormatter.FormatVideoFileRelocated(args, config.InstanceName));

    private void OnVideoFileDeleted(object? sender, VideoFileEventArgs e) =>
        TryEnqueue(
            nameof(IVideoService.VideoFileDeleted),
            e,
            c => c.VideoFileDeleted,
            (args, config) => DiscordEmbedFormatter.FormatVideoFileDeleted(args, config.InstanceName));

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

    private void TryEnqueue<TArgs>(
        string eventName,
        TArgs? e,
        Func<ShokoDenDenConfiguration.EnabledEventsConfiguration, bool> isEnabled,
        Func<TArgs, ShokoDenDenConfiguration, NotificationEnvelope> format,
        Func<TArgs, bool>? shouldHandle = null) where TArgs : EventArgs
    {
        try
        {
            ArgumentNullException.ThrowIfNull(e);

            if (shouldHandle is not null && !shouldHandle(e))
                return;

            var config = _configurationProvider.Load();
            if (string.IsNullOrWhiteSpace(config.DiscordWebhookUrl))
                return;

            var enabledEvents = config.EnabledEvents;
            if (enabledEvents is null || !isEnabled(enabledEvents))
                return;

            _channel.Writer.TryWrite(format(e, config));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Unhandled error while handling {EventName} event.", eventName);
        }
    }

    private void OnNotificationDropped(NotificationEnvelope envelope) =>
        _logger.LogWarning(
            "Notification channel is full (capacity {Capacity}); dropping {Notification}.",
            ChannelCapacity,
            envelope.Payload.Embeds?.FirstOrDefault()?.Title ?? "Notification");
}

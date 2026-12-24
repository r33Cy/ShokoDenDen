using System.Globalization;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Shoko.Abstractions.Config;
using Shoko.Abstractions.Metadata.Enums;
using Shoko.Abstractions.Metadata.Events;
using Shoko.Abstractions.Metadata.Image;
using Shoko.Abstractions.Metadata.Services;
using Shoko.Abstractions.Metadata.Shoko;
using Shoko.Abstractions.Video;
using Shoko.Abstractions.Video.Events;
using Shoko.Abstractions.Video.Services;
using ShokoDenDen.Configuration;
using ShokoDenDen.Discord;
using ShokoDenDen.Notifications;
using ShokoDenDen.Templates;

namespace ShokoDenDen.Services;

/// <summary>
/// Subscribes to Shoko Server lifecycle and matching events, batches eligible events globally,
/// and fans rendered notifications out per matching target to <see cref="NotificationDispatcher"/>.
/// </summary>
public sealed class EventSubscriberService : IHostedService, IDisposable
{
    private const string ManualLinkProviderName = "User";
    private static readonly TimeSpan RecentImportWindow = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan ShutdownDrainTimeout = TimeSpan.FromSeconds(5);

    private readonly IVideoService _videoService;
    private readonly IVideoReleaseService _videoReleaseService;
    private readonly IMetadataService _metadataService;
    private readonly IImageManager? _imageManager;
    private readonly ConfigurationProvider<ShokoDenDenConfiguration> _configurationProvider;
    private readonly NotificationTemplateProvider _templateProvider;
    private readonly TokenMapBuilder _tokenMapBuilder;
    private readonly NotificationDispatcher _dispatcher;
    private readonly ILogger<EventSubscriberService> _logger;
    private readonly NotificationBatcher<EpisodeBatchItem> _episodeBatcher;
    private readonly NotificationBatcher<FileEventBatchItem> _fileBatcher;
    private readonly RecentEventDeduplicator _recentMatchedVideos;
    private readonly RecentEventDeduplicator _recentDetectedFiles;
    private readonly TimeProvider _timeProvider;

    /// <summary>
    /// Initialises a new instance of the <see cref="EventSubscriberService"/> class.
    /// </summary>
    /// <param name="videoService">Shoko video file service.</param>
    /// <param name="videoReleaseService">Shoko video release matching service.</param>
    /// <param name="metadataService">Shoko metadata service.</param>
    /// <param name="configurationProvider">Shoko configuration provider for <see cref="ShokoDenDenConfiguration"/>.</param>
    /// <param name="templateProvider">Provider for active declarative notification templates.</param>
    /// <param name="tokenMapBuilder">Token extractor for rich notification templates.</param>
    /// <param name="dispatcher">Per-target notification dispatcher.</param>
    /// <param name="logger">Logger instance.</param>
    /// <param name="imageManager">Optional Shoko image manager used to resolve public remote artwork URLs.</param>
    /// <param name="timeProvider">Optional time provider for batching timers (defaults to <see cref="TimeProvider.System"/>).</param>
    /// <exception cref="ArgumentNullException">Any required service dependency is <c>null</c>.</exception>
    public EventSubscriberService(
        IVideoService videoService,
        IVideoReleaseService videoReleaseService,
        IMetadataService metadataService,
        ConfigurationProvider<ShokoDenDenConfiguration> configurationProvider,
        NotificationTemplateProvider templateProvider,
        TokenMapBuilder tokenMapBuilder,
        NotificationDispatcher dispatcher,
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
        ArgumentNullException.ThrowIfNull(dispatcher);
        ArgumentNullException.ThrowIfNull(logger);

        _videoService = videoService;
        _videoReleaseService = videoReleaseService;
        _metadataService = metadataService;
        _imageManager = imageManager;
        _configurationProvider = configurationProvider;
        _templateProvider = templateProvider;
        _tokenMapBuilder = tokenMapBuilder;
        _dispatcher = dispatcher;
        _logger = logger;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _episodeBatcher = new NotificationBatcher<EpisodeBatchItem>(
            OnSingleEpisodeFlushed,
            OnEpisodeBatchFlushed,
            _timeProvider,
            logger);
        _fileBatcher = new NotificationBatcher<FileEventBatchItem>(
            OnSingleFileEventFlushed,
            OnFileEventBatchFlushed,
            _timeProvider,
            logger);
        _recentMatchedVideos = new RecentEventDeduplicator(_timeProvider, RecentImportWindow, StringComparer.Ordinal);
        _recentDetectedFiles = new RecentEventDeduplicator(
            _timeProvider,
            RecentImportWindow,
            OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
    }

    /// <inheritdoc />
    public Task StartAsync(CancellationToken cancellationToken)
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

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public async Task StopAsync(CancellationToken cancellationToken)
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

        _episodeBatcher.FlushAll();
        _fileBatcher.FlushAll();
        _episodeBatcher.Dispose();
        _fileBatcher.Dispose();

        await _dispatcher.CompleteAndDrainAsync(ShutdownDrainTimeout, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _episodeBatcher.Dispose();
        _fileBatcher.Dispose();
    }

    // Automatic matches are announced from SearchCompleted, which Shoko raises after its duplicate auto-delete step.
    // shortcut: a release posted through the API under a provider's name gets no card; check GetAvailableProviders if users report it.
    private void OnReleaseSaved(object? sender, VideoReleaseSavedEventArgs e) =>
        HandleMatched(
            nameof(IVideoReleaseService.ReleaseSaved),
            e,
            // Shoko's rule (StoredReleaseInfo.HasProviderName): the Web UI saves edited links as e.g. "AniDB+User".
            args => args.ReleaseInfo?.ProviderName?.Split('+').Contains(ManualLinkProviderName) is true);

    private void HandleMatched(
        string eventName,
        VideoReleaseSavedEventArgs e,
        Func<VideoReleaseSavedEventArgs, bool>? shouldHandle = null,
        bool deduplicateByVideo = false)
    {
        try
        {
            if (!TryLoadMatchingTargets(
                    e,
                    c => c.ReleaseSaved,
                    out var config,
                    out var targets,
                    args => (shouldHandle?.Invoke(args) ?? true) && IsRecentImport(args.Video)))
            {
                return;
            }

            if (deduplicateByVideo
                && ResolveVideoDedupKey(e.Video) is { } videoDedupKey
                && !_recentMatchedVideos.TryMarkSeen(videoDedupKey))
            {
                return;
            }

            // Snapshot series and episodes once so tokens, artwork, and batch key see a consistent view.
            var series = e.Video?.Series?.FirstOrDefault();
            var episodeEntities = e.Video?.Episodes?
                .Where(ep => ep is not null)
                .ToArray() ?? [];
            var baseTokens = _tokenMapBuilder.BuildForReleaseSaved(e, config.ShokoWebUiBaseUrl, series, episodeEntities);
            var isMovie = series?.Type == AnimeType.Movie;
            var singleEpisode = !isMovie && episodeEntities.Length == 1 ? episodeEntities[0] : null;
            var anidbAnimeId = series?.AnidbAnimeID is > 0
                ? series.AnidbAnimeID
                : e.Video?.CrossReferences?.FirstOrDefault(x => x is { AnidbAnimeID: > 0 })?.AnidbAnimeID ?? 0;

            var seriesTitles = TitleCandidate.Snapshot(series);
            var episodeTitles = singleEpisode is not null ? TitleCandidate.Snapshot(singleEpisode) : [];
            var posterImage = series?.PrimaryImage;
            var seriesBackdropImage = series?.BackdropImage;
            var episodeBackdropImage = !isMovie && DiscordEmbedFormatter.CanResolveImage(singleEpisode?.BackdropImage, _imageManager)
                ? singleEpisode!.BackdropImage
                : null;

            if (config.Batching is { Enabled: true } batchSettings
                && !isMovie
                && (series is { LocalID: > 0 } || anidbAnimeId > 0))
            {
                var episodes = episodeEntities
                    .Select(ep => (ep.Type, ep.EpisodeNumber))
                    .ToArray();

                var fileSizeBytes = TokenMapBuilder.ResolveFileSize(TokenMapBuilder.ResolvePrimaryFile(e.Video), e.Video);
                baseTokens.TryGetValue("release.group", out var releaseGroup);
                baseTokens.TryGetValue("media.quality", out var quality);

                var item = new EpisodeBatchItem(
                    series?.LocalID ?? 0,
                    episodes,
                    fileSizeBytes,
                    releaseGroup,
                    quality,
                    seriesTitles,
                    episodeTitles,
                    baseTokens,
                    posterImage,
                    seriesBackdropImage,
                    episodeBackdropImage,
                    e.Video?.LocalID ?? 0,
                    anidbAnimeId);

                _episodeBatcher.Add(item, batchSettings);
                return;
            }

            var templates = _templateProvider.GetTemplates();
            var template = isMovie ? templates.MovieMatched : templates.EpisodeMatched;
            var renderedEventType = isMovie
                ? nameof(NotificationTemplateSet.MovieMatched)
                : nameof(NotificationTemplateSet.EpisodeMatched);
            var backdropImage = episodeBackdropImage ?? seriesBackdropImage;

            foreach (var target in targets)
            {
                var notification = RenderTemplatedForTarget(
                    renderedEventType,
                    template,
                    baseTokens,
                    seriesTitles,
                    episodeTitles,
                    target,
                    config.InstanceName,
                    DiscordEmbedFormatter.ColorGreen,
                    posterImage,
                    backdropImage,
                    applyEpisodeLanguageOverride: !isMovie && singleEpisode is not null);
                _dispatcher.Enqueue(target, notification);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Unhandled error while handling {EventName} event.", eventName);
        }
    }

    // Shoko keeps the old import date only when it re-saves the same release, so an older date means a refresh, not a new match.
    private bool IsRecentImport(IVideo? video) =>
        video?.ImportedAt is not { } importedAt
        || importedAt >= _timeProvider.GetUtcNow().UtcDateTime - RecentImportWindow;

    private IShokoSeries? TryResolveSeries(int seriesId, int anidbAnimeId)
    {
        try
        {
            if (seriesId > 0 && _metadataService.GetShokoSeriesByID(seriesId) is { } byId)
                return byId;

            if (anidbAnimeId > 0)
                return _metadataService.GetShokoSeriesByAnidbID(anidbAnimeId);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(
                ex,
                "Failed to refresh series metadata at batch flush (SeriesId={SeriesId}, AnidbAnimeId={AnidbAnimeId}); using snapshot.",
                seriesId,
                anidbAnimeId);
        }

        return null;
    }

    private IReadOnlyList<IShokoEpisode> TryResolveEpisodes(int videoId)
    {
        if (videoId <= 0)
            return [];

        try
        {
            return _videoService.GetVideoByID(videoId)?.Episodes?
                .Where(ep => ep is not null)
                .ToArray() ?? [];
        }
        catch (Exception ex)
        {
            _logger.LogWarning(
                ex,
                "Failed to refresh episodes at batch flush (VideoId={VideoId}); using snapshot.",
                videoId);
            return [];
        }
    }

    private void OnSingleEpisodeFlushed(EpisodeBatchItem item)
    {
        var (config, targets) = LoadMatchingTargets(c => c.ReleaseSaved);
        if (targets.Count == 0)
            return;

        var refreshedSeries = TryResolveSeries(item.SeriesId, item.AnidbAnimeId);
        var tokens = item.SingleTokens;
        var seriesTitles = item.SeriesTitles;
        var episodeTitles = item.EpisodeTitles;
        var posterImage = item.PosterImage;
        var seriesBackdropImage = item.SeriesBackdropImage;
        var episodeBackdropImage = item.EpisodeBackdropImage;
        var isMovie = false;
        var applyEpisodeLanguageOverride = true;

        if (refreshedSeries is not null)
        {
            var refreshedEpisodes = item.Episodes.Count == 0 ? TryResolveEpisodes(item.VideoId) : [];
            isMovie = refreshedSeries.Type == AnimeType.Movie;
            tokens = _tokenMapBuilder.RefreshReleaseTokens(
                item.SingleTokens,
                refreshedSeries,
                refreshedEpisodes,
                item.VideoId,
                config.ShokoWebUiBaseUrl);

            var refreshedSeriesTitles = TitleCandidate.Snapshot(refreshedSeries);
            if (refreshedSeriesTitles.Count > 0)
                seriesTitles = refreshedSeriesTitles;

            var singleRefreshedEpisode = !isMovie && refreshedEpisodes.Count == 1 ? refreshedEpisodes[0] : null;
            if (singleRefreshedEpisode is not null)
            {
                var refreshedEpisodeTitles = TitleCandidate.Snapshot(singleRefreshedEpisode);
                if (refreshedEpisodeTitles.Count > 0)
                    episodeTitles = refreshedEpisodeTitles;

                if (DiscordEmbedFormatter.CanResolveImage(singleRefreshedEpisode.BackdropImage, _imageManager))
                    episodeBackdropImage = singleRefreshedEpisode.BackdropImage;
            }

            posterImage = refreshedSeries.PrimaryImage ?? posterImage;
            seriesBackdropImage = refreshedSeries.BackdropImage ?? seriesBackdropImage;
            applyEpisodeLanguageOverride = !isMovie && (episodeTitles.Count > 0 || item.Episodes.Count == 1);
        }

        var templates = _templateProvider.GetTemplates();
        var template = isMovie ? templates.MovieMatched : templates.EpisodeMatched;
        var renderedEventType = isMovie
            ? nameof(NotificationTemplateSet.MovieMatched)
            : nameof(NotificationTemplateSet.EpisodeMatched);
        var backdropImage = isMovie ? seriesBackdropImage : episodeBackdropImage ?? seriesBackdropImage;

        foreach (var target in targets)
        {
            var notification = RenderTemplatedForTarget(
                renderedEventType,
                template,
                tokens,
                seriesTitles,
                episodeTitles,
                target,
                config.InstanceName,
                DiscordEmbedFormatter.ColorGreen,
                posterImage,
                backdropImage,
                applyEpisodeLanguageOverride);
            _dispatcher.Enqueue(target, notification);
        }
    }

    private void OnEpisodeBatchFlushed(IReadOnlyList<EpisodeBatchItem> items)
    {
        if (items.Count == 0)
            return;

        var (config, targets) = LoadMatchingTargets(c => c.ReleaseSaved);
        if (targets.Count == 0)
            return;

        var seriesId = items.LastOrDefault(i => i.SeriesId > 0)?.SeriesId ?? 0;
        var anidbAnimeId = items.LastOrDefault(i => i.AnidbAnimeId > 0)?.AnidbAnimeId ?? 0;
        var refreshedSeries = TryResolveSeries(seriesId, anidbAnimeId);

        var enrichedItems = items;
        if (items.Any(i => i.Episodes.Count == 0 && i.VideoId > 0))
        {
            enrichedItems = items
                .Select(item =>
                {
                    if (item.Episodes.Count > 0 || item.VideoId <= 0)
                        return item;

                    var resolved = TryResolveEpisodes(item.VideoId);
                    return resolved.Count > 0
                        ? item with { Episodes = resolved.Select(ep => (ep.Type, ep.EpisodeNumber)).ToArray() }
                        : item;
                })
                .ToArray();
        }

        var template = _templateProvider.GetTemplates().EpisodesBatched;
        var baseTokens = _tokenMapBuilder.BuildForEpisodesBatched(enrichedItems, config.ShokoWebUiBaseUrl, refreshedSeries);
        var fallbackItem = items.LastOrDefault(i => !string.IsNullOrWhiteSpace(i.SingleTokens?.GetValueOrDefault("series.title")))
            ?? items[0];
        var refreshedTitles = refreshedSeries is not null ? TitleCandidate.Snapshot(refreshedSeries) : [];
        var seriesTitles = refreshedTitles.Count > 0 ? refreshedTitles : fallbackItem.SeriesTitles;
        var posterImage = refreshedSeries?.PrimaryImage ?? fallbackItem.PosterImage;
        var backdropImage = refreshedSeries?.BackdropImage ?? fallbackItem.SeriesBackdropImage;

        foreach (var target in targets)
        {
            var notification = RenderTemplatedForTarget(
                nameof(NotificationTemplateSet.EpisodesBatched),
                template,
                baseTokens,
                seriesTitles,
                episodeTitles: null,
                target,
                config.InstanceName,
                DiscordEmbedFormatter.ColorGreen,
                posterImage,
                backdropImage,
                applyEpisodeLanguageOverride: false);
            _dispatcher.Enqueue(target, notification);
        }
    }

    private void OnSearchCompleted(object? sender, VideoReleaseSearchCompletedEventArgs e)
    {
        if (e is not null && e.IsSuccessful && e.IsSaved)
        {
            HandleMatched(
                nameof(IVideoReleaseService.SearchCompleted),
                new VideoReleaseSavedEventArgs { Video = e.Video, ReleaseInfo = e.ReleaseInfo },
                deduplicateByVideo: true);
            return;
        }

        TryEnqueueFileEvent(
            nameof(IVideoReleaseService.SearchCompleted),
            e,
            c => c.MappingFailed,
            (args, config) => TemplateRenderer.RenderNotification(
                nameof(NotificationTemplateSet.ManualInteractionNeeded),
                _templateProvider.GetTemplates().ManualInteractionNeeded,
                _tokenMapBuilder.BuildForMappingFailed(args, config.ShokoWebUiBaseUrl),
                DiscordEmbedFormatter.ColorOrange,
                authorName: config.InstanceName),
            // The Web UI's link tool previews with saveRelease: false (IsSaved = false); import-queue failures always set IsSaved.
            args => !args.IsSuccessful && !args.IsCancelled && args.IsSaved,
            args => (DiscordEmbedFormatter.ResolveFileName(null, args.Video), args.Video?.Size ?? 0));
    }

    private void OnVideoFileDetected(object? sender, VideoFileDetectedEventArgs e) =>
        TryEnqueueFileEvent(
            nameof(IVideoService.VideoFileDetected),
            e,
            c => c.VideoFileDetected,
            (args, config) => DiscordEmbedFormatter.BuildVideoFileDetectedNotification(args, config.InstanceName),
            describeForBatch: args => (Path.GetFileName(args.RelativePath), 0L),
            resolveDedupKey: ResolveDetectedFileDedupKey,
            deduplicator: _recentDetectedFiles);

    private void OnVideoFileHashed(object? sender, VideoFileHashedEventArgs e) =>
        TryEnqueueFileEvent(
            nameof(IVideoService.VideoFileHashed),
            e,
            c => c.VideoFileHashed,
            (args, config) => DiscordEmbedFormatter.BuildVideoFileHashedNotification(args, config.InstanceName),
            args => !args.SkipEvents && args.IsNewFile,
            DescribeFileEvent);

    private void OnVideoFileRelocated(object? sender, VideoFileRelocatedEventArgs e) =>
        TryEnqueueFileEvent(
            nameof(IVideoService.VideoFileRelocated),
            e,
            c => c.VideoFileRelocated,
            (args, config) => DiscordEmbedFormatter.BuildVideoFileRelocatedNotification(args, config.InstanceName),
            describeForBatch: args => (Path.GetFileName(args.RelativePath), TokenMapBuilder.ResolveFileSize(args.File, args.Video)));

    private void OnVideoFileDeleted(object? sender, VideoFileEventArgs e)
    {
        // Lazy so the lookup runs once, inside TryEnqueueFileEvent's try/catch and only when the event is enabled.
        var keptCopy = new Lazy<IVideoFile?>(() => DiscordEmbedFormatter.FindKeptCopy(e));
        TryEnqueueFileEvent(
            nameof(IVideoService.VideoFileDeleted),
            e,
            c => c.VideoFileDeleted,
            (args, config) => DiscordEmbedFormatter.BuildVideoFileDeletedNotification(args, keptCopy.Value, config.InstanceName),
            describeForBatch: DescribeFileEvent,
            resolveBatchKey: _ => keptCopy.Value is null
                ? nameof(IVideoService.VideoFileDeleted)
                : DiscordEmbedFormatter.DuplicateFileRemovedEventName);
    }

    private void OnSeriesAdded(object? sender, SeriesInfoUpdatedEventArgs e)
    {
        try
        {
            if (!TryLoadMatchingTargets(
                    e,
                    c => c.SeriesAdded,
                    out var config,
                    out var targets,
                    args => args.SeriesInfo is IShokoSeries))
            {
                return;
            }

            var seriesTitles = TitleCandidate.Snapshot(e!.SeriesInfo);
            var baseTokens = _tokenMapBuilder.BuildForSeriesAdded(e, config.ShokoWebUiBaseUrl);
            var template = _templateProvider.GetTemplates().SeriesAdded;
            var posterImage = e.SeriesInfo?.PrimaryImage;
            var backdropImage = e.SeriesInfo?.BackdropImage;

            foreach (var target in targets)
            {
                var notification = RenderTemplatedForTarget(
                    nameof(IMetadataService.SeriesAdded),
                    template,
                    baseTokens,
                    seriesTitles,
                    episodeTitles: null,
                    target,
                    config.InstanceName,
                    DiscordEmbedFormatter.ColorGreen,
                    posterImage,
                    backdropImage,
                    applyEpisodeLanguageOverride: false);
                _dispatcher.Enqueue(target, notification);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Unhandled error while handling {EventName} event.", nameof(IMetadataService.SeriesAdded));
        }
    }

    // Direct replacements (NewReleaseInfo set) are skipped because Shoko raises ReleaseSaved next; other clears (e.g. AniDB refresh, purges) still notify.
    private void OnReleaseDeleted(object? sender, VideoReleaseDeletedEventArgs e) =>
        TryEnqueueFileEvent(
            nameof(IVideoReleaseService.ReleaseDeleted),
            e,
            c => c.ReleaseDeleted,
            (args, config) => DiscordEmbedFormatter.BuildReleaseDeletedNotification(args, config.InstanceName),
            args => args.NewReleaseInfo is null,
            args => (DiscordEmbedFormatter.ResolveFileName(null, args.Video) ?? args.ReleaseInfo?.OriginalFilename, args.Video?.Size ?? 0));

    private void OnSeriesRemoved(object? sender, SeriesInfoUpdatedEventArgs e)
    {
        try
        {
            if (!TryLoadMatchingTargets(
                    e,
                    c => c.SeriesRemoved,
                    out var config,
                    out var targets,
                    args => args.SeriesInfo is IShokoSeries))
            {
                return;
            }

            var series = e!.SeriesInfo;
            var defaultTitle = series?.Title;
            var seriesTitles = TitleCandidate.Snapshot(series);
            var seriesYear = series?.AirDate?.Year;
            var seriesType = series?.Type ?? AnimeType.Unknown;
            var shokoSeriesId = series is IShokoSeries { LocalID: > 0 } shokoSeries ? shokoSeries.LocalID : 0;

            foreach (var target in targets)
            {
                var resolvedTitle = TitleResolver.ResolveTitle(defaultTitle, seriesTitles, target.SeriesTitleLanguageOverride);
                var notification = DiscordEmbedFormatter.BuildSeriesRemovedNotification(
                    resolvedTitle,
                    seriesYear,
                    seriesType,
                    shokoSeriesId,
                    RenderedNotification.ResolveAuthorName(target.InstanceName, config.InstanceName));
                _dispatcher.Enqueue(target, notification);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Unhandled error while handling {EventName} event.", nameof(IMetadataService.SeriesRemoved));
        }
    }

    private void TryEnqueueFileEvent<TArgs>(
        string eventName,
        TArgs? e,
        Func<ShokoDenDenConfiguration.EnabledEventsConfiguration, bool> isEnabled,
        Func<TArgs, ShokoDenDenConfiguration, RenderedNotification> buildNotification,
        Func<TArgs, bool>? shouldHandle = null,
        Func<TArgs, (string? FileName, long FileSizeBytes)>? describeForBatch = null,
        Func<TArgs, string>? resolveBatchKey = null,
        Func<TArgs, string?>? resolveDedupKey = null,
        RecentEventDeduplicator? deduplicator = null) where TArgs : EventArgs
    {
        try
        {
            if (!TryLoadMatchingTargets(e, isEnabled, out var config, out var targets, shouldHandle))
                return;

            if (deduplicator is not null
                && resolveDedupKey?.Invoke(e!) is { } dedupKey
                && !deduplicator.TryMarkSeen(dedupKey))
            {
                return;
            }

            var baseNotification = buildNotification(e!, config);
            if (describeForBatch is not null && config.Batching is { Enabled: true } batchSettings)
            {
                var (fileName, fileSizeBytes) = describeForBatch(e!);
                var batchKey = resolveBatchKey?.Invoke(e!) ?? eventName;
                _fileBatcher.Add(new FileEventBatchItem(batchKey, fileName, fileSizeBytes, baseNotification), batchSettings);
                return;
            }

            FanOutWithAuthorName(targets, baseNotification, config.InstanceName);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Unhandled error while handling {EventName} event.", eventName);
        }
    }

    private void OnSingleFileEventFlushed(FileEventBatchItem item)
    {
        var (config, targets) = LoadMatchingTargets(events => IsFileEventEnabled(item.EventName, events));
        if (targets.Count == 0)
            return;

        FanOutWithAuthorName(targets, item.SingleNotification, config.InstanceName);
    }

    private void OnFileEventBatchFlushed(IReadOnlyList<FileEventBatchItem> items)
    {
        if (items.Count == 0)
            return;

        var eventName = items[0].EventName;
        var (config, targets) = LoadMatchingTargets(events => IsFileEventEnabled(eventName, events));
        if (targets.Count == 0)
            return;

        var baseNotification = DiscordEmbedFormatter.BuildVideoFilesBatchedNotification(eventName, items, config.InstanceName);
        FanOutWithAuthorName(targets, baseNotification, config.InstanceName);
    }

    private void FanOutWithAuthorName(
        IReadOnlyList<NotificationTargetConfiguration> targets,
        RenderedNotification baseNotification,
        string? globalInstanceName)
    {
        foreach (var target in targets)
        {
            var notification = baseNotification with
            {
                AuthorName = RenderedNotification.ResolveAuthorName(target.InstanceName, globalInstanceName),
            };
            _dispatcher.Enqueue(target, notification);
        }
    }

    private static RenderedNotification RenderTemplatedForTarget(
        string eventType,
        NotificationTemplate template,
        IReadOnlyDictionary<string, string?> baseTokens,
        IReadOnlyList<TitleCandidate>? seriesTitles,
        IReadOnlyList<TitleCandidate>? episodeTitles,
        NotificationTargetConfiguration target,
        string? globalInstanceName,
        int fallbackColor,
        IImage? posterImage,
        IImage? backdropImage,
        bool applyEpisodeLanguageOverride)
    {
        var tokens = TokenMapBuilder.ApplyTitleLanguageOverrides(
            baseTokens,
            seriesTitles,
            applyEpisodeLanguageOverride ? episodeTitles : null,
            target.SeriesTitleLanguageOverride,
            applyEpisodeLanguageOverride ? target.EpisodeTitleLanguageOverride : null);

        return TemplateRenderer.RenderNotification(
            eventType,
            template,
            tokens,
            fallbackColor,
            RenderedNotification.ResolveAuthorName(target.InstanceName, globalInstanceName),
            posterImage: posterImage,
            backdropImage: backdropImage);
    }

    private static bool IsFileEventEnabled(string eventName, ShokoDenDenConfiguration.EnabledEventsConfiguration events) =>
        eventName switch
        {
            nameof(IVideoService.VideoFileDetected) => events.VideoFileDetected,
            nameof(IVideoService.VideoFileHashed) => events.VideoFileHashed,
            nameof(IVideoService.VideoFileRelocated) => events.VideoFileRelocated,
            nameof(IVideoService.VideoFileDeleted) or DiscordEmbedFormatter.DuplicateFileRemovedEventName => events.VideoFileDeleted,
            nameof(IVideoReleaseService.SearchCompleted) => events.MappingFailed,
            nameof(IVideoReleaseService.ReleaseDeleted) => events.ReleaseDeleted,
            _ => false,
        };

    private static (string? FileName, long FileSizeBytes) DescribeFileEvent(VideoFileEventArgs e) =>
        (DiscordEmbedFormatter.ResolveFileName(e.File, e.Video, e.RelativePath), TokenMapBuilder.ResolveFileSize(e.File, e.Video));

    private bool TryLoadMatchingTargets<TArgs>(
        TArgs? e,
        Func<ShokoDenDenConfiguration.EnabledEventsConfiguration, bool> isEnabled,
        out ShokoDenDenConfiguration config,
        out List<NotificationTargetConfiguration> matchingTargets,
        Func<TArgs, bool>? shouldHandle = null) where TArgs : EventArgs
    {
        ArgumentNullException.ThrowIfNull(e);

        if (shouldHandle is not null && !shouldHandle(e))
        {
            config = null!;
            matchingTargets = [];
            return false;
        }

        (config, matchingTargets) = LoadMatchingTargets(isEnabled);
        return matchingTargets.Count > 0;
    }

    private (ShokoDenDenConfiguration Config, List<NotificationTargetConfiguration> Targets) LoadMatchingTargets(
        Func<ShokoDenDenConfiguration.EnabledEventsConfiguration, bool> isEnabled)
    {
        var config = _configurationProvider.Load();
        _dispatcher.ReconcileLanes(config.Targets);

        var matching = new List<NotificationTargetConfiguration>();
        if (config.Targets is not null)
        {
            foreach (var target in config.Targets)
            {
                if (target is { Enabled: true, EnabledEvents: not null } &&
                    isEnabled(target.EnabledEvents) &&
                    _dispatcher.IsTargetDeliverable(target))
                {
                    matching.Add(target);
                }
            }
        }

        return (config, matching);
    }

    private static string? ResolveVideoDedupKey(IVideo? video)
    {
        if (video is null)
            return null;

        if (!string.IsNullOrWhiteSpace(video.ED2K) && video.Size > 0)
            return $"ed2k:{video.ED2K.Trim().ToUpperInvariant()}:{video.Size.ToString(CultureInfo.InvariantCulture)}";

        if (video.LocalID > 0)
            return $"id:{video.LocalID.ToString(CultureInfo.InvariantCulture)}";

        return null;
    }

    private static string? ResolveDetectedFileDedupKey(VideoFileDetectedEventArgs args)
    {
        if (!string.IsNullOrWhiteSpace(args.RelativePath))
            return $"{(args.ManagedFolder?.ID ?? 0).ToString(CultureInfo.InvariantCulture)}:{args.RelativePath.Trim().Replace('\\', '/')}";

        if (!string.IsNullOrWhiteSpace(args.Path))
            return args.Path.Trim();

        return null;
    }

    /// <summary>
    /// Bounded thread-safe TTL cache used to suppress duplicate Shoko Server events within a short window.
    /// </summary>
    private sealed class RecentEventDeduplicator(
        TimeProvider timeProvider,
        TimeSpan ttl,
        StringComparer comparer,
        int maxEntries = 2048)
    {
        private const int PruneThreshold = 64;
        private readonly object _sync = new();
        private readonly Dictionary<string, DateTimeOffset> _entries = new(comparer);

        public bool TryMarkSeen(string key)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(key);
            var now = timeProvider.GetUtcNow();

            lock (_sync)
            {
                if (_entries.TryGetValue(key, out var existingExpiry) && existingExpiry > now)
                    return false;

                if (_entries.Count >= PruneThreshold)
                    PruneExpiredLocked(now);

                if (!_entries.ContainsKey(key) && _entries.Count >= maxEntries)
                    EvictEarliestLocked();

                _entries[key] = now + ttl;
                return true;
            }
        }

        private void PruneExpiredLocked(DateTimeOffset now)
        {
            List<string>? expired = null;
            foreach (var (entryKey, expiresAt) in _entries)
            {
                if (expiresAt <= now)
                {
                    expired ??= [];
                    expired.Add(entryKey);
                }
            }

            if (expired is null)
                return;

            foreach (var entryKey in expired)
                _entries.Remove(entryKey);
        }

        private void EvictEarliestLocked()
        {
            string? earliestKey = null;
            var earliestExpiry = DateTimeOffset.MaxValue;
            foreach (var (entryKey, expiresAt) in _entries)
            {
                if (expiresAt < earliestExpiry)
                {
                    earliestExpiry = expiresAt;
                    earliestKey = entryKey;
                }
            }

            if (earliestKey is not null)
                _entries.Remove(earliestKey);
        }
    }
}

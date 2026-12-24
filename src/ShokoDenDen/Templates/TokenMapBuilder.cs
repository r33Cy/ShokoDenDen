using System.Collections.Concurrent;
using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using Shoko.Abstractions.Extensions;
using Shoko.Abstractions.Metadata;
using Shoko.Abstractions.Metadata.Anidb;
using Shoko.Abstractions.Metadata.Containers;
using Shoko.Abstractions.Metadata.Enums;
using Shoko.Abstractions.Metadata.Events;
using Shoko.Abstractions.Metadata.Services;
using Shoko.Abstractions.Metadata.Shoko;
using Shoko.Abstractions.Video;
using Shoko.Abstractions.Video.Enums;
using Shoko.Abstractions.Video.Events;
using Shoko.Abstractions.Video.Media;
using Shoko.Abstractions.Video.Release;
using Shoko.Abstractions.Video.Services;
using Shoko.Abstractions.Web.Enums;
using Shoko.Abstractions.Web.Services;

namespace ShokoDenDen.Templates;

/// <summary>
/// Extracts pre-composed smart tokens and atomic metadata, media, and link tokens
/// from Shoko Server v6 entities and events into a token dictionary for <see cref="TemplateRenderer"/>.
/// </summary>
public sealed partial class TokenMapBuilder
{
    private const int OverviewMaxLength = 300;
    private static readonly WebUILinkType[] SingleEpisodeLinkOrder = [WebUILinkType.Episode, WebUILinkType.Series, WebUILinkType.Video, WebUILinkType.Home];
    private static readonly WebUILinkType[] SeriesOrMovieLinkOrder = [WebUILinkType.Series, WebUILinkType.Video, WebUILinkType.Home];
    private static readonly WebUILinkType[] SeriesAddedLinkOrder = [WebUILinkType.Series, WebUILinkType.Home];
    private static readonly WebUILinkType[] MappingFailedLinkOrder = [WebUILinkType.Video, WebUILinkType.Home];

    private static readonly TitleCandidate[] SampleSeriesTitles =
    [
        new("Sousou no Frieren", TitleLanguage.Romaji, TitleType.Main, IsSynthesized: false),
        new("Frieren: Beyond Journey's End", TitleLanguage.English, TitleType.Official, IsSynthesized: false),
        new("葬送のフリーレン", TitleLanguage.Japanese, TitleType.Official, IsSynthesized: false),
    ];

    private static readonly TitleCandidate[] SampleEpisodeTitles =
    [
        new("Like a Fairy Tale", TitleLanguage.English, TitleType.Main, IsSynthesized: false),
        new("Otogibanashi no You na Mono", TitleLanguage.Romaji, TitleType.Official, IsSynthesized: false),
        new("おとぎ話のようなもの", TitleLanguage.Japanese, TitleType.Official, IsSynthesized: false),
    ];

    private static readonly HashSet<string> UnknownLanguageCodes = new(StringComparer.OrdinalIgnoreCase)
    {
        "none",
        "und",
        "unk",
        "x-unk",
        "x-other",
        "x-main",
        "zxx",
        "mul",
        "mis",
        "map",
        "unknown",
        "sdh",
        "undefined",
    };

    private readonly IMetadataService? _metadataService;
    private readonly IWebUIService? _webUiService;
    private readonly ILogger<TokenMapBuilder>? _logger;
    private readonly ConcurrentDictionary<string, byte> _loggedInvalidBaseUrls = new(StringComparer.OrdinalIgnoreCase);

    [GeneratedRegex(@"\[https?://\S+\s+([^\]]+)\]|https?://\S+\s+\[([^\]]+)\]", RegexOptions.CultureInvariant)]
    private static partial Regex AniDbUrlMarkupRegex();

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex WhitespaceRegex();

    [GeneratedRegex(@"\{[a-zA-Z0-9_]+\}", RegexOptions.CultureInvariant)]
    private static partial Regex UnresolvedRoutePlaceholderRegex();

    /// <summary>
    /// Initialises a new instance of the <see cref="TokenMapBuilder"/> class.
    /// </summary>
    /// <param name="metadataService">Optional metadata service used for merged genre resolution.</param>
    /// <param name="webUiService">Optional web UI service used to construct Shoko Web UI deep links.</param>
    /// <param name="logger">Optional logger.</param>
    public TokenMapBuilder(
        IMetadataService? metadataService = null,
        IWebUIService? webUiService = null,
        ILogger<TokenMapBuilder>? logger = null)
    {
        _metadataService = metadataService;
        _webUiService = webUiService;
        _logger = logger;
    }

    /// <summary>
    /// Builds a token map for a <see cref="IVideoReleaseService.ReleaseSaved"/> event.
    /// </summary>
    /// <param name="args">Release saved event arguments.</param>
    /// <param name="shokoWebUiBaseUrl">Optional user-configured Shoko Web UI base URL.</param>
    /// <returns>Dictionary of resolved tokens keyed without braces.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="args"/> is <c>null</c>.</exception>
    public IReadOnlyDictionary<string, string?> BuildForReleaseSaved(
        VideoReleaseSavedEventArgs args,
        string? shokoWebUiBaseUrl = null)
    {
        ArgumentNullException.ThrowIfNull(args);

        var video = args.Video;
        var series = video?.Series?.FirstOrDefault();
        var episodes = video?.Episodes?.Where(e => e is not null).ToList() ?? [];
        return BuildForReleaseSaved(args, shokoWebUiBaseUrl, series, episodes);
    }

    internal IReadOnlyDictionary<string, string?> BuildForReleaseSaved(
        VideoReleaseSavedEventArgs args,
        string? shokoWebUiBaseUrl,
        IShokoSeries? series,
        IReadOnlyList<IShokoEpisode> episodes)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(episodes);

        var tokens = new Dictionary<string, string?>(StringComparer.Ordinal);
        PopulateSeriesTokens(tokens, series);
        PopulateEpisodeTokens(tokens, episodes);
        PopulateMediaAndFileTokens(tokens, args.Video, args.ReleaseInfo);
        PopulateReleaseSummaryTokens(tokens, series, episodes, args.Video?.LocalID, shokoWebUiBaseUrl, preserveExistingUrl: false);
        return tokens;
    }

    internal IReadOnlyDictionary<string, string?> RefreshReleaseTokens(
        IReadOnlyDictionary<string, string?> existingTokens,
        IShokoSeries series,
        IReadOnlyList<IShokoEpisode> episodes,
        int videoId,
        string? shokoWebUiBaseUrl)
    {
        ArgumentNullException.ThrowIfNull(existingTokens);
        ArgumentNullException.ThrowIfNull(series);
        ArgumentNullException.ThrowIfNull(episodes);

        var tokens = new Dictionary<string, string?>(existingTokens, StringComparer.Ordinal);
        PopulateSeriesTokens(tokens, series);
        if (episodes.Count > 0)
            PopulateEpisodeTokens(tokens, episodes);

        var preserveExistingUrl = episodes.Count == 0
            && series.Type != AnimeType.Movie
            && !string.IsNullOrWhiteSpace(existingTokens.GetValueOrDefault("series.title"))
            && !string.IsNullOrWhiteSpace(existingTokens.GetValueOrDefault("embed.url"));
        PopulateReleaseSummaryTokens(tokens, series, episodes, videoId > 0 ? videoId : null, shokoWebUiBaseUrl, preserveExistingUrl);
        return tokens;
    }

    private void PopulateReleaseSummaryTokens(
        Dictionary<string, string?> tokens,
        IShokoSeries? series,
        IReadOnlyList<IShokoEpisode> episodes,
        int? videoId,
        string? shokoWebUiBaseUrl,
        bool preserveExistingUrl)
    {
        var singleEpisode = episodes.Count == 1 ? episodes[0] : null;
        var isMovie = series?.Type == AnimeType.Movie;

        var seriesTitle = tokens.GetValueOrDefault("series.title");
        var seriesYear = tokens.GetValueOrDefault("series.year");
        var episodeCode = tokens.GetValueOrDefault("episode.code");
        var episodeTitle = tokens.GetValueOrDefault("episode.title");
        var fileName = tokens.GetValueOrDefault("file.name");

        if (isMovie)
        {
            var isMultiPartMovie = episodes.Count > 1 ||
                (series is not null &&
                 (series.EpisodeCounts?.Episodes > 1 ||
                  series.Episodes?.Count(e => e?.Type == EpisodeType.Episode) > 1));
            var appendEpisodeCode = isMultiPartMovie || singleEpisode?.Type is not null and not EpisodeType.Episode;
            tokens["embed.title"] = FormatMovieMatchedTitle(seriesTitle, seriesYear, episodeCode, appendEpisodeCode, fileName);
            tokens["embed.status"] = "Movie Matched";
        }
        else
        {
            tokens["embed.title"] = FormatEpisodeMatchedTitle(seriesTitle, episodeCode, episodeTitle, fileName);
            tokens["embed.status"] = "Episode Matched";
        }

        if (preserveExistingUrl)
            return;

        var linkOrder = !isMovie && singleEpisode is not null ? SingleEpisodeLinkOrder : SeriesOrMovieLinkOrder;
        SetIfNotEmpty(
            tokens,
            "embed.url",
            BuildWebUiUrl(
                shokoWebUiBaseUrl,
                linkOrder,
                series?.LocalID,
                singleEpisode?.LocalID,
                videoId));
    }

    /// <summary>
    /// Builds a token map for a debounced batch of non-movie <see cref="IVideoReleaseService.ReleaseSaved"/> events.
    /// </summary>
    /// <param name="items">Ordered episode snapshots belonging to the same series.</param>
    /// <param name="shokoWebUiBaseUrl">Optional user-configured Shoko Web UI base URL.</param>
    /// <returns>Dictionary of resolved batch, series, and link tokens keyed without braces.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="items"/> is <c>null</c>.</exception>
    /// <exception cref="ArgumentException"><paramref name="items"/> is empty.</exception>
    public IReadOnlyDictionary<string, string?> BuildForEpisodesBatched(
        IReadOnlyList<EpisodeBatchItem> items,
        string? shokoWebUiBaseUrl = null) =>
        BuildForEpisodesBatched(items, shokoWebUiBaseUrl, refreshedSeries: null);

    internal IReadOnlyDictionary<string, string?> BuildForEpisodesBatched(
        IReadOnlyList<EpisodeBatchItem> items,
        string? shokoWebUiBaseUrl,
        IShokoSeries? refreshedSeries)
    {
        ArgumentNullException.ThrowIfNull(items);
        if (items.Count == 0)
            throw new ArgumentException("Batch must contain at least one episode item.", nameof(items));

        var tokens = new Dictionary<string, string?>(StringComparer.Ordinal);
        int seriesIdForUrl;
        if (refreshedSeries is not null)
        {
            PopulateSeriesTokens(tokens, refreshedSeries);
            seriesIdForUrl = refreshedSeries.LocalID > 0
                ? refreshedSeries.LocalID
                : items.LastOrDefault(i => i.SeriesId > 0)?.SeriesId ?? items[0].SeriesId;
        }
        else
        {
            var seriesSource = items.LastOrDefault(i => !string.IsNullOrWhiteSpace(i.SingleTokens?.GetValueOrDefault("series.title")))
                ?? items[0];
            if (seriesSource.SingleTokens is not null)
            {
                foreach (var (key, value) in seriesSource.SingleTokens)
                {
                    if ((key.StartsWith("series.", StringComparison.Ordinal)
                            || key.StartsWith("link.", StringComparison.Ordinal)
                            || string.Equals(key, "links", StringComparison.Ordinal))
                        && !string.IsNullOrWhiteSpace(value))
                    {
                        tokens[key] = value;
                    }
                }
            }

            seriesIdForUrl = seriesSource.SeriesId > 0 ? seriesSource.SeriesId : items[0].SeriesId;
        }

        var distinctEpisodes = items
            .Where(i => i.Episodes is not null)
            .SelectMany(i => i.Episodes)
            .Distinct()
            .ToList();

        var batchCount = distinctEpisodes.Count > 0 ? distinctEpisodes.Count : items.Count;
        var countText = batchCount.ToString(CultureInfo.InvariantCulture);

        tokens["embed.title"] = FormatMovieHeading(tokens.GetValueOrDefault("series.title"), tokens.GetValueOrDefault("series.year"))
            ?? "Unknown";
        tokens["batch.count"] = countText;
        tokens["embed.status"] = batchCount == 1
            ? "1 Episode Matched"
            : $"{countText} Episodes Matched";

        SetIfNotEmpty(tokens, "batch.episodes", FormatBatchedEpisodes(distinctEpisodes));

        var seenVideoIds = new HashSet<int>();
        var totalBytes = 0L;
        foreach (var item in items)
        {
            if (item.VideoId > 0 && !seenVideoIds.Add(item.VideoId))
                continue;

            totalBytes += Math.Max(0L, item.FileSizeBytes);
        }

        if (totalBytes > 0)
            tokens["batch.total_size"] = FormatFileSize(totalBytes);

        if (DeduplicateNames(items.Select(i => i.ReleaseGroup)) is { } groups)
            tokens["batch.groups"] = TemplateRenderer.Truncate(groups, 256);

        if (DeduplicateNames(items.Select(i => i.Quality)) is { } qualities)
            tokens["batch.qualities"] = TemplateRenderer.Truncate(qualities, 256);

        SetIfNotEmpty(
            tokens,
            "embed.url",
            BuildWebUiUrl(shokoWebUiBaseUrl, SeriesAddedLinkOrder, seriesIdForUrl > 0 ? seriesIdForUrl : null, null, null));

        return tokens;
    }

    /// <summary>
    /// Builds a token map for a <see cref="IMetadataService.SeriesAdded"/> event.
    /// </summary>
    /// <param name="args">Series info updated event arguments.</param>
    /// <param name="shokoWebUiBaseUrl">Optional user-configured Shoko Web UI base URL.</param>
    /// <returns>Dictionary of resolved tokens keyed without braces.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="args"/> is <c>null</c>.</exception>
    public IReadOnlyDictionary<string, string?> BuildForSeriesAdded(
        SeriesInfoUpdatedEventArgs args,
        string? shokoWebUiBaseUrl = null)
    {
        ArgumentNullException.ThrowIfNull(args);

        var tokens = new Dictionary<string, string?>(StringComparer.Ordinal);
        var series = args.SeriesInfo;
        PopulateSeriesTokens(tokens, series);

        var seriesTitle = tokens.GetValueOrDefault("series.title");
        var seriesYear = tokens.GetValueOrDefault("series.year");
        var isMovie = series?.Type == AnimeType.Movie;

        tokens["embed.title"] = isMovie
            ? FormatMovieHeading(seriesTitle, seriesYear) ?? "Unknown"
            : seriesTitle ?? "Unknown";
        tokens["embed.status"] = "Series Added";

        var shokoSeriesId = series is IShokoSeries shokoSeries && shokoSeries.LocalID > 0
            ? shokoSeries.LocalID
            : series?.ShokoSeriesIDs?.FirstOrDefault(id => id > 0);
        SetIfNotEmpty(
            tokens,
            "embed.url",
            BuildWebUiUrl(shokoWebUiBaseUrl, SeriesAddedLinkOrder, shokoSeriesId, null, null));

        return tokens;
    }

    /// <summary>
    /// Builds a token map for a failed <see cref="IVideoReleaseService.SearchCompleted"/> event (<c>MappingFailed</c>).
    /// </summary>
    /// <param name="args">Release search completed event arguments.</param>
    /// <param name="shokoWebUiBaseUrl">Optional user-configured Shoko Web UI base URL.</param>
    /// <returns>Dictionary of resolved tokens keyed without braces.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="args"/> is <c>null</c>.</exception>
    public IReadOnlyDictionary<string, string?> BuildForMappingFailed(
        VideoReleaseSearchCompletedEventArgs args,
        string? shokoWebUiBaseUrl = null)
    {
        ArgumentNullException.ThrowIfNull(args);

        var tokens = new Dictionary<string, string?>(StringComparer.Ordinal);
        var video = args.Video;
        PopulateMediaAndFileTokens(tokens, video, args.ReleaseInfo);

        tokens["embed.title"] = FirstNonEmpty(tokens.GetValueOrDefault("file.name"), tokens.GetValueOrDefault("file.ed2k")) ?? "Unknown";
        tokens["embed.status"] = "Manual interaction needed";
        SetIfNotEmpty(tokens, "error.message", args.Exception?.Message);
        SetIfNotEmpty(
            tokens,
            "embed.url",
            BuildWebUiUrl(shokoWebUiBaseUrl, MappingFailedLinkOrder, null, null, video?.LocalID));

        return tokens;
    }

    /// <summary>
    /// Returns a token map with independent series and episode title language overrides applied without
    /// mutating <paramref name="baseTokens"/>, recomputing <c>embed.title</c> when either title changes.
    /// </summary>
    /// <param name="baseTokens">Base token dictionary derived from Shoko Server's default preferences.</param>
    /// <param name="seriesTitles">Snapshotted series title candidates.</param>
    /// <param name="episodeTitles">Snapshotted episode title candidates.</param>
    /// <param name="seriesLanguageOverride">Optional series title language override (<c>null</c> keeps default).</param>
    /// <param name="episodeLanguageOverride">Optional episode title language override (<c>null</c> keeps default).</param>
    /// <returns>
    /// <paramref name="baseTokens"/> unchanged when no override applies or neither resolved title differs;
    /// otherwise a cloned dictionary with updated title tokens and recomputed <c>embed.title</c>.
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="baseTokens"/> is <c>null</c>.</exception>
    public static IReadOnlyDictionary<string, string?> ApplyTitleLanguageOverrides(
        IReadOnlyDictionary<string, string?> baseTokens,
        IReadOnlyList<TitleCandidate>? seriesTitles,
        IReadOnlyList<TitleCandidate>? episodeTitles,
        TitleLanguage? seriesLanguageOverride,
        TitleLanguage? episodeLanguageOverride)
    {
        ArgumentNullException.ThrowIfNull(baseTokens);

        if (seriesLanguageOverride is null && episodeLanguageOverride is null)
            return baseTokens;

        var baseSeriesTitle = baseTokens.GetValueOrDefault("series.title");
        var baseEpisodeTitle = baseTokens.GetValueOrDefault("episode.title");
        var hasEpisodeTitle = baseTokens.ContainsKey("episode.title");

        var resolvedSeriesTitle = seriesLanguageOverride is not null
            ? NonEmptyOrNull(TitleResolver.ResolveTitle(baseSeriesTitle, seriesTitles, seriesLanguageOverride))
            : NonEmptyOrNull(baseSeriesTitle);

        var resolvedEpisodeTitle = episodeLanguageOverride is not null && hasEpisodeTitle
            ? NonEmptyOrNull(TitleResolver.ResolveTitle(baseEpisodeTitle, episodeTitles, episodeLanguageOverride))
            : NonEmptyOrNull(baseEpisodeTitle);

        if (string.Equals(resolvedSeriesTitle, baseSeriesTitle, StringComparison.Ordinal)
            && string.Equals(resolvedEpisodeTitle, baseEpisodeTitle, StringComparison.Ordinal))
        {
            return baseTokens;
        }

        var updated = new Dictionary<string, string?>(baseTokens, StringComparer.Ordinal);
        if (resolvedSeriesTitle is not null)
            updated["series.title"] = resolvedSeriesTitle;

        if (hasEpisodeTitle && resolvedEpisodeTitle is not null)
            updated["episode.title"] = resolvedEpisodeTitle;

        var status = updated.GetValueOrDefault("embed.status");
        var seriesYear = updated.GetValueOrDefault("series.year");
        var episodeCode = updated.GetValueOrDefault("episode.code");
        var fileName = updated.GetValueOrDefault("file.name");

        if (string.Equals(status, "Episode Matched", StringComparison.Ordinal))
        {
            updated["embed.title"] = FormatEpisodeMatchedTitle(
                resolvedSeriesTitle,
                episodeCode,
                hasEpisodeTitle ? resolvedEpisodeTitle : null,
                fileName);
        }
        else if (string.Equals(status, "Movie Matched", StringComparison.Ordinal))
        {
            var baseMovieHeading = FormatMovieHeading(baseSeriesTitle, seriesYear);
            var appendEpisodeCode = baseMovieHeading is not null
                && !string.IsNullOrWhiteSpace(episodeCode)
                && string.Equals(baseTokens.GetValueOrDefault("embed.title"), $"{baseMovieHeading} - {episodeCode}", StringComparison.Ordinal);
            updated["embed.title"] = FormatMovieMatchedTitle(
                resolvedSeriesTitle,
                seriesYear,
                episodeCode,
                appendEpisodeCode,
                fileName);
        }
        else if (updated.ContainsKey("batch.count"))
        {
            updated["embed.title"] = FormatMovieHeading(resolvedSeriesTitle, seriesYear) ?? "Unknown";
        }
        else if (string.Equals(status, "Series Added", StringComparison.Ordinal))
        {
            updated["embed.title"] = string.Equals(updated.GetValueOrDefault("series.type"), "Movie", StringComparison.Ordinal)
                ? FormatMovieHeading(resolvedSeriesTitle, seriesYear) ?? "Unknown"
                : resolvedSeriesTitle ?? "Unknown";
        }
        else if (string.Equals(status, "Series Removed", StringComparison.Ordinal))
        {
            updated["embed.title"] = resolvedSeriesTitle ?? "Unknown";
        }

        return updated;
    }

    /// <summary>
    /// Creates a realistic sample anime token map used for one-click test notifications and template previews.
    /// </summary>
    /// <param name="shokoWebUiBaseUrl">Optional validated Shoko Web UI base URL.</param>
    /// <param name="seriesTitleLanguageOverride">Optional series title language override (<c>null</c> keeps default).</param>
    /// <param name="episodeTitleLanguageOverride">Optional episode title language override (<c>null</c> keeps default).</param>
    /// <returns>Dictionary containing sample values for all smart and atomic tokens.</returns>
    public static IReadOnlyDictionary<string, string?> CreateSampleTokenMap(
        string? shokoWebUiBaseUrl = null,
        TitleLanguage? seriesTitleLanguageOverride = null,
        TitleLanguage? episodeTitleLanguageOverride = null)
    {
        var tokens = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["embed.title"] = "Frieren: Beyond Journey's End - Episode 7 - Like a Fairy Tale",
            ["embed.status"] = "Episode Matched",
            ["series.title"] = "Frieren: Beyond Journey's End",
            ["series.year"] = "2023",
            ["series.type"] = "TV",
            ["series.overview"] = "After a ten-year quest alongside the hero Himmel to defeat the Demon King, the elven mage Frieren begins a new journey to understand humanity and the fleeting nature of time.",
            ["series.rating"] = "9.1",
            ["series.genres"] = "Adventure, Drama, Fantasy",
            ["episode.code"] = "Episode 7",
            ["episode.title"] = "Like a Fairy Tale",
            ["episode.overview"] = "Frieren, Fern, and Stark arrive at a fortified city in the northern plateau where statues commemorate heroes long forgotten, forcing Frieren to confront Aura the Guillotine's envoys.",
            ["episode.air_date"] = "2023-10-20",
            ["tmdb.season"] = "1",
            ["tmdb.episode"] = "7",
            ["tmdb.season_padded"] = "01",
            ["tmdb.episode_padded"] = "07",
            ["media.source"] = "BluRay",
            ["media.resolution"] = "1080p",
            ["media.hdr"] = null,
            ["media.quality"] = "BluRay-1080p",
            ["media.video_codec"] = "h265",
            ["media.audio_codec"] = "flac",
            ["media.audio_channels"] = "2.0",
            ["media.codecs"] = "h265 / flac 2.0",
            ["media.languages"] = "jpn / eng",
            ["media.subtitles"] = "eng",
            ["release.group"] = "SubsPlease",
            ["release.provider"] = "AniDB",
            ["release.filename"] = "[SubsPlease] Sousou no Frieren - 07 (1080p) [A1B2C3D4].mkv",
            ["release.code_block"] = "```\n[SubsPlease] Sousou no Frieren - 07 (1080p) [A1B2C3D4].mkv\n```",
            ["file.name"] = "[SubsPlease] Sousou no Frieren - 07 (1080p) [A1B2C3D4].mkv",
            ["file.path"] = "/anime/Frieren/[SubsPlease] Sousou no Frieren - 07 (1080p) [A1B2C3D4].mkv",
            ["file.size"] = "1.4 GB",
            ["file.ed2k"] = "0123456789ABCDEF0123456789ABCDEF",
            ["link.anidb"] = "[AniDB](https://anidb.net/anime/17617)",
            ["link.tmdb"] = "[TMDB](https://www.themoviedb.org/tv/209867)",
            ["link.mal"] = "[MAL](https://myanimelist.net/anime/52991)",
            ["link.imdb"] = "[IMDb](https://www.imdb.com/title/tt22248376)",
            ["links"] = "[AniDB](https://anidb.net/anime/17617) / [TMDB](https://www.themoviedb.org/tv/209867) / [MAL](https://myanimelist.net/anime/52991) / [IMDb](https://www.imdb.com/title/tt22248376)",
        };

        if (TryParseBaseUri(shokoWebUiBaseUrl, out var baseUri))
            tokens["embed.url"] = CombineUri(baseUri, "/webui", "/collection/series/1");

        return ApplyTitleLanguageOverrides(
            tokens,
            SampleSeriesTitles,
            SampleEpisodeTitles,
            seriesTitleLanguageOverride,
            episodeTitleLanguageOverride);
    }

    /// <summary>
    /// Creates realistic per-card sample token maps used by the Settings UI live preview and target tests.
    /// </summary>
    /// <param name="shokoWebUiBaseUrl">Optional validated Shoko Web UI base URL.</param>
    /// <param name="seriesTitleLanguageOverride">Optional series title language override (<c>null</c> keeps default).</param>
    /// <param name="episodeTitleLanguageOverride">Optional episode title language override (<c>null</c> keeps default).</param>
    /// <returns>Sample token maps keyed by <see cref="NotificationTemplateSet"/> card property name.</returns>
    public static IReadOnlyDictionary<string, IReadOnlyDictionary<string, string?>> CreateSampleTokenMaps(
        string? shokoWebUiBaseUrl = null,
        TitleLanguage? seriesTitleLanguageOverride = null,
        TitleLanguage? episodeTitleLanguageOverride = null)
    {
        var episode = CreateSampleTokenMap(
            shokoWebUiBaseUrl,
            seriesTitleLanguageOverride,
            episodeTitleLanguageOverride);
        var seriesTitle = episode.GetValueOrDefault("series.title") ?? "Unknown";
        var seriesHeading = FormatMovieHeading(episode.GetValueOrDefault("series.title"), episode.GetValueOrDefault("series.year")) ?? "Unknown";

        return new Dictionary<string, IReadOnlyDictionary<string, string?>>(StringComparer.Ordinal)
        {
            [nameof(NotificationTemplateSet.EpisodeMatched)] = episode,
            [nameof(NotificationTemplateSet.MovieMatched)] = DeriveSampleTokenMap(
                episode,
                ["embed.", "series.", "media.", "release.", "file.", "link"],
                ("series.type", "Movie"),
                ("embed.title", seriesHeading),
                ("embed.status", "Movie Matched")),
            [nameof(NotificationTemplateSet.EpisodesBatched)] = DeriveSampleTokenMap(
                episode,
                ["series.", "link", "embed.url"],
                ("embed.title", seriesHeading),
                ("embed.status", "12 Episodes Matched"),
                ("batch.count", "12"),
                ("batch.episodes", "E01–E12"),
                ("batch.total_size", "16.8 GB"),
                ("batch.groups", "SubsPlease"),
                ("batch.qualities", "BluRay-1080p")),
            [nameof(NotificationTemplateSet.SeriesAdded)] = DeriveSampleTokenMap(
                episode,
                ["series.", "link", "embed.url"],
                ("embed.title", seriesTitle),
                ("embed.status", "Series Added")),
            [nameof(NotificationTemplateSet.ManualInteractionNeeded)] = DeriveSampleTokenMap(
                episode,
                ["media.", "release.", "file.", "embed.url"],
                ("embed.title", episode["file.name"] ?? "Unknown"),
                ("embed.status", "Manual interaction needed"),
                ("error.message", "No matching release was found on AniDB for this file.")),
        };
    }

    private static IReadOnlyDictionary<string, string?> DeriveSampleTokenMap(
        IReadOnlyDictionary<string, string?> source,
        string[] keepPrefixes,
        params (string Key, string Value)[] overrides)
    {
        var derived = source
            .Where(pair => keepPrefixes.Any(prefix => pair.Key.StartsWith(prefix, StringComparison.Ordinal)))
            .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);

        foreach (var (key, value) in overrides)
            derived[key] = value;

        return derived;
    }

    private void PopulateSeriesTokens(Dictionary<string, string?> tokens, ISeries? series)
    {
        if (series is null)
            return;

        SetIfNotEmpty(tokens, "series.title", series.Title);
        if (series.AirDate is { } airDate)
            tokens["series.year"] = airDate.Year.ToString(CultureInfo.InvariantCulture);

        if (series.Type != AnimeType.Unknown)
            tokens["series.type"] = series.Type.ToString();

        SetIfNotEmpty(tokens, "series.overview", FormatOverview(GetOverviewText(series)));

        if (series.Rating > 0)
            tokens["series.rating"] = series.Rating.ToString("0.0", CultureInfo.InvariantCulture);

        SetIfNotEmpty(tokens, "series.genres", ExtractGenres(series));
        PopulateLinkTokens(tokens, series);
    }

    private static void PopulateEpisodeTokens(Dictionary<string, string?> tokens, IReadOnlyList<IShokoEpisode> episodes)
    {
        if (episodes.Count == 0)
            return;

        if (episodes.Count == 1)
        {
            var episode = episodes[0];
            tokens["episode.code"] = FormatEpisodeCode(episode.Type, episode.EpisodeNumber);
            SetIfNotEmpty(tokens, "episode.title", episode.Title);
            SetIfNotEmpty(tokens, "episode.overview", FormatOverview(GetOverviewText(episode)));
            if (episode.AirDate is { } airDate)
                tokens["episode.air_date"] = airDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

            var tmdbEpisode = episode.LinkedEpisodes?.FirstOrDefault(e => e is not null && (e.Source ?? e.ID?.Source) == MetadataSource.TMDB);
            if (tmdbEpisode is not null)
            {
                if (tmdbEpisode.SeasonNumber is { } season)
                {
                    tokens["tmdb.season"] = season.ToString(CultureInfo.InvariantCulture);
                    tokens["tmdb.season_padded"] = season.ToString("D2", CultureInfo.InvariantCulture);
                }

                if (tmdbEpisode.EpisodeNumber > 0)
                {
                    tokens["tmdb.episode"] = tmdbEpisode.EpisodeNumber.ToString(CultureInfo.InvariantCulture);
                    tokens["tmdb.episode_padded"] = tmdbEpisode.EpisodeNumber.ToString("D2", CultureInfo.InvariantCulture);
                }
            }

            return;
        }

        SetIfNotEmpty(tokens, "episode.code", FormatMultiEpisodeCode(episodes));
    }

    private static void PopulateMediaAndFileTokens(
        Dictionary<string, string?> tokens,
        IVideo? video,
        IReleaseInfo? releaseInfo)
    {
        var primaryFile = ResolvePrimaryFile(video);
        var fileName = FirstNonEmpty(primaryFile?.FileName, video?.EarliestKnownName);
        SetIfNotEmpty(tokens, "file.name", fileName);
        if (primaryFile is not null)
            SetIfNotEmpty(tokens, "file.path", FirstNonEmpty(primaryFile.RelativePath, SafeGetFilePath(primaryFile)));

        var size = ResolveFileSize(primaryFile, video);
        if (size > 0)
            tokens["file.size"] = FormatFileSize(size);

        SetIfNotEmpty(tokens, "file.ed2k", video?.ED2K);

        string? mediaSource = null;
        if (releaseInfo is not null)
        {
            var groupName = FirstNonEmpty(releaseInfo.Group?.Name, releaseInfo.Group?.ShortName);
            SetIfNotEmpty(tokens, "release.group", groupName);
            SetIfNotEmpty(tokens, "release.provider", releaseInfo.ProviderName);

            if (releaseInfo.Source is not ReleaseSource.Unknown and not ReleaseSource.Other)
            {
                mediaSource = releaseInfo.Source.ToString();
                tokens["media.source"] = mediaSource;
            }
        }

        var releaseFilename = FirstNonEmpty(releaseInfo?.OriginalFilename, fileName);
        if (releaseFilename is not null)
        {
            tokens["release.filename"] = releaseFilename;
            tokens["release.code_block"] = $"```\n{releaseFilename.Replace("```", "``\u200B`", StringComparison.Ordinal)}\n```";
        }

        PopulateTechnicalMediaTokens(tokens, video, releaseInfo, mediaSource);
    }

    private static void PopulateTechnicalMediaTokens(
        Dictionary<string, string?> tokens,
        IVideo? video,
        IReleaseInfo? releaseInfo,
        string? mediaSource)
    {
        var mediaInfo = video?.MediaInfo;
        var videoStream = mediaInfo?.VideoStream ?? mediaInfo?.VideoStreams?.FirstOrDefault();
        var audioStream = mediaInfo?.AudioStreams?.FirstOrDefault(s => s is not null && s.IsDefault)
            ?? mediaInfo?.AudioStreams?.FirstOrDefault(s => s is not null);

        var resolution = ResolveResolution(videoStream);
        var hdr = NonEmptyOrNull(videoStream?.Format?.HDR);

        SetIfNotEmpty(tokens, "media.resolution", resolution);
        SetIfNotEmpty(tokens, "media.hdr", hdr);

        var qualityBase = JoinPair(mediaSource, resolution, "-");
        SetIfNotEmpty(tokens, "media.quality", JoinPair(qualityBase, hdr, " "));

        var videoCodec = FirstNonEmpty(
            videoStream?.Codec?.Simplified,
            videoStream?.Codec?.Name,
            videoStream?.Format?.Name);
        var audioCodec = FirstNonEmpty(
            audioStream?.Codec?.Simplified,
            audioStream?.Format?.Name,
            audioStream?.Codec?.Name);
        var audioChannels = FormatAudioChannels(audioStream?.Channels ?? 0);

        SetIfNotEmpty(tokens, "media.video_codec", videoCodec);
        SetIfNotEmpty(tokens, "media.audio_codec", audioCodec);
        SetIfNotEmpty(tokens, "media.audio_channels", audioChannels);

        var audioSummary = JoinPair(audioCodec, audioChannels, " ");
        SetIfNotEmpty(tokens, "media.codecs", JoinPair(videoCodec, audioSummary, " / "));

        SetIfNotEmpty(
            tokens,
            "media.languages",
            ExtractLanguageList(
                mediaInfo?.AudioStreams,
                video?.AudioLanguages,
                releaseInfo?.MediaInfo?.AudioLanguages));

        SetIfNotEmpty(
            tokens,
            "media.subtitles",
            ExtractLanguageList(
                mediaInfo?.TextStreams,
                video?.SubtitleLanguages,
                releaseInfo?.MediaInfo?.SubtitleLanguages));
    }

    private string? ExtractGenres(ISeries series)
    {
        var shokoSeries = series as IShokoSeries;
        if (_metadataService is not null && shokoSeries is { AnidbAnimeID: > 0 })
        {
            var merged = _metadataService.GetMergedGenres(shokoSeries.AnidbAnimeID);
            if (merged is { Count: > 0 })
            {
                var names = DeduplicateNames(merged.Select(t => t?.Name));
                if (names is not null)
                    return names;
            }
        }

        var fallbackTags = shokoSeries?.AnidbAnime?.Tags?.Cast<ITag>()
            ?? series.Tags;
        if (fallbackTags is null)
            return null;

        var genreNames = fallbackTags
            .Where(t => t is not null
                && t.Kind == TagKind.Genre
                && !t.IsSpoiler
                && !t.IsRestricted
                && t is not IAnidbTagForAnime { IsLocalSpoiler: true })
            .Select(t => t.Name);

        return DeduplicateNames(genreNames);
    }

    private static void PopulateLinkTokens(Dictionary<string, string?> tokens, ISeries series)
    {
        var shokoSeries = series as IShokoSeries;
        var anidbId = shokoSeries?.AnidbAnimeID > 0
            ? shokoSeries.AnidbAnimeID
            : (series.Source ?? series.ID?.Source) == MetadataSource.AniDB && series.ID is not null && series.ID.TryGetNumericID<int>(out var parsedAnidbId) && parsedAnidbId > 0
                ? parsedAnidbId
                : (int?)null;

        var anidbLink = anidbId is { } anidbAnimeId ? $"[AniDB](https://anidb.net/anime/{anidbAnimeId})" : null;
        var tmdbLink = ResolveTmdbLink(series, shokoSeries);
        var malLink = ResolveMalLink(series, shokoSeries);
        var imdbLink = ResolveImdbLink(series, shokoSeries);

        SetIfNotEmpty(tokens, "link.anidb", anidbLink);
        SetIfNotEmpty(tokens, "link.tmdb", tmdbLink);
        SetIfNotEmpty(tokens, "link.mal", malLink);
        SetIfNotEmpty(tokens, "link.imdb", imdbLink);

        var combined = new[] { anidbLink, tmdbLink, malLink, imdbLink }
            .Where(l => !string.IsNullOrWhiteSpace(l))
            .ToArray();
        if (combined.Length > 0)
            tokens["links"] = string.Join(" / ", combined);
    }

    private static string? ResolveTmdbLink(ISeries series, IShokoSeries? shokoSeries)
    {
        var linkedMovie = shokoSeries?.LinkedMovies?.FirstOrDefault(m => m is not null && (m.Source ?? m.ID?.Source) == MetadataSource.TMDB);
        if (linkedMovie is not null && !string.IsNullOrWhiteSpace(linkedMovie.ID?.ID))
            return $"[TMDB](https://www.themoviedb.org/movie/{linkedMovie.ID.ID})";

        var linkedSeries = shokoSeries?.LinkedSeries?.FirstOrDefault(s => s is not null && (s.Source ?? s.ID?.Source) == MetadataSource.TMDB);
        if (linkedSeries is not null && !string.IsNullOrWhiteSpace(linkedSeries.ID?.ID))
            return $"[TMDB](https://www.themoviedb.org/tv/{linkedSeries.ID.ID})";

        var movieXref = series.MetadataMovieCrossReferences?.FirstOrDefault(x => x?.Source == MetadataSource.TMDB && x.ProviderID is not null);
        if (movieXref?.ProviderID is { } movieProviderId && !string.IsNullOrWhiteSpace(movieProviderId.ID))
            return $"[TMDB](https://www.themoviedb.org/movie/{movieProviderId.ID})";

        var seriesXref = series.MetadataSeriesCrossReferences?.FirstOrDefault(x => x?.Source == MetadataSource.TMDB && x.ProviderID is not null);
        if (seriesXref?.ProviderID is { } seriesProviderId && !string.IsNullOrWhiteSpace(seriesProviderId.ID))
        {
            var segment = seriesProviderId.EntityType == MetadataEntityType.Movie ? "movie" : "tv";
            return $"[TMDB](https://www.themoviedb.org/{segment}/{seriesProviderId.ID})";
        }

        return null;
    }

    private static string? ResolveMalLink(ISeries series, IShokoSeries? shokoSeries)
    {
        var malId = shokoSeries?.AnidbAnime?.MalIDs?.FirstOrDefault(id => id > 0);
        if (malId is > 0)
            return $"[MAL](https://myanimelist.net/anime/{malId.Value})";

        var resource = FindCrossReferenceResource(series, shokoSeries, "MAL", "MyAnimeList");
        return FormatResourceLink(resource, "MAL", "https://myanimelist.net/anime/");
    }

    private static string? ResolveImdbLink(ISeries series, IShokoSeries? shokoSeries)
    {
        foreach (var candidate in EnumerateRelatedMetadata(series, shokoSeries))
        {
            var imdbGuid = candidate.CrossSourceIDs?.FirstOrDefault(id =>
                id is not null &&
                string.Equals(id.Source?.Value, "imdb", StringComparison.OrdinalIgnoreCase) &&
                !string.IsNullOrWhiteSpace(id.ID));
            if (imdbGuid is not null)
                return $"[IMDb](https://www.imdb.com/title/{imdbGuid.ID})";
        }

        var resource = FindCrossReferenceResource(series, shokoSeries, "IMDb");
        return FormatResourceLink(resource, "IMDb", "https://www.imdb.com/title/");
    }

    private static string? FormatResourceLink(Resource? resource, string label, string idUrlPrefix)
    {
        if (resource is null)
            return null;

        if (!string.IsNullOrWhiteSpace(resource.ID))
            return $"[{label}]({idUrlPrefix}{resource.ID.Trim()})";

        return IsHttpUrl(resource.Url) ? $"[{label}]({resource.Url})" : null;
    }

    private static IEnumerable<IWithCrossSources> EnumerateRelatedMetadata(ISeries series, IShokoSeries? shokoSeries)
    {
        yield return series;

        if (shokoSeries?.AnidbAnime is { } anime)
            yield return anime;

        if (shokoSeries?.LinkedMovies is { } linkedMovies)
        {
            foreach (var movie in linkedMovies)
            {
                if (movie is not null)
                    yield return movie;
            }
        }

        if (shokoSeries?.LinkedSeries is { } linkedSeries)
        {
            foreach (var linked in linkedSeries)
            {
                if (linked is not null)
                    yield return linked;
            }
        }
    }

    private static Resource? FindCrossReferenceResource(ISeries series, IShokoSeries? shokoSeries, params string[] exactNames)
    {
        foreach (var holder in EnumerateRelatedMetadata(series, shokoSeries).OfType<IWithResources>())
        {
            var resources = holder.Resources;
            if (resources is null)
                continue;

            foreach (var resource in resources)
            {
                if (resource is null || resource.Type != ResourceType.CrossReference || string.IsNullOrWhiteSpace(resource.Name))
                    continue;

                var trimmedName = resource.Name.Trim();
                if (exactNames.Any(n => string.Equals(trimmedName, n, StringComparison.OrdinalIgnoreCase)))
                    return resource;
            }
        }

        return null;
    }

    private string? BuildWebUiUrl(
        string? rawBaseUrl,
        IReadOnlyList<WebUILinkType> linkPriority,
        int? seriesId,
        int? episodeId,
        int? videoId)
    {
        if (string.IsNullOrWhiteSpace(rawBaseUrl))
            return null;

        if (!TryParseBaseUri(rawBaseUrl, out var baseUri))
        {
            var trimmed = rawBaseUrl.Trim();
            if (_loggedInvalidBaseUrls.TryAdd(trimmed, 0))
                _logger?.LogWarning("Ignoring invalid ShokoWebUiBaseUrl '{BaseUrl}'; expected an absolute http or https URI.", trimmed);
            return null;
        }

        var activeProvider = _webUiService?.ActiveProvider;
        if (activeProvider?.Links is null)
            return null;

        foreach (var linkType in linkPriority)
        {
            if (!activeProvider.Links.TryGetValue(linkType, out var template) || string.IsNullOrWhiteSpace(template))
                continue;

            var route = template;
            if (seriesId is > 0)
                route = route.Replace("{seriesID}", seriesId.Value.ToString(CultureInfo.InvariantCulture), StringComparison.OrdinalIgnoreCase);
            if (episodeId is > 0)
                route = route.Replace("{episodeID}", episodeId.Value.ToString(CultureInfo.InvariantCulture), StringComparison.OrdinalIgnoreCase);
            if (videoId is > 0)
                route = route.Replace("{videoID}", videoId.Value.ToString(CultureInfo.InvariantCulture), StringComparison.OrdinalIgnoreCase);

            if (UnresolvedRoutePlaceholderRegex().IsMatch(route))
                continue;

            return CombineUri(baseUri, activeProvider.MountPath, route);
        }

        return null;
    }

    internal static bool TryParseBaseUri(string? rawBaseUrl, out Uri baseUri)
    {
        baseUri = null!;
        if (string.IsNullOrWhiteSpace(rawBaseUrl))
            return false;

        if (!Uri.TryCreate(rawBaseUrl.Trim(), UriKind.Absolute, out var parsed))
            return false;

        if (parsed.Scheme is not ("http" or "https") || string.IsNullOrWhiteSpace(parsed.Host))
            return false;

        baseUri = parsed;
        return true;
    }

    private static string CombineUri(Uri baseUri, string? mountPath, string? route)
    {
        var authority = baseUri.GetLeftPart(UriPartial.Authority);
        var pathParts = new List<string>();

        var basePath = baseUri.AbsolutePath.Trim('/');
        if (!string.IsNullOrEmpty(basePath))
            pathParts.Add(basePath);

        var trimmedMount = mountPath?.Trim('/');
        if (!string.IsNullOrEmpty(trimmedMount)
            && !basePath.Equals(trimmedMount, StringComparison.OrdinalIgnoreCase)
            && !basePath.EndsWith($"/{trimmedMount}", StringComparison.OrdinalIgnoreCase))
        {
            pathParts.Add(trimmedMount);
        }

        var trimmedRoute = route?.Trim('/');
        if (!string.IsNullOrEmpty(trimmedRoute))
            pathParts.Add(trimmedRoute);

        return pathParts.Count == 0
            ? $"{authority}/"
            : $"{authority}/{string.Join('/', pathParts)}";
    }

    private static string FormatEpisodeMatchedTitle(
        string? seriesTitle,
        string? episodeCode,
        string? episodeTitle,
        string? fileName)
    {
        var titleParts = new[] { seriesTitle, episodeCode, episodeTitle }
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .ToArray();
        return titleParts.Length > 0
            ? string.Join(" - ", titleParts)
            : fileName ?? "Unknown";
    }

    private static string FormatMovieMatchedTitle(
        string? seriesTitle,
        string? seriesYear,
        string? episodeCode,
        bool appendEpisodeCode,
        string? fileName)
    {
        var movieHeading = FormatMovieHeading(seriesTitle, seriesYear);
        return appendEpisodeCode && movieHeading is not null && episodeCode is not null
            ? $"{movieHeading} - {episodeCode}"
            : movieHeading ?? fileName ?? "Unknown";
    }

    private static string? FormatMovieHeading(string? title, string? year) =>
        string.IsNullOrWhiteSpace(title)
            ? null
            : string.IsNullOrWhiteSpace(year)
                ? title
                : $"{title} ({year})";

    private static string FormatEpisodeCode(EpisodeType type, int episodeNumber) =>
        type == EpisodeType.Episode
            ? $"Episode {episodeNumber}"
            : $"{type} {episodeNumber}";

    private static string FormatMultiEpisodeCode(IReadOnlyList<IShokoEpisode> episodes)
    {
        var groups = new List<(EpisodeType Type, List<int> Numbers)>();
        var groupIndices = new Dictionary<EpisodeType, int>();

        foreach (var episode in episodes)
        {
            if (!groupIndices.TryGetValue(episode.Type, out var groupIndex))
            {
                groupIndex = groups.Count;
                groupIndices[episode.Type] = groupIndex;
                groups.Add((episode.Type, []));
            }

            groups[groupIndex].Numbers.Add(episode.EpisodeNumber);
        }

        var parts = new List<string>(groups.Count);
        foreach (var (type, rawNumbers) in groups)
        {
            var numbers = rawNumbers.Distinct().OrderBy(n => n).ToList();
            var label = GetEpisodeTypeLabel(type, plural: numbers.Count > 1);
            parts.Add($"{label} {FormatNumberRuns(numbers)}");
        }

        return string.Join(", ", parts);
    }

    private static string GetEpisodeTypeLabel(EpisodeType type, bool plural) =>
        (type, plural) switch
        {
            (EpisodeType.Episode, true) => "Episodes",
            (EpisodeType.Episode, false) => "Episode",
            (EpisodeType.Credits, _) => "Credits",
            (EpisodeType.Parody, true) => "Parodies",
            (EpisodeType.Parody, false) => "Parody",
            (_, true) => $"{type}s",
            (_, false) => type.ToString(),
        };

    private static string FormatNumberRuns(IReadOnlyList<int> sortedNumbers, Func<int, string>? formatNumber = null)
    {
        var format = formatNumber ?? (static n => n.ToString(CultureInfo.InvariantCulture));
        var ranges = new List<string>();
        var start = sortedNumbers[0];
        var end = start;

        for (var i = 1; i < sortedNumbers.Count; i++)
        {
            var current = sortedNumbers[i];
            if (current == end + 1)
            {
                end = current;
                continue;
            }

            ranges.Add(start == end ? format(start) : $"{format(start)}\u2013{format(end)}");
            start = end = current;
        }

        ranges.Add(start == end ? format(start) : $"{format(start)}\u2013{format(end)}");
        return string.Join(", ", ranges);
    }

    private static string? FormatBatchedEpisodes(IReadOnlyList<(EpisodeType Type, int Number)> episodes)
    {
        if (episodes.Count == 0)
            return null;

        var parts = new List<string>();
        foreach (var group in episodes
            .GroupBy(e => e.Type)
            .Select(g => (Group: g, Meta: GetEpisodeTypeMetadata(g.Key)))
            .OrderBy(x => x.Meta.Order))
        {
            var prefix = group.Meta.Prefix;
            var numbers = group.Group.Select(e => e.Number).Distinct().OrderBy(n => n).ToList();
            parts.Add(FormatNumberRuns(numbers, n => string.Create(CultureInfo.InvariantCulture, $"{prefix}{n:D2}")));
        }

        return string.Join(", ", parts);
    }

    private static (int Order, string Prefix) GetEpisodeTypeMetadata(EpisodeType type) =>
        type switch
        {
            EpisodeType.Episode => (0, "E"),
            EpisodeType.Special => (1, "S"),
            EpisodeType.Credits => (2, "C"),
            EpisodeType.Trailer => (3, "T"),
            EpisodeType.Parody => (4, "P"),
            _ => (5, "O"),
        };

    private static string? GetOverviewText(IWithOverviews? container) =>
        FirstNonEmpty(container?.PreferredOverview?.Value, container?.DefaultOverview?.Value);

    internal static string? FormatOverview(string? rawOverview)
    {
        if (string.IsNullOrWhiteSpace(rawOverview))
            return null;

        var stripped = AniDbUrlMarkupRegex().Replace(rawOverview, "$1$2");
        var normalised = WhitespaceRegex().Replace(stripped, " ").Trim();
        if (string.IsNullOrEmpty(normalised))
            return null;

        if (normalised.Length <= OverviewMaxLength)
            return normalised;

        var maxBody = OverviewMaxLength - 3;
        var lastSpace = normalised.LastIndexOf(' ', maxBody);
        var cutIndex = lastSpace > maxBody / 2 ? lastSpace : maxBody;
        if (cutIndex > 0 && char.IsHighSurrogate(normalised[cutIndex - 1]))
            cutIndex--;
        var body = normalised[..cutIndex].TrimEnd();
        return string.Concat(body, "...");
    }

    private static string? ResolveResolution(IVideoStream? videoStream)
    {
        if (videoStream is null)
            return null;

        if (!string.IsNullOrWhiteSpace(videoStream.Resolution))
            return videoStream.Resolution.Trim();

        if (videoStream.Height > 0)
        {
            return (videoStream.Width, videoStream.Height) switch
            {
                ( >= 3800, _) or (_, >= 2100) => "2160p",
                ( >= 1900, _) or (_, >= 1060) => "1080p",
                ( >= 1260, _) or (_, >= 700) => "720p",
                (_, >= 560) => "576p",
                (_, >= 460) => "480p",
                _ => $"{videoStream.Height}p",
            };
        }

        return null;
    }

    private static string? FormatAudioChannels(int channels) =>
        channels switch
        {
            <= 0 => null,
            1 => "1.0",
            2 => "2.0",
            6 => "5.1",
            8 => "7.1",
            _ => $"{channels}.0",
        };

    private static string? ExtractLanguageList(
        IEnumerable<IStream>? streams,
        params IEnumerable<TitleLanguage>?[] fallbackLanguageSets)
    {
        var seenLanguages = new HashSet<TitleLanguage>();
        var seenCodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var ordered = new List<string>();

        void AddLanguage(string? rawCode, TitleLanguage enumLanguage)
        {
            var code = NormaliseLanguageCode(rawCode);
            var resolvedLanguage = enumLanguage is not TitleLanguage.None and not TitleLanguage.Unknown and not TitleLanguage.Main
                ? enumLanguage
                : TitleLanguage.None;

            if (code is not null && LanguageExtensions.TryGetTitleLanguage(code, out var parsedLanguage))
                resolvedLanguage = parsedLanguage;

            var outputCode = code ?? (resolvedLanguage is not TitleLanguage.None ? NormaliseLanguageCode(resolvedLanguage.GetString()) : null);
            if (outputCode is null)
                return;

            if (resolvedLanguage is not TitleLanguage.None && !seenLanguages.Add(resolvedLanguage))
                return;

            if (seenCodes.Add(outputCode))
                ordered.Add(outputCode);
        }

        if (streams is not null)
        {
            foreach (var stream in streams)
            {
                if (stream is not null)
                    AddLanguage(stream.LanguageCode, stream.Language);
            }
        }

        if (ordered.Count == 0)
        {
            foreach (var fallbackSet in fallbackLanguageSets)
            {
                if (fallbackSet is null)
                    continue;

                foreach (var language in fallbackSet)
                    AddLanguage(null, language);

                if (ordered.Count > 0)
                    break;
            }
        }

        return ordered.Count > 0 ? string.Join(" / ", ordered) : null;
    }

    private static string? NormaliseLanguageCode(string? rawCode)
    {
        if (string.IsNullOrWhiteSpace(rawCode))
            return null;

        var trimmed = rawCode.Trim().ToLowerInvariant();
        return UnknownLanguageCodes.Contains(trimmed) ? null : trimmed;
    }

    private static string? DeduplicateNames(IEnumerable<string?> values)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var ordered = new List<string>();
        foreach (var value in values)
        {
            if (string.IsNullOrWhiteSpace(value))
                continue;

            var trimmed = value.Trim();
            if (seen.Add(trimmed))
                ordered.Add(trimmed);
        }

        return ordered.Count > 0 ? string.Join(", ", ordered) : null;
    }

    private static string? JoinPair(string? left, string? right, string separator) =>
        (left, right) switch
        {
            (not null, not null) => $"{left}{separator}{right}",
            (not null, null) => left,
            (null, not null) => right,
            _ => null,
        };

    private static string? SafeGetFilePath(IVideoFile file) =>
        file.IsAvailable ? file.Path : null;

    private static bool IsHttpUrl(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https";

    private static void SetIfNotEmpty(Dictionary<string, string?> tokens, string key, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value))
            tokens[key] = value.Trim();
    }

    private static string? NonEmptyOrNull(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    internal static string? FirstNonEmpty(params string?[] candidates)
    {
        foreach (var candidate in candidates)
        {
            if (!string.IsNullOrWhiteSpace(candidate))
                return candidate.Trim();
        }

        return null;
    }

    /// <summary>
    /// Picks the file that represents a video: the first available file, else the first file.
    /// </summary>
    /// <param name="video">Video whose files to inspect.</param>
    /// <returns>The primary file, or <c>null</c> when the video has no files.</returns>
    internal static IVideoFile? ResolvePrimaryFile(IVideo? video) =>
        video?.Files?.FirstOrDefault(f => f is not null && f.IsAvailable)
        ?? video?.Files?.FirstOrDefault(f => f is not null);

    /// <summary>
    /// Returns the file's size when known, else the video's size.
    /// </summary>
    /// <param name="file">File whose size to prefer.</param>
    /// <param name="video">Video whose size is the fallback.</param>
    /// <returns>Size in bytes, or <c>0</c> when neither is known.</returns>
    internal static long ResolveFileSize(IVideoFile? file, IVideo? video) =>
        file?.Size > 0 ? file.Size : video?.Size ?? 0;

    internal static string FormatFileSize(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double value = bytes;
        var unitIndex = 0;

        while (value >= 1024 && unitIndex < units.Length - 1)
        {
            value /= 1024;
            unitIndex++;
        }

        return unitIndex == 0
            ? $"{bytes} B"
            : string.Create(CultureInfo.InvariantCulture, $"{value:0.##} {units[unitIndex]}");
    }
}

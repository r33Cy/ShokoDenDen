using System.Globalization;
using Shoko.Abstractions.Metadata.Enums;
using Shoko.Abstractions.Metadata.Image;

namespace ShokoDenDen.Templates;

/// <summary>
/// Lightweight snapshot of a matched non-movie episode stored while debouncing a series batch.
/// </summary>
/// <param name="SeriesId">Local Shoko series identifier (<c>IShokoSeries.LocalID</c>).</param>
/// <param name="Episodes">Episode type and number pairs linked to this video file.</param>
/// <param name="FileSizeBytes">Video file size in bytes (0 when unavailable).</param>
/// <param name="ReleaseGroup">Resolved release group name, if known.</param>
/// <param name="Quality">Resolved media quality string, if known.</param>
/// <param name="SeriesTitles">Snapshotted series title candidates captured on the event thread.</param>
/// <param name="EpisodeTitles">Snapshotted episode title candidates captured on the event thread.</param>
/// <param name="SingleTokens">Full single-episode token map captured on the event thread for below-threshold rendering and batch series/link fields.</param>
/// <param name="PosterImage">Series poster artwork reference, if available.</param>
/// <param name="SeriesBackdropImage">Series backdrop artwork reference, if available.</param>
/// <param name="EpisodeBackdropImage">Resolved single-episode backdrop artwork reference, if available.</param>
/// <param name="VideoId">Optional local Shoko video identifier (<c>IVideo.LocalID</c>) used to avoid double-counting duplicate video items.</param>
/// <param name="AnidbAnimeId">Optional AniDB anime identifier used to group episodes before a local <c>IShokoSeries</c> record exists.</param>
public sealed record EpisodeBatchItem(
    int SeriesId,
    IReadOnlyList<(EpisodeType Type, int Number)> Episodes,
    long FileSizeBytes,
    string? ReleaseGroup,
    string? Quality,
    IReadOnlyList<TitleCandidate> SeriesTitles,
    IReadOnlyList<TitleCandidate> EpisodeTitles,
    IReadOnlyDictionary<string, string?> SingleTokens,
    IImage? PosterImage,
    IImage? SeriesBackdropImage,
    IImage? EpisodeBackdropImage,
    int VideoId = 0,
    int AnidbAnimeId = 0) : IBatchItem
{
    /// <inheritdoc />
    public string BatchKey => AnidbAnimeId > 0
        ? $"anidb:{AnidbAnimeId.ToString(CultureInfo.InvariantCulture)}"
        : SeriesId.ToString(CultureInfo.InvariantCulture);
}

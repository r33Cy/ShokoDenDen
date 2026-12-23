using Shoko.Abstractions.Metadata.Containers;
using Shoko.Abstractions.Metadata.Enums;

namespace ShokoDenDen.Templates;

/// <summary>
/// Immutable snapshot of a metadata title entry captured synchronously on the Shoko event thread.
/// </summary>
/// <param name="Value">Trimmed title text.</param>
/// <param name="Language">Language associated with the title entry.</param>
/// <param name="Type">Title classification (main, official, synonym, etc.).</param>
/// <param name="IsSynthesized">Whether the title was synthesised on the fly (for example, <c>Episode 5</c>).</param>
/// <param name="IsEnabled">Whether the title is enabled for selection.</param>
public sealed record TitleCandidate(
    string Value,
    TitleLanguage Language,
    TitleType Type,
    bool IsSynthesized,
    bool IsEnabled = true)
{
    /// <summary>
    /// Captures all non-blank titles from <paramref name="source"/> synchronously so callers never retain
    /// live metadata entities after the event handler returns.
    /// </summary>
    /// <param name="source">Series or episode entity implementing <see cref="IWithTitles"/>.</param>
    /// <returns>Immutable list of snapshotted title candidates, or an empty list when none are present.</returns>
    public static IReadOnlyList<TitleCandidate> Snapshot(IWithTitles? source)
    {
        var titles = source?.Titles;
        if (titles is null || titles.Count == 0)
            return [];

        var snapshot = new List<TitleCandidate>(titles.Count);
        foreach (var title in titles)
        {
            if (title is null || string.IsNullOrWhiteSpace(title.Value))
                continue;

            snapshot.Add(new TitleCandidate(
                title.Value.Trim(),
                title.Language,
                title.Type,
                title.IsSynthesized,
                title.IsEnabled));
        }

        return snapshot.Count == 0 ? [] : snapshot;
    }
}

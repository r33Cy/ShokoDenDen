using Shoko.Abstractions.Metadata.Enums;

namespace ShokoDenDen.Templates;

/// <summary>
/// Resolves a title from snapshotted <see cref="TitleCandidate"/> entries according to an optional
/// per-target <see cref="TitleLanguage"/> override.
/// </summary>
public static class TitleResolver
{
    /// <summary>
    /// Resolves the best matching title for <paramref name="languageOverride"/> using a three-pass
    /// hierarchy (official/main/untyped, then synonyms/other real titles, then synthesised titles),
    /// falling back to <paramref name="defaultTitle"/> when no override is set or no candidate matches.
    /// </summary>
    /// <param name="defaultTitle">Shoko Server's default or preferred title.</param>
    /// <param name="candidates">Snapshotted title candidates.</param>
    /// <param name="languageOverride">Target language override, or <c>null</c> to follow Shoko Server.</param>
    /// <returns>The resolved title, or <paramref name="defaultTitle"/> when falling back.</returns>
    public static string? ResolveTitle(
        string? defaultTitle,
        IReadOnlyList<TitleCandidate>? candidates,
        TitleLanguage? languageOverride)
    {
        if (languageOverride is null || candidates is null || candidates.Count == 0)
            return defaultTitle;

        var targetLanguage = languageOverride.Value;
        string? pass2 = null;
        string? pass3 = null;

        foreach (var candidate in candidates)
        {
            if (candidate is null || !candidate.IsEnabled || string.IsNullOrWhiteSpace(candidate.Value))
                continue;

            var matchesLanguage = targetLanguage == TitleLanguage.Main
                ? candidate.Type == TitleType.Main || candidate.Language == TitleLanguage.Main
                : candidate.Language == targetLanguage;

            if (!matchesLanguage)
                continue;

            if (!candidate.IsSynthesized)
            {
                if (candidate.Type is TitleType.Main or TitleType.Official or TitleType.None)
                    return candidate.Value.Trim();

                if (pass2 is null && candidate.Type is TitleType.Synonym or TitleType.Short or TitleType.TitleCard or TitleType.KanjiReading)
                    pass2 = candidate.Value.Trim();
            }
            else
            {
                pass3 ??= candidate.Value.Trim();
            }
        }

        return pass2 ?? pass3 ?? defaultTitle;
    }
}

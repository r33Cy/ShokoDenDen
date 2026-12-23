using Shoko.Abstractions.Metadata;
using Shoko.Abstractions.Metadata.Containers;
using Shoko.Abstractions.Metadata.Enums;
using Shoko.Abstractions.Metadata.Stub;
using ShokoDenDen.Templates;

namespace ShokoDenDen.Tests.Templates;

public class TitleResolverTests
{
    [Fact]
    public void Snapshot_NullSourceOrEmptyTitles_ReturnsEmpty()
    {
        Assert.Empty(TitleCandidate.Snapshot(null));
        Assert.Empty(TitleCandidate.Snapshot(new FakeWithTitles([])));
        Assert.Empty(TitleCandidate.Snapshot(new FakeWithTitles(
        [
            null!,
            CreateTitleStub("   ", TitleLanguage.English, TitleType.Official),
            CreateTitleStub(string.Empty, TitleLanguage.Romaji, TitleType.Main),
        ])));
    }

    [Fact]
    public void Snapshot_SkipsBlankAndPreservesTrimmedMetadata()
    {
        var source = new FakeWithTitles(
        [
            null!,
            CreateTitleStub("   ", TitleLanguage.English, TitleType.Official),
            CreateTitleStub("  Sousou no Frieren  ", TitleLanguage.Romaji, TitleType.Main, isSynthesized: false, isEnabled: true),
            CreateTitleStub("Episode 5", TitleLanguage.English, TitleType.Official, isSynthesized: true, isEnabled: true),
            CreateTitleStub("Disabled Title", TitleLanguage.English, TitleType.Official, isSynthesized: false, isEnabled: false),
        ]);

        var snapshot = TitleCandidate.Snapshot(source);

        Assert.Equal(3, snapshot.Count);
        Assert.Equal(new TitleCandidate("Sousou no Frieren", TitleLanguage.Romaji, TitleType.Main, IsSynthesized: false, IsEnabled: true), snapshot[0]);
        Assert.Equal(new TitleCandidate("Episode 5", TitleLanguage.English, TitleType.Official, IsSynthesized: true, IsEnabled: true), snapshot[1]);
        Assert.Equal(new TitleCandidate("Disabled Title", TitleLanguage.English, TitleType.Official, IsSynthesized: false, IsEnabled: false), snapshot[2]);
    }

    [Fact]
    public void ResolveTitle_NullOverride_ReturnsDefaultTitle()
    {
        var candidates = new[]
        {
            new TitleCandidate("Sousou no Frieren", TitleLanguage.Romaji, TitleType.Main, IsSynthesized: false),
            new TitleCandidate("Frieren: Beyond Journey's End", TitleLanguage.English, TitleType.Official, IsSynthesized: false),
        };

        var result = TitleResolver.ResolveTitle("Shoko Preferred", candidates, languageOverride: null);

        Assert.Equal("Shoko Preferred", result);
    }

    [Theory]
    [InlineData(TitleLanguage.English, "Frieren: Beyond Journey's End")]
    [InlineData(TitleLanguage.Romaji, "Sousou no Frieren")]
    [InlineData(TitleLanguage.Japanese, "葬送のフリーレン")]
    [InlineData(TitleLanguage.Main, "Sousou no Frieren")]
    public void ResolveTitle_SelectsRequestedLanguageIncludingMain(TitleLanguage languageOverride, string expected)
    {
        var candidates = new[]
        {
            new TitleCandidate("Sousou no Frieren", TitleLanguage.Romaji, TitleType.Main, IsSynthesized: false),
            new TitleCandidate("Frieren: Beyond Journey's End", TitleLanguage.English, TitleType.Official, IsSynthesized: false),
            new TitleCandidate("葬送のフリーレン", TitleLanguage.Japanese, TitleType.Official, IsSynthesized: false),
        };

        var result = TitleResolver.ResolveTitle("Default Title", candidates, languageOverride);

        Assert.Equal(expected, result);
    }

    [Fact]
    public void ResolveTitle_MainOverrideMatchesLanguageMainWhenTypeIsUntyped()
    {
        var candidates = new[]
        {
            new TitleCandidate("Source Default", TitleLanguage.Main, TitleType.None, IsSynthesized: false),
            new TitleCandidate("English Name", TitleLanguage.English, TitleType.Official, IsSynthesized: false),
        };

        var result = TitleResolver.ResolveTitle("Fallback", candidates, TitleLanguage.Main);

        Assert.Equal("Source Default", result);
    }

    [Fact]
    public void ResolveTitle_OfficialMainOrNoneBeatsSynonymWhichBeatsSynthesized()
    {
        var withOfficial = new[]
        {
            new TitleCandidate("Episode 5", TitleLanguage.English, TitleType.Official, IsSynthesized: true),
            new TitleCandidate("Syn Title", TitleLanguage.English, TitleType.Synonym, IsSynthesized: false),
            new TitleCandidate("Official Title", TitleLanguage.English, TitleType.Official, IsSynthesized: false),
        };
        Assert.Equal("Official Title", TitleResolver.ResolveTitle("Fallback", withOfficial, TitleLanguage.English));

        var withUntyped = new[]
        {
            new TitleCandidate("Short Title", TitleLanguage.English, TitleType.Short, IsSynthesized: false),
            new TitleCandidate("Untyped Title", TitleLanguage.English, TitleType.None, IsSynthesized: false),
        };
        Assert.Equal("Untyped Title", TitleResolver.ResolveTitle("Fallback", withUntyped, TitleLanguage.English));

        var withSynonymAndSynthesized = new[]
        {
            new TitleCandidate("Episode 5", TitleLanguage.English, TitleType.Official, IsSynthesized: true),
            new TitleCandidate("Syn Title", TitleLanguage.English, TitleType.Synonym, IsSynthesized: false),
        };
        Assert.Equal("Syn Title", TitleResolver.ResolveTitle("Fallback", withSynonymAndSynthesized, TitleLanguage.English));

        var withOnlySynthesized = new[]
        {
            new TitleCandidate("Episode 5", TitleLanguage.English, TitleType.Official, IsSynthesized: true),
            new TitleCandidate("第5話", TitleLanguage.Japanese, TitleType.Official, IsSynthesized: false),
        };
        Assert.Equal("Episode 5", TitleResolver.ResolveTitle("Fallback", withOnlySynthesized, TitleLanguage.English));
    }

    [Theory]
    [InlineData(TitleType.Synonym)]
    [InlineData(TitleType.Short)]
    [InlineData(TitleType.TitleCard)]
    [InlineData(TitleType.KanjiReading)]
    public void ResolveTitle_AcceptsSecondaryRealTitleTypesInPass2(TitleType type)
    {
        var candidates = new[]
        {
            new TitleCandidate("Episode 1", TitleLanguage.Japanese, TitleType.Official, IsSynthesized: true),
            new TitleCandidate("Secondary Real", TitleLanguage.Japanese, type, IsSynthesized: false),
        };

        Assert.Equal("Secondary Real", TitleResolver.ResolveTitle("Fallback", candidates, TitleLanguage.Japanese));
    }

    [Fact]
    public void ResolveTitle_IgnoresDisabledAndWhitespaceCandidates()
    {
        var candidates = new[]
        {
            new TitleCandidate("Disabled Official", TitleLanguage.English, TitleType.Official, IsSynthesized: false, IsEnabled: false),
            new TitleCandidate("   ", TitleLanguage.English, TitleType.Official, IsSynthesized: false, IsEnabled: true),
            new TitleCandidate("Enabled Synonym", TitleLanguage.English, TitleType.Synonym, IsSynthesized: false, IsEnabled: true),
        };

        Assert.Equal("Enabled Synonym", TitleResolver.ResolveTitle("Fallback", candidates, TitleLanguage.English));
    }

    [Fact]
    public void ResolveTitle_MissingLanguage_FallsBackToDefaultTitle()
    {
        var candidates = new[]
        {
            new TitleCandidate("Sousou no Frieren", TitleLanguage.Romaji, TitleType.Main, IsSynthesized: false),
            new TitleCandidate("葬送のフリーレン", TitleLanguage.Japanese, TitleType.Official, IsSynthesized: false),
        };

        Assert.Equal("Shoko Default", TitleResolver.ResolveTitle("Shoko Default", candidates, TitleLanguage.French));
        Assert.Equal("Shoko Default", TitleResolver.ResolveTitle("Shoko Default", null, TitleLanguage.French));
        Assert.Equal("Shoko Default", TitleResolver.ResolveTitle("Shoko Default", [], TitleLanguage.French));
    }

    private static TitleStub CreateTitleStub(
        string value,
        TitleLanguage language,
        TitleType type,
        bool isSynthesized = false,
        bool isEnabled = true) =>
        new()
        {
            Source = MetadataSource.AniDB,
            Language = language,
            LanguageCode = language.ToString(),
            Value = value,
            Type = type,
            IsSynthesized = isSynthesized,
            IsEnabled = isEnabled,
        };

    private sealed class FakeWithTitles(IReadOnlyList<ITitle> titles) : IWithTitles
    {
        public string Title => titles.FirstOrDefault()?.Value ?? string.Empty;
        public ITitle DefaultTitle => titles.First();
        public ITitle? PreferredTitle => titles.FirstOrDefault();
        public IReadOnlyList<ITitle> Titles => titles;
        public string? OriginalLanguageCode => null;
        public string? OriginalCountryCode => null;
        public TitleLanguage? OriginalLanguage => null;
        public ITitle? OriginalTitle => null;
    }
}

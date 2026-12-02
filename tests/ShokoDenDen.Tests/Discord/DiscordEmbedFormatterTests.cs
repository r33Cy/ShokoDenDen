using System.Reflection;
using System.Runtime.CompilerServices;
using Shoko.Abstractions.FileSystem;
using Shoko.Abstractions.FileSystem.Services;
using Shoko.Abstractions.Metadata.Enums;
using Shoko.Abstractions.Metadata.Events;
using Shoko.Abstractions.Metadata.Shoko;
using Shoko.Abstractions.Video;
using Shoko.Abstractions.Video.Events;
using Shoko.Abstractions.Video.Hashing;
using Shoko.Abstractions.Video.Release;
using ShokoDenDen.Discord;

namespace ShokoDenDen.Tests.Discord;

public class DiscordEmbedFormatterTests
{
    [Fact]
    public void FormatReleaseSaved_WithFullMetadata_ReturnsGreenEpisodeMatchedEmbed()
    {
        var series = Stub<IShokoSeries>(new Dictionary<string, object?>
        {
            [nameof(IShokoSeries.Title)] = "Frieren: Beyond Journey's End",
        });
        var episode = Stub<IShokoEpisode>(new Dictionary<string, object?>
        {
            [nameof(IShokoEpisode.Type)] = EpisodeType.Episode,
            [nameof(IShokoEpisode.EpisodeNumber)] = 1,
            [nameof(IShokoEpisode.Title)] = "The Journey's End",
        });
        var video = Stub<IVideo>(new Dictionary<string, object?>
        {
            [nameof(IVideo.Series)] = new IShokoSeries[] { series },
            [nameof(IVideo.Episodes)] = new IShokoEpisode[] { episode },
            [nameof(IVideo.EarliestKnownName)] = "fallback-name.mkv",
        });
        var group = Stub<IReleaseGroup>(new Dictionary<string, object?>
        {
            [nameof(IReleaseGroup.Name)] = "SubsPlease",
            [nameof(IReleaseGroup.ShortName)] = "SP",
        });
        var releaseInfo = Stub<IReleaseInfo>(new Dictionary<string, object?>
        {
            [nameof(IReleaseInfo.Group)] = group,
            [nameof(IReleaseInfo.ProviderName)] = "AniDB",
            [nameof(IReleaseInfo.OriginalFilename)] = "[SubsPlease] Frieren - 01 (1080p).mkv",
        });

        var before = DateTimeOffset.UtcNow.AddSeconds(-1);
        var payload = DiscordEmbedFormatter.FormatReleaseSaved(new VideoReleaseSavedEventArgs
        {
            Video = video,
            ReleaseInfo = releaseInfo,
        });
        var after = DateTimeOffset.UtcNow.AddSeconds(1);

        var embed = Assert.Single(payload.Embeds!);
        Assert.Equal("Episode Matched", embed.Title);
        Assert.Equal(0x57F287, embed.Color);
        Assert.Equal("ShokoDenDen", embed.Footer?.Text);
        Assert.NotNull(embed.Timestamp);
        Assert.InRange(embed.Timestamp!.Value, before, after);

        AssertField(embed, "Series", "Frieren: Beyond Journey's End");
        AssertField(embed, "Episode", "Episode 1 - The Journey's End");
        AssertField(embed, "Group", "SubsPlease");
        AssertField(embed, "Provider", "AniDB");
        AssertField(embed, "File", "[SubsPlease] Frieren - 01 (1080p).mkv");
    }

    [Fact]
    public void FormatReleaseSaved_WithSparseMetadataAndSpecialEpisode_OmitsEmptyFieldsAndUsesFallbacks()
    {
        var episode = Stub<IShokoEpisode>(new Dictionary<string, object?>
        {
            [nameof(IShokoEpisode.Type)] = EpisodeType.Special,
            [nameof(IShokoEpisode.EpisodeNumber)] = 2,
            [nameof(IShokoEpisode.Title)] = "",
        });
        var video = Stub<IVideo>(new Dictionary<string, object?>
        {
            [nameof(IVideo.Episodes)] = new IShokoEpisode[] { episode },
            [nameof(IVideo.EarliestKnownName)] = "special-02.mkv",
        });
        var group = Stub<IReleaseGroup>(new Dictionary<string, object?>
        {
            [nameof(IReleaseGroup.Name)] = "",
            [nameof(IReleaseGroup.ShortName)] = "SP",
        });
        var releaseInfo = Stub<IReleaseInfo>(new Dictionary<string, object?>
        {
            [nameof(IReleaseInfo.Group)] = group,
            [nameof(IReleaseInfo.ProviderName)] = "",
        });

        var payload = DiscordEmbedFormatter.FormatReleaseSaved(new VideoReleaseSavedEventArgs
        {
            Video = video,
            ReleaseInfo = releaseInfo,
        });

        var embed = Assert.Single(payload.Embeds!);
        Assert.DoesNotContain(embed.Fields!, f => f.Name == "Series" || f.Name == "Provider");
        AssertField(embed, "Episode", "Special 2");
        AssertField(embed, "Group", "SP", expectedInline: true);
        AssertField(embed, "File", "special-02.mkv");
    }

    [Fact]
    public void FormatMappingFailed_WithException_ReturnsRedEmbedWithTruncatedError()
    {
        var video = Stub<IVideo>(new Dictionary<string, object?>
        {
            [nameof(IVideo.EarliestKnownName)] = "unmatched-file.mkv",
            [nameof(IVideo.ED2K)] = "ABCDEF1234",
        });
        var longError = new string('x', 1200);
        var args = CreateSearchCompletedArgs(video, new InvalidOperationException(longError));

        var payload = DiscordEmbedFormatter.FormatMappingFailed(args);

        var embed = Assert.Single(payload.Embeds!);
        Assert.Equal("Mapping Failed", embed.Title);
        Assert.Equal(0xED4245, embed.Color);
        Assert.Equal("ShokoDenDen", embed.Footer?.Text);
        AssertField(embed, "File", "unmatched-file.mkv");

        var errorField = Assert.Single(embed.Fields!, f => f.Name == "Error");
        Assert.Equal(1024, errorField.Value.Length);
        Assert.EndsWith("...", errorField.Value, StringComparison.Ordinal);
    }

    [Fact]
    public void FormatMappingFailed_WithoutExceptionAndFilename_FallsBackToEd2kAndOmitsError()
    {
        var video = Stub<IVideo>(new Dictionary<string, object?>
        {
            [nameof(IVideo.ED2K)] = "DEAD1234BEEF",
        });
        var args = CreateSearchCompletedArgs(video, exception: null);

        var payload = DiscordEmbedFormatter.FormatMappingFailed(args);

        var embed = Assert.Single(payload.Embeds!);
        Assert.Equal(0xED4245, embed.Color);
        AssertField(embed, "File", "DEAD1234BEEF");
        Assert.DoesNotContain(embed.Fields!, f => f.Name == "Error");
    }

    [Fact]
    public void FormatVideoFileDetected_ReturnsBlueEmbedWithFilePathAndFolder()
    {
        var folder = Stub<IManagedFolder>(new Dictionary<string, object?>
        {
            [nameof(IManagedFolder.Name)] = "Anime Drop",
        });
        var entry = new FileSystemEntry(Stub<IFileSystem>(), "/media/incoming/episode01.mkv", isDirectory: false);
        var args = new VideoFileDetectedEventArgs("incoming/episode01.mkv", entry, folder);

        var payload = DiscordEmbedFormatter.FormatVideoFileDetected(args);

        var embed = Assert.Single(payload.Embeds!);
        Assert.Equal("Video File Detected", embed.Title);
        Assert.Equal(0x5865F2, embed.Color);
        AssertField(embed, "File", "episode01.mkv");
        AssertField(embed, "Path", args.RelativePath);
        AssertField(embed, "Folder", "Anime Drop", expectedInline: true);
    }

    [Fact]
    public void FormatVideoFileHashed_ReturnsBlueEmbedWithFileSizeAndEd2k()
    {
        var folder = Stub<IManagedFolder>();
        var file = Stub<IVideoFile>(new Dictionary<string, object?>
        {
            [nameof(IVideoFile.FileName)] = "hashed-ep.mkv",
            [nameof(IVideoFile.Path)] = "/media/hashed-ep.mkv",
            [nameof(IVideoFile.Size)] = 524_288_000L, // 500 MB
        });
        var video = Stub<IVideo>(new Dictionary<string, object?>
        {
            [nameof(IVideo.ED2K)] = "11223344AABBCCDD",
        });
        var args = new VideoFileHashedEventArgs("hashed-ep.mkv", folder, file, video)
        {
            UsedExistingHashes = false,
            IsNewVideo = true,
            IsNewFile = true,
            SkipEvents = false,
            Hashes = Array.Empty<IHashDigest>(),
        };

        var payload = DiscordEmbedFormatter.FormatVideoFileHashed(args);

        var embed = Assert.Single(payload.Embeds!);
        Assert.Equal("Video File Hashed", embed.Title);
        Assert.Equal(0x5865F2, embed.Color);
        AssertField(embed, "File", "hashed-ep.mkv");
        AssertField(embed, "Size", "500 MB", expectedInline: true);
        AssertField(embed, "ED2K", "11223344AABBCCDD", expectedInline: true);
    }

    [Fact]
    public void FormatVideoFileRelocated_ReturnsYellowEmbedWithFromAndToPaths()
    {
        var folder = Stub<IManagedFolder>();
        var file = Stub<IVideoFile>(new Dictionary<string, object?>
        {
            [nameof(IVideoFile.Path)] = "/media/Series/ep01.mkv",
        });
        var args = new VideoFileRelocatedEventArgs(
            "Series/ep01.mkv",
            folder,
            "incoming/ep01.mkv",
            folder,
            file,
            Stub<IVideo>(),
            [],
            [],
            []);

        var payload = DiscordEmbedFormatter.FormatVideoFileRelocated(args);

        var embed = Assert.Single(payload.Embeds!);
        Assert.Equal("Video File Relocated", embed.Title);
        Assert.Equal(0xFEE75C, embed.Color);
        AssertField(embed, "From", args.PreviousRelativePath);
        AssertField(embed, "To", args.RelativePath);
    }

    [Fact]
    public void FormatVideoFileDeleted_ReturnsOrangeEmbedWithFileAndPath()
    {
        var folder = Stub<IManagedFolder>();
        var file = Stub<IVideoFile>(new Dictionary<string, object?>
        {
            [nameof(IVideoFile.FileName)] = "deleted-ep.mkv",
            [nameof(IVideoFile.Path)] = "/media/Series/deleted-ep.mkv",
        });
        var args = new VideoFileEventArgs("Series/deleted-ep.mkv", folder, file, Stub<IVideo>());

        var payload = DiscordEmbedFormatter.FormatVideoFileDeleted(args);

        var embed = Assert.Single(payload.Embeds!);
        Assert.Equal("Video File Deleted", embed.Title);
        Assert.Equal(0xE67E22, embed.Color);
        AssertField(embed, "File", "deleted-ep.mkv");
        AssertField(embed, "Path", args.RelativePath);
    }

    [Fact]
    public void FormatSeriesAdded_ReturnsGreenEmbedWithSeriesAndType()
    {
        var series = Stub<IShokoSeries>(new Dictionary<string, object?>
        {
            [nameof(IShokoSeries.Title)] = "Dungeon Meshi",
            [nameof(IShokoSeries.Type)] = AnimeType.TV,
        });
        var args = new SeriesInfoUpdatedEventArgs(series, UpdateReason.Added);

        var payload = DiscordEmbedFormatter.FormatSeriesAdded(args);

        var embed = Assert.Single(payload.Embeds!);
        Assert.Equal("Series Added", embed.Title);
        Assert.Equal(0x57F287, embed.Color);
        AssertField(embed, "Series", "Dungeon Meshi");
        AssertField(embed, "Type", "TV", expectedInline: true);
    }

    [Fact]
    public void TestNotification_ReturnsBlueTestEmbed()
    {
        var payload = DiscordEmbedFormatter.TestNotification();

        var embed = Assert.Single(payload.Embeds!);
        Assert.Equal("ShokoDenDen Test Notification", embed.Title);
        Assert.Equal("Your Discord webhook is configured and working.", embed.Description);
        Assert.Equal(0x5865F2, embed.Color);
        Assert.Equal("ShokoDenDen", embed.Footer?.Text);
        Assert.NotNull(embed.Timestamp);
    }

    [Fact]
    public void FormatMethods_WithNullArgs_ThrowArgumentNullException()
    {
        Assert.Throws<ArgumentNullException>(() => DiscordEmbedFormatter.FormatReleaseSaved(null!));
        Assert.Throws<ArgumentNullException>(() => DiscordEmbedFormatter.FormatMappingFailed(null!));
        Assert.Throws<ArgumentNullException>(() => DiscordEmbedFormatter.FormatVideoFileDetected(null!));
        Assert.Throws<ArgumentNullException>(() => DiscordEmbedFormatter.FormatVideoFileHashed(null!));
        Assert.Throws<ArgumentNullException>(() => DiscordEmbedFormatter.FormatVideoFileRelocated(null!));
        Assert.Throws<ArgumentNullException>(() => DiscordEmbedFormatter.FormatVideoFileDeleted(null!));
        Assert.Throws<ArgumentNullException>(() => DiscordEmbedFormatter.FormatSeriesAdded(null!));
    }

    private static VideoReleaseSearchCompletedEventArgs CreateSearchCompletedArgs(IVideo video, Exception? exception) =>
        new()
        {
            IsSaved = false,
            IsAutomatic = true,
            AttemptedProviders = Array.Empty<ReleaseProviderInfo>(),
            SelectedProvider = null,
            Video = video,
            ReleaseInfo = null,
            Exception = exception,
            StartedAt = DateTime.UtcNow,
            CompletedAt = DateTime.UtcNow,
            IsCancelled = false,
        };

    private static void AssertField(DiscordEmbed embed, string name, string expectedValue, bool? expectedInline = null)
    {
        var field = Assert.Single(embed.Fields!, f => f.Name == name);
        Assert.Equal(expectedValue, field.Value);
        if (expectedInline is not null)
            Assert.Equal(expectedInline.Value, field.Inline);
    }

    private static T Stub<T>(IReadOnlyDictionary<string, object?>? properties = null) where T : class
    {
        var instance = DispatchProxy.Create<T, PropertyBagProxy>();
        ((PropertyBagProxy)(object)instance).Properties = properties;
        return instance;
    }

    private class PropertyBagProxy : DispatchProxy
    {
        public IReadOnlyDictionary<string, object?>? Properties { get; set; }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod is null)
                return null;

            if (Properties is not null && targetMethod.Name.StartsWith("get_", StringComparison.Ordinal))
            {
                var propertyName = targetMethod.Name["get_".Length..];
                if (Properties.TryGetValue(propertyName, out var value))
                    return value;
            }

            if (targetMethod.ReturnType.IsGenericType &&
                targetMethod.ReturnType.GetGenericTypeDefinition() == typeof(IReadOnlyList<>))
            {
                return Array.CreateInstance(targetMethod.ReturnType.GetGenericArguments()[0], 0);
            }

            return targetMethod.ReturnType.IsValueType
                ? Activator.CreateInstance(targetMethod.ReturnType)
                : null;
        }
    }
}

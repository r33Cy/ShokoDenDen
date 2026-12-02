using System.Reflection;
using System.Runtime.CompilerServices;
using Shoko.Abstractions.FileSystem;
using Shoko.Abstractions.FileSystem.Services;
using Shoko.Abstractions.Metadata.Enums;
using Shoko.Abstractions.Metadata.Events;
using Shoko.Abstractions.Metadata.Image;
using Shoko.Abstractions.Metadata.Shoko;
using Shoko.Abstractions.Video;
using Shoko.Abstractions.Video.Events;
using Shoko.Abstractions.Video.Hashing;
using Shoko.Abstractions.Video.Release;
using ShokoDenDen.Discord;
using ShokoDenDen.Templates;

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
    public void FormatVideoFileDetected_ReturnsBlueEnvelopeWithFilePathAndFolder()
    {
        var folder = Stub<IManagedFolder>(new Dictionary<string, object?>
        {
            [nameof(IManagedFolder.Name)] = "Anime Drop",
        });
        var entry = new FileSystemEntry(Stub<IFileSystem>(), "/media/incoming/episode01.mkv", isDirectory: false);
        var args = new VideoFileDetectedEventArgs("incoming/episode01.mkv", entry, folder);

        var envelope = DiscordEmbedFormatter.FormatVideoFileDetected(args);

        Assert.Empty(envelope.Attachments);
        var embed = Assert.Single(envelope.Payload.Embeds!);
        Assert.Equal("Video File Detected", embed.Title);
        Assert.Equal(0x5865F2, embed.Color);
        Assert.Equal("ShokoDenDen", embed.Author?.Name);
        Assert.Equal("ShokoDenDen", embed.Footer?.Text);
        AssertField(embed, "File", "episode01.mkv");
        AssertField(embed, "Path", args.RelativePath);
        AssertField(embed, "Folder", "Anime Drop", expectedInline: true);
    }

    [Fact]
    public void FormatVideoFileHashed_ReturnsBlueEnvelopeWithFileSizeAndEd2k()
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

        var envelope = DiscordEmbedFormatter.FormatVideoFileHashed(args, "Custom Node");

        Assert.Empty(envelope.Attachments);
        var embed = Assert.Single(envelope.Payload.Embeds!);
        Assert.Equal("Video File Hashed", embed.Title);
        Assert.Equal(0x5865F2, embed.Color);
        Assert.Equal("Custom Node", embed.Author?.Name);
        Assert.Equal("ShokoDenDen", embed.Footer?.Text);
        AssertField(embed, "File", "hashed-ep.mkv");
        AssertField(embed, "Size", "500 MB", expectedInline: true);
        AssertField(embed, "ED2K", "11223344AABBCCDD", expectedInline: true);
    }

    [Fact]
    public void FormatVideoFileRelocated_ReturnsYellowEnvelopeWithFromAndToPaths()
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

        var envelope = DiscordEmbedFormatter.FormatVideoFileRelocated(args);

        Assert.Empty(envelope.Attachments);
        var embed = Assert.Single(envelope.Payload.Embeds!);
        Assert.Equal("Video File Relocated", embed.Title);
        Assert.Equal(0xFEE75C, embed.Color);
        Assert.Equal("ShokoDenDen", embed.Author?.Name);
        Assert.Equal("ShokoDenDen", embed.Footer?.Text);
        AssertField(embed, "From", args.PreviousRelativePath);
        AssertField(embed, "To", args.RelativePath);
    }

    [Fact]
    public void FormatVideoFileDeleted_ReturnsRedEnvelopeWithFileAndPath()
    {
        var folder = Stub<IManagedFolder>();
        var file = Stub<IVideoFile>(new Dictionary<string, object?>
        {
            [nameof(IVideoFile.FileName)] = "deleted-ep.mkv",
            [nameof(IVideoFile.Path)] = "/media/Series/deleted-ep.mkv",
        });
        var args = new VideoFileEventArgs("Series/deleted-ep.mkv", folder, file, Stub<IVideo>());

        var envelope = DiscordEmbedFormatter.FormatVideoFileDeleted(args);

        Assert.Empty(envelope.Attachments);
        var embed = Assert.Single(envelope.Payload.Embeds!);
        Assert.Equal("Video File Deleted", embed.Title);
        Assert.Equal(0xED4245, embed.Color);
        Assert.Equal("ShokoDenDen", embed.Author?.Name);
        Assert.Equal("ShokoDenDen", embed.Footer?.Text);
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
    public void FormatReleaseSaved_TemplatedSeries_UsesEpisodeMatchedAndAttachesPosterAndEpisodeBackdrop()
    {
        var seriesPoster = StubImage("/cache/series-poster.png", "image/png", isAvailable: true);
        var seriesBackdrop = StubImage("/cache/series-backdrop.jpg", "image/jpeg", isAvailable: true);
        var episodeBackdrop = StubImage("/cache/ep-backdrop.webp", "application/octet-stream", isAvailable: true);

        var series = Stub<IShokoSeries>(new Dictionary<string, object?>
        {
            [nameof(IShokoSeries.Title)] = "Frieren: Beyond Journey's End",
            [nameof(IShokoSeries.Type)] = AnimeType.TV,
            [nameof(IShokoSeries.PrimaryImage)] = seriesPoster,
            [nameof(IShokoSeries.BackdropImage)] = seriesBackdrop,
        });
        var episode = Stub<IShokoEpisode>(new Dictionary<string, object?>
        {
            [nameof(IShokoEpisode.Type)] = EpisodeType.Episode,
            [nameof(IShokoEpisode.EpisodeNumber)] = 7,
            [nameof(IShokoEpisode.Title)] = "Like a Fairy Tale",
            [nameof(IShokoEpisode.BackdropImage)] = episodeBackdrop,
        });
        var video = Stub<IVideo>(new Dictionary<string, object?>
        {
            [nameof(IVideo.Series)] = new IShokoSeries[] { series },
            [nameof(IVideo.Episodes)] = new IShokoEpisode[] { episode },
        });
        var args = new VideoReleaseSavedEventArgs
        {
            Video = video,
            ReleaseInfo = Stub<IReleaseInfo>(),
        };
        var templates = NotificationTemplateSet.CreateDefaults();
        var tokens = new Dictionary<string, string?>
        {
            ["embed.title"] = "Frieren - Episode 7 - Like a Fairy Tale",
            ["embed.status"] = "Episode Matched",
            ["episode.overview"] = "A quiet journey continues.",
        };

        var before = DateTimeOffset.UtcNow.AddSeconds(-1);
        var envelope = DiscordEmbedFormatter.FormatReleaseSaved(args, templates, tokens);
        var after = DateTimeOffset.UtcNow.AddSeconds(1);

        var embed = Assert.Single(envelope.Payload.Embeds!);
        Assert.Equal("Frieren - Episode 7 - Like a Fairy Tale", embed.Title);
        Assert.Equal("Episode Matched", embed.Description);
        Assert.Equal(0x57F287, embed.Color);
        Assert.Equal("ShokoDenDen", embed.Author?.Name);
        Assert.Equal("ShokoDenDen", embed.Footer?.Text);
        Assert.NotNull(embed.Timestamp);
        Assert.InRange(embed.Timestamp!.Value, before, after);
        Assert.Equal("attachment://poster.png", embed.Thumbnail?.Url);
        Assert.Equal("attachment://backdrop.webp", embed.Image?.Url);
        AssertField(embed, "Overview", "A quiet journey continues.");

        Assert.Collection(
            envelope.Attachments,
            poster =>
            {
                Assert.Equal(EmbedAttachmentRole.Thumbnail, poster.Role);
                Assert.Equal("poster.png", poster.FileName);
                Assert.Equal("/cache/series-poster.png", poster.LocalPath);
                Assert.Equal("image/png", poster.ContentType);
            },
            backdrop =>
            {
                Assert.Equal(EmbedAttachmentRole.Image, backdrop.Role);
                Assert.Equal("backdrop.webp", backdrop.FileName);
                Assert.Equal("/cache/ep-backdrop.webp", backdrop.LocalPath);
                Assert.Equal("image/webp", backdrop.ContentType);
            });
    }

    [Fact]
    public void FormatReleaseSaved_TemplatedSeries_FallsBackToSeriesBackdropAndSkipsUnavailableImages()
    {
        var unavailablePoster = StubImage("/cache/missing.jpg", "image/jpeg", isAvailable: false);
        var unavailableEpisodeBackdrop = StubImage("/cache/ep-missing.jpg", "image/jpeg", isAvailable: false);
        var seriesBackdrop = StubImage("/cache/series-backdrop.jpg", "image/jpeg", isAvailable: true);

        var series = Stub<IShokoSeries>(new Dictionary<string, object?>
        {
            [nameof(IShokoSeries.Type)] = AnimeType.TV,
            [nameof(IShokoSeries.PrimaryImage)] = unavailablePoster,
            [nameof(IShokoSeries.BackdropImage)] = seriesBackdrop,
        });
        var episode = Stub<IShokoEpisode>(new Dictionary<string, object?>
        {
            [nameof(IShokoEpisode.BackdropImage)] = unavailableEpisodeBackdrop,
        });
        var video = Stub<IVideo>(new Dictionary<string, object?>
        {
            [nameof(IVideo.Series)] = new IShokoSeries[] { series },
            [nameof(IVideo.Episodes)] = new IShokoEpisode[] { episode },
        });
        var templates = NotificationTemplateSet.CreateDefaults();
        var tokens = new Dictionary<string, string?> { ["embed.title"] = "Test Series - Episode 1" };

        var envelope = DiscordEmbedFormatter.FormatReleaseSaved(
            new VideoReleaseSavedEventArgs { Video = video, ReleaseInfo = Stub<IReleaseInfo>() },
            templates,
            tokens,
            instanceName: "  Home Shoko  ");

        var embed = Assert.Single(envelope.Payload.Embeds!);
        Assert.Equal("Home Shoko", embed.Author?.Name);
        Assert.Null(embed.Thumbnail);
        Assert.Equal("attachment://backdrop.jpg", embed.Image?.Url);

        var attachment = Assert.Single(envelope.Attachments);
        Assert.Equal(EmbedAttachmentRole.Image, attachment.Role);
        Assert.Equal("/cache/series-backdrop.jpg", attachment.LocalPath);
    }

    [Fact]
    public void FormatReleaseSaved_TemplatedMovie_UsesMovieMatchedAndSeriesArtwork()
    {
        var moviePoster = StubImage("/cache/movie-poster.jpg", "image/jpeg", isAvailable: true);
        var movieBackdrop = StubImage("/cache/movie-backdrop.jpg", "image/jpeg", isAvailable: true);
        var episodeBackdrop = StubImage("/cache/ep-backdrop.jpg", "image/jpeg", isAvailable: true);

        var series = Stub<IShokoSeries>(new Dictionary<string, object?>
        {
            [nameof(IShokoSeries.Type)] = AnimeType.Movie,
            [nameof(IShokoSeries.PrimaryImage)] = moviePoster,
            [nameof(IShokoSeries.BackdropImage)] = movieBackdrop,
        });
        var episode = Stub<IShokoEpisode>(new Dictionary<string, object?>
        {
            [nameof(IShokoEpisode.BackdropImage)] = episodeBackdrop,
        });
        var video = Stub<IVideo>(new Dictionary<string, object?>
        {
            [nameof(IVideo.Series)] = new IShokoSeries[] { series },
            [nameof(IVideo.Episodes)] = new IShokoEpisode[] { episode },
        });
        var templates = NotificationTemplateSet.CreateDefaults();
        templates.EpisodeMatched.Title = "WRONG TEMPLATE";
        templates.MovieMatched.Color = "not-a-color";
        var tokens = new Dictionary<string, string?>
        {
            ["embed.title"] = "Suzume (2022)",
            ["embed.status"] = "Movie Matched",
            ["series.overview"] = "Movie synopsis.",
        };

        var envelope = DiscordEmbedFormatter.FormatReleaseSaved(
            new VideoReleaseSavedEventArgs { Video = video, ReleaseInfo = Stub<IReleaseInfo>() },
            templates,
            tokens);

        var embed = Assert.Single(envelope.Payload.Embeds!);
        Assert.Equal("Suzume (2022)", embed.Title);
        Assert.Equal("Movie Matched", embed.Description);
        Assert.Equal(0x57F287, embed.Color);
        AssertField(embed, "Overview", "Movie synopsis.");
        Assert.Equal(2, envelope.Attachments.Count);
        Assert.Equal("/cache/movie-backdrop.jpg", envelope.Attachments[1].LocalPath);
    }

    [Fact]
    public void FormatReleaseSaved_TemplatedWithArtworkDisabled_OmitsAttachments()
    {
        var series = Stub<IShokoSeries>(new Dictionary<string, object?>
        {
            [nameof(IShokoSeries.Type)] = AnimeType.TV,
            [nameof(IShokoSeries.PrimaryImage)] = StubImage("/cache/poster.jpg", "image/jpeg", isAvailable: true),
            [nameof(IShokoSeries.BackdropImage)] = StubImage("/cache/backdrop.jpg", "image/jpeg", isAvailable: true),
        });
        var video = Stub<IVideo>(new Dictionary<string, object?>
        {
            [nameof(IVideo.Series)] = new IShokoSeries[] { series },
        });
        var templates = NotificationTemplateSet.CreateDefaults();
        templates.EpisodeMatched.ShowPoster = false;
        templates.EpisodeMatched.ShowBackdrop = false;

        var envelope = DiscordEmbedFormatter.FormatReleaseSaved(
            new VideoReleaseSavedEventArgs { Video = video, ReleaseInfo = Stub<IReleaseInfo>() },
            templates,
            new Dictionary<string, string?> { ["embed.title"] = "Title" });

        var embed = Assert.Single(envelope.Payload.Embeds!);
        Assert.Null(embed.Thumbnail);
        Assert.Null(embed.Image);
        Assert.Empty(envelope.Attachments);
    }

    [Fact]
    public void FormatReleaseSaved_TemplatedMultiEpisodeAndMissingSeries_UsesSeriesBackdropAndHandlesEmptySeries()
    {
        var seriesBackdrop = StubImage("/cache/series-backdrop.jpg", "", isAvailable: true);
        var episode1Backdrop = StubImage("/cache/ep1-backdrop.png", "image/png", isAvailable: true);
        var series = Stub<IShokoSeries>(new Dictionary<string, object?>
        {
            [nameof(IShokoSeries.Type)] = AnimeType.TV,
            [nameof(IShokoSeries.BackdropImage)] = seriesBackdrop,
        });
        var ep1 = Stub<IShokoEpisode>(new Dictionary<string, object?> { [nameof(IShokoEpisode.BackdropImage)] = episode1Backdrop });
        var ep2 = Stub<IShokoEpisode>();
        var multiEpisodeVideo = Stub<IVideo>(new Dictionary<string, object?>
        {
            [nameof(IVideo.Series)] = new IShokoSeries[] { series },
            [nameof(IVideo.Episodes)] = new IShokoEpisode[] { ep1, ep2 },
        });
        var templates = NotificationTemplateSet.CreateDefaults();
        var tokens = new Dictionary<string, string?> { ["embed.title"] = "Multi-Ep" };

        var multiEnvelope = DiscordEmbedFormatter.FormatReleaseSaved(
            new VideoReleaseSavedEventArgs { Video = multiEpisodeVideo, ReleaseInfo = Stub<IReleaseInfo>() },
            templates,
            tokens);

        var attachment = Assert.Single(multiEnvelope.Attachments);
        Assert.Equal("backdrop.jpg", attachment.FileName);
        Assert.Equal("image/jpeg", attachment.ContentType);
        Assert.Equal("/cache/series-backdrop.jpg", attachment.LocalPath);

        var orphanEnvelope = DiscordEmbedFormatter.FormatReleaseSaved(
            new VideoReleaseSavedEventArgs { Video = Stub<IVideo>(), ReleaseInfo = Stub<IReleaseInfo>() },
            templates,
            tokens);

        Assert.Empty(orphanEnvelope.Attachments);
        Assert.Equal(0x57F287, Assert.Single(orphanEnvelope.Payload.Embeds!).Color);
    }

    [Fact]
    public void FormatReleaseSaved_ExtensionlessPathAndLongAuthor_InfersExtensionFromContentTypeAndClampsAuthor()
    {
        var series = Stub<IShokoSeries>(new Dictionary<string, object?>
        {
            [nameof(IShokoSeries.Type)] = AnimeType.TV,
            [nameof(IShokoSeries.PrimaryImage)] = StubImage("/cache/poster-blob", "image/gif", isAvailable: true),
        });
        var video = Stub<IVideo>(new Dictionary<string, object?>
        {
            [nameof(IVideo.Series)] = new IShokoSeries[] { series },
        });
        var longInstanceName = new string('A', 300);

        var releaseEnvelope = DiscordEmbedFormatter.FormatReleaseSaved(
            new VideoReleaseSavedEventArgs { Video = video, ReleaseInfo = Stub<IReleaseInfo>() },
            NotificationTemplateSet.CreateDefaults(),
            new Dictionary<string, string?> { ["embed.title"] = "Test" },
            longInstanceName);

        var poster = Assert.Single(releaseEnvelope.Attachments);
        Assert.Equal("poster.gif", poster.FileName);
        Assert.Equal("image/gif", poster.ContentType);

        var fileEnvelope = DiscordEmbedFormatter.FormatVideoFileDetected(
            new VideoFileDetectedEventArgs("ep.mkv", new FileSystemEntry(Stub<IFileSystem>(), "/media/ep.mkv", false), Stub<IManagedFolder>()),
            longInstanceName);

        var fileAuthor = Assert.Single(fileEnvelope.Payload.Embeds!).Author?.Name;
        Assert.NotNull(fileAuthor);
        Assert.Equal(256, fileAuthor!.Length);
        Assert.EndsWith("...", fileAuthor, StringComparison.Ordinal);
    }

    [Fact]
    public void FormatSeriesAdded_Templated_UsesSeriesAddedTemplateAndAttachesSeriesArtwork()
    {
        var seriesPoster = StubImage("/cache/series-poster.jpg", "image/jpeg", isAvailable: true);
        var seriesBackdrop = StubImage("/cache/series-backdrop.png", "image/png", isAvailable: true);
        var series = Stub<IShokoSeries>(new Dictionary<string, object?>
        {
            [nameof(IShokoSeries.Title)] = "Dungeon Meshi",
            [nameof(IShokoSeries.Type)] = AnimeType.TV,
            [nameof(IShokoSeries.PrimaryImage)] = seriesPoster,
            [nameof(IShokoSeries.BackdropImage)] = seriesBackdrop,
        });
        var args = new SeriesInfoUpdatedEventArgs(series, UpdateReason.Added);
        var templates = NotificationTemplateSet.CreateDefaults();
        var tokens = new Dictionary<string, string?>
        {
            ["embed.title"] = "Dungeon Meshi",
            ["embed.status"] = "Series Added",
            ["series.overview"] = "Adventurers cook monsters.",
            ["series.type"] = "TV",
        };

        var envelope = DiscordEmbedFormatter.FormatSeriesAdded(args, templates, tokens, "Custom Shoko");

        var embed = Assert.Single(envelope.Payload.Embeds!);
        Assert.Equal("Dungeon Meshi", embed.Title);
        Assert.Equal("Series Added", embed.Description);
        Assert.Equal(0x57F287, embed.Color);
        Assert.Equal("Custom Shoko", embed.Author?.Name);
        Assert.Equal("ShokoDenDen", embed.Footer?.Text);
        Assert.Equal("attachment://poster.jpg", embed.Thumbnail?.Url);
        Assert.Equal("attachment://backdrop.png", embed.Image?.Url);
        AssertField(embed, "Overview", "Adventurers cook monsters.");
        AssertField(embed, "Type", "TV", expectedInline: true);
        Assert.Equal(2, envelope.Attachments.Count);
    }

    [Fact]
    public void FormatMappingFailed_Templated_UsesAmberAndNeverAttachesArtwork()
    {
        var video = Stub<IVideo>(new Dictionary<string, object?>
        {
            [nameof(IVideo.EarliestKnownName)] = "unmatched-file.mkv",
        });
        var args = CreateSearchCompletedArgs(video, new InvalidOperationException("No match found."));
        var templates = NotificationTemplateSet.CreateDefaults();
        templates.ManualInteractionNeeded.ShowPoster = true;
        templates.ManualInteractionNeeded.ShowBackdrop = true;
        templates.ManualInteractionNeeded.Color = "";
        var tokens = new Dictionary<string, string?>
        {
            ["embed.title"] = "unmatched-file.mkv",
            ["embed.status"] = "Manual interaction needed",
            ["error.message"] = "No match found.",
        };

        var envelope = DiscordEmbedFormatter.FormatMappingFailed(args, templates, tokens);

        var embed = Assert.Single(envelope.Payload.Embeds!);
        Assert.Equal("unmatched-file.mkv", embed.Title);
        Assert.Equal("Manual interaction needed", embed.Description);
        Assert.Equal(0xE67E22, embed.Color);
        Assert.Equal("ShokoDenDen", embed.Author?.Name);
        Assert.Equal("ShokoDenDen", embed.Footer?.Text);
        Assert.Null(embed.Thumbnail);
        Assert.Null(embed.Image);
        Assert.Empty(envelope.Attachments);
        AssertField(embed, "Reason", "No match found.");
    }

    [Fact]
    public void TestNotification_Templated_RendersSampleTokensThroughEpisodeMatchedTemplate()
    {
        var templates = NotificationTemplateSet.CreateDefaults();
        templates.EpisodeMatched.Title = "Custom Preview: {series.title}";
        templates.EpisodeMatched.Color = "#3498DB";

        var envelope = DiscordEmbedFormatter.TestNotification(templates, instanceName: "Test Instance");

        var embed = Assert.Single(envelope.Payload.Embeds!);
        Assert.Equal("Custom Preview: Frieren: Beyond Journey's End", embed.Title);
        Assert.Equal("Episode Matched", embed.Description);
        Assert.Equal(0x3498DB, embed.Color);
        Assert.Equal("Test Instance", embed.Author?.Name);
        Assert.Equal("ShokoDenDen", embed.Footer?.Text);
        Assert.NotNull(embed.Timestamp);
        Assert.Null(embed.Thumbnail);
        Assert.Null(embed.Image);
        Assert.Empty(envelope.Attachments);
        AssertField(embed, "Rating", "9.1", expectedInline: true);
        AssertField(embed, "Quality", "BluRay-1080p", expectedInline: true);
    }

    [Fact]
    public void FormatMethods_WithNullArgs_ThrowArgumentNullException()
    {
        var templates = NotificationTemplateSet.CreateDefaults();
        var tokens = new Dictionary<string, string?>();
        var releaseArgs = new VideoReleaseSavedEventArgs { Video = Stub<IVideo>(), ReleaseInfo = Stub<IReleaseInfo>() };
        var mappingArgs = CreateSearchCompletedArgs(Stub<IVideo>(), exception: null);
        var seriesArgs = new SeriesInfoUpdatedEventArgs(Stub<IShokoSeries>(), UpdateReason.Added);

        Assert.Throws<ArgumentNullException>(() => DiscordEmbedFormatter.FormatReleaseSaved(null!));
        Assert.Throws<ArgumentNullException>(() => DiscordEmbedFormatter.FormatReleaseSaved(null!, templates, tokens));
        Assert.Throws<ArgumentNullException>(() => DiscordEmbedFormatter.FormatReleaseSaved(releaseArgs, null!, tokens));
        Assert.Throws<ArgumentNullException>(() => DiscordEmbedFormatter.FormatReleaseSaved(releaseArgs, templates, null!));
        Assert.Throws<ArgumentNullException>(() => DiscordEmbedFormatter.FormatMappingFailed(null!));
        Assert.Throws<ArgumentNullException>(() => DiscordEmbedFormatter.FormatMappingFailed(null!, templates, tokens));
        Assert.Throws<ArgumentNullException>(() => DiscordEmbedFormatter.FormatMappingFailed(mappingArgs, null!, tokens));
        Assert.Throws<ArgumentNullException>(() => DiscordEmbedFormatter.FormatMappingFailed(mappingArgs, templates, null!));
        Assert.Throws<ArgumentNullException>(() => DiscordEmbedFormatter.FormatVideoFileDetected(null!));
        Assert.Throws<ArgumentNullException>(() => DiscordEmbedFormatter.FormatVideoFileHashed(null!));
        Assert.Throws<ArgumentNullException>(() => DiscordEmbedFormatter.FormatVideoFileRelocated(null!));
        Assert.Throws<ArgumentNullException>(() => DiscordEmbedFormatter.FormatVideoFileDeleted(null!));
        Assert.Throws<ArgumentNullException>(() => DiscordEmbedFormatter.FormatSeriesAdded(null!));
        Assert.Throws<ArgumentNullException>(() => DiscordEmbedFormatter.FormatSeriesAdded(null!, templates, tokens));
        Assert.Throws<ArgumentNullException>(() => DiscordEmbedFormatter.FormatSeriesAdded(seriesArgs, null!, tokens));
        Assert.Throws<ArgumentNullException>(() => DiscordEmbedFormatter.FormatSeriesAdded(seriesArgs, templates, null!));
        Assert.Throws<ArgumentNullException>(() => DiscordEmbedFormatter.TestNotification(null!));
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

    private static IImage StubImage(string localPath, string contentType, bool isAvailable) =>
        Stub<IImage>(new Dictionary<string, object?>
        {
            [nameof(IImage.LocalPath)] = localPath,
            [nameof(IImage.ContentType)] = contentType,
            [nameof(IImage.IsAvailable)] = isAvailable,
        });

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

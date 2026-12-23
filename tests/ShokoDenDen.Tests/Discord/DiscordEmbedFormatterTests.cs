using System.Reflection;
using System.Runtime.CompilerServices;
using Shoko.Abstractions.FileSystem;
using Shoko.Abstractions.FileSystem.Services;
using Shoko.Abstractions.Metadata;
using Shoko.Abstractions.Metadata.Enums;
using Shoko.Abstractions.Metadata.Events;
using Shoko.Abstractions.Metadata.Image;
using Shoko.Abstractions.Metadata.Services;
using Shoko.Abstractions.Metadata.Shoko;
using Shoko.Abstractions.Video;
using Shoko.Abstractions.Video.Events;
using Shoko.Abstractions.Video.Hashing;
using Shoko.Abstractions.Video.Release;
using ShokoDenDen.Discord;
using ShokoDenDen.Services;
using ShokoDenDen.Templates;

namespace ShokoDenDen.Tests.Discord;

public class DiscordEmbedFormatterTests
{
    [Fact]
    public void BuildVideoFileDetectedNotification_ReturnsBlueEnvelopeWithFilePathAndFolder()
    {
        var folder = Stub<IManagedFolder>(new Dictionary<string, object?>
        {
            [nameof(IManagedFolder.Name)] = "Anime Drop",
        });
        var entry = new FileSystemEntry(Stub<IFileSystem>(), "/media/incoming/episode01.mkv", isDirectory: false);
        var args = new VideoFileDetectedEventArgs("incoming/episode01.mkv", entry, folder);

        var envelope = DiscordEmbedFormatter.FromRenderedNotification(
            DiscordEmbedFormatter.BuildVideoFileDetectedNotification(args));

        Assert.Empty(envelope.Attachments);
        var embed = Assert.Single(envelope.Payload.Embeds!);
        Assert.Equal("Video File Detected", embed.Title);
        Assert.Equal(0x5865F2, embed.Color);
        Assert.Equal("ShokoDenDen", embed.Author?.Name);
        Assert.Equal(DiscordEmbedFormatter.DefaultAuthorIconUrl, embed.Author?.IconUrl);
        Assert.Equal("ShokoDenDen", embed.Footer?.Text);
        AssertField(embed, "File", "episode01.mkv");
        AssertField(embed, "Path", args.RelativePath);
        AssertField(embed, "Folder", "Anime Drop", expectedInline: true);
    }

    [Fact]
    public void BuildVideoFileHashedNotification_ReturnsBlueEnvelopeWithFileSizeAndEd2k()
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

        var envelope = DiscordEmbedFormatter.FromRenderedNotification(
            DiscordEmbedFormatter.BuildVideoFileHashedNotification(args, "Custom Node"));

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
    public void BuildVideoFileRelocatedNotification_ReturnsYellowEnvelopeWithFromAndToPaths()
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

        var envelope = DiscordEmbedFormatter.FromRenderedNotification(
            DiscordEmbedFormatter.BuildVideoFileRelocatedNotification(args));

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
    public void BuildVideoFileDeletedNotification_ReturnsRedEnvelopeWithFileAndPath()
    {
        var folder = Stub<IManagedFolder>();
        var file = Stub<IVideoFile>(new Dictionary<string, object?>
        {
            [nameof(IVideoFile.FileName)] = "deleted-ep.mkv",
            [nameof(IVideoFile.Path)] = "/media/Series/deleted-ep.mkv",
        });
        var args = new VideoFileEventArgs("Series/deleted-ep.mkv", folder, file, Stub<IVideo>());

        var envelope = DiscordEmbedFormatter.FromRenderedNotification(
            DiscordEmbedFormatter.BuildVideoFileDeletedNotification(args, keptCopy: null));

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
    public void BuildReleaseDeletedNotification_WithVideo_ReturnsAmberEnvelopeWithAllDetails()
    {
        var video = Stub<IVideo>(new Dictionary<string, object?>
        {
            [nameof(IVideo.EarliestKnownName)] = "deleted-ep.mkv",
            [nameof(IVideo.ED2K)] = "ABCDEF0123456789",
            [nameof(IVideo.Size)] = 1_073_741_824L,
        });
        var releaseInfo = Stub<IReleaseInfo>(new Dictionary<string, object?>
        {
            [nameof(IReleaseInfo.ProviderName)] = "AniDB",
            [nameof(IReleaseInfo.ReleaseURI)] = "anidb://file/123",
            [nameof(IReleaseInfo.Group)] = Stub<IReleaseGroup>(new Dictionary<string, object?>
            {
                [nameof(IReleaseGroup.Name)] = "SubsPlease",
            }),
        });

        var envelope = DiscordEmbedFormatter.FromRenderedNotification(
            DiscordEmbedFormatter.BuildReleaseDeletedNotification(
                new VideoReleaseDeletedEventArgs { Video = video, ReleaseInfo = releaseInfo, NewReleaseInfo = null }));

        Assert.Empty(envelope.Attachments);
        var embed = Assert.Single(envelope.Payload.Embeds!);
        Assert.Equal("Release Deleted", embed.Title);
        Assert.Equal(0xE67E22, embed.Color);
        AssertField(embed, "File", "deleted-ep.mkv");
        AssertField(embed, "ED2K", "ABCDEF0123456789", expectedInline: true);
        AssertField(embed, "Size", TokenMapBuilder.FormatFileSize(1_073_741_824L), expectedInline: true);
        AssertField(embed, "Release Group", "SubsPlease", expectedInline: true);
        AssertField(embed, "Provider", "AniDB", expectedInline: true);
        AssertField(embed, "Release URI", "anidb://file/123");
    }

    [Fact]
    public void BuildReleaseDeletedNotification_WithNullVideo_FallsBackToOriginalFilenameWithoutThrowing()
    {
        var releaseInfo = Stub<IReleaseInfo>(new Dictionary<string, object?>
        {
            [nameof(IReleaseInfo.ProviderName)] = "AniDB",
            [nameof(IReleaseInfo.OriginalFilename)] = "[Group] Original.mkv",
        });

        var envelope = DiscordEmbedFormatter.FromRenderedNotification(
            DiscordEmbedFormatter.BuildReleaseDeletedNotification(
                new VideoReleaseDeletedEventArgs { Video = null, ReleaseInfo = releaseInfo, NewReleaseInfo = null }));

        var embed = Assert.Single(envelope.Payload.Embeds!);
        Assert.Equal("Release Deleted", embed.Title);
        AssertField(embed, "File", "[Group] Original.mkv");
        AssertField(embed, "Provider", "AniDB", expectedInline: true);
        Assert.DoesNotContain(embed.Fields!, f => f.Name is "Path" or "ED2K" or "Size");
    }

    [Fact]
    public void BuildReleaseDeletedNotification_WithDistinctRelativePath_IncludesPathFieldAndOmitsWhenEqual()
    {
        var nestedFile = StubFile(id: 1, fileName: "ep01.mkv", relativePath: "Anime/Show/ep01.mkv");
        var nestedVideo = Stub<IVideo>(new Dictionary<string, object?>
        {
            [nameof(IVideo.Files)] = new[] { nestedFile },
        });
        var nestedEmbed = Assert.Single(DiscordEmbedFormatter.FromRenderedNotification(
            DiscordEmbedFormatter.BuildReleaseDeletedNotification(
                new VideoReleaseDeletedEventArgs { Video = nestedVideo, ReleaseInfo = Stub<IReleaseInfo>(), NewReleaseInfo = null })).Payload.Embeds!);
        AssertField(nestedEmbed, "File", "ep01.mkv");
        AssertField(nestedEmbed, "Path", "Anime/Show/ep01.mkv");

        var rootFile = StubFile(id: 2, fileName: "ep02.mkv", relativePath: "ep02.mkv");
        var rootVideo = Stub<IVideo>(new Dictionary<string, object?>
        {
            [nameof(IVideo.Files)] = new[] { rootFile },
        });
        var rootEmbed = Assert.Single(DiscordEmbedFormatter.FromRenderedNotification(
            DiscordEmbedFormatter.BuildReleaseDeletedNotification(
                new VideoReleaseDeletedEventArgs { Video = rootVideo, ReleaseInfo = Stub<IReleaseInfo>(), NewReleaseInfo = null })).Payload.Embeds!);
        AssertField(rootEmbed, "File", "ep02.mkv");
        Assert.DoesNotContain(rootEmbed.Fields!, f => f.Name == "Path");
    }

    [Fact]
    public void BuildSeriesRemovedNotification_ReturnsRedEnvelopeWithTitleYearTypeAndShokoId()
    {
        var envelope = DiscordEmbedFormatter.FromRenderedNotification(
            DiscordEmbedFormatter.BuildSeriesRemovedNotification(
                "Frieren",
                2023,
                AnimeType.TV,
                42));

        Assert.Empty(envelope.Attachments);
        var embed = Assert.Single(envelope.Payload.Embeds!);
        Assert.Equal("Series Removed", embed.Title);
        Assert.Equal(0xED4245, embed.Color);
        AssertField(embed, "Series", "Frieren (2023)");
        AssertField(embed, "Type", "TV", expectedInline: true);
        AssertField(embed, "Shoko Series ID", "42", expectedInline: true);
    }

    [Fact]
    public void FromRenderedNotification_TemplatedEpisode_AttachesPosterAndEpisodeBackdrop()
    {
        var seriesPoster = StubImage("/cache/series-poster.png", "image/png", isAvailable: true);
        var episodeBackdrop = StubImage("/cache/ep-backdrop.webp", "application/octet-stream", isAvailable: true);
        var templates = NotificationTemplateSet.CreateDefaults();
        var tokens = new Dictionary<string, string?>
        {
            ["embed.title"] = "Frieren - Episode 7 - Like a Fairy Tale",
            ["embed.status"] = "Episode Matched",
            ["episode.overview"] = "A quiet journey continues.",
        };

        var before = DateTimeOffset.UtcNow.AddSeconds(-1);
        var notification = TemplateRenderer.RenderNotification(
            nameof(NotificationTemplateSet.EpisodeMatched),
            templates.EpisodeMatched,
            tokens,
            DiscordEmbedFormatter.ColorGreen,
            posterImage: seriesPoster,
            backdropImage: episodeBackdrop);
        var envelope = DiscordEmbedFormatter.FromRenderedNotification(notification);
        var after = DateTimeOffset.UtcNow.AddSeconds(1);

        var embed = Assert.Single(envelope.Payload.Embeds!);
        Assert.Equal("Frieren - Episode 7 - Like a Fairy Tale", embed.Title);
        Assert.Equal("Episode Matched", embed.Description);
        Assert.Equal(0x57F287, embed.Color);
        Assert.Equal("ShokoDenDen", embed.Author?.Name);
        Assert.Equal(DiscordEmbedFormatter.DefaultAuthorIconUrl, embed.Author?.IconUrl);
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
                Assert.Equal("poster.png", poster.FileName);
                Assert.Equal("/cache/series-poster.png", poster.LocalPath);
                Assert.Equal("image/png", poster.ContentType);
            },
            backdrop =>
            {
                Assert.Equal("backdrop.webp", backdrop.FileName);
                Assert.Equal("/cache/ep-backdrop.webp", backdrop.LocalPath);
                Assert.Equal("image/webp", backdrop.ContentType);
            });
    }

    [Fact]
    public void FromRenderedNotification_SkipsUnavailableImagesAndTrimsAuthor()
    {
        var unavailablePoster = StubImage("/cache/missing.jpg", "image/jpeg", isAvailable: false);
        var seriesBackdrop = StubImage("/cache/series-backdrop.jpg", "image/jpeg", isAvailable: true);
        var templates = NotificationTemplateSet.CreateDefaults();
        var tokens = new Dictionary<string, string?> { ["embed.title"] = "Test Series - Episode 1" };

        var notification = TemplateRenderer.RenderNotification(
            nameof(NotificationTemplateSet.EpisodeMatched),
            templates.EpisodeMatched,
            tokens,
            DiscordEmbedFormatter.ColorGreen,
            authorName: "  Home Shoko  ",
            posterImage: unavailablePoster,
            backdropImage: seriesBackdrop);
        var envelope = DiscordEmbedFormatter.FromRenderedNotification(notification);

        var embed = Assert.Single(envelope.Payload.Embeds!);
        Assert.Equal("Home Shoko", embed.Author?.Name);
        Assert.Null(embed.Thumbnail);
        Assert.Equal("attachment://backdrop.jpg", embed.Image?.Url);

        var attachment = Assert.Single(envelope.Attachments);
        Assert.Equal("backdrop.jpg", attachment.FileName);
        Assert.Equal("/cache/series-backdrop.jpg", attachment.LocalPath);
    }

    [Fact]
    public void FromRenderedNotification_MovieWithInvalidColor_UsesFallbackColorAndSeriesArtwork()
    {
        var moviePoster = StubImage("/cache/movie-poster.jpg", "image/jpeg", isAvailable: true);
        var movieBackdrop = StubImage("/cache/movie-backdrop.jpg", "image/jpeg", isAvailable: true);
        var templates = NotificationTemplateSet.CreateDefaults();
        templates.MovieMatched.Color = "not-a-color";
        var tokens = new Dictionary<string, string?>
        {
            ["embed.title"] = "Suzume (2022)",
            ["embed.status"] = "Movie Matched",
            ["series.overview"] = "Movie synopsis.",
        };

        var notification = TemplateRenderer.RenderNotification(
            nameof(NotificationTemplateSet.MovieMatched),
            templates.MovieMatched,
            tokens,
            DiscordEmbedFormatter.ColorGreen,
            posterImage: moviePoster,
            backdropImage: movieBackdrop);
        var envelope = DiscordEmbedFormatter.FromRenderedNotification(notification);

        var embed = Assert.Single(envelope.Payload.Embeds!);
        Assert.Equal("Suzume (2022)", embed.Title);
        Assert.Equal("Movie Matched", embed.Description);
        Assert.Equal(0x57F287, embed.Color);
        AssertField(embed, "Overview", "Movie synopsis.");
        Assert.Equal(2, envelope.Attachments.Count);
        Assert.Equal("/cache/movie-backdrop.jpg", envelope.Attachments[1].LocalPath);
    }

    [Fact]
    public void FromRenderedNotification_WithArtworkDisabledOnTemplate_OmitsAttachments()
    {
        var templates = NotificationTemplateSet.CreateDefaults();
        templates.EpisodeMatched.ShowPoster = false;
        templates.EpisodeMatched.ShowBackdrop = false;

        var notification = TemplateRenderer.RenderNotification(
            nameof(NotificationTemplateSet.EpisodeMatched),
            templates.EpisodeMatched,
            new Dictionary<string, string?> { ["embed.title"] = "Title" },
            DiscordEmbedFormatter.ColorGreen,
            posterImage: StubImage("/cache/poster.jpg", "image/jpeg", isAvailable: true),
            backdropImage: StubImage("/cache/backdrop.jpg", "image/jpeg", isAvailable: true));
        var envelope = DiscordEmbedFormatter.FromRenderedNotification(notification);

        var embed = Assert.Single(envelope.Payload.Embeds!);
        Assert.Null(embed.Thumbnail);
        Assert.Null(embed.Image);
        Assert.Empty(envelope.Attachments);
    }

    [Fact]
    public void FromRenderedNotification_EmptyContentTypeAndNoArtwork_InfersJpegAndHandlesNullImages()
    {
        var seriesBackdrop = StubImage("/cache/series-backdrop.jpg", "", isAvailable: true);
        var templates = NotificationTemplateSet.CreateDefaults();
        var tokens = new Dictionary<string, string?> { ["embed.title"] = "Multi-Ep" };

        var withBackdrop = DiscordEmbedFormatter.FromRenderedNotification(
            TemplateRenderer.RenderNotification(
                nameof(NotificationTemplateSet.EpisodeMatched),
                templates.EpisodeMatched,
                tokens,
                DiscordEmbedFormatter.ColorGreen,
                backdropImage: seriesBackdrop));

        var attachment = Assert.Single(withBackdrop.Attachments);
        Assert.Equal("backdrop.jpg", attachment.FileName);
        Assert.Equal("image/jpeg", attachment.ContentType);
        Assert.Equal("/cache/series-backdrop.jpg", attachment.LocalPath);

        var withoutArtwork = DiscordEmbedFormatter.FromRenderedNotification(
            TemplateRenderer.RenderNotification(
                nameof(NotificationTemplateSet.EpisodeMatched),
                templates.EpisodeMatched,
                tokens,
                DiscordEmbedFormatter.ColorGreen));

        Assert.Empty(withoutArtwork.Attachments);
        Assert.Equal(0x57F287, Assert.Single(withoutArtwork.Payload.Embeds!).Color);
    }

    [Fact]
    public void FromRenderedNotification_ExtensionlessPathAndLongAuthor_InfersExtensionFromContentTypeAndClampsAuthor()
    {
        var longInstanceName = new string('A', 300);
        var releaseEnvelope = DiscordEmbedFormatter.FromRenderedNotification(
            TemplateRenderer.RenderNotification(
                nameof(NotificationTemplateSet.EpisodeMatched),
                NotificationTemplateSet.CreateDefaults().EpisodeMatched,
                new Dictionary<string, string?> { ["embed.title"] = "Test" },
                DiscordEmbedFormatter.ColorGreen,
                authorName: longInstanceName,
                posterImage: StubImage("/cache/poster-blob", "image/gif", isAvailable: true)));

        var poster = Assert.Single(releaseEnvelope.Attachments);
        Assert.Equal("poster.gif", poster.FileName);
        Assert.Equal("image/gif", poster.ContentType);

        var fileEnvelope = DiscordEmbedFormatter.FromRenderedNotification(
            DiscordEmbedFormatter.BuildVideoFileDetectedNotification(
                new VideoFileDetectedEventArgs("ep.mkv", new FileSystemEntry(Stub<IFileSystem>(), "/media/ep.mkv", false), Stub<IManagedFolder>()),
                longInstanceName));

        var fileAuthor = Assert.Single(fileEnvelope.Payload.Embeds!).Author?.Name;
        Assert.NotNull(fileAuthor);
        Assert.Equal(256, fileAuthor!.Length);
        Assert.EndsWith("...", fileAuthor, StringComparison.Ordinal);
    }

    [Fact]
    public void FromRenderedNotification_SeriesAddedTemplate_AttachesSeriesArtwork()
    {
        var seriesPoster = StubImage("/cache/series-poster.jpg", "image/jpeg", isAvailable: true);
        var seriesBackdrop = StubImage("/cache/series-backdrop.png", "image/png", isAvailable: true);
        var templates = NotificationTemplateSet.CreateDefaults();
        var tokens = new Dictionary<string, string?>
        {
            ["embed.title"] = "Dungeon Meshi",
            ["embed.status"] = "Series Added",
            ["series.overview"] = "Adventurers cook monsters.",
            ["series.type"] = "TV",
        };

        var envelope = DiscordEmbedFormatter.FromRenderedNotification(
            TemplateRenderer.RenderNotification(
                nameof(NotificationTemplateSet.SeriesAdded),
                templates.SeriesAdded,
                tokens,
                DiscordEmbedFormatter.ColorGreen,
                authorName: "Custom Shoko",
                posterImage: seriesPoster,
                backdropImage: seriesBackdrop));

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
    public void FromRenderedNotification_MappingFailedTemplate_UsesAmberAndOmitsArtworkWhenNotProvided()
    {
        var templates = NotificationTemplateSet.CreateDefaults();
        templates.ManualInteractionNeeded.Color = "";
        var tokens = new Dictionary<string, string?>
        {
            ["embed.title"] = "unmatched-file.mkv",
            ["embed.status"] = "Manual interaction needed",
            ["error.message"] = "No match found.",
        };

        var envelope = DiscordEmbedFormatter.FromRenderedNotification(
            TemplateRenderer.RenderNotification(
                nameof(NotificationTemplateSet.ManualInteractionNeeded),
                templates.ManualInteractionNeeded,
                tokens,
                DiscordEmbedFormatter.ColorOrange));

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
    public void FromRenderedNotification_EpisodesBatchedTemplate_AttachesSeriesArtwork()
    {
        var seriesPoster = StubImage("/cache/batch-poster.jpg", "image/jpeg", isAvailable: true);
        var seriesBackdrop = StubImage("/cache/batch-backdrop.png", "image/png", isAvailable: true);
        var templates = NotificationTemplateSet.CreateDefaults();
        var tokens = new Dictionary<string, string?>
        {
            ["embed.title"] = "Frieren (2023)",
            ["embed.status"] = "5 Episodes Matched",
            ["embed.url"] = "https://shoko.example.com/webui/collection/series/42",
            ["series.overview"] = "An elven mage reflects on mortality.",
            ["batch.episodes"] = "E01\u2013E05",
            ["batch.total_size"] = "7.2 GB",
            ["batch.qualities"] = "BluRay-1080p",
            ["batch.groups"] = "SubsPlease",
            ["links"] = "[AniDB](https://anidb.net/anime/17617)",
        };

        var envelope = DiscordEmbedFormatter.FromRenderedNotification(
            TemplateRenderer.RenderNotification(
                nameof(NotificationTemplateSet.EpisodesBatched),
                templates.EpisodesBatched,
                tokens,
                DiscordEmbedFormatter.ColorGreen,
                authorName: "My Shoko",
                posterImage: seriesPoster,
                backdropImage: seriesBackdrop));

        var embed = Assert.Single(envelope.Payload.Embeds!);
        Assert.Equal("Frieren (2023)", embed.Title);
        Assert.Equal("5 Episodes Matched", embed.Description);
        Assert.Equal("https://shoko.example.com/webui/collection/series/42", embed.Url);
        Assert.Equal(0x57F287, embed.Color);
        Assert.Equal("My Shoko", embed.Author?.Name);
        Assert.Equal("attachment://poster.jpg", embed.Thumbnail?.Url);
        Assert.Equal("attachment://backdrop.png", embed.Image?.Url);
        AssertField(embed, "Overview", "An elven mage reflects on mortality.", expectedInline: false);
        AssertField(embed, "Episodes", "E01\u2013E05", expectedInline: true);
        AssertField(embed, "Total Size", "7.2 GB", expectedInline: true);
        AssertField(embed, "Quality", "BluRay-1080p", expectedInline: true);
        AssertField(embed, "Groups", "SubsPlease", expectedInline: true);
        AssertField(embed, "Links", "[AniDB](https://anidb.net/anime/17617)", expectedInline: false);
        Assert.Equal(2, envelope.Attachments.Count);
    }

    [Fact]
    public void CreateSampleTestNotification_RendersSampleTokensThroughEpisodeMatchedTemplate()
    {
        var templates = NotificationTemplateSet.CreateDefaults();
        templates.EpisodeMatched.Title = "Custom Preview: {series.title}";
        templates.EpisodeMatched.Color = "#3498DB";

        var notification = ShokoDenDen.Configuration.ShokoDenDenConfiguration.CreateSampleTestNotification(
            templates,
            new ShokoDenDen.Configuration.ShokoDenDenConfiguration(),
            new ShokoDenDen.Configuration.NotificationTargetConfiguration { InstanceName = "Test Instance" });
        var envelope = DiscordEmbedFormatter.FromRenderedNotification(notification);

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
    public void BuildAndConvertMethods_WithNullArgs_ThrowArgumentNullException()
    {
        Assert.Throws<ArgumentNullException>(() => DiscordEmbedFormatter.FromRenderedNotification(null!));
        Assert.Throws<ArgumentNullException>(() => DiscordEmbedFormatter.BuildVideoFileDetectedNotification(null!));
        Assert.Throws<ArgumentNullException>(() => DiscordEmbedFormatter.BuildVideoFileHashedNotification(null!));
        Assert.Throws<ArgumentNullException>(() => DiscordEmbedFormatter.BuildVideoFileRelocatedNotification(null!));
        Assert.Throws<ArgumentNullException>(() => DiscordEmbedFormatter.BuildVideoFileDeletedNotification(null!, keptCopy: null));
        Assert.Throws<ArgumentNullException>(() => DiscordEmbedFormatter.BuildReleaseDeletedNotification(null!));
    }

    [Fact]
    public void FromRenderedNotification_WithRemoteImageManager_UsesPublicHttpsUrlsAndZeroAttachments()
    {
        var seriesPoster = StubRemoteImage(MetadataSource.AniDB, "12345.jpg", isAvailable: false);
        var episodeBackdrop = StubRemoteImage(MetadataSource.TMDB, "/abcBackdrop.jpg", isAvailable: false);
        var imageManager = StubImageManager(new Dictionary<MetadataSource, string?>
        {
            [MetadataSource.AniDB] = "https://cdn.anidb.net/images/main/{0}",
            [MetadataSource.TMDB] = "https://image.tmdb.org/t/p/original{0}",
        });
        var templates = NotificationTemplateSet.CreateDefaults();
        var tokens = new Dictionary<string, string?> { ["embed.title"] = "Frieren - Episode 7" };

        var envelope = DiscordEmbedFormatter.FromRenderedNotification(
            TemplateRenderer.RenderNotification(
                nameof(NotificationTemplateSet.EpisodeMatched),
                templates.EpisodeMatched,
                tokens,
                DiscordEmbedFormatter.ColorGreen,
                posterImage: seriesPoster,
                backdropImage: episodeBackdrop),
            imageManager: imageManager);

        var embed = Assert.Single(envelope.Payload.Embeds!);
        Assert.Equal("https://cdn.anidb.net/images/main/12345.jpg", embed.Thumbnail?.Url);
        Assert.Equal("https://image.tmdb.org/t/p/original/abcBackdrop.jpg", embed.Image?.Url);
        Assert.Empty(envelope.Attachments);
    }

    [Fact]
    public void FromRenderedNotification_WithRemoteAndLocalFallback_PrefersRemoteUrlsAndFallsBackToLocalAttachments()
    {
        var remotePoster = StubRemoteImage(MetadataSource.AniDB, "999.png", isAvailable: true, localPath: "/cache/poster.png");
        var localBackdrop = Stub<IImage>(new Dictionary<string, object?>
        {
            [nameof(IImage.Source)] = MetadataSource.User,
            [nameof(IImage.ResourceID)] = "user-hash",
            [nameof(IImage.LocalPath)] = "/cache/user-backdrop.jpg",
            [nameof(IImage.ContentType)] = "image/jpeg",
            [nameof(IImage.IsAvailable)] = true,
        });
        var imageManager = StubImageManager(new Dictionary<MetadataSource, string?>
        {
            [MetadataSource.AniDB] = "https://cdn.anidb.net/images/main/{0}",
            [MetadataSource.User] = "https://should-not-be-used/{0}",
        });
        var templates = NotificationTemplateSet.CreateDefaults();
        var tokens = new Dictionary<string, string?> { ["embed.title"] = "The Prince of Tennis II" };

        var envelope = DiscordEmbedFormatter.FromRenderedNotification(
            TemplateRenderer.RenderNotification(
                nameof(NotificationTemplateSet.SeriesAdded),
                templates.SeriesAdded,
                tokens,
                DiscordEmbedFormatter.ColorGreen,
                posterImage: remotePoster,
                backdropImage: localBackdrop),
            imageManager: imageManager);

        var embed = Assert.Single(envelope.Payload.Embeds!);
        Assert.Equal("https://cdn.anidb.net/images/main/999.png", embed.Thumbnail?.Url);
        Assert.Equal("attachment://backdrop.jpg", embed.Image?.Url);
        var attachment = Assert.Single(envelope.Attachments);
        Assert.Equal("/cache/user-backdrop.jpg", attachment.LocalPath);
    }

    [Fact]
    public void CanResolveImage_ChecksRemoteTemplateUrlAndLocalAvailability()
    {
        var remoteImage = StubRemoteImage(MetadataSource.TMDB, "/abc.jpg", isAvailable: false);
        var unavailableLocal = StubImage("/cache/missing.jpg", "image/jpeg", isAvailable: false);
        var availableLocal = StubImage("/cache/ok.jpg", "image/jpeg", isAvailable: true);
        var imageManager = StubImageManager(new Dictionary<MetadataSource, string?>
        {
            [MetadataSource.TMDB] = "https://image.tmdb.org/t/p/original{0}",
        });

        Assert.True(DiscordEmbedFormatter.CanResolveImage(remoteImage, imageManager));
        Assert.False(DiscordEmbedFormatter.CanResolveImage(remoteImage, imageManager: null));
        Assert.False(DiscordEmbedFormatter.CanResolveImage(unavailableLocal, imageManager));
        Assert.True(DiscordEmbedFormatter.CanResolveImage(availableLocal, imageManager));
    }

    [Theory]
    [InlineData("[SubsPlease] Episode 02.mkv")]
    [InlineData("/[SubsPlease] Episode 02.mkv")]
    [InlineData("\\[SubsPlease] Episode 02.mkv")]
    public void BuildVideoFileDetectedAndDeleted_RootFileWithoutSubfolder_OmitsRedundantPathField(string relativePath)
    {
        var folder = Stub<IManagedFolder>(new Dictionary<string, object?> { [nameof(IManagedFolder.Name)] = "Drop" });
        var entry = new FileSystemEntry(Stub<IFileSystem>(), $"/drop/{Path.GetFileName(relativePath)}", isDirectory: false);
        var detected = DiscordEmbedFormatter.FromRenderedNotification(
            DiscordEmbedFormatter.BuildVideoFileDetectedNotification(new VideoFileDetectedEventArgs(relativePath, entry, folder)));

        var detectedEmbed = Assert.Single(detected.Payload.Embeds!);
        AssertField(detectedEmbed, "File", "[SubsPlease] Episode 02.mkv");
        AssertField(detectedEmbed, "Folder", "Drop", expectedInline: true);
        Assert.DoesNotContain(detectedEmbed.Fields!, f => f.Name == "Path");

        var deleted = DiscordEmbedFormatter.FromRenderedNotification(
            DiscordEmbedFormatter.BuildVideoFileDeletedNotification(
                new VideoFileEventArgs(relativePath, folder, Stub<IVideoFile>(), Stub<IVideo>()),
                keptCopy: null));
        var deletedEmbed = Assert.Single(deleted.Payload.Embeds!);
        AssertField(deletedEmbed, "File", "[SubsPlease] Episode 02.mkv");
        Assert.DoesNotContain(deletedEmbed.Fields!, f => f.Name == "Path");
    }

    private static IImage StubRemoteImage(
        MetadataSource source,
        string resourceId,
        bool isAvailable,
        string? localPath = null) =>
        Stub<IImage>(new Dictionary<string, object?>
        {
            [nameof(IImage.Source)] = source,
            [nameof(IImage.ResourceID)] = resourceId,
            [nameof(IImage.LocalPath)] = localPath ?? string.Empty,
            [nameof(IImage.ContentType)] = "image/jpeg",
            [nameof(IImage.IsAvailable)] = isAvailable,
        });

    private static IImageManager StubImageManager(IReadOnlyDictionary<MetadataSource, string?> templates)
    {
        var proxy = DispatchProxy.Create<IImageManager, ImageManagerProxy>();
        ((ImageManagerProxy)(object)proxy).Templates = templates;
        return proxy;
    }

    private class ImageManagerProxy : DispatchProxy
    {
        public IReadOnlyDictionary<MetadataSource, string?>? Templates { get; set; }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod?.Name == nameof(IImageManager.GetTemplateUrlForSource)
                && args is [MetadataSource source]
                && Templates is not null
                && Templates.TryGetValue(source, out var url))
            {
                return url;
            }

            return null;
        }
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

    [Theory]
    [InlineData("VideoFileDetected", "Video Files Detected (3)", 0x5865F2)]
    [InlineData("VideoFileHashed", "Video Files Hashed (3)", 0x5865F2)]
    [InlineData("VideoFileRelocated", "Video Files Relocated (3)", 0xFEE75C)]
    [InlineData("VideoFileDeleted", "Video Files Deleted (3)", 0xED4245)]
    [InlineData("SearchCompleted", "Manual Interaction Needed (3)", 0xE67E22)]
    [InlineData("ReleaseDeleted", "Releases Deleted (3)", 0xE67E22)]
    public void BuildVideoFilesBatchedNotification_UsesPluralTitleCountAndSingleCardColour(string eventName, string expectedTitle, int expectedColour)
    {
        var items = CreateFileItems(eventName, 3);

        var envelope = DiscordEmbedFormatter.FromRenderedNotification(
            DiscordEmbedFormatter.BuildVideoFilesBatchedNotification(eventName, items, "Custom Node"));

        Assert.Empty(envelope.Attachments);
        var embed = Assert.Single(envelope.Payload.Embeds!);
        Assert.Equal(expectedTitle, embed.Title);
        Assert.Equal(expectedColour, embed.Color);
        Assert.Equal("Custom Node", embed.Author?.Name);
        Assert.Equal("ShokoDenDen", embed.Footer?.Text);
    }

    [Fact]
    public void BuildVideoFilesBatchedNotification_ListsFileNamesAlphabeticallyAndSumsSizes()
    {
        var items = new[]
        {
            new FileEventBatchItem("VideoFileHashed", "b.mkv", 1_048_576L, SingleNotificationStub),
            new FileEventBatchItem("VideoFileHashed", "  ", 0L, SingleNotificationStub),
            new FileEventBatchItem("VideoFileHashed", "C.mkv", 0L, SingleNotificationStub),
            new FileEventBatchItem("VideoFileHashed", "a.mkv", 1_048_576L, SingleNotificationStub),
        };

        var embed = Assert.Single(DiscordEmbedFormatter.FromRenderedNotification(
            DiscordEmbedFormatter.BuildVideoFilesBatchedNotification("VideoFileHashed", items)).Payload.Embeds!);

        AssertField(embed, "Files", "a.mkv\nb.mkv\nC.mkv", expectedInline: false);
        AssertField(embed, "Total Size", TokenMapBuilder.FormatFileSize(2_097_152L), expectedInline: true);
    }

    [Fact]
    public void BuildVideoFilesBatchedNotification_WhenAllSizesAreZero_OmitsTotalSize()
    {
        var embed = Assert.Single(DiscordEmbedFormatter.FromRenderedNotification(
            DiscordEmbedFormatter.BuildVideoFilesBatchedNotification("VideoFileDetected", CreateFileItems("VideoFileDetected", 2)))
            .Payload.Embeds!);

        Assert.DoesNotContain(embed.Fields!, f => f.Name == "Total Size");
    }

    [Fact]
    public void BuildVideoFilesBatchedNotification_WhenNamesExceedFieldLimit_TruncatesWithMoreLine()
    {
        var items = CreateFileItems("VideoFileHashed", 100, nameLength: 40);

        var embed = Assert.Single(DiscordEmbedFormatter.FromRenderedNotification(
            DiscordEmbedFormatter.BuildVideoFilesBatchedNotification("VideoFileHashed", items)).Payload.Embeds!);

        var value = Assert.Single(embed.Fields!, f => f.Name == "Files").Value;
        Assert.True(value.Length <= 1024, $"Files field was {value.Length} characters.");
        var lines = value.Split('\n');
        var shown = lines.Length - 1;
        Assert.InRange(shown, 1, 99);
        Assert.Equal($"(+{100 - shown} more)", lines[^1]);
        Assert.Equal(items[0].FileName, lines[0]);
    }

    [Fact]
    public void BuildVideoFilesBatchedNotification_WhenEventNameUnknown_Throws() =>
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            DiscordEmbedFormatter.BuildVideoFilesBatchedNotification("SeriesAdded", CreateFileItems("SeriesAdded", 2)));

    [Fact]
    public void BuildVideoFileDeletedNotification_WhenAnotherFileRemains_ReturnsBlueDuplicateCardWithKeptRelativePath()
    {
        var args = CreateDeleteArgs(
            removed: StubFile(id: 1, fileName: "dup.mkv", relativePath: "Drop/dup.mkv", size: 1_048_576L),
            remaining: StubFile(id: 2, fileName: "orig.mkv", relativePath: "Show/orig.mkv"));

        var embed = Assert.Single(DiscordEmbedFormatter.FromRenderedNotification(
            DiscordEmbedFormatter.BuildVideoFileDeletedNotification(args, DiscordEmbedFormatter.FindKeptCopy(args))).Payload.Embeds!);

        Assert.Equal("Duplicate File Removed", embed.Title);
        Assert.Equal(0x5865F2, embed.Color);
        AssertField(embed, "File", "dup.mkv");
        AssertField(embed, "Kept", "Show/orig.mkv");
        AssertField(embed, "Size", TokenMapBuilder.FormatFileSize(1_048_576L), expectedInline: true);
    }

    [Fact]
    public void BuildVideoFileDeletedNotification_WhenKeptCopyHasNoRelativePath_FallsBackToFileName()
    {
        var args = CreateDeleteArgs(
            removed: StubFile(id: 1, fileName: "dup.mkv"),
            remaining: StubFile(id: 2, fileName: "orig.mkv", relativePath: "  "));

        var embed = Assert.Single(DiscordEmbedFormatter.FromRenderedNotification(
            DiscordEmbedFormatter.BuildVideoFileDeletedNotification(args, DiscordEmbedFormatter.FindKeptCopy(args))).Payload.Embeds!);

        AssertField(embed, "Kept", "orig.mkv");
        Assert.DoesNotContain(embed.Fields!, f => f.Name == "Size");
    }

    [Fact]
    public void BuildVideoFileDeletedNotification_WhenOnlyTheRemovedFileIsListed_StaysRedDeleteCard()
    {
        var removed = StubFile(id: 1, fileName: "last.mkv");
        var args = CreateDeleteArgs(removed, remaining: removed);

        var embed = Assert.Single(DiscordEmbedFormatter.FromRenderedNotification(
            DiscordEmbedFormatter.BuildVideoFileDeletedNotification(args, DiscordEmbedFormatter.FindKeptCopy(args))).Payload.Embeds!);

        Assert.Equal("Video File Deleted", embed.Title);
        Assert.Equal(0xED4245, embed.Color);
        Assert.DoesNotContain(embed.Fields!, f => f.Name == "Kept");
    }

    [Fact]
    public void FindKeptCopy_WhenDeletedFileIsNull_ReturnsNull()
    {
        var args = (VideoFileEventArgs)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(VideoFileEventArgs));
        var video = Stub<IVideo>(new Dictionary<string, object?>
        {
            [nameof(IVideo.Files)] = new[] { StubFile(id: 2, fileName: "orig.mkv") },
        });
        typeof(VideoFileEventArgs)
            .GetField($"<{nameof(VideoFileEventArgs.Video)}>k__BackingField", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .SetValue(args, video);

        Assert.Null(DiscordEmbedFormatter.FindKeptCopy(args));
    }

    [Theory]
    [InlineData(1, "Duplicate Files Removed (1)", "1 original still in the library")]
    [InlineData(3, "Duplicate Files Removed (3)", "3 originals still in the library")]
    public void BuildVideoFilesBatchedNotification_ForDuplicates_ReturnsBlueCardWithKeptCount(int count, string expectedTitle, string expectedKept)
    {
        var items = CreateFileItems(DiscordEmbedFormatter.DuplicateFileRemovedEventName, count);

        var embed = Assert.Single(DiscordEmbedFormatter.FromRenderedNotification(
            DiscordEmbedFormatter.BuildVideoFilesBatchedNotification(DiscordEmbedFormatter.DuplicateFileRemovedEventName, items))
            .Payload.Embeds!);

        Assert.Equal(expectedTitle, embed.Title);
        Assert.Equal(0x5865F2, embed.Color);
        AssertField(embed, "Kept", expectedKept, expectedInline: false);
        Assert.Equal(["Files", "Kept"], embed.Fields!.Select(f => f.Name));
    }

    [Fact]
    public void BuildVideoFilesBatchedNotification_ForRealDeletes_OmitsKeptField()
    {
        var embed = Assert.Single(DiscordEmbedFormatter.FromRenderedNotification(
            DiscordEmbedFormatter.BuildVideoFilesBatchedNotification("VideoFileDeleted", CreateFileItems("VideoFileDeleted", 2)))
            .Payload.Embeds!);

        Assert.DoesNotContain(embed.Fields!, f => f.Name == "Kept");
    }

    [Fact]
    public void BuildVideoFilesBatchedNotification_WhenItemsNullOrEmpty_Throws()
    {
        Assert.Throws<ArgumentNullException>(() => DiscordEmbedFormatter.BuildVideoFilesBatchedNotification("VideoFileHashed", null!));
        Assert.Throws<ArgumentException>(() => DiscordEmbedFormatter.BuildVideoFilesBatchedNotification("VideoFileHashed", []));
    }

    private static IVideoFile StubFile(int id, string fileName, string? relativePath = null, long size = 0L) =>
        Stub<IVideoFile>(new Dictionary<string, object?>
        {
            [nameof(IVideoFile.ID)] = id,
            [nameof(IVideoFile.FileName)] = fileName,
            [nameof(IVideoFile.RelativePath)] = relativePath ?? string.Empty,
            [nameof(IVideoFile.Size)] = size,
        });

    private static VideoFileEventArgs CreateDeleteArgs(IVideoFile removed, IVideoFile remaining) =>
        new(
            $"Drop/{removed.FileName}",
            Stub<IManagedFolder>(),
            removed,
            Stub<IVideo>(new Dictionary<string, object?>
            {
                [nameof(IVideo.Files)] = new[] { removed, remaining },
            }));

    private static ShokoDenDen.Notifications.RenderedNotification SingleNotificationStub { get; } =
        new() { EventType = "VideoFileHashed", Title = "Stub" };

    private static List<FileEventBatchItem> CreateFileItems(string eventName, int count, int nameLength = 8) =>
        Enumerable.Range(1, count)
            .Select(i => new FileEventBatchItem(
                eventName,
                $"{i:D3}".PadRight(nameLength, 'x') + ".mkv",
                0L,
                SingleNotificationStub))
            .ToList();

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

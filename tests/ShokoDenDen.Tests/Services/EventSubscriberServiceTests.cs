using System.Collections.Concurrent;
using System.Net;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Shoko.Abstractions.Config;
using Shoko.Abstractions.Config.Services;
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
using Shoko.Abstractions.Video.Services;
using ShokoDenDen.Configuration;
using ShokoDenDen.Discord;
using ShokoDenDen.Services;
using ShokoDenDen.Templates;

namespace ShokoDenDen.Tests.Services;

public class EventSubscriberServiceTests : IDisposable
{
    private const string ValidWebhookUrl = "https://discord.com/api/webhooks/123456789012345678/secret-token-value";
    private const string SecondWebhookUrl = "https://discord.com/api/webhooks/987654321098765432/second-secret-token";
    private readonly List<string> _tempDirs = [];
    private readonly List<NotificationDispatcher> _dispatchers = [];
    private CapturingLogger<NotificationDispatcher>? _lastDispatcherLogger;

    public void Dispose()
    {
        foreach (var dispatcher in _dispatchers)
            dispatcher.Dispose();

        foreach (var dir in _tempDirs)
        {
            if (Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task MonitoredEvents_WhenAllEnabled_AreFormattedAndDeliveredSequentially()
    {
        var (videoProxy, releaseProxy, metadataProxy, httpHandler, _, _, service) =
            CreateHarness(() => AllEventsEnabledConfig());
        await service.StartAsync(CancellationToken.None);

        try
        {
            var folder = Stub<IManagedFolder>();
            var videoFile = Stub<IVideoFile>();
            var video = Stub<IVideo>();

            releaseProxy.Raise(nameof(IVideoReleaseService.ReleaseSaved), new VideoReleaseSavedEventArgs
            {
                Video = video,
                ReleaseInfo = ManualRelease(),
            });
            releaseProxy.Raise(nameof(IVideoReleaseService.SearchCompleted), CreateSearchCompletedArgs(
                video, isSuccessful: false, isCancelled: false, isSaved: true));
            videoProxy.Raise(nameof(IVideoService.VideoFileDetected), new VideoFileDetectedEventArgs(
                "test.mkv", new FileSystemEntry(Stub<IFileSystem>(), "/media/test.mkv", isDirectory: false), folder));
            videoProxy.Raise(nameof(IVideoService.VideoFileHashed), CreateHashedArgs(
                folder, videoFile, video, skipEvents: false, isNewFile: true));
            videoProxy.Raise(nameof(IVideoService.VideoFileRelocated), new VideoFileRelocatedEventArgs(
                "new/test.mkv", folder, "old/test.mkv", folder, videoFile, video, [], [], []));
            videoProxy.Raise(nameof(IVideoService.VideoFileDeleted), new VideoFileEventArgs(
                "test.mkv", folder, videoFile, video));
            metadataProxy.Raise(nameof(IMetadataService.SeriesAdded), new SeriesInfoUpdatedEventArgs(
                Stub<IShokoSeries>(), UpdateReason.Added));

            await httpHandler.WaitForRequestCountAsync(7);

            Assert.Equal(
                [
                    "Episode Matched",
                    "Manual interaction needed",
                    "Video File Detected",
                    "Video File Hashed",
                    "Video File Relocated",
                    "Video File Deleted",
                    "Series Added",
                ],
                httpHandler.DeliveredLabels);
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
            service.Dispose();
        }
    }

    [Fact]
    public async Task EventFiltering_UsesPointOfUseConfigurationAndSkipsDisabledEvents()
    {
        var config = new ShokoDenDenConfiguration
        {
            Targets = [new NotificationTargetConfiguration { Name = "Default Discord", Discord = new DiscordTargetSettings { WebhookUrl = ValidWebhookUrl } }],
        };
        var (videoProxy, releaseProxy, metadataProxy, httpHandler, _, _, service) =
            CreateHarness(() => config);
        await service.StartAsync(CancellationToken.None);

        try
        {
            var folder = Stub<IManagedFolder>();
            var videoFile = Stub<IVideoFile>();
            var video = Stub<IVideo>();

            // Default config disables file lifecycle and series-added events.
            videoProxy.Raise(nameof(IVideoService.VideoFileDetected), new VideoFileDetectedEventArgs(
                "ignored.mkv", new FileSystemEntry(Stub<IFileSystem>(), "/media/ignored.mkv", isDirectory: false), folder));
            videoProxy.Raise(nameof(IVideoService.VideoFileHashed), CreateHashedArgs(
                folder, videoFile, video, skipEvents: false, isNewFile: true));
            videoProxy.Raise(nameof(IVideoService.VideoFileRelocated), new VideoFileRelocatedEventArgs(
                "new/ignored.mkv", folder, "old/ignored.mkv", folder, videoFile, video, [], [], []));
            videoProxy.Raise(nameof(IVideoService.VideoFileDeleted), new VideoFileEventArgs(
                "ignored.mkv", folder, videoFile, video));
            metadataProxy.Raise(nameof(IMetadataService.SeriesAdded), new SeriesInfoUpdatedEventArgs(
                Stub<IShokoSeries>(), UpdateReason.Added));

            // Enabled by default: acts as an ordering barrier proving disabled events were never queued.
            releaseProxy.Raise(nameof(IVideoReleaseService.ReleaseSaved), new VideoReleaseSavedEventArgs
            {
                Video = video,
                ReleaseInfo = ManualRelease(),
            });

            await httpHandler.WaitForRequestCountAsync(1);
            Assert.Equal(["Episode Matched"], httpHandler.DeliveredLabels);

            // Toggle SeriesAdded at runtime; point-of-use Load() must pick it up immediately.
            config.Targets[0].EnabledEvents.SeriesAdded = true;
            metadataProxy.Raise(nameof(IMetadataService.SeriesAdded), new SeriesInfoUpdatedEventArgs(
                Stub<IShokoSeries>(), UpdateReason.Added));

            await httpHandler.WaitForRequestCountAsync(2);
            Assert.Equal(["Episode Matched", "Series Added"], httpHandler.DeliveredLabels);
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
            service.Dispose();
        }
    }

    [Fact]
    public async Task VideoFileHashed_WithSkipEventsOrNotNewFile_IsIgnored()
    {
        var (videoProxy, releaseProxy, _, httpHandler, _, _, service) =
            CreateHarness(() => AllEventsEnabledConfig());
        await service.StartAsync(CancellationToken.None);

        try
        {
            var folder = Stub<IManagedFolder>();
            var videoFile = Stub<IVideoFile>();
            var video = Stub<IVideo>();

            videoProxy.Raise(nameof(IVideoService.VideoFileHashed), CreateHashedArgs(
                folder, videoFile, video, skipEvents: true, isNewFile: true));
            videoProxy.Raise(nameof(IVideoService.VideoFileHashed), CreateHashedArgs(
                folder, videoFile, video, skipEvents: false, isNewFile: false));

            releaseProxy.Raise(nameof(IVideoReleaseService.ReleaseSaved), new VideoReleaseSavedEventArgs
            {
                Video = video,
                ReleaseInfo = ManualRelease(),
            });

            await httpHandler.WaitForRequestCountAsync(1);

            Assert.Equal(["Episode Matched"], httpHandler.DeliveredLabels);
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
            service.Dispose();
        }
    }

    [Fact]
    public async Task SearchCompleted_WhenSuccessfulCancelledOrUnsavedPreview_IsIgnored()
    {
        var (_, releaseProxy, _, httpHandler, _, _, service) =
            CreateHarness(() => AllEventsEnabledConfig());
        await service.StartAsync(CancellationToken.None);

        try
        {
            var video = Stub<IVideo>();

            releaseProxy.Raise(nameof(IVideoReleaseService.SearchCompleted), CreateSearchCompletedArgs(
                video, isSuccessful: true, isCancelled: false));
            releaseProxy.Raise(nameof(IVideoReleaseService.SearchCompleted), CreateSearchCompletedArgs(
                video, isSuccessful: false, isCancelled: true));
            // The Web UI's link-tool preview finding nothing.
            releaseProxy.Raise(nameof(IVideoReleaseService.SearchCompleted), CreateSearchCompletedArgs(
                video, isSuccessful: false, isCancelled: false, isSaved: false));

            releaseProxy.Raise(nameof(IVideoReleaseService.ReleaseSaved), new VideoReleaseSavedEventArgs
            {
                Video = video,
                ReleaseInfo = ManualRelease(),
            });

            await httpHandler.WaitForRequestCountAsync(1);

            Assert.Equal(["Episode Matched"], httpHandler.DeliveredLabels);
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
            service.Dispose();
        }
    }

    [Fact]
    public async Task SeriesAdded_ForNonShokoSeries_IsIgnored()
    {
        var (_, releaseProxy, metadataProxy, httpHandler, _, _, service) =
            CreateHarness(() => AllEventsEnabledConfig());
        await service.StartAsync(CancellationToken.None);

        try
        {
            metadataProxy.Raise(nameof(IMetadataService.SeriesAdded), new SeriesInfoUpdatedEventArgs(
                Stub<ISeries>(), UpdateReason.Added));

            releaseProxy.Raise(nameof(IVideoReleaseService.ReleaseSaved), new VideoReleaseSavedEventArgs
            {
                Video = Stub<IVideo>(),
                ReleaseInfo = ManualRelease(),
            });

            await httpHandler.WaitForRequestCountAsync(1);

            Assert.Equal(["Episode Matched"], httpHandler.DeliveredLabels);
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
            service.Dispose();
        }
    }

    [Fact]
    public async Task ReleaseDeleted_AndSeriesRemoved_AreOffByDefault()
    {
        var config = new ShokoDenDenConfiguration
        {
            Targets = [new NotificationTargetConfiguration { Name = "Default Discord", Discord = new DiscordTargetSettings { WebhookUrl = ValidWebhookUrl } }],
        };
        Assert.False(config.Targets[0].EnabledEvents.ReleaseDeleted);
        Assert.False(config.Targets[0].EnabledEvents.SeriesRemoved);

        var (_, releaseProxy, metadataProxy, httpHandler, _, _, service) = CreateHarness(() => config);
        await service.StartAsync(CancellationToken.None);

        try
        {
            releaseProxy.Raise(nameof(IVideoReleaseService.ReleaseDeleted), new VideoReleaseDeletedEventArgs
            {
                Video = Stub<IVideo>(),
                ReleaseInfo = ManualRelease(),
                NewReleaseInfo = null,
            });
            metadataProxy.Raise(nameof(IMetadataService.SeriesRemoved), new SeriesInfoUpdatedEventArgs(
                Stub<IShokoSeries>(), UpdateReason.Removed));

            // Enabled by default: ordering barrier proving the disabled events were never queued.
            releaseProxy.Raise(nameof(IVideoReleaseService.ReleaseSaved), new VideoReleaseSavedEventArgs
            {
                Video = Stub<IVideo>(),
                ReleaseInfo = ManualRelease(),
            });

            await httpHandler.WaitForRequestCountAsync(1);
            Assert.Equal(["Episode Matched"], httpHandler.DeliveredLabels);
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
            service.Dispose();
        }
    }

    [Fact]
    public async Task ReleaseDeleted_WhenEnabled_SkipsReplacementsAndHandlesNullVideo()
    {
        var config = new ShokoDenDenConfiguration
        {
            Targets =
            [
                new NotificationTargetConfiguration
                {
                    Name = "Default Discord",
                    Discord = new DiscordTargetSettings { WebhookUrl = ValidWebhookUrl },
                    EnabledEvents = new ShokoDenDenConfiguration.EnabledEventsConfiguration { ReleaseDeleted = true },
                },
            ],
        };
        var (_, releaseProxy, _, httpHandler, logger, _, service) = CreateHarness(() => config);
        await service.StartAsync(CancellationToken.None);

        try
        {
            releaseProxy.Raise(nameof(IVideoReleaseService.ReleaseDeleted), new VideoReleaseDeletedEventArgs
            {
                Video = Stub<IVideo>(),
                ReleaseInfo = Stub<IReleaseInfo>(),
                NewReleaseInfo = null,
            });
            releaseProxy.Raise(nameof(IVideoReleaseService.ReleaseDeleted), new VideoReleaseDeletedEventArgs
            {
                Video = Stub<IVideo>(),
                ReleaseInfo = Stub<IReleaseInfo>(),
                NewReleaseInfo = Stub<IReleaseInfo>(),
            });
            releaseProxy.Raise(nameof(IVideoReleaseService.ReleaseDeleted), new VideoReleaseDeletedEventArgs
            {
                Video = null,
                ReleaseInfo = Stub<IReleaseInfo>(),
                NewReleaseInfo = null,
            });
            // Barrier: the channel is FIFO, so anything wrongly enqueued above would be delivered before this.
            releaseProxy.Raise(nameof(IVideoReleaseService.ReleaseSaved), new VideoReleaseSavedEventArgs
            {
                Video = Stub<IVideo>(),
                ReleaseInfo = ManualRelease(),
            });

            await httpHandler.WaitForRequestCountAsync(3);
            Assert.Equal(["Release Deleted", "Release Deleted", "Episode Matched"], httpHandler.DeliveredLabels);
            Assert.DoesNotContain(logger.Entries, entry => entry.Level == LogLevel.Error);
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
            service.Dispose();
        }
    }

    [Fact]
    public async Task SeriesRemoved_WhenEnabled_OnlyFiresForShokoSeries()
    {
        var config = new ShokoDenDenConfiguration
        {
            Targets =
            [
                new NotificationTargetConfiguration
                {
                    Name = "Default Discord",
                    Discord = new DiscordTargetSettings { WebhookUrl = ValidWebhookUrl },
                    EnabledEvents = new ShokoDenDenConfiguration.EnabledEventsConfiguration { SeriesRemoved = true },
                },
            ],
        };
        var (_, releaseProxy, metadataProxy, httpHandler, _, _, service) = CreateHarness(() => config);
        await service.StartAsync(CancellationToken.None);

        try
        {
            metadataProxy.Raise(nameof(IMetadataService.SeriesRemoved), new SeriesInfoUpdatedEventArgs(
                Stub<IShokoSeries>(), UpdateReason.Removed));
            metadataProxy.Raise(nameof(IMetadataService.SeriesRemoved), new SeriesInfoUpdatedEventArgs(
                Stub<ISeries>(), UpdateReason.Removed));
            // Barrier: the channel is FIFO, so anything wrongly enqueued above would be delivered before this.
            releaseProxy.Raise(nameof(IVideoReleaseService.ReleaseSaved), new VideoReleaseSavedEventArgs
            {
                Video = Stub<IVideo>(),
                ReleaseInfo = ManualRelease(),
            });

            await httpHandler.WaitForRequestCountAsync(2);
            Assert.Equal(["Series Removed", "Episode Matched"], httpHandler.DeliveredLabels);
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
            service.Dispose();
        }
    }

    [Fact]
    public async Task Enqueue_WhenChannelIsFull_LogsOneDropWarningThenTheTotalOnceDrained()
    {
        var (_, releaseProxy, _, httpHandler, logger, _, service) =
            CreateHarness(() => AllEventsEnabledConfig());
        using var pauseGate = new ManualResetEventSlim(false);
        using var workerEnteredGate = new ManualResetEventSlim(false);
        httpHandler.BlockFirstRequestOn(workerEnteredGate, pauseGate);

        await service.StartAsync(CancellationToken.None);

        try
        {
            var args = new VideoReleaseSavedEventArgs
            {
                Video = Stub<IVideo>(),
                ReleaseInfo = ManualRelease(),
            };

            // Item #1 starts draining and pauses inside the HTTP handler, holding the worker while the 256-slot channel fills.
            releaseProxy.Raise(nameof(IVideoReleaseService.ReleaseSaved), args);
            Assert.True(workerEnteredGate.Wait(TimeSpan.FromSeconds(5)));

            // 256 fill the channel; the last 4 are dropped.
            for (var i = 0; i < 260; i++)
                releaseProxy.Raise(nameof(IVideoReleaseService.ReleaseSaved), args);

            Assert.Single(_lastDispatcherLogger!.Entries, e =>
                e.Level == LogLevel.Warning &&
                e.Message.Contains("Notification queue for target", StringComparison.Ordinal));

            pauseGate.Set();
            await httpHandler.WaitForRequestCountAsync(257);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            while (!_lastDispatcherLogger.Entries.Any(e => e.Message.StartsWith("Dropped 4 notifications", StringComparison.Ordinal)))
                await Task.Delay(10, timeout.Token);

            Assert.Single(_lastDispatcherLogger.Entries, e => e.Message.StartsWith("Dropped ", StringComparison.Ordinal));
        }
        finally
        {
            pauseGate.Set();
            await service.StopAsync(CancellationToken.None);
            service.Dispose();
        }
    }

    [Fact]
    public async Task ReleaseSaved_OnlyManualLinksSendEpisodeMatched()
    {
        var (_, releaseProxy, _, httpHandler, _, _, service) = CreateHarness(() => AllEventsEnabledConfig());
        await service.StartAsync(CancellationToken.None);

        try
        {
            releaseProxy.Raise(nameof(IVideoReleaseService.ReleaseSaved), new VideoReleaseSavedEventArgs
            {
                Video = Stub<IVideo>(),
                ReleaseInfo = ReleaseFrom("AniDB"),
            });
            releaseProxy.Raise(nameof(IVideoReleaseService.ReleaseSaved), new VideoReleaseSavedEventArgs
            {
                Video = Stub<IVideo>(),
                ReleaseInfo = ManualRelease(),
            });
            releaseProxy.Raise(nameof(IVideoReleaseService.ReleaseSaved), new VideoReleaseSavedEventArgs
            {
                Video = Stub<IVideo>(),
                ReleaseInfo = ReleaseFrom("AniDB+User"),
            });
            // Barrier: a provider match wrongly enqueued above would arrive before this.
            releaseProxy.Raise(nameof(IVideoReleaseService.SearchCompleted), CreateSearchCompletedArgs(
                Stub<IVideo>(), isSuccessful: false, isCancelled: false, isSaved: true));

            await httpHandler.WaitForRequestCountAsync(3);
            Assert.Equal(["Episode Matched", "Episode Matched", "Manual interaction needed"], httpHandler.DeliveredLabels);
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
            service.Dispose();
        }
    }

    [Fact]
    public async Task SearchCompleted_WhenSavedSendsEpisodeMatched_AndWhenAutoDeletedSendsNothing()
    {
        var (_, releaseProxy, _, httpHandler, _, _, service) = CreateHarness(() => AllEventsEnabledConfig());
        await service.StartAsync(CancellationToken.None);

        try
        {
            releaseProxy.Raise(nameof(IVideoReleaseService.SearchCompleted), CreateSearchCompletedArgs(
                Stub<IVideo>(), isSuccessful: true, isCancelled: true, isSaved: false));
            releaseProxy.Raise(nameof(IVideoReleaseService.SearchCompleted), CreateSearchCompletedArgs(
                Stub<IVideo>(), isSuccessful: true, isCancelled: false, isSaved: true));

            await httpHandler.WaitForRequestCountAsync(1);
            Assert.Equal(["Episode Matched"], httpHandler.DeliveredLabels);
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
            service.Dispose();
        }
    }

    [Fact]
    public async Task Matched_WhenVideoWasImportedLongAgo_SendsNothingOnEitherPath()
    {
        var clock = new FakeTimeProvider();
        var (_, releaseProxy, _, httpHandler, _, _, service) =
            CreateHarness(() => AllEventsEnabledConfig(), timeProvider: clock);
        await service.StartAsync(CancellationToken.None);

        try
        {
            var oldVideo = VideoImportedAt(clock.GetUtcNow().UtcDateTime.AddDays(-30));
            releaseProxy.Raise(nameof(IVideoReleaseService.ReleaseSaved), new VideoReleaseSavedEventArgs
            {
                Video = oldVideo,
                ReleaseInfo = ManualRelease(),
            });
            releaseProxy.Raise(nameof(IVideoReleaseService.SearchCompleted), CreateSearchCompletedArgs(
                oldVideo, isSuccessful: true, isCancelled: false, isSaved: true));
            // Barrier: a fresh import, so anything wrongly enqueued above would be delivered first.
            releaseProxy.Raise(nameof(IVideoReleaseService.ReleaseSaved), new VideoReleaseSavedEventArgs
            {
                Video = VideoImportedAt(clock.GetUtcNow().UtcDateTime.AddMinutes(-1)),
                ReleaseInfo = ManualRelease(),
            });

            await httpHandler.WaitForRequestCountAsync(1);
            Assert.Single(httpHandler.DeliveredLabels);
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
            service.Dispose();
        }
    }

    [Fact]
    public async Task StopAsync_WhenBatchingDisabled_DeliversCardsStillQueued()
    {
        var (_, releaseProxy, _, httpHandler, _, _, service) = CreateHarness(() => AllEventsEnabledConfig());
        await service.StartAsync(CancellationToken.None);

        try
        {
            releaseProxy.Raise(nameof(IVideoReleaseService.ReleaseSaved), new VideoReleaseSavedEventArgs
            {
                Video = Stub<IVideo>(),
                ReleaseInfo = ManualRelease(),
            });

            await service.StopAsync(CancellationToken.None);

            Assert.Equal(["Episode Matched"], httpHandler.DeliveredLabels);
        }
        finally
        {
            service.Dispose();
        }
    }

    [Fact]
    public async Task HandlerException_IsCaughtLoggedAndDoesNotPropagate()
    {
        var (_, releaseProxy, _, _, logger, _, service) =
            CreateHarness(() => AllEventsEnabledConfig());
        await service.StartAsync(CancellationToken.None);

        try
        {
            var exception = Record.Exception(() =>
                releaseProxy.Raise(nameof(IVideoReleaseService.ReleaseSaved), null));

            Assert.Null(exception);
            Assert.Contains(logger.Entries, e => e.Level == LogLevel.Error && e.Exception is not null);
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
            service.Dispose();
        }
    }

    [Fact]
    public async Task UnconfiguredWebhookUrl_SkipsQueueingAndResumesWhenUrlIsSet()
    {
        var config = new ShokoDenDenConfiguration
        {
            Targets = [new NotificationTargetConfiguration { Name = "Default Discord", Discord = new DiscordTargetSettings { WebhookUrl = null } }],
        };
        var (_, releaseProxy, _, httpHandler, _, _, service) =
            CreateHarness(() => config);
        await service.StartAsync(CancellationToken.None);

        try
        {
            var args = new VideoReleaseSavedEventArgs
            {
                Video = Stub<IVideo>(),
                ReleaseInfo = ManualRelease(),
            };

            // Filling past 256 while unconfigured must neither enqueue (no drop warning) nor send HTTP requests.
            for (var i = 0; i < 260; i++)
                releaseProxy.Raise(nameof(IVideoReleaseService.ReleaseSaved), args);

            Assert.Empty(httpHandler.DeliveredLabels);
            Assert.DoesNotContain(_lastDispatcherLogger!.Entries, e =>
                e.Level == LogLevel.Warning &&
                e.Message.Contains("Notification queue for target", StringComparison.Ordinal));

            config.Targets[0].Discord.WebhookUrl = ValidWebhookUrl;
            releaseProxy.Raise(nameof(IVideoReleaseService.ReleaseSaved), args);

            await httpHandler.WaitForRequestCountAsync(1);
            Assert.Equal(["Episode Matched"], httpHandler.DeliveredLabels);
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
            service.Dispose();
        }
    }

    [Fact]
    public async Task DeliveryException_IsLoggedAndConsumerLoopContinues()
    {
        var (_, releaseProxy, _, httpHandler, logger, _, service) =
            CreateHarness(() => AllEventsEnabledConfig());
        httpHandler.ThrowOnFirstRequest(new InvalidOperationException("Simulated transport failure"));
        await service.StartAsync(CancellationToken.None);

        try
        {
            var args = new VideoReleaseSavedEventArgs
            {
                Video = Stub<IVideo>(),
                ReleaseInfo = ManualRelease(),
            };

            releaseProxy.Raise(nameof(IVideoReleaseService.ReleaseSaved), args);
            releaseProxy.Raise(nameof(IVideoReleaseService.ReleaseSaved), args);

            await httpHandler.WaitForRequestCountAsync(1);

            Assert.Equal(["Episode Matched"], httpHandler.DeliveredLabels);
            Assert.Contains(_lastDispatcherLogger!.Entries, e =>
                e.Level == LogLevel.Error &&
                e.Exception is InvalidOperationException);
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
            service.Dispose();
        }
    }

    [Fact]
    public async Task StopAsync_DetachesAllHandlersAndExitsCleanly()
    {
        var (videoProxy, releaseProxy, metadataProxy, httpHandler, _, _, service) =
            CreateHarness(() => AllEventsEnabledConfig());
        await service.StartAsync(CancellationToken.None);

        try
        {
            Assert.True(releaseProxy.HasSubscribers(nameof(IVideoReleaseService.ReleaseSaved)));
            Assert.True(releaseProxy.HasSubscribers(nameof(IVideoReleaseService.SearchCompleted)));
            Assert.True(videoProxy.HasSubscribers(nameof(IVideoService.VideoFileDetected)));
            Assert.True(videoProxy.HasSubscribers(nameof(IVideoService.VideoFileHashed)));
            Assert.True(videoProxy.HasSubscribers(nameof(IVideoService.VideoFileRelocated)));
            Assert.True(videoProxy.HasSubscribers(nameof(IVideoService.VideoFileDeleted)));
            Assert.True(metadataProxy.HasSubscribers(nameof(IMetadataService.SeriesAdded)));

            await service.StopAsync(CancellationToken.None);

            Assert.False(releaseProxy.HasSubscribers(nameof(IVideoReleaseService.ReleaseSaved)));
            Assert.False(releaseProxy.HasSubscribers(nameof(IVideoReleaseService.SearchCompleted)));
            Assert.False(videoProxy.HasSubscribers(nameof(IVideoService.VideoFileDetected)));
            Assert.False(videoProxy.HasSubscribers(nameof(IVideoService.VideoFileHashed)));
            Assert.False(videoProxy.HasSubscribers(nameof(IVideoService.VideoFileRelocated)));
            Assert.False(videoProxy.HasSubscribers(nameof(IVideoService.VideoFileDeleted)));
            Assert.False(metadataProxy.HasSubscribers(nameof(IMetadataService.SeriesAdded)));

            releaseProxy.Raise(nameof(IVideoReleaseService.ReleaseSaved), new VideoReleaseSavedEventArgs
            {
                Video = Stub<IVideo>(),
                ReleaseInfo = ManualRelease(),
            });

            Assert.Empty(httpHandler.DeliveredLabels);
        }
        finally
        {
            service.Dispose();
        }
    }

    [Fact]
    public async Task StartAsync_DoesNotSeedTemplatesFileBeforeFirstEvent()
    {
        var (_, _, _, _, _, templateProvider, service) = CreateHarness(() => AllEventsEnabledConfig());
        await service.StartAsync(CancellationToken.None);

        try
        {
            Assert.False(File.Exists(templateProvider.TemplatesFilePath));
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
            service.Dispose();
        }
    }

    [Fact]
    public async Task RichEvents_DeliverTemplatedEmbedsWithMultipartArtwork()
    {
        var config = AllEventsEnabledConfig();
        config.InstanceName = "Media Node";

        var (_, releaseProxy, metadataProxy, httpHandler, _, templateProvider, service) = CreateHarness(() => config);
        var artworkDir = Path.GetDirectoryName(templateProvider.TemplatesFilePath)!;
        Directory.CreateDirectory(artworkDir);
        var posterPath = Path.Combine(artworkDir, "poster.jpg");
        var episodeBackdropPath = Path.Combine(artworkDir, "ep-backdrop.png");
        var movieBackdropPath = Path.Combine(artworkDir, "movie-backdrop.jpg");
        File.WriteAllBytes(posterPath, [0xFF, 0xD8, 0xFF, 0xD9]);
        File.WriteAllBytes(episodeBackdropPath, [0x89, 0x50, 0x4E, 0x47]);
        File.WriteAllBytes(movieBackdropPath, [0xFF, 0xD8, 0xFF, 0xD9]);

        var poster = StubWith<IImage>(new Dictionary<string, object?>
        {
            [nameof(IImage.LocalPath)] = posterPath,
            [nameof(IImage.ContentType)] = "image/jpeg",
            [nameof(IImage.IsAvailable)] = true,
        });
        var epBackdrop = StubWith<IImage>(new Dictionary<string, object?>
        {
            [nameof(IImage.LocalPath)] = episodeBackdropPath,
            [nameof(IImage.ContentType)] = "image/png",
            [nameof(IImage.IsAvailable)] = true,
        });
        var movieBackdrop = StubWith<IImage>(new Dictionary<string, object?>
        {
            [nameof(IImage.LocalPath)] = movieBackdropPath,
            [nameof(IImage.ContentType)] = "image/jpeg",
            [nameof(IImage.IsAvailable)] = true,
        });

        var tvSeries = StubWith<IShokoSeries>(new Dictionary<string, object?>
        {
            [nameof(IShokoSeries.Title)] = "Frieren",
            [nameof(IShokoSeries.Type)] = AnimeType.TV,
            [nameof(IShokoSeries.PrimaryImage)] = poster,
            [nameof(IShokoSeries.BackdropImage)] = movieBackdrop,
        });
        var episode = StubWith<IShokoEpisode>(new Dictionary<string, object?>
        {
            [nameof(IShokoEpisode.Type)] = EpisodeType.Episode,
            [nameof(IShokoEpisode.EpisodeNumber)] = 7,
            [nameof(IShokoEpisode.Title)] = "Like a Fairy Tale",
            [nameof(IShokoEpisode.BackdropImage)] = epBackdrop,
        });
        var tvVideo = StubWith<IVideo>(new Dictionary<string, object?>
        {
            [nameof(IVideo.Series)] = new IShokoSeries[] { tvSeries },
            [nameof(IVideo.Episodes)] = new IShokoEpisode[] { episode },
            [nameof(IVideo.EarliestKnownName)] = "frieren-07.mkv",
        });

        var movieSeries = StubWith<IShokoSeries>(new Dictionary<string, object?>
        {
            [nameof(IShokoSeries.Title)] = "Suzume",
            [nameof(IShokoSeries.Type)] = AnimeType.Movie,
            [nameof(IShokoSeries.AirDate)] = new PartialDateOnly(2022, 11, 11),
            [nameof(IShokoSeries.PrimaryImage)] = poster,
            [nameof(IShokoSeries.BackdropImage)] = movieBackdrop,
        });
        var movieVideo = StubWith<IVideo>(new Dictionary<string, object?>
        {
            [nameof(IVideo.Series)] = new IShokoSeries[] { movieSeries },
            [nameof(IVideo.EarliestKnownName)] = "suzume.mkv",
        });

        var failedVideo = StubWith<IVideo>(new Dictionary<string, object?>
        {
            [nameof(IVideo.EarliestKnownName)] = "unknown-release.mkv",
        });

        await service.StartAsync(CancellationToken.None);

        try
        {
            releaseProxy.Raise(nameof(IVideoReleaseService.ReleaseSaved), new VideoReleaseSavedEventArgs
            {
                Video = tvVideo,
                ReleaseInfo = ManualRelease(),
            });
            releaseProxy.Raise(nameof(IVideoReleaseService.ReleaseSaved), new VideoReleaseSavedEventArgs
            {
                Video = movieVideo,
                ReleaseInfo = ManualRelease(),
            });
            metadataProxy.Raise(nameof(IMetadataService.SeriesAdded), new SeriesInfoUpdatedEventArgs(
                tvSeries, UpdateReason.Added));
            releaseProxy.Raise(nameof(IVideoReleaseService.SearchCompleted), CreateSearchCompletedArgs(
                failedVideo, isSuccessful: false, isCancelled: false, isSaved: true));

            await httpHandler.WaitForRequestCountAsync(4);

            var deliveries = httpHandler.Deliveries;
            Assert.Equal(4, deliveries.Count);

            Assert.Equal("Frieren - Episode 7 - Like a Fairy Tale", deliveries[0].Title);
            Assert.Equal("Episode Matched", deliveries[0].Description);
            Assert.Equal(0x57F287, deliveries[0].Color);
            Assert.Equal("Media Node", deliveries[0].AuthorName);
            Assert.Equal("attachment://poster.jpg", deliveries[0].ThumbnailUrl);
            Assert.Equal("attachment://backdrop.png", deliveries[0].ImageUrl);
            Assert.Equal(["poster.jpg", "backdrop.png"], deliveries[0].AttachmentFileNames);

            Assert.Equal("Suzume (2022)", deliveries[1].Title);
            Assert.Equal("Movie Matched", deliveries[1].Description);
            Assert.Equal(0x57F287, deliveries[1].Color);
            Assert.Equal(["poster.jpg", "backdrop.jpg"], deliveries[1].AttachmentFileNames);

            Assert.Equal("Frieren", deliveries[2].Title);
            Assert.Equal("Series Added", deliveries[2].Description);
            Assert.Equal(0x57F287, deliveries[2].Color);
            Assert.Equal(["poster.jpg", "backdrop.jpg"], deliveries[2].AttachmentFileNames);

            Assert.Equal("unknown-release.mkv", deliveries[3].Title);
            Assert.Equal("Manual interaction needed", deliveries[3].Description);
            Assert.Equal(0xE67E22, deliveries[3].Color);
            Assert.Empty(deliveries[3].AttachmentFileNames);
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
            service.Dispose();
        }
    }

    [Fact]
    public async Task TemplatesFileEdit_IsReflectedOnNextEvent()
    {
        var (_, releaseProxy, _, httpHandler, _, templateProvider, service) =
            CreateHarness(() => AllEventsEnabledConfig());
        await service.StartAsync(CancellationToken.None);

        try
        {
            var args = new VideoReleaseSavedEventArgs
            {
                Video = Stub<IVideo>(),
                ReleaseInfo = ManualRelease(),
            };

            releaseProxy.Raise(nameof(IVideoReleaseService.ReleaseSaved), args);
            await httpHandler.WaitForRequestCountAsync(1);
            Assert.Equal("Episode Matched", httpHandler.Deliveries[0].Description);

            File.WriteAllText(
                templateProvider.TemplatesFilePath,
                """{"EpisodeMatched":{"Title":"Custom: {file.name}","Description":"Live Reloaded","Color":"#123456"}}""");
            File.SetLastWriteTimeUtc(templateProvider.TemplatesFilePath, DateTime.UtcNow.AddSeconds(2));

            releaseProxy.Raise(nameof(IVideoReleaseService.ReleaseSaved), args);
            await httpHandler.WaitForRequestCountAsync(2);

            Assert.Equal("Custom: /media/test.mkv", httpHandler.Deliveries[1].Title);
            Assert.Equal("Live Reloaded", httpHandler.Deliveries[1].Description);
            Assert.Equal(0x123456, httpHandler.Deliveries[1].Color);
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
            service.Dispose();
        }
    }

    [Fact]
    public async Task ReleaseSaved_WithImageManager_SendsRemoteArtworkAsPlainJsonWithoutAttachments()
    {
        var imageManager = StubImageManager(new Dictionary<MetadataSource, string?>
        {
            [MetadataSource.AniDB] = "https://cdn.anidb.net/images/main/{0}",
            [MetadataSource.TMDB] = "https://image.tmdb.org/t/p/original/{0}",
        });
        var (_, releaseProxy, _, httpHandler, _, _, service) =
            CreateHarness(() => AllEventsEnabledConfig(), imageManager);
        await service.StartAsync(CancellationToken.None);

        try
        {
            var poster = StubWith<IImage>(new Dictionary<string, object?>
            {
                [nameof(IImage.Source)] = MetadataSource.AniDB,
                [nameof(IImage.ResourceID)] = "12345.jpg",
                [nameof(IImage.IsAvailable)] = false,
            });
            var backdrop = StubWith<IImage>(new Dictionary<string, object?>
            {
                [nameof(IImage.Source)] = MetadataSource.TMDB,
                [nameof(IImage.ResourceID)] = "backdrop.jpg",
                [nameof(IImage.IsAvailable)] = false,
            });
            var series = StubWith<IShokoSeries>(new Dictionary<string, object?>
            {
                [nameof(IShokoSeries.Type)] = AnimeType.TV,
                [nameof(IShokoSeries.Title)] = "Frieren",
                [nameof(IShokoSeries.PrimaryImage)] = poster,
            });
            var episode = StubWith<IShokoEpisode>(new Dictionary<string, object?>
            {
                [nameof(IShokoEpisode.BackdropImage)] = backdrop,
            });
            var video = StubWith<IVideo>(new Dictionary<string, object?>
            {
                [nameof(IVideo.Series)] = new IShokoSeries[] { series },
                [nameof(IVideo.Episodes)] = new IShokoEpisode[] { episode },
            });

            releaseProxy.Raise(
                nameof(IVideoReleaseService.ReleaseSaved),
                new VideoReleaseSavedEventArgs { Video = video, ReleaseInfo = ManualRelease() });
            await httpHandler.WaitForRequestCountAsync(1);

            var delivery = Assert.Single(httpHandler.Deliveries);
            Assert.Equal("https://cdn.anidb.net/images/main/12345.jpg", delivery.ThumbnailUrl);
            Assert.Equal("https://image.tmdb.org/t/p/original/backdrop.jpg", delivery.ImageUrl);
            Assert.Empty(delivery.AttachmentFileNames);
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
            service.Dispose();
        }
    }

    [Fact]
    public async Task ReleaseSaved_WhenBatchingDisabled_DeliversEachEpisodeImmediately()
    {
        var fakeTime = new FakeTimeProvider();
        var config = AllEventsEnabledConfig();
        config.Batching.Enabled = false;
        var (_, releaseProxy, _, httpHandler, _, _, service) =
            CreateHarness(() => config, timeProvider: fakeTime);
        await service.StartAsync(CancellationToken.None);

        try
        {
            var series = StubWith<IShokoSeries>(new Dictionary<string, object?>
            {
                [nameof(IShokoSeries.LocalID)] = 42,
                [nameof(IShokoSeries.Title)] = "Frieren",
                [nameof(IShokoSeries.Type)] = AnimeType.TV,
            });
            var ep1 = StubWith<IShokoEpisode>(new Dictionary<string, object?>
            {
                [nameof(IShokoEpisode.Type)] = EpisodeType.Episode,
                [nameof(IShokoEpisode.EpisodeNumber)] = 1,
                [nameof(IShokoEpisode.Title)] = "The Journey's End",
            });
            var video = StubWith<IVideo>(new Dictionary<string, object?>
            {
                [nameof(IVideo.Series)] = new IShokoSeries[] { series },
                [nameof(IVideo.Episodes)] = new IShokoEpisode[] { ep1 },
            });

            releaseProxy.Raise(nameof(IVideoReleaseService.ReleaseSaved), new VideoReleaseSavedEventArgs
            {
                Video = video,
                ReleaseInfo = ManualRelease(),
            });

            await httpHandler.WaitForRequestCountAsync(1);
            Assert.Equal(["Episode Matched"], httpHandler.DeliveredLabels);
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
            service.Dispose();
        }
    }

    [Fact]
    public async Task ReleaseSaved_WhenBatchingEnabled_DebouncesNonMovieEpisodesIntoSingleBatchEmbed()
    {
        var fakeTime = new FakeTimeProvider();
        var config = AllEventsEnabledConfig();
        config.Batching.Enabled = true;
        config.Batching.WindowSeconds = 15;
        config.Batching.MaxWaitSeconds = 60;
        config.Batching.MinimumBatchSize = 2;

        var (_, releaseProxy, _, httpHandler, _, _, service) =
            CreateHarness(() => config, timeProvider: fakeTime);
        await service.StartAsync(CancellationToken.None);

        try
        {
            var series = StubWith<IShokoSeries>(new Dictionary<string, object?>
            {
                [nameof(IShokoSeries.LocalID)] = 42,
                [nameof(IShokoSeries.Title)] = "Frieren",
                [nameof(IShokoSeries.Type)] = AnimeType.TV,
            });

            for (var epNum = 1; epNum <= 3; epNum++)
            {
                var episode = StubWith<IShokoEpisode>(new Dictionary<string, object?>
                {
                    [nameof(IShokoEpisode.Type)] = EpisodeType.Episode,
                    [nameof(IShokoEpisode.EpisodeNumber)] = epNum,
                    [nameof(IShokoEpisode.Title)] = $"Episode {epNum}",
                });
                var video = StubWith<IVideo>(new Dictionary<string, object?>
                {
                    [nameof(IVideo.Series)] = new IShokoSeries[] { series },
                    [nameof(IVideo.Episodes)] = new IShokoEpisode[] { episode },
                    [nameof(IVideo.Size)] = 1_073_741_824L,
                });

                releaseProxy.Raise(nameof(IVideoReleaseService.ReleaseSaved), new VideoReleaseSavedEventArgs
                {
                    Video = video,
                    ReleaseInfo = ManualRelease(),
                });
            }

            Assert.Empty(httpHandler.Deliveries);

            fakeTime.Advance(TimeSpan.FromSeconds(15));
            await httpHandler.WaitForRequestCountAsync(1);

            var delivery = Assert.Single(httpHandler.Deliveries);
            Assert.Equal("Frieren", delivery.Title);
            Assert.Equal("3 Episodes Matched", delivery.Description);
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
            service.Dispose();
        }
    }

    [Fact]
    public async Task ReleaseSaved_WhenBatchingEnabled_BypassesMoviesAndMissingSeriesId()
    {
        var fakeTime = new FakeTimeProvider();
        var config = AllEventsEnabledConfig();
        config.Batching.Enabled = true;
        config.Batching.WindowSeconds = 15;
        config.Batching.MaxWaitSeconds = 60;
        config.Batching.MinimumBatchSize = 2;

        var (_, releaseProxy, _, httpHandler, _, _, service) =
            CreateHarness(() => config, timeProvider: fakeTime);
        await service.StartAsync(CancellationToken.None);

        try
        {
            var movieSeries = StubWith<IShokoSeries>(new Dictionary<string, object?>
            {
                [nameof(IShokoSeries.LocalID)] = 100,
                [nameof(IShokoSeries.Title)] = "Spirited Away",
                [nameof(IShokoSeries.Type)] = AnimeType.Movie,
            });
            var movieVideo = StubWith<IVideo>(new Dictionary<string, object?>
            {
                [nameof(IVideo.Series)] = new IShokoSeries[] { movieSeries },
            });
            var orphanVideo = StubWith<IVideo>(new Dictionary<string, object?>
            {
                [nameof(IVideo.EarliestKnownName)] = "orphan.mkv",
            });

            releaseProxy.Raise(nameof(IVideoReleaseService.ReleaseSaved), new VideoReleaseSavedEventArgs
            {
                Video = movieVideo,
                ReleaseInfo = ManualRelease(),
            });
            releaseProxy.Raise(nameof(IVideoReleaseService.ReleaseSaved), new VideoReleaseSavedEventArgs
            {
                Video = orphanVideo,
                ReleaseInfo = ManualRelease(),
            });

            await httpHandler.WaitForRequestCountAsync(2);
            Assert.Equal(["Movie Matched", "Episode Matched"], httpHandler.DeliveredLabels);
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
            service.Dispose();
        }
    }

    [Fact]
    public async Task ReleaseSaved_WhenFirstEpisodeArrivesBeforeSeriesExists_BatchesBothWithRefreshedMetadata()
    {
        var fakeTime = new FakeTimeProvider();
        var config = AllEventsEnabledConfig();
        config.Batching.Enabled = true;
        config.Batching.WindowSeconds = 15;
        config.Batching.MaxWaitSeconds = 60;
        config.Batching.MinimumBatchSize = 2;

        var imageManager = StubImageManager(new Dictionary<MetadataSource, string?>
        {
            [MetadataSource.AniDB] = "https://cdn.anidb.net/images/main/{0}",
        });
        var (videoProxy, releaseProxy, metadataProxy, httpHandler, _, _, service) =
            CreateHarness(() => config, imageManager: imageManager, timeProvider: fakeTime);
        await service.StartAsync(CancellationToken.None);

        try
        {
            var poster = StubWith<IImage>(new Dictionary<string, object?>
            {
                [nameof(IImage.Source)] = MetadataSource.AniDB,
                [nameof(IImage.ResourceID)] = "777.jpg",
                [nameof(IImage.IsAvailable)] = false,
            });
            var series = StubWith<IShokoSeries>(new Dictionary<string, object?>
            {
                [nameof(IShokoSeries.LocalID)] = 55,
                [nameof(IShokoSeries.AnidbAnimeID)] = 777,
                [nameof(IShokoSeries.Title)] = "Fool Night",
                [nameof(IShokoSeries.Type)] = AnimeType.TV,
                [nameof(IShokoSeries.PreferredOverview)] = StubWith<IText>(new Dictionary<string, object?>
                {
                    [nameof(IText.Value)] = "A city buried under clouds.",
                }),
                [nameof(IShokoSeries.PrimaryImage)] = poster,
            });
            var ep1 = StubWith<IShokoEpisode>(new Dictionary<string, object?>
            {
                [nameof(IShokoEpisode.LocalID)] = 1001,
                [nameof(IShokoEpisode.Type)] = EpisodeType.Episode,
                [nameof(IShokoEpisode.EpisodeNumber)] = 1,
                [nameof(IShokoEpisode.Title)] = "Red Spider Lily",
            });
            var ep2 = StubWith<IShokoEpisode>(new Dictionary<string, object?>
            {
                [nameof(IShokoEpisode.LocalID)] = 1002,
                [nameof(IShokoEpisode.Type)] = EpisodeType.Episode,
                [nameof(IShokoEpisode.EpisodeNumber)] = 2,
                [nameof(IShokoEpisode.Title)] = "Sapphire Berry",
            });
            var xref = StubWith<IVideoCrossReference>(new Dictionary<string, object?>
            {
                [nameof(IVideoCrossReference.AnidbAnimeID)] = 777,
            });
            var video1BeforeSeries = StubWith<IVideo>(new Dictionary<string, object?>
            {
                [nameof(IVideo.LocalID)] = 101,
                [nameof(IVideo.EarliestKnownName)] = "Fool.Night.S01E01.mkv",
                [nameof(IVideo.Size)] = 1_100_000_000L,
                [nameof(IVideo.CrossReferences)] = new IVideoCrossReference[] { xref },
            });
            var video1AfterSeries = StubWith<IVideo>(new Dictionary<string, object?>
            {
                [nameof(IVideo.LocalID)] = 101,
                [nameof(IVideo.Episodes)] = new IShokoEpisode[] { ep1 },
            });
            var video2 = StubWith<IVideo>(new Dictionary<string, object?>
            {
                [nameof(IVideo.LocalID)] = 102,
                [nameof(IVideo.EarliestKnownName)] = "Fool.Night.S01E02.mkv",
                [nameof(IVideo.Size)] = 1_100_000_000L,
                [nameof(IVideo.Series)] = new IShokoSeries[] { series },
                [nameof(IVideo.Episodes)] = new IShokoEpisode[] { ep2 },
            });

            metadataProxy.MethodHandlers[nameof(IMetadataService.GetShokoSeriesByID)] =
                args => args is [55] ? series : null;
            videoProxy.MethodHandlers[nameof(IVideoService.GetVideoByID)] =
                args => args is [101] ? video1AfterSeries : args is [102] ? video2 : null;

            releaseProxy.Raise(nameof(IVideoReleaseService.ReleaseSaved), new VideoReleaseSavedEventArgs
            {
                Video = video1BeforeSeries,
                ReleaseInfo = ManualRelease(),
            });
            releaseProxy.Raise(nameof(IVideoReleaseService.ReleaseSaved), new VideoReleaseSavedEventArgs
            {
                Video = video2,
                ReleaseInfo = ManualRelease(),
            });

            Assert.Empty(httpHandler.Deliveries);
            fakeTime.Advance(TimeSpan.FromSeconds(15));
            await httpHandler.WaitForRequestCountAsync(1);

            var delivery = Assert.Single(httpHandler.Deliveries);
            Assert.Equal("Fool Night", delivery.Title);
            Assert.Equal("2 Episodes Matched", delivery.Description);
            Assert.Equal("E01\u2013E02", delivery.Fields?["Episodes"]);
            Assert.Equal("A city buried under clouds.", delivery.Fields?["Overview"]);
            Assert.Equal("[AniDB](https://anidb.net/anime/777)", delivery.Fields?["Links"]);
            Assert.Equal("https://cdn.anidb.net/images/main/777.jpg", delivery.ThumbnailUrl);
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
            service.Dispose();
        }
    }

    [Fact]
    public async Task ReleaseSaved_WhenSingleEpisodeMovieSeriesResolvesAtFlush_RendersMovieMatched()
    {
        var fakeTime = new FakeTimeProvider();
        var config = AllEventsEnabledConfig();
        config.Batching.Enabled = true;
        config.Batching.WindowSeconds = 15;
        config.Batching.MaxWaitSeconds = 60;
        config.Batching.MinimumBatchSize = 2;

        var (_, releaseProxy, metadataProxy, httpHandler, _, _, service) =
            CreateHarness(() => config, timeProvider: fakeTime);
        await service.StartAsync(CancellationToken.None);

        try
        {
            var movieSeries = StubWith<IShokoSeries>(new Dictionary<string, object?>
            {
                [nameof(IShokoSeries.LocalID)] = 66,
                [nameof(IShokoSeries.AnidbAnimeID)] = 888,
                [nameof(IShokoSeries.Title)] = "Akira",
                [nameof(IShokoSeries.Type)] = AnimeType.Movie,
            });
            var xref = StubWith<IVideoCrossReference>(new Dictionary<string, object?>
            {
                [nameof(IVideoCrossReference.AnidbAnimeID)] = 888,
            });
            var videoBeforeSeries = StubWith<IVideo>(new Dictionary<string, object?>
            {
                [nameof(IVideo.LocalID)] = 201,
                [nameof(IVideo.EarliestKnownName)] = "Akira.1988.mkv",
                [nameof(IVideo.CrossReferences)] = new IVideoCrossReference[] { xref },
            });

            metadataProxy.MethodHandlers[nameof(IMetadataService.GetShokoSeriesByAnidbID)] =
                args => args is [888] ? movieSeries : null;

            releaseProxy.Raise(nameof(IVideoReleaseService.ReleaseSaved), new VideoReleaseSavedEventArgs
            {
                Video = videoBeforeSeries,
                ReleaseInfo = ManualRelease(),
            });

            fakeTime.Advance(TimeSpan.FromSeconds(15));
            await httpHandler.WaitForRequestCountAsync(1);

            var delivery = Assert.Single(httpHandler.Deliveries);
            Assert.Equal("Movie Matched", delivery.Description);
            Assert.Equal("Akira", delivery.Title);
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
            service.Dispose();
        }
    }

    [Fact]
    public async Task ReleaseSaved_WhenFlushSeriesLookupThrows_LogsWarningAndDeliversSnapshot()
    {
        var fakeTime = new FakeTimeProvider();
        var config = AllEventsEnabledConfig();
        config.Batching.Enabled = true;
        config.Batching.WindowSeconds = 15;
        config.Batching.MaxWaitSeconds = 60;
        config.Batching.MinimumBatchSize = 2;

        var (_, releaseProxy, metadataProxy, httpHandler, logger, _, service) =
            CreateHarness(() => config, timeProvider: fakeTime);
        await service.StartAsync(CancellationToken.None);

        try
        {
            var series = StubWith<IShokoSeries>(new Dictionary<string, object?>
            {
                [nameof(IShokoSeries.LocalID)] = 42,
                [nameof(IShokoSeries.AnidbAnimeID)] = 17617,
                [nameof(IShokoSeries.Title)] = "Frieren",
                [nameof(IShokoSeries.Type)] = AnimeType.TV,
            });
            var video = StubWith<IVideo>(new Dictionary<string, object?>
            {
                [nameof(IVideo.LocalID)] = 301,
                [nameof(IVideo.Series)] = new IShokoSeries[] { series },
            });

            metadataProxy.MethodHandlers[nameof(IMetadataService.GetShokoSeriesByID)] =
                _ => throw new InvalidOperationException("Database is closing");

            releaseProxy.Raise(nameof(IVideoReleaseService.ReleaseSaved), new VideoReleaseSavedEventArgs
            {
                Video = video,
                ReleaseInfo = ManualRelease(),
            });

            fakeTime.Advance(TimeSpan.FromSeconds(15));
            await httpHandler.WaitForRequestCountAsync(1);

            var delivery = Assert.Single(httpHandler.Deliveries);
            Assert.Contains("Frieren", delivery.Title, StringComparison.Ordinal);
            Assert.Contains(logger.Entries, entry =>
                entry.Level == LogLevel.Warning &&
                entry.Message.Contains("Failed to refresh series metadata", StringComparison.Ordinal));
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
            service.Dispose();
        }
    }

    [Fact]
    public async Task StopAsync_WhenBatchingEnabled_FlushesPendingBatchBeforeShutdown()
    {
        var fakeTime = new FakeTimeProvider();
        var config = AllEventsEnabledConfig();
        config.Batching.Enabled = true;
        config.Batching.WindowSeconds = 15;
        config.Batching.MaxWaitSeconds = 60;
        config.Batching.MinimumBatchSize = 2;

        var (_, releaseProxy, _, httpHandler, _, _, service) =
            CreateHarness(() => config, timeProvider: fakeTime);
        await service.StartAsync(CancellationToken.None);

        try
        {
            var series = StubWith<IShokoSeries>(new Dictionary<string, object?>
            {
                [nameof(IShokoSeries.LocalID)] = 77,
                [nameof(IShokoSeries.Title)] = "Shutdown Series",
                [nameof(IShokoSeries.Type)] = AnimeType.TV,
            });

            for (var epNum = 1; epNum <= 2; epNum++)
            {
                var episode = StubWith<IShokoEpisode>(new Dictionary<string, object?>
                {
                    [nameof(IShokoEpisode.Type)] = EpisodeType.Episode,
                    [nameof(IShokoEpisode.EpisodeNumber)] = epNum,
                });
                var video = StubWith<IVideo>(new Dictionary<string, object?>
                {
                    [nameof(IVideo.Series)] = new IShokoSeries[] { series },
                    [nameof(IVideo.Episodes)] = new IShokoEpisode[] { episode },
                });
                releaseProxy.Raise(nameof(IVideoReleaseService.ReleaseSaved), new VideoReleaseSavedEventArgs
                {
                    Video = video,
                    ReleaseInfo = ManualRelease(),
                });
            }

            Assert.Empty(httpHandler.Deliveries);
            await service.StopAsync(CancellationToken.None);

            var delivery = Assert.Single(httpHandler.Deliveries);
            Assert.Equal("2 Episodes Matched", delivery.Description);
        }
        finally
        {
            service.Dispose();
        }
    }

    [Fact]
    public async Task VideoFileHashed_WhenBatchingEnabled_DebouncesBurstIntoOneSummaryCard()
    {
        var fakeTime = new FakeTimeProvider();
        var config = AllEventsEnabledConfig();
        config.Batching = FileBatching(minimumBatchSize: 2);
        var (videoProxy, _, _, httpHandler, _, _, service) = CreateHarness(() => config, timeProvider: fakeTime);
        await service.StartAsync(CancellationToken.None);

        try
        {
            RaiseHashed(videoProxy, 3);

            Assert.Empty(httpHandler.Deliveries);

            fakeTime.Advance(TimeSpan.FromSeconds(15));
            await httpHandler.WaitForRequestCountAsync(1);

            Assert.Equal(["Video Files Hashed (3)"], httpHandler.DeliveredLabels);
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
            service.Dispose();
        }
    }

    [Fact]
    public async Task VideoFileEvents_WhenBatchingEnabled_BatchEachEventTypeSeparately()
    {
        var fakeTime = new FakeTimeProvider();
        var config = AllEventsEnabledConfig();
        config.Batching = FileBatching(minimumBatchSize: 2);
        var (videoProxy, _, _, httpHandler, _, _, service) = CreateHarness(() => config, timeProvider: fakeTime);
        await service.StartAsync(CancellationToken.None);

        try
        {
            RaiseHashed(videoProxy, 2);
            var folder = Stub<IManagedFolder>();
            for (var i = 0; i < 2; i++)
            {
                videoProxy.Raise(nameof(IVideoService.VideoFileRelocated), new VideoFileRelocatedEventArgs(
                    "new/test.mkv", folder, "old/test.mkv", folder, Stub<IVideoFile>(), Stub<IVideo>(), [], [], []));
            }

            fakeTime.Advance(TimeSpan.FromSeconds(15));
            await httpHandler.WaitForRequestCountAsync(2);

            Assert.Equal(
                ["Video Files Hashed (2)", "Video Files Relocated (2)"],
                httpHandler.DeliveredLabels.OrderBy(label => label, StringComparer.Ordinal));
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
            service.Dispose();
        }
    }

    [Fact]
    public async Task VideoFileHashed_WhenBatchBelowMinimumSize_EmitsOriginalSingleCard()
    {
        var fakeTime = new FakeTimeProvider();
        var config = AllEventsEnabledConfig();
        config.Batching = FileBatching(minimumBatchSize: 2);
        var (videoProxy, _, _, httpHandler, _, _, service) = CreateHarness(() => config, timeProvider: fakeTime);
        await service.StartAsync(CancellationToken.None);

        try
        {
            RaiseHashed(videoProxy, 1);

            fakeTime.Advance(TimeSpan.FromSeconds(15));
            await httpHandler.WaitForRequestCountAsync(1);

            Assert.Equal(["Video File Hashed"], httpHandler.DeliveredLabels);
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
            service.Dispose();
        }
    }

    [Fact]
    public async Task VideoFileHashed_WhenBatchingDisabled_DeliversEachCardImmediately()
    {
        var config = AllEventsEnabledConfig();
        config.Batching.Enabled = false;
        var (videoProxy, _, _, httpHandler, _, _, service) = CreateHarness(() => config, timeProvider: new FakeTimeProvider());
        await service.StartAsync(CancellationToken.None);

        try
        {
            RaiseHashed(videoProxy, 3);

            await httpHandler.WaitForRequestCountAsync(3);
            Assert.Equal(["Video File Hashed", "Video File Hashed", "Video File Hashed"], httpHandler.DeliveredLabels);
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
            service.Dispose();
        }
    }

    [Fact]
    public async Task StopAsync_WhenFileBatchPending_FlushesSummaryCardBeforeShutdown()
    {
        var fakeTime = new FakeTimeProvider();
        var config = AllEventsEnabledConfig();
        config.Batching = FileBatching(minimumBatchSize: 2);
        var (videoProxy, _, _, httpHandler, _, _, service) = CreateHarness(() => config, timeProvider: fakeTime);
        await service.StartAsync(CancellationToken.None);

        try
        {
            RaiseHashed(videoProxy, 2);
            Assert.Empty(httpHandler.Deliveries);

            await service.StopAsync(CancellationToken.None);

            Assert.Equal(["Video Files Hashed (2)"], httpHandler.DeliveredLabels);
        }
        finally
        {
            service.Dispose();
        }
    }

    [Fact]
    public async Task VideoFileRelocated_WhenBatchingEnabled_SummaryListsNewFileNames()
    {
        var fakeTime = new FakeTimeProvider();
        var config = AllEventsEnabledConfig();
        config.Batching = FileBatching(minimumBatchSize: 2);
        var (videoProxy, _, _, httpHandler, _, _, service) = CreateHarness(() => config, timeProvider: fakeTime);
        await service.StartAsync(CancellationToken.None);

        try
        {
            var folder = Stub<IManagedFolder>();
            foreach (var fileName in new[] { "Show - 01.mkv", "Show - 02.mkv" })
            {
                videoProxy.Raise(nameof(IVideoService.VideoFileRelocated), new VideoFileRelocatedEventArgs(
                    Path.Combine("Show", fileName), folder, Path.Combine("Old", fileName), folder,
                    Stub<IVideoFile>(), Stub<IVideo>(), [], [], []));
            }

            fakeTime.Advance(TimeSpan.FromSeconds(15));
            await httpHandler.WaitForRequestCountAsync(1);

            var delivery = Assert.Single(httpHandler.Deliveries);
            Assert.Equal("Video Files Relocated (2)", delivery.Title);
            Assert.Equal("Show - 01.mkv\nShow - 02.mkv", delivery.FilesFieldValue);
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
            service.Dispose();
        }
    }

    [Fact]
    public async Task VideoFileDetected_WhenBatchingEnabled_SummaryListsFileNames()
    {
        var fakeTime = new FakeTimeProvider();
        var config = AllEventsEnabledConfig();
        config.Batching = FileBatching(minimumBatchSize: 2);
        var (videoProxy, _, _, httpHandler, _, _, service) = CreateHarness(() => config, timeProvider: fakeTime);
        await service.StartAsync(CancellationToken.None);

        try
        {
            var folder = Stub<IManagedFolder>();
            foreach (var fileName in new[] { "Show - 01.mkv", "Show - 02.mkv" })
            {
                var relativePath = Path.Combine("Show", fileName);
                videoProxy.Raise(nameof(IVideoService.VideoFileDetected), new VideoFileDetectedEventArgs(
                    relativePath,
                    new FileSystemEntry(Stub<IFileSystem>(), "/media/" + relativePath, isDirectory: false),
                    folder));
            }

            fakeTime.Advance(TimeSpan.FromSeconds(15));
            await httpHandler.WaitForRequestCountAsync(1);

            var delivery = Assert.Single(httpHandler.Deliveries);
            Assert.Equal("Video Files Detected (2)", delivery.Title);
            Assert.Equal("Show - 01.mkv\nShow - 02.mkv", delivery.FilesFieldValue);
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
            service.Dispose();
        }
    }

    [Fact]
    public async Task VideoFileDetected_WhenSamePathFiresRepeatedlyWithinWindow_DeduplicatesWithinAndAcrossBatches()
    {
        var fakeTime = new FakeTimeProvider();
        var config = AllEventsEnabledConfig();
        config.Batching = FileBatching(minimumBatchSize: 2);
        var (videoProxy, _, _, httpHandler, _, _, service) = CreateHarness(() => config, timeProvider: fakeTime);
        await service.StartAsync(CancellationToken.None);

        try
        {
            var folder = StubWith<IManagedFolder>(new Dictionary<string, object?>
            {
                [nameof(IManagedFolder.ID)] = 1,
            });
            var ep1Path = Path.Combine("Show", "Ep01.mkv");
            var ep2Path = Path.Combine("Show", "Ep02.mkv");

            // Burst 1: duplicate events for the same two paths.
            for (var i = 0; i < 3; i++)
            {
                videoProxy.Raise(nameof(IVideoService.VideoFileDetected), new VideoFileDetectedEventArgs(
                    ep1Path,
                    new FileSystemEntry(Stub<IFileSystem>(), "/media/" + ep1Path, isDirectory: false),
                    folder));
            }
            for (var i = 0; i < 2; i++)
            {
                videoProxy.Raise(nameof(IVideoService.VideoFileDetected), new VideoFileDetectedEventArgs(
                    ep2Path,
                    new FileSystemEntry(Stub<IFileSystem>(), "/media/" + ep2Path, isDirectory: false),
                    folder));
            }

            fakeTime.Advance(TimeSpan.FromSeconds(15));
            await httpHandler.WaitForRequestCountAsync(1);

            var firstDelivery = Assert.Single(httpHandler.Deliveries);
            Assert.Equal("Video Files Detected (2)", firstDelivery.Title);
            Assert.Equal("Ep01.mkv\nEp02.mkv", firstDelivery.FilesFieldValue);

            // Burst 2: 45s later (still within 10m window) — same paths must be suppressed.
            fakeTime.Advance(TimeSpan.FromSeconds(45));
            foreach (var path in new[] { ep1Path, ep2Path })
            {
                videoProxy.Raise(nameof(IVideoService.VideoFileDetected), new VideoFileDetectedEventArgs(
                    path,
                    new FileSystemEntry(Stub<IFileSystem>(), "/media/" + path, isDirectory: false),
                    folder));
            }

            fakeTime.Advance(TimeSpan.FromSeconds(20));
            Assert.Single(httpHandler.Deliveries);

            // After the 10-minute window expires, the same path is announced again.
            fakeTime.Advance(TimeSpan.FromMinutes(10));
            videoProxy.Raise(nameof(IVideoService.VideoFileDetected), new VideoFileDetectedEventArgs(
                ep1Path,
                new FileSystemEntry(Stub<IFileSystem>(), "/media/" + ep1Path, isDirectory: false),
                folder));

            fakeTime.Advance(TimeSpan.FromSeconds(15));
            await httpHandler.WaitForRequestCountAsync(2);

            Assert.Equal(2, httpHandler.Deliveries.Count);
            Assert.Equal("Video File Detected", httpHandler.Deliveries[1].Title);
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
            service.Dispose();
        }
    }

    [Fact]
    public async Task SearchCompleted_WhenSameVideoMatchesRepeatedlyWithinWindow_SuppressesDuplicates()
    {
        var fakeTime = new FakeTimeProvider();
        var config = AllEventsEnabledConfig();
        config.Batching = FileBatching(minimumBatchSize: 2);
        var (_, releaseProxy, _, httpHandler, _, _, service) = CreateHarness(() => config, timeProvider: fakeTime);
        await service.StartAsync(CancellationToken.None);

        try
        {
            var series = StubWith<IShokoSeries>(new Dictionary<string, object?>
            {
                [nameof(IShokoSeries.LocalID)] = 8168,
                [nameof(IShokoSeries.Title)] = "Nichijou",
                [nameof(IShokoSeries.Type)] = AnimeType.TV,
            });
            var ep1 = StubWith<IShokoEpisode>(new Dictionary<string, object?>
            {
                [nameof(IShokoEpisode.Type)] = EpisodeType.Episode,
                [nameof(IShokoEpisode.EpisodeNumber)] = 1,
                [nameof(IShokoEpisode.Title)] = "Episode 1",
            });
            var ep2 = StubWith<IShokoEpisode>(new Dictionary<string, object?>
            {
                [nameof(IShokoEpisode.Type)] = EpisodeType.Episode,
                [nameof(IShokoEpisode.EpisodeNumber)] = 2,
                [nameof(IShokoEpisode.Title)] = "Episode 2",
            });

            var importedAt = fakeTime.GetUtcNow().UtcDateTime;
            var video1 = StubWith<IVideo>(new Dictionary<string, object?>
            {
                [nameof(IVideo.LocalID)] = 101,
                [nameof(IVideo.ED2K)] = "ABC",
                [nameof(IVideo.Size)] = 400_000_000L,
                [nameof(IVideo.ImportedAt)] = importedAt,
                [nameof(IVideo.Series)] = new IShokoSeries[] { series },
                [nameof(IVideo.Episodes)] = new IShokoEpisode[] { ep1 },
            });
            var video2 = StubWith<IVideo>(new Dictionary<string, object?>
            {
                [nameof(IVideo.LocalID)] = 102,
                [nameof(IVideo.ED2K)] = "DEF",
                [nameof(IVideo.Size)] = 300_000_000L,
                [nameof(IVideo.ImportedAt)] = importedAt,
                [nameof(IVideo.Series)] = new IShokoSeries[] { series },
                [nameof(IVideo.Episodes)] = new IShokoEpisode[] { ep2 },
            });

            // Video 101 fires twice, Video 102 once.
            releaseProxy.Raise(nameof(IVideoReleaseService.SearchCompleted), CreateSearchCompletedArgs(
                video1, isSuccessful: true, isCancelled: false, isSaved: true));
            releaseProxy.Raise(nameof(IVideoReleaseService.SearchCompleted), CreateSearchCompletedArgs(
                video1, isSuccessful: true, isCancelled: false, isSaved: true));
            releaseProxy.Raise(nameof(IVideoReleaseService.SearchCompleted), CreateSearchCompletedArgs(
                video2, isSuccessful: true, isCancelled: false, isSaved: true));

            fakeTime.Advance(TimeSpan.FromSeconds(15));
            await httpHandler.WaitForRequestCountAsync(1);

            var batchDelivery = Assert.Single(httpHandler.Deliveries);
            Assert.Equal("2 Episodes Matched", batchDelivery.Description);
            Assert.Equal(TokenMapBuilder.FormatFileSize(700_000_000L), batchDelivery.TotalSizeFieldValue);

            // Duplicate SearchCompleted for video 101 after flush (still within 10m window) is ignored.
            fakeTime.Advance(TimeSpan.FromMinutes(2));
            releaseProxy.Raise(nameof(IVideoReleaseService.SearchCompleted), CreateSearchCompletedArgs(
                video1, isSuccessful: true, isCancelled: false, isSaved: true));
            fakeTime.Advance(TimeSpan.FromSeconds(15));
            Assert.Single(httpHandler.Deliveries);

            // Manual ReleaseSaved (AniDB+User) for video 101 within the same window is NOT suppressed.
            releaseProxy.Raise(nameof(IVideoReleaseService.ReleaseSaved), new VideoReleaseSavedEventArgs
            {
                Video = video1,
                ReleaseInfo = ManualRelease(),
            });
            fakeTime.Advance(TimeSpan.FromSeconds(15));
            await httpHandler.WaitForRequestCountAsync(2);
            Assert.Equal("Episode Matched", httpHandler.Deliveries[1].Description);

            // After 10-minute window expires, a fresh automatic match for video 101 is accepted again.
            fakeTime.Advance(TimeSpan.FromMinutes(10));
            var refreshedVideo1 = StubWith<IVideo>(new Dictionary<string, object?>
            {
                [nameof(IVideo.LocalID)] = 101,
                [nameof(IVideo.ED2K)] = "ABC",
                [nameof(IVideo.Size)] = 400_000_000L,
                [nameof(IVideo.ImportedAt)] = fakeTime.GetUtcNow().UtcDateTime,
                [nameof(IVideo.Series)] = new IShokoSeries[] { series },
                [nameof(IVideo.Episodes)] = new IShokoEpisode[] { ep1 },
            });
            releaseProxy.Raise(nameof(IVideoReleaseService.SearchCompleted), CreateSearchCompletedArgs(
                refreshedVideo1, isSuccessful: true, isCancelled: false, isSaved: true));
            fakeTime.Advance(TimeSpan.FromSeconds(15));
            await httpHandler.WaitForRequestCountAsync(3);
            Assert.Equal(3, httpHandler.Deliveries.Count);
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
            service.Dispose();
        }
    }

    [Fact]
    public async Task SearchCompleted_WhenFailedAndBatchingEnabled_BatchesIntoOneCompactCard()
    {
        var fakeTime = new FakeTimeProvider();
        var config = AllEventsEnabledConfig();
        config.Batching = FileBatching(minimumBatchSize: 2);
        var (_, releaseProxy, _, httpHandler, _, _, service) = CreateHarness(() => config, timeProvider: fakeTime);
        await service.StartAsync(CancellationToken.None);

        try
        {
            foreach (var fileName in new[] { "Show - 01.mkv", "Show - 02.mkv", "Show - 03.mkv" })
            {
                var video = StubWith<IVideo>(new Dictionary<string, object?>
                {
                    [nameof(IVideo.EarliestKnownName)] = fileName,
                });
                releaseProxy.Raise(nameof(IVideoReleaseService.SearchCompleted), CreateSearchCompletedArgs(
                    video, isSuccessful: false, isCancelled: false, isSaved: true));
            }

            Assert.Empty(httpHandler.Deliveries);

            fakeTime.Advance(TimeSpan.FromSeconds(15));
            await httpHandler.WaitForRequestCountAsync(1);

            var delivery = Assert.Single(httpHandler.Deliveries);
            Assert.Equal("Manual Interaction Needed (3)", delivery.Title);
            Assert.Equal("Show - 01.mkv\nShow - 02.mkv\nShow - 03.mkv", delivery.FilesFieldValue);
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
            service.Dispose();
        }
    }

    [Fact]
    public async Task ReleaseDeleted_WhenBatchingEnabled_BatchesIntoOneCompactCard()
    {
        var fakeTime = new FakeTimeProvider();
        var config = new ShokoDenDenConfiguration
        {
            Targets =
            [
                new NotificationTargetConfiguration
                {
                    Name = "Default Discord",
                    Discord = new DiscordTargetSettings { WebhookUrl = ValidWebhookUrl },
                    EnabledEvents = new ShokoDenDenConfiguration.EnabledEventsConfiguration { ReleaseDeleted = true },
                },
            ],
            Batching = FileBatching(minimumBatchSize: 2),
        };
        var (_, releaseProxy, _, httpHandler, _, _, service) = CreateHarness(() => config, timeProvider: fakeTime);
        await service.StartAsync(CancellationToken.None);

        try
        {
            foreach (var fileName in new[] { "Show - 03.mkv", "Show - 01.mkv", "Show - 02.mkv" })
            {
                releaseProxy.Raise(nameof(IVideoReleaseService.ReleaseDeleted), new VideoReleaseDeletedEventArgs
                {
                    Video = StubWith<IVideo>(new Dictionary<string, object?>
                    {
                        [nameof(IVideo.EarliestKnownName)] = fileName,
                    }),
                    ReleaseInfo = Stub<IReleaseInfo>(),
                    NewReleaseInfo = null,
                });
            }

            // A direct replacement is skipped before it can reach the batcher.
            releaseProxy.Raise(nameof(IVideoReleaseService.ReleaseDeleted), new VideoReleaseDeletedEventArgs
            {
                Video = StubWith<IVideo>(new Dictionary<string, object?>
                {
                    [nameof(IVideo.EarliestKnownName)] = "Replaced.mkv",
                }),
                ReleaseInfo = Stub<IReleaseInfo>(),
                NewReleaseInfo = Stub<IReleaseInfo>(),
            });

            Assert.Empty(httpHandler.Deliveries);

            fakeTime.Advance(TimeSpan.FromSeconds(15));
            await httpHandler.WaitForRequestCountAsync(1);

            var delivery = Assert.Single(httpHandler.Deliveries);
            Assert.Equal("Releases Deleted (3)", delivery.Title);
            Assert.Equal("Show - 01.mkv\nShow - 02.mkv\nShow - 03.mkv", delivery.FilesFieldValue);
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
            service.Dispose();
        }
    }

    [Fact]
    public async Task SearchCompleted_WhenFailedBelowMinimumBatchSize_EmitsOriginalTemplatedCard()
    {
        var fakeTime = new FakeTimeProvider();
        var config = AllEventsEnabledConfig();
        config.Batching = FileBatching(minimumBatchSize: 2);
        var (_, releaseProxy, _, httpHandler, _, _, service) = CreateHarness(() => config, timeProvider: fakeTime);
        await service.StartAsync(CancellationToken.None);

        try
        {
            releaseProxy.Raise(nameof(IVideoReleaseService.SearchCompleted), CreateSearchCompletedArgs(
                Stub<IVideo>(), isSuccessful: false, isCancelled: false, isSaved: true));

            fakeTime.Advance(TimeSpan.FromSeconds(15));
            await httpHandler.WaitForRequestCountAsync(1);

            Assert.Equal(["Manual interaction needed"], httpHandler.DeliveredLabels);
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
            service.Dispose();
        }
    }

    [Fact]
    public async Task SearchCompleted_WhenSuccessfulOrCancelledAndBatchingEnabled_SendsNothing()
    {
        var fakeTime = new FakeTimeProvider();
        var config = AllEventsEnabledConfig();
        config.Batching = FileBatching(minimumBatchSize: 1);
        var (_, releaseProxy, _, httpHandler, _, _, service) = CreateHarness(() => config, timeProvider: fakeTime);
        await service.StartAsync(CancellationToken.None);

        try
        {
            var video = Stub<IVideo>();
            releaseProxy.Raise(nameof(IVideoReleaseService.SearchCompleted), CreateSearchCompletedArgs(
                video, isSuccessful: true, isCancelled: false));
            releaseProxy.Raise(nameof(IVideoReleaseService.SearchCompleted), CreateSearchCompletedArgs(
                video, isSuccessful: false, isCancelled: true));

            fakeTime.Advance(TimeSpan.FromSeconds(15));
            await service.StopAsync(CancellationToken.None);

            Assert.Empty(httpHandler.Deliveries);
        }
        finally
        {
            service.Dispose();
        }
    }

    [Fact]
    public async Task VideoFileDeleted_WhenBatchingEnabled_DebouncesIntoSummaryCard()
    {
        var fakeTime = new FakeTimeProvider();
        var config = AllEventsEnabledConfig();
        config.Batching = FileBatching(minimumBatchSize: 2);
        var (videoProxy, _, _, httpHandler, _, _, service) = CreateHarness(() => config, timeProvider: fakeTime);
        await service.StartAsync(CancellationToken.None);

        try
        {
            var folder = Stub<IManagedFolder>();
            foreach (var fileName in new[] { "Show - 01.mkv", "Show - 02.mkv" })
            {
                var file = StubWith<IVideoFile>(new Dictionary<string, object?>
                {
                    [nameof(IVideoFile.FileName)] = fileName,
                });
                videoProxy.Raise(nameof(IVideoService.VideoFileDeleted), new VideoFileEventArgs(
                    Path.Combine("Show", fileName), folder, file, Stub<IVideo>()));
            }

            Assert.Empty(httpHandler.Deliveries);

            fakeTime.Advance(TimeSpan.FromSeconds(15));
            await httpHandler.WaitForRequestCountAsync(1);

            var delivery = Assert.Single(httpHandler.Deliveries);
            Assert.Equal("Video Files Deleted (2)", delivery.Title);
            Assert.Equal("Show - 01.mkv\nShow - 02.mkv", delivery.FilesFieldValue);
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
            service.Dispose();
        }
    }

    [Fact]
    public async Task VideoFileDeleted_WhenBatchingEnabled_BatchesDuplicateRemovalsSeparatelyFromRealDeletes()
    {
        var fakeTime = new FakeTimeProvider();
        var config = AllEventsEnabledConfig();
        config.Batching = FileBatching(minimumBatchSize: 2);
        var (videoProxy, _, _, httpHandler, _, _, service) = CreateHarness(() => config, timeProvider: fakeTime);
        await service.StartAsync(CancellationToken.None);

        try
        {
            var original = StubWith<IVideoFile>(new Dictionary<string, object?>
            {
                [nameof(IVideoFile.ID)] = 100,
                [nameof(IVideoFile.FileName)] = "Show - 01.mkv",
            });
            var folder = Stub<IManagedFolder>();
            foreach (var (id, fileName) in new[] { (1, "dup-1.mkv"), (2, "dup-2.mkv") })
            {
                var removed = StubWith<IVideoFile>(new Dictionary<string, object?>
                {
                    [nameof(IVideoFile.ID)] = id,
                    [nameof(IVideoFile.FileName)] = fileName,
                });
                var video = StubWith<IVideo>(new Dictionary<string, object?>
                {
                    [nameof(IVideo.Files)] = new[] { removed, original },
                });
                videoProxy.Raise(nameof(IVideoService.VideoFileDeleted), new VideoFileEventArgs(
                    $"Drop/{fileName}", folder, removed, video));
            }

            var lastCopy = StubWith<IVideoFile>(new Dictionary<string, object?>
            {
                [nameof(IVideoFile.ID)] = 3,
                [nameof(IVideoFile.FileName)] = "gone.mkv",
            });
            videoProxy.Raise(nameof(IVideoService.VideoFileDeleted), new VideoFileEventArgs(
                "Show/gone.mkv",
                folder,
                lastCopy,
                StubWith<IVideo>(new Dictionary<string, object?> { [nameof(IVideo.Files)] = new[] { lastCopy } })));

            Assert.Empty(httpHandler.Deliveries);

            fakeTime.Advance(TimeSpan.FromSeconds(15));
            await httpHandler.WaitForRequestCountAsync(2);

            Assert.Equivalent(
                new[] { "Duplicate Files Removed (2)", "Video File Deleted" },
                httpHandler.Deliveries.Select(d => d.Title).ToArray());
            var duplicateCard = Assert.Single(httpHandler.Deliveries, d => d.Title.StartsWith("Duplicate", StringComparison.Ordinal));
            Assert.Equal("dup-1.mkv\ndup-2.mkv", duplicateCard.FilesFieldValue);
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
            service.Dispose();
        }
    }

    [Fact]
    public async Task VideoFileDeleted_WhenBatchingDisabledAndAnotherFileRemains_SendsDuplicateCardImmediately()
    {
        var config = AllEventsEnabledConfig();
        var (videoProxy, _, _, httpHandler, _, _, service) = CreateHarness(() => config);
        await service.StartAsync(CancellationToken.None);

        try
        {
            var removed = StubWith<IVideoFile>(new Dictionary<string, object?>
            {
                [nameof(IVideoFile.ID)] = 1,
                [nameof(IVideoFile.FileName)] = "dup.mkv",
            });
            var original = StubWith<IVideoFile>(new Dictionary<string, object?>
            {
                [nameof(IVideoFile.ID)] = 2,
                [nameof(IVideoFile.FileName)] = "orig.mkv",
            });
            var video = StubWith<IVideo>(new Dictionary<string, object?>
            {
                [nameof(IVideo.Files)] = new[] { removed, original },
            });
            videoProxy.Raise(nameof(IVideoService.VideoFileDeleted), new VideoFileEventArgs(
                "Drop/dup.mkv", Stub<IManagedFolder>(), removed, video));

            await httpHandler.WaitForRequestCountAsync(1);

            Assert.Equal(["Duplicate File Removed"], httpHandler.DeliveredLabels);
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
            service.Dispose();
        }
    }

    private static ShokoDenDenConfiguration.BatchingConfiguration FileBatching(int minimumBatchSize) => new()
    {
        Enabled = true,
        WindowSeconds = 15,
        MaxWaitSeconds = 60,
        MinimumBatchSize = minimumBatchSize,
    };

    private static void RaiseHashed(EventRaisingProxy<IVideoService> videoProxy, int count)
    {
        var folder = Stub<IManagedFolder>();
        for (var i = 0; i < count; i++)
        {
            videoProxy.Raise(nameof(IVideoService.VideoFileHashed), CreateHashedArgs(
                folder, Stub<IVideoFile>(), Stub<IVideo>(), skipEvents: false, isNewFile: true));
        }
    }

    [Fact]
    public async Task EarlyShortCircuit_WhenNoEnabledTargetSubscribes_SkipsTokenExtractionAndDelivery()
    {
        var config = new ShokoDenDenConfiguration
        {
            Targets =
            [
                new NotificationTargetConfiguration
                {
                    Id = "disabled-target",
                    Name = "Disabled",
                    Enabled = false,
                    Discord = new DiscordTargetSettings { WebhookUrl = ValidWebhookUrl },
                    EnabledEvents = new ShokoDenDenConfiguration.EnabledEventsConfiguration { ReleaseSaved = true, SeriesAdded = true },
                },
                new NotificationTargetConfiguration
                {
                    Id = "other-events",
                    Name = "Files Only",
                    Enabled = true,
                    Discord = new DiscordTargetSettings { WebhookUrl = SecondWebhookUrl },
                    EnabledEvents = new ShokoDenDenConfiguration.EnabledEventsConfiguration { ReleaseSaved = false, SeriesAdded = false, VideoFileDeleted = true },
                },
            ],
        };

        var (_, releaseProxy, metadataProxy, httpHandler, _, _, service) = CreateHarness(() => config);
        await service.StartAsync(CancellationToken.None);

        try
        {
            var titleReadCount = 0;
            var video = StubWith<IVideo>(new Dictionary<string, object?>
            {
                [nameof(IVideo.Series)] = new[]
                {
                    StubWith<IShokoSeries>(new Dictionary<string, object?>
                    {
                        [nameof(IShokoSeries.LocalID)] = 1,
                        [nameof(IShokoSeries.Type)] = AnimeType.TV,
                        [nameof(IShokoSeries.Title)] = "Should Not Read",
                    }),
                },
                [nameof(IVideo.EarliestKnownName)] = "ignored.mkv",
            });
            var trackedSeries = DispatchProxy.Create<IShokoSeries, CallbackPropertyProxy>();
            ((CallbackPropertyProxy)(object)trackedSeries).OnRead = name =>
            {
                if (name is nameof(IShokoSeries.Title) or nameof(IShokoSeries.Titles))
                    Interlocked.Increment(ref titleReadCount);

                return name == nameof(IShokoSeries.LocalID) ? 1 : name == nameof(IShokoSeries.Type) ? AnimeType.TV : null;
            };

            releaseProxy.Raise(nameof(IVideoReleaseService.ReleaseSaved), new VideoReleaseSavedEventArgs
            {
                Video = video,
                ReleaseInfo = ManualRelease(),
            });
            metadataProxy.Raise(nameof(IMetadataService.SeriesAdded), new SeriesInfoUpdatedEventArgs(trackedSeries, UpdateReason.Added));

            await Task.Delay(100);
            Assert.Equal(0, titleReadCount);
            Assert.Empty(httpHandler.Deliveries);
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
            service.Dispose();
        }
    }

    [Fact]
    public async Task MultiTargetFanOut_AppliesPerTargetTitleLanguagesAndInstanceName_OnSingleAndBatchedEvents()
    {
        var timeProvider = new FakeTimeProvider();
        var config = new ShokoDenDenConfiguration
        {
            InstanceName = "GlobalShoko",
            Batching = new ShokoDenDenConfiguration.BatchingConfiguration
            {
                Enabled = false,
            },
            Targets =
            [
                new NotificationTargetConfiguration
                {
                    Id = "english-target",
                    Name = "English Feed",
                    Enabled = true,
                    Discord = new DiscordTargetSettings { WebhookUrl = ValidWebhookUrl },
                    SeriesTitleLanguageOverride = TitleLanguage.English,
                    EpisodeTitleLanguageOverride = TitleLanguage.English,
                    InstanceName = "EnglishBot",
                    EnabledEvents = new ShokoDenDenConfiguration.EnabledEventsConfiguration
                    {
                        ReleaseSaved = true,
                        SeriesAdded = true,
                        SeriesRemoved = true,
                    },
                },
                new NotificationTargetConfiguration
                {
                    Id = "mixed-target",
                    Name = "Romaji/Japanese Feed",
                    Enabled = true,
                    Discord = new DiscordTargetSettings { WebhookUrl = SecondWebhookUrl },
                    SeriesTitleLanguageOverride = TitleLanguage.Romaji,
                    EpisodeTitleLanguageOverride = TitleLanguage.Japanese,
                    InstanceName = null,
                    EnabledEvents = new ShokoDenDenConfiguration.EnabledEventsConfiguration
                    {
                        ReleaseSaved = true,
                        SeriesAdded = true,
                        SeriesRemoved = true,
                    },
                },
            ],
        };

        var (_, releaseProxy, metadataProxy, httpHandler, _, _, service) =
            CreateHarness(() => config, timeProvider: timeProvider);
        await service.StartAsync(CancellationToken.None);

        try
        {
            var series = CreateMultiLanguageSeries(10, "Default Title");
            var ep1 = CreateMultiLanguageEpisode(101, 1, "Default Ep 1", "Ep 1 JP", "Ep 1 EN");

            releaseProxy.Raise(nameof(IVideoReleaseService.ReleaseSaved), new VideoReleaseSavedEventArgs
            {
                Video = CreateMatchedVideo(series, ep1, 1001, "ep1.mkv"),
                ReleaseInfo = ManualRelease(),
            });
            metadataProxy.Raise(nameof(IMetadataService.SeriesAdded), new SeriesInfoUpdatedEventArgs(series, UpdateReason.Added));
            metadataProxy.Raise(nameof(IMetadataService.SeriesRemoved), new SeriesInfoUpdatedEventArgs(series, UpdateReason.Removed));

            await httpHandler.WaitForRequestCountAsync(6);

            Assert.Contains(httpHandler.Deliveries, d =>
                d.RequestUrl == ValidWebhookUrl
                && d.AuthorName == "EnglishBot"
                && d.Title == "Frieren: Beyond Journey's End - Episode 1 - Ep 1 EN");
            Assert.Contains(httpHandler.Deliveries, d =>
                d.RequestUrl == SecondWebhookUrl
                && d.AuthorName == "GlobalShoko"
                && d.Title == "Sousou no Frieren - Episode 1 - Ep 1 JP");
            Assert.Contains(httpHandler.Deliveries, d =>
                d.RequestUrl == ValidWebhookUrl && d.Title == "Frieren: Beyond Journey's End");
            Assert.Contains(httpHandler.Deliveries, d =>
                d.RequestUrl == SecondWebhookUrl && d.Title == "Sousou no Frieren");
            Assert.Contains(httpHandler.Deliveries, d =>
                d.RequestUrl == ValidWebhookUrl
                && d.Title == "Series Removed"
                && d.Fields!.GetValueOrDefault("Series") == "Frieren: Beyond Journey's End (2023)");
            Assert.Contains(httpHandler.Deliveries, d =>
                d.RequestUrl == SecondWebhookUrl
                && d.Title == "Series Removed"
                && d.Fields!.GetValueOrDefault("Series") == "Sousou no Frieren (2023)");

            // Now enable batching and flush two episodes for the same series.
            config.Batching = new ShokoDenDenConfiguration.BatchingConfiguration
            {
                Enabled = true,
                WindowSeconds = 10,
                MaxWaitSeconds = 60,
                MinimumBatchSize = 2,
            };
            var ep2 = CreateMultiLanguageEpisode(102, 2, "Default Ep 2", "Ep 2 JP", "Ep 2 EN");
            releaseProxy.Raise(nameof(IVideoReleaseService.ReleaseSaved), new VideoReleaseSavedEventArgs
            {
                Video = CreateMatchedVideo(series, ep1, 1002, "ep1-b.mkv"),
                ReleaseInfo = ManualRelease(),
            });
            releaseProxy.Raise(nameof(IVideoReleaseService.ReleaseSaved), new VideoReleaseSavedEventArgs
            {
                Video = CreateMatchedVideo(series, ep2, 1003, "ep2.mkv"),
                ReleaseInfo = ManualRelease(),
            });

            timeProvider.Advance(TimeSpan.FromSeconds(10));
            await httpHandler.WaitForRequestCountAsync(8);

            Assert.Contains(httpHandler.Deliveries, d =>
                d.RequestUrl == ValidWebhookUrl
                && d.AuthorName == "EnglishBot"
                && d.Title == "Frieren: Beyond Journey's End (2023)");
            Assert.Contains(httpHandler.Deliveries, d =>
                d.RequestUrl == SecondWebhookUrl
                && d.AuthorName == "GlobalShoko"
                && d.Title == "Sousou no Frieren (2023)");
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
            service.Dispose();
        }
    }

    [Fact]
    public async Task BelowThresholdEpisodeFlush_PreservesFullSingleEpisodeDetailsAndLanguageOverrides()
    {
        var timeProvider = new FakeTimeProvider();
        var config = new ShokoDenDenConfiguration
        {
            Batching = new ShokoDenDenConfiguration.BatchingConfiguration
            {
                Enabled = true,
                WindowSeconds = 10,
                MaxWaitSeconds = 60,
                MinimumBatchSize = 2,
            },
            Targets =
            [
                new NotificationTargetConfiguration
                {
                    Id = "english-target",
                    Name = "English",
                    Enabled = true,
                    Discord = new DiscordTargetSettings { WebhookUrl = ValidWebhookUrl },
                    SeriesTitleLanguageOverride = TitleLanguage.English,
                    EpisodeTitleLanguageOverride = TitleLanguage.English,
                    EnabledEvents = new ShokoDenDenConfiguration.EnabledEventsConfiguration { ReleaseSaved = true },
                },
                new NotificationTargetConfiguration
                {
                    Id = "jp-target",
                    Name = "Japanese",
                    Enabled = true,
                    Discord = new DiscordTargetSettings { WebhookUrl = SecondWebhookUrl },
                    SeriesTitleLanguageOverride = TitleLanguage.Romaji,
                    EpisodeTitleLanguageOverride = TitleLanguage.Japanese,
                    EnabledEvents = new ShokoDenDenConfiguration.EnabledEventsConfiguration { ReleaseSaved = true },
                },
            ],
        };

        var imageManager = StubImageManager(new Dictionary<MetadataSource, string?>
        {
            [MetadataSource.TMDB] = "https://image.tmdb.org/t/p/original/{0}",
        });
        var (_, releaseProxy, _, httpHandler, _, _, service) =
            CreateHarness(() => config, imageManager: imageManager, timeProvider: timeProvider);
        await service.StartAsync(CancellationToken.None);

        try
        {
            var episodeBackdrop = StubWith<IImage>(new Dictionary<string, object?>
            {
                [nameof(IImage.Source)] = MetadataSource.TMDB,
                [nameof(IImage.ResourceID)] = "ep-still.jpg",
                [nameof(IImage.IsAvailable)] = false,
            });
            var series = CreateMultiLanguageSeries(20, "Default Show");
            var ep = CreateMultiLanguageEpisode(201, 7, "Default Ep 7", "第7話", "Like a Fairy Tale", episodeBackdrop, "A northern city stands quiet.");

            releaseProxy.Raise(nameof(IVideoReleaseService.ReleaseSaved), new VideoReleaseSavedEventArgs
            {
                Video = CreateMatchedVideo(series, ep, 2001, "frieren-07.mkv"),
                ReleaseInfo = ManualRelease(),
            });

            timeProvider.Advance(TimeSpan.FromSeconds(10));
            await httpHandler.WaitForRequestCountAsync(2);

            Assert.Contains(httpHandler.Deliveries, d =>
                d.RequestUrl == ValidWebhookUrl
                && d.Title == "Frieren: Beyond Journey's End - Episode 7 - Like a Fairy Tale"
                && d.ImageUrl == "https://image.tmdb.org/t/p/original/ep-still.jpg"
                && d.Fields!.Values.Any(v => v.Contains("A northern city stands quiet.", StringComparison.Ordinal)));
            Assert.Contains(httpHandler.Deliveries, d =>
                d.RequestUrl == SecondWebhookUrl
                && d.Title == "Sousou no Frieren - Episode 7 - 第7話"
                && d.ImageUrl == "https://image.tmdb.org/t/p/original/ep-still.jpg");
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
            service.Dispose();
        }
    }

    [Fact]
    public async Task MidBatchTargetDisablement_DropsCleanlyWithoutError()
    {
        var timeProvider = new FakeTimeProvider();
        var config = new ShokoDenDenConfiguration
        {
            Batching = new ShokoDenDenConfiguration.BatchingConfiguration
            {
                Enabled = true,
                WindowSeconds = 10,
                MaxWaitSeconds = 60,
                MinimumBatchSize = 2,
            },
            Targets =
            [
                new NotificationTargetConfiguration
                {
                    Id = "only-target",
                    Name = "Only Target",
                    Enabled = true,
                    Discord = new DiscordTargetSettings { WebhookUrl = ValidWebhookUrl },
                    EnabledEvents = new ShokoDenDenConfiguration.EnabledEventsConfiguration { ReleaseSaved = true, VideoFileHashed = true },
                },
            ],
        };

        var (videoProxy, releaseProxy, _, httpHandler, logger, _, service) =
            CreateHarness(() => config, timeProvider: timeProvider);
        await service.StartAsync(CancellationToken.None);

        try
        {
            var series = CreateMultiLanguageSeries(30, "Show");
            releaseProxy.Raise(nameof(IVideoReleaseService.ReleaseSaved), new VideoReleaseSavedEventArgs
            {
                Video = CreateMatchedVideo(series, CreateMultiLanguageEpisode(301, 1, "Ep 1", "Ep 1 JP", "Ep 1 EN"), 3001, "a.mkv"),
                ReleaseInfo = ManualRelease(),
            });
            videoProxy.Raise(nameof(IVideoService.VideoFileHashed), CreateHashedArgs(
                Stub<IManagedFolder>(), Stub<IVideoFile>(), Stub<IVideo>(), skipEvents: false, isNewFile: true));

            // Disable target mid-batch.
            config.Targets[0].Enabled = false;
            timeProvider.Advance(TimeSpan.FromSeconds(10));
            await Task.Delay(100);

            Assert.Empty(httpHandler.Deliveries);
            Assert.DoesNotContain(logger.Entries, e => e.Level >= LogLevel.Error);
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
            service.Dispose();
        }
    }

    private static IShokoSeries CreateMultiLanguageSeries(int localId, string defaultTitle)
    {
        var seriesBackdrop = StubWith<IImage>(new Dictionary<string, object?>
        {
            [nameof(IImage.Source)] = MetadataSource.TMDB,
            [nameof(IImage.ResourceID)] = "series-backdrop.jpg",
            [nameof(IImage.IsAvailable)] = false,
        });
        return StubWith<IShokoSeries>(new Dictionary<string, object?>
        {
            [nameof(IShokoSeries.LocalID)] = localId,
            [nameof(IShokoSeries.Type)] = AnimeType.TV,
            [nameof(IShokoSeries.Title)] = defaultTitle,
            [nameof(IShokoSeries.AirDate)] = new PartialDateOnly(2023, 9, 29),
            [nameof(IShokoSeries.BackdropImage)] = seriesBackdrop,
            [nameof(IShokoSeries.Titles)] = new[]
            {
                CreateTitle(TitleLanguage.English, TitleType.Official, "Frieren: Beyond Journey's End"),
                CreateTitle(TitleLanguage.Romaji, TitleType.Main, "Sousou no Frieren"),
            },
        });
    }

    private static IShokoEpisode CreateMultiLanguageEpisode(
        int localId,
        int episodeNumber,
        string defaultTitle,
        string japaneseTitle,
        string englishTitle,
        IImage? backdrop = null,
        string? description = null) =>
        StubWith<IShokoEpisode>(new Dictionary<string, object?>
        {
            [nameof(IShokoEpisode.LocalID)] = localId,
            [nameof(IShokoEpisode.Type)] = EpisodeType.Episode,
            [nameof(IShokoEpisode.EpisodeNumber)] = episodeNumber,
            [nameof(IShokoEpisode.Title)] = defaultTitle,
            [nameof(IShokoEpisode.PreferredOverview)] = string.IsNullOrWhiteSpace(description)
                ? null
                : StubWith<IText>(new Dictionary<string, object?> { [nameof(IText.Value)] = description }),
            [nameof(IShokoEpisode.AirDate)] = new DateOnly(2023, 10, 20),
            [nameof(IShokoEpisode.BackdropImage)] = backdrop,
            [nameof(IShokoEpisode.Titles)] = new[]
            {
                CreateTitle(TitleLanguage.English, TitleType.Official, englishTitle),
                CreateTitle(TitleLanguage.Japanese, TitleType.Official, japaneseTitle),
            },
        });

    private static IVideo CreateMatchedVideo(IShokoSeries series, IShokoEpisode episode, int videoId, string fileName) =>
        StubWith<IVideo>(new Dictionary<string, object?>
        {
            [nameof(IVideo.LocalID)] = videoId,
            [nameof(IVideo.EarliestKnownName)] = fileName,
            [nameof(IVideo.Series)] = new[] { series },
            [nameof(IVideo.Episodes)] = new[] { episode },
        });

    private static ITitle CreateTitle(TitleLanguage language, TitleType type, string value) =>
        StubWith<ITitle>(new Dictionary<string, object?>
        {
            [nameof(ITitle.Language)] = language,
            [nameof(ITitle.Type)] = type,
            [nameof(ITitle.Value)] = value,
            [nameof(ITitle.IsSynthesized)] = false,
            [nameof(ITitle.IsEnabled)] = true,
        });

    private class CallbackPropertyProxy : DispatchProxy
    {
        public Func<string, object?>? OnRead { get; set; }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod is not null && targetMethod.Name.StartsWith("get_", StringComparison.Ordinal))
            {
                var propertyName = targetMethod.Name["get_".Length..];
                var value = OnRead?.Invoke(propertyName);
                if (value is not null)
                    return value;
            }

            if (targetMethod?.ReturnType.IsGenericType == true
                && targetMethod.ReturnType.GetGenericTypeDefinition() == typeof(IReadOnlyList<>))
            {
                return Array.CreateInstance(targetMethod.ReturnType.GetGenericArguments()[0], 0);
            }

            return targetMethod?.ReturnType.IsValueType == true
                ? Activator.CreateInstance(targetMethod.ReturnType)
                : null;
        }
    }

    private static ShokoDenDenConfiguration AllEventsEnabledConfig() => new()
    {
        Targets =
        [
            new NotificationTargetConfiguration
            {
                Id = "default-discord",
                Name = "Default Discord",
                Discord = new DiscordTargetSettings { WebhookUrl = ValidWebhookUrl },
                EnabledEvents = new ShokoDenDenConfiguration.EnabledEventsConfiguration
                {
                    ReleaseSaved = true,
                    MappingFailed = true,
                    VideoFileDetected = true,
                    VideoFileHashed = true,
                    VideoFileRelocated = true,
                    VideoFileDeleted = true,
                    SeriesAdded = true,
                },
            },
        ],
    };

    private (
        EventRaisingProxy<IVideoService> VideoProxy,
        EventRaisingProxy<IVideoReleaseService> ReleaseProxy,
        EventRaisingProxy<IMetadataService> MetadataProxy,
        RecordingHttpMessageHandler HttpHandler,
        CapturingLogger<EventSubscriberService> Logger,
        NotificationTemplateProvider TemplateProvider,
        EventSubscriberService Service) CreateHarness(
            Func<ShokoDenDenConfiguration> getConfig,
            IImageManager? imageManager = null,
            TimeProvider? timeProvider = null)
    {
        var (videoProxy, videoService) = CreateEventProxy<IVideoService>();
        var (releaseProxy, releaseService) = CreateEventProxy<IVideoReleaseService>();
        var (metadataProxy, metadataService) = CreateEventProxy<IMetadataService>();

        var configService = DispatchProxy.Create<IConfigurationService, ConfigServiceProxy>();
        ((ConfigServiceProxy)(object)configService).GetConfig = getConfig;
        var configProvider = new ConfigurationProvider<ShokoDenDenConfiguration>(configService);

        var tempDir = Path.Combine(Path.GetTempPath(), $"shokodenden-service-tests-{Guid.NewGuid():N}");
        _tempDirs.Add(tempDir);
        var templateProvider = new NotificationTemplateProvider(
            Path.Combine(tempDir, "templates.json"),
            new CapturingLogger<NotificationTemplateProvider>());
        var tokenMapBuilder = new TokenMapBuilder(metadataService);

        var httpHandler = new RecordingHttpMessageHandler();
        var webhookClient = new DiscordWebhookClient(
            new HttpClient(httpHandler),
            new CapturingLogger<DiscordWebhookClient>());
        var discordProvider = new DiscordNotificationProvider(webhookClient, imageManager);
        _lastDispatcherLogger = new CapturingLogger<NotificationDispatcher>();
        var dispatcher = new NotificationDispatcher([discordProvider], _lastDispatcherLogger);
        _dispatchers.Add(dispatcher);

        var logger = new CapturingLogger<EventSubscriberService>();
        var service = new EventSubscriberService(
            videoService,
            releaseService,
            metadataService,
            configProvider,
            templateProvider,
            tokenMapBuilder,
            dispatcher,
            logger,
            imageManager,
            timeProvider);

        return (videoProxy, releaseProxy, metadataProxy, httpHandler, logger, templateProvider, service);
    }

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

    private static VideoFileHashedEventArgs CreateHashedArgs(
        IManagedFolder folder,
        IVideoFile videoFile,
        IVideo video,
        bool skipEvents,
        bool isNewFile) =>
        new("test.mkv", folder, videoFile, video)
        {
            UsedExistingHashes = false,
            IsNewVideo = true,
            IsNewFile = isNewFile,
            SkipEvents = skipEvents,
            Hashes = Array.Empty<IHashDigest>(),
        };

    private static VideoReleaseSearchCompletedEventArgs CreateSearchCompletedArgs(
        IVideo video,
        bool isSuccessful,
        bool isCancelled,
        bool isSaved = false) =>
        new()
        {
            IsSaved = isSaved,
            IsAutomatic = true,
            AttemptedProviders = Array.Empty<ReleaseProviderInfo>(),
            SelectedProvider = isSuccessful
                ? (ReleaseProviderInfo)RuntimeHelpers.GetUninitializedObject(typeof(ReleaseProviderInfo))
                : null,
            Video = video,
            ReleaseInfo = isSuccessful ? Stub<IReleaseInfo>() : null,
            Exception = null,
            StartedAt = DateTime.UtcNow,
            CompletedAt = DateTime.UtcNow,
            IsCancelled = isCancelled,
        };

    private static (EventRaisingProxy<T> Proxy, T Instance) CreateEventProxy<T>() where T : class
    {
        var instance = DispatchProxy.Create<T, EventRaisingProxy<T>>();
        return ((EventRaisingProxy<T>)(object)instance, instance);
    }

    private static T Stub<T>() where T : class
    {
        var instance = DispatchProxy.Create<T, PropertyBagProxy>();
        ((PropertyBagProxy)(object)instance).DefaultStringValue = "/media/test.mkv";
        return instance;
    }

    private static IVideo VideoImportedAt(DateTime importedAtUtc)
    {
        var instance = Stub<IVideo>();
        ((PropertyBagProxy)(object)instance).Properties = new Dictionary<string, object?>
        {
            [nameof(IVideo.ImportedAt)] = importedAtUtc,
        };
        return instance;
    }

    private static IReleaseInfo ManualRelease() => ReleaseFrom("User");

    private static IReleaseInfo ReleaseFrom(string providerName)
    {
        var instance = Stub<IReleaseInfo>();
        ((PropertyBagProxy)(object)instance).Properties = new Dictionary<string, object?>
        {
            [nameof(IReleaseInfo.ProviderName)] = providerName,
        };
        return instance;
    }

    private static T StubWith<T>(IReadOnlyDictionary<string, object?> properties) where T : class
    {
        var instance = DispatchProxy.Create<T, PropertyBagProxy>();
        ((PropertyBagProxy)(object)instance).Properties = properties;
        return instance;
    }

    private sealed record RecordedDelivery(
        string Title,
        string? Description,
        int? Color,
        string? AuthorName,
        string? ThumbnailUrl,
        string? ImageUrl,
        IReadOnlyList<string> AttachmentFileNames,
        string? FilesFieldValue,
        string? TotalSizeFieldValue = null,
        string? RequestUrl = null,
        IReadOnlyDictionary<string, string>? Fields = null);

    private sealed class RecordingHttpMessageHandler : HttpMessageHandler
    {
        private readonly ConcurrentQueue<RecordedDelivery> _deliveries = new();
        private readonly SemaphoreSlim _deliveredSignal = new(0);
        private ManualResetEventSlim? _enteredGate;
        private ManualResetEventSlim? _pauseGate;
        private int _blockedOnce;
        private Exception? _firstRequestException;

        public IReadOnlyList<RecordedDelivery> Deliveries => _deliveries.ToArray();

        public IReadOnlyList<string> DeliveredLabels =>
            _deliveries.Select(d => d.Description ?? d.Title).ToArray();

        public void BlockFirstRequestOn(ManualResetEventSlim enteredGate, ManualResetEventSlim pauseGate)
        {
            _enteredGate = enteredGate;
            _pauseGate = pauseGate;
        }

        public void ThrowOnFirstRequest(Exception exception) => _firstRequestException = exception;

        public async Task WaitForRequestCountAsync(int totalExpectedCount, int timeoutMs = 5000)
        {
            using var cts = new CancellationTokenSource(timeoutMs);
            while (_deliveries.Count < totalExpectedCount)
                await _deliveredSignal.WaitAsync(cts.Token);
        }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var exceptionToThrow = Interlocked.Exchange(ref _firstRequestException, null);
            if (exceptionToThrow is not null)
                throw exceptionToThrow;

            if (_pauseGate is not null && Interlocked.Exchange(ref _blockedOnce, 1) == 0)
            {
                _enteredGate?.Set();
                _pauseGate.Wait(TimeSpan.FromSeconds(5));
            }

            if (request.Content is not null)
            {
                string? jsonBody = null;
                var attachmentFileNames = new List<string>();

                if (request.Content is MultipartContent multipart)
                {
                    foreach (var part in multipart)
                    {
                        var partName = part.Headers.ContentDisposition?.Name?.Trim('"');
                        if (string.Equals(partName, "payload_json", StringComparison.Ordinal))
                        {
                            jsonBody = await part.ReadAsStringAsync(cancellationToken);
                        }
                        else if (part.Headers.ContentDisposition?.FileName?.Trim('"') is { Length: > 0 } fileName)
                        {
                            attachmentFileNames.Add(fileName);
                        }
                    }
                }
                else
                {
                    jsonBody = await request.Content.ReadAsStringAsync(cancellationToken);
                }

                if (jsonBody is not null)
                {
                    using var doc = JsonDocument.Parse(jsonBody);
                    var embed = doc.RootElement.GetProperty("embeds")[0];
                    var title = embed.TryGetProperty("title", out var titleProp) ? titleProp.GetString() ?? "" : "";
                    var description = embed.TryGetProperty("description", out var descProp) ? descProp.GetString() : null;
                    int? color = embed.TryGetProperty("color", out var colorProp) ? colorProp.GetInt32() : null;
                    var authorName = embed.TryGetProperty("author", out var authorProp) && authorProp.TryGetProperty("name", out var authorNameProp)
                        ? authorNameProp.GetString()
                        : null;
                    var thumbnailUrl = embed.TryGetProperty("thumbnail", out var thumbProp) && thumbProp.TryGetProperty("url", out var thumbUrlProp)
                        ? thumbUrlProp.GetString()
                        : null;
                    var imageUrl = embed.TryGetProperty("image", out var imgProp) && imgProp.TryGetProperty("url", out var imgUrlProp)
                        ? imgUrlProp.GetString()
                        : null;

                    string? filesFieldValue = null;
                    string? totalSizeFieldValue = null;
                    var fieldsMap = new Dictionary<string, string>(StringComparer.Ordinal);
                    if (embed.TryGetProperty("fields", out var fieldsProp))
                    {
                        foreach (var field in fieldsProp.EnumerateArray())
                        {
                            var fieldName = field.GetProperty("name").GetString();
                            var fieldValue = field.GetProperty("value").GetString() ?? "";
                            if (fieldName is not null)
                                fieldsMap[fieldName] = fieldValue;

                            if (fieldName == "Files")
                                filesFieldValue = fieldValue;
                            else if (fieldName == "Total Size")
                                totalSizeFieldValue = fieldValue;
                        }
                    }

                    _deliveries.Enqueue(new RecordedDelivery(
                        title,
                        description,
                        color,
                        authorName,
                        thumbnailUrl,
                        imageUrl,
                        attachmentFileNames,
                        filesFieldValue,
                        totalSizeFieldValue,
                        request.RequestUri?.AbsoluteUri,
                        fieldsMap));
                    _deliveredSignal.Release();
                }
            }

            return new HttpResponseMessage(HttpStatusCode.NoContent);
        }
    }

    private class ConfigServiceProxy : DispatchProxy
    {
        private static readonly ConfigurationInfo DummyInfo =
            (ConfigurationInfo)RuntimeHelpers.GetUninitializedObject(typeof(ConfigurationInfo));

        public Func<ShokoDenDenConfiguration>? GetConfig { get; set; }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            return targetMethod?.Name switch
            {
                nameof(IConfigurationService.GetConfigurationInfo) => DummyInfo,
                nameof(IConfigurationService.Load) => GetConfig?.Invoke() ?? new ShokoDenDenConfiguration(),
                _ => null,
            };
        }
    }

    private class EventRaisingProxy<T> : DispatchProxy where T : class
    {
        private readonly Dictionary<string, Delegate?> _handlers = new();

        public Dictionary<string, Func<object?[]?, object?>> MethodHandlers { get; } = new(StringComparer.Ordinal);

        public bool HasSubscribers(string eventName) =>
            _handlers.TryGetValue(eventName, out var handler) && handler is not null;

        public void Raise(string eventName, object? args)
        {
            if (_handlers.TryGetValue(eventName, out var handler) && handler is not null)
                handler.DynamicInvoke(this, args);
        }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod is null)
                return null;

            if (MethodHandlers.TryGetValue(targetMethod.Name, out var methodHandler))
                return methodHandler(args);

            if (args is not [Delegate del])
                return null;

            if (targetMethod.Name.StartsWith("add_", StringComparison.Ordinal))
            {
                var eventName = targetMethod.Name["add_".Length..];
                _handlers[eventName] = Delegate.Combine(_handlers.GetValueOrDefault(eventName), del);
            }
            else if (targetMethod.Name.StartsWith("remove_", StringComparison.Ordinal))
            {
                var eventName = targetMethod.Name["remove_".Length..];
                _handlers[eventName] = Delegate.Remove(_handlers.GetValueOrDefault(eventName), del);
            }

            return null;
        }
    }

    private class PropertyBagProxy : DispatchProxy
    {
        public IReadOnlyDictionary<string, object?>? Properties { get; set; }
        public string? DefaultStringValue { get; set; }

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

            if (DefaultStringValue is not null && targetMethod.ReturnType == typeof(string))
                return DefaultStringValue;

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

    private sealed class CapturingLogger<T> : ILogger<T>
    {
        public ConcurrentQueue<LogEntry> Entries { get; } = new();

        public IDisposable BeginScope<TState>(TState state) where TState : notnull => NullScope.Instance;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            Entries.Enqueue(new LogEntry(logLevel, formatter(state, exception), exception));
        }

        public sealed record LogEntry(LogLevel Level, string Message, Exception? Exception);

        private sealed class NullScope : IDisposable
        {
            public static readonly NullScope Instance = new();
            public void Dispose() { }
        }
    }
}

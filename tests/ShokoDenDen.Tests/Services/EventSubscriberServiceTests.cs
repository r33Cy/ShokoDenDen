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

namespace ShokoDenDen.Tests.Services;

public class EventSubscriberServiceTests
{
    private const string ValidWebhookUrl = "https://discord.com/api/webhooks/123456789012345678/secret-token-value";

    [Fact]
    public async Task MonitoredEvents_WhenAllEnabled_AreFormattedAndDeliveredSequentially()
    {
        var (videoProxy, releaseProxy, metadataProxy, httpHandler, _, service) =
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
                ReleaseInfo = Stub<IReleaseInfo>(),
            });
            releaseProxy.Raise(nameof(IVideoReleaseService.SearchCompleted), CreateSearchCompletedArgs(
                video, isSuccessful: false, isCancelled: false));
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
                    "Mapping Failed",
                    "Video File Detected",
                    "Video File Hashed",
                    "Video File Relocated",
                    "Video File Deleted",
                    "Series Added",
                ],
                httpHandler.DeliveredTitles);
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
        var config = new ShokoDenDenConfiguration { DiscordWebhookUrl = ValidWebhookUrl };
        var (videoProxy, releaseProxy, metadataProxy, httpHandler, _, service) =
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
                ReleaseInfo = Stub<IReleaseInfo>(),
            });

            await httpHandler.WaitForRequestCountAsync(1);
            Assert.Equal(["Episode Matched"], httpHandler.DeliveredTitles);

            // Toggle SeriesAdded at runtime; point-of-use Load() must pick it up immediately.
            config.EnabledEvents.SeriesAdded = true;
            metadataProxy.Raise(nameof(IMetadataService.SeriesAdded), new SeriesInfoUpdatedEventArgs(
                Stub<IShokoSeries>(), UpdateReason.Added));

            await httpHandler.WaitForRequestCountAsync(2);
            Assert.Equal(["Episode Matched", "Series Added"], httpHandler.DeliveredTitles);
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
        var (videoProxy, releaseProxy, _, httpHandler, _, service) =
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
                ReleaseInfo = Stub<IReleaseInfo>(),
            });

            await httpHandler.WaitForRequestCountAsync(1);

            Assert.Equal(["Episode Matched"], httpHandler.DeliveredTitles);
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
            service.Dispose();
        }
    }

    [Fact]
    public async Task SearchCompleted_WhenSuccessfulOrCancelled_IsIgnored()
    {
        var (_, releaseProxy, _, httpHandler, _, service) =
            CreateHarness(() => AllEventsEnabledConfig());
        await service.StartAsync(CancellationToken.None);

        try
        {
            var video = Stub<IVideo>();

            releaseProxy.Raise(nameof(IVideoReleaseService.SearchCompleted), CreateSearchCompletedArgs(
                video, isSuccessful: true, isCancelled: false));
            releaseProxy.Raise(nameof(IVideoReleaseService.SearchCompleted), CreateSearchCompletedArgs(
                video, isSuccessful: false, isCancelled: true));

            releaseProxy.Raise(nameof(IVideoReleaseService.ReleaseSaved), new VideoReleaseSavedEventArgs
            {
                Video = video,
                ReleaseInfo = Stub<IReleaseInfo>(),
            });

            await httpHandler.WaitForRequestCountAsync(1);

            Assert.Equal(["Episode Matched"], httpHandler.DeliveredTitles);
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
        var (_, releaseProxy, metadataProxy, httpHandler, _, service) =
            CreateHarness(() => AllEventsEnabledConfig());
        await service.StartAsync(CancellationToken.None);

        try
        {
            metadataProxy.Raise(nameof(IMetadataService.SeriesAdded), new SeriesInfoUpdatedEventArgs(
                Stub<ISeries>(), UpdateReason.Added));

            releaseProxy.Raise(nameof(IVideoReleaseService.ReleaseSaved), new VideoReleaseSavedEventArgs
            {
                Video = Stub<IVideo>(),
                ReleaseInfo = Stub<IReleaseInfo>(),
            });

            await httpHandler.WaitForRequestCountAsync(1);

            Assert.Equal(["Episode Matched"], httpHandler.DeliveredTitles);
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
            service.Dispose();
        }
    }

    [Fact]
    public async Task Enqueue_WhenChannelIsFull_LogsDropWarning()
    {
        var (_, releaseProxy, _, httpHandler, logger, service) =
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
                ReleaseInfo = Stub<IReleaseInfo>(),
            };

            // Item #1 starts draining and pauses inside the HTTP handler, holding the worker while the 256-slot channel fills.
            releaseProxy.Raise(nameof(IVideoReleaseService.ReleaseSaved), args);
            Assert.True(workerEnteredGate.Wait(TimeSpan.FromSeconds(5)));

            for (var i = 0; i < 257; i++)
                releaseProxy.Raise(nameof(IVideoReleaseService.ReleaseSaved), args);

            Assert.Contains(logger.Entries, e =>
                e.Level == LogLevel.Warning &&
                e.Message.Contains("Notification channel is full", StringComparison.Ordinal));
        }
        finally
        {
            pauseGate.Set();
            await service.StopAsync(CancellationToken.None);
            service.Dispose();
        }
    }

    [Fact]
    public async Task HandlerException_IsCaughtLoggedAndDoesNotPropagate()
    {
        var (_, releaseProxy, _, _, logger, service) =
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
        var config = new ShokoDenDenConfiguration { DiscordWebhookUrl = null };
        var (_, releaseProxy, _, httpHandler, logger, service) =
            CreateHarness(() => config);
        await service.StartAsync(CancellationToken.None);

        try
        {
            var args = new VideoReleaseSavedEventArgs
            {
                Video = Stub<IVideo>(),
                ReleaseInfo = Stub<IReleaseInfo>(),
            };

            // Filling past 256 while unconfigured must neither enqueue (no drop warning) nor send HTTP requests.
            for (var i = 0; i < 260; i++)
                releaseProxy.Raise(nameof(IVideoReleaseService.ReleaseSaved), args);

            Assert.Empty(httpHandler.DeliveredTitles);
            Assert.DoesNotContain(logger.Entries, e =>
                e.Level == LogLevel.Warning &&
                e.Message.Contains("Notification channel is full", StringComparison.Ordinal));

            config.DiscordWebhookUrl = ValidWebhookUrl;
            releaseProxy.Raise(nameof(IVideoReleaseService.ReleaseSaved), args);

            await httpHandler.WaitForRequestCountAsync(1);
            Assert.Equal(["Episode Matched"], httpHandler.DeliveredTitles);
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
        var (_, releaseProxy, _, httpHandler, logger, service) =
            CreateHarness(() => AllEventsEnabledConfig());
        httpHandler.ThrowOnFirstRequest(new InvalidOperationException("Simulated transport failure"));
        await service.StartAsync(CancellationToken.None);

        try
        {
            var args = new VideoReleaseSavedEventArgs
            {
                Video = Stub<IVideo>(),
                ReleaseInfo = Stub<IReleaseInfo>(),
            };

            releaseProxy.Raise(nameof(IVideoReleaseService.ReleaseSaved), args);
            releaseProxy.Raise(nameof(IVideoReleaseService.ReleaseSaved), args);

            await httpHandler.WaitForRequestCountAsync(1);

            Assert.Equal(["Episode Matched"], httpHandler.DeliveredTitles);
            Assert.Contains(logger.Entries, e =>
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
        var (videoProxy, releaseProxy, metadataProxy, httpHandler, _, service) =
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
                ReleaseInfo = Stub<IReleaseInfo>(),
            });

            Assert.Empty(httpHandler.DeliveredTitles);
        }
        finally
        {
            service.Dispose();
        }
    }

    private static ShokoDenDenConfiguration AllEventsEnabledConfig() => new()
    {
        DiscordWebhookUrl = ValidWebhookUrl,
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
    };

    private static (
        EventRaisingProxy<IVideoService> VideoProxy,
        EventRaisingProxy<IVideoReleaseService> ReleaseProxy,
        EventRaisingProxy<IMetadataService> MetadataProxy,
        RecordingHttpMessageHandler HttpHandler,
        CapturingLogger<EventSubscriberService> Logger,
        EventSubscriberService Service) CreateHarness(Func<ShokoDenDenConfiguration> getConfig)
    {
        var (videoProxy, videoService) = CreateEventProxy<IVideoService>();
        var (releaseProxy, releaseService) = CreateEventProxy<IVideoReleaseService>();
        var (metadataProxy, metadataService) = CreateEventProxy<IMetadataService>();

        var configService = DispatchProxy.Create<IConfigurationService, ConfigServiceProxy>();
        ((ConfigServiceProxy)(object)configService).GetConfig = getConfig;
        var configProvider = new ConfigurationProvider<ShokoDenDenConfiguration>(configService);

        var httpHandler = new RecordingHttpMessageHandler();
        var webhookClient = new DiscordWebhookClient(
            new HttpClient(httpHandler),
            configProvider,
            new CapturingLogger<DiscordWebhookClient>());

        var logger = new CapturingLogger<EventSubscriberService>();
        var service = new EventSubscriberService(
            videoService,
            releaseService,
            metadataService,
            configProvider,
            webhookClient,
            logger);

        return (videoProxy, releaseProxy, metadataProxy, httpHandler, logger, service);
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
        bool isCancelled) =>
        new()
        {
            IsSaved = false,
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

    private static T Stub<T>() where T : class => DispatchProxy.Create<T, MinimalStubProxy>();

    private sealed class RecordingHttpMessageHandler : HttpMessageHandler
    {
        private readonly ConcurrentQueue<string> _titles = new();
        private readonly SemaphoreSlim _deliveredSignal = new(0);
        private ManualResetEventSlim? _enteredGate;
        private ManualResetEventSlim? _pauseGate;
        private int _blockedOnce;
        private Exception? _firstRequestException;

        public IReadOnlyList<string> DeliveredTitles => _titles.ToArray();

        public void BlockFirstRequestOn(ManualResetEventSlim enteredGate, ManualResetEventSlim pauseGate)
        {
            _enteredGate = enteredGate;
            _pauseGate = pauseGate;
        }

        public void ThrowOnFirstRequest(Exception exception) => _firstRequestException = exception;

        public async Task WaitForRequestCountAsync(int totalExpectedCount, int timeoutMs = 5000)
        {
            using var cts = new CancellationTokenSource(timeoutMs);
            while (_titles.Count < totalExpectedCount)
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
                var body = await request.Content.ReadAsStringAsync(cancellationToken);
                using var doc = JsonDocument.Parse(body);
                var title = doc.RootElement.GetProperty("embeds")[0].GetProperty("title").GetString() ?? "";
                _titles.Enqueue(title);
                _deliveredSignal.Release();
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

        public bool HasSubscribers(string eventName) =>
            _handlers.TryGetValue(eventName, out var handler) && handler is not null;

        public void Raise(string eventName, object? args)
        {
            if (_handlers.TryGetValue(eventName, out var handler) && handler is not null)
                handler.DynamicInvoke(this, args);
        }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod is null || args is not [Delegate del])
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

    private class MinimalStubProxy : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod is null)
                return null;

            if (targetMethod.ReturnType == typeof(string))
                return "/media/test.mkv";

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

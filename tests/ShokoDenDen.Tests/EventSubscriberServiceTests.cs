using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.Logging;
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

namespace ShokoDenDen.Tests;

public class EventSubscriberServiceTests
{
    [Fact]
    public async Task MonitoredEvents_AreEnqueuedAndProcessedSequentially()
    {
        var (videoProxy, releaseProxy, metadataProxy, logger, service) = CreateHarness();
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

            await logger.WaitForProcessedCountAsync(7);

            Assert.Equal(
                [
                    "ReleaseSaved",
                    "MappingFailed",
                    "VideoFileDetected",
                    "VideoFileHashed",
                    "VideoFileRelocated",
                    "VideoFileDeleted",
                    "SeriesAdded",
                ],
                logger.ProcessedNotifications);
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
        var (videoProxy, releaseProxy, _, logger, service) = CreateHarness();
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

            await logger.WaitForProcessedCountAsync(1);

            Assert.Equal(["ReleaseSaved"], logger.ProcessedNotifications);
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
        var (_, releaseProxy, _, logger, service) = CreateHarness();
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

            await logger.WaitForProcessedCountAsync(1);

            Assert.Equal(["ReleaseSaved"], logger.ProcessedNotifications);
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
        var (_, releaseProxy, metadataProxy, logger, service) = CreateHarness();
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

            await logger.WaitForProcessedCountAsync(1);

            Assert.Equal(["ReleaseSaved"], logger.ProcessedNotifications);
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
        var (_, releaseProxy, _, logger, service) = CreateHarness();
        using var pauseGate = new ManualResetEventSlim(false);
        using var workerEnteredGate = new ManualResetEventSlim(false);
        logger.BlockFirstProcessingOn(workerEnteredGate, pauseGate);

        await service.StartAsync(CancellationToken.None);

        try
        {
            var args = new VideoReleaseSavedEventArgs
            {
                Video = Stub<IVideo>(),
                ReleaseInfo = Stub<IReleaseInfo>(),
            };

            // Item #1 starts draining and pauses inside the logger, holding the worker while the 256-slot channel fills.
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
        var (_, releaseProxy, _, logger, service) = CreateHarness();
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
    public async Task StopAsync_DetachesAllHandlersAndExitsCleanly()
    {
        var (videoProxy, releaseProxy, metadataProxy, logger, service) = CreateHarness();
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

            Assert.Empty(logger.ProcessedNotifications);
        }
        finally
        {
            service.Dispose();
        }
    }

    private static (
        EventRaisingProxy<IVideoService> VideoProxy,
        EventRaisingProxy<IVideoReleaseService> ReleaseProxy,
        EventRaisingProxy<IMetadataService> MetadataProxy,
        CapturingLogger<EventSubscriberService> Logger,
        EventSubscriberService Service) CreateHarness()
    {
        var (videoProxy, videoService) = CreateEventProxy<IVideoService>();
        var (releaseProxy, releaseService) = CreateEventProxy<IVideoReleaseService>();
        var (metadataProxy, metadataService) = CreateEventProxy<IMetadataService>();
        var logger = new CapturingLogger<EventSubscriberService>();
        var service = new EventSubscriberService(videoService, releaseService, metadataService, logger);
        return (videoProxy, releaseProxy, metadataProxy, logger, service);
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
        private readonly ConcurrentQueue<LogEntry> _entries = new();
        private readonly ConcurrentQueue<string> _processed = new();
        private readonly SemaphoreSlim _processedSignal = new(0);
        private ManualResetEventSlim? _enteredGate;
        private ManualResetEventSlim? _pauseGate;
        private int _blockedOnce;

        public IReadOnlyCollection<LogEntry> Entries => _entries.ToArray();

        public IReadOnlyList<string> ProcessedNotifications => _processed.ToArray();

        public void BlockFirstProcessingOn(ManualResetEventSlim enteredGate, ManualResetEventSlim pauseGate)
        {
            _enteredGate = enteredGate;
            _pauseGate = pauseGate;
        }

        public IDisposable BeginScope<TState>(TState state) where TState : notnull => NullScope.Instance;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            var message = formatter(state, exception);
            _entries.Enqueue(new LogEntry(logLevel, message, exception));

            const string prefix = "Processing notification: ";
            if (message.StartsWith(prefix, StringComparison.Ordinal))
            {
                if (_pauseGate is not null && Interlocked.Exchange(ref _blockedOnce, 1) == 0)
                {
                    _enteredGate?.Set();
                    _pauseGate.Wait(TimeSpan.FromSeconds(5));
                }

                _processed.Enqueue(message[prefix.Length..]);
                _processedSignal.Release();
            }
        }

        public async Task WaitForProcessedCountAsync(int expectedCount, int timeoutMs = 5000)
        {
            using var cts = new CancellationTokenSource(timeoutMs);
            for (var i = 0; i < expectedCount; i++)
                await _processedSignal.WaitAsync(cts.Token);
        }

        public sealed record LogEntry(LogLevel Level, string Message, Exception? Exception);

        private sealed class NullScope : IDisposable
        {
            public static readonly NullScope Instance = new();
            public void Dispose() { }
        }
    }
}

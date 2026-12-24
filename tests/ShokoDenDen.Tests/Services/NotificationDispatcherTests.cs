using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using ShokoDenDen.Configuration;
using ShokoDenDen.Notifications;
using ShokoDenDen.Services;

namespace ShokoDenDen.Tests.Services;

public class NotificationDispatcherTests
{
    [Fact]
    public async Task Enqueue_SlowOrFailingTargetA_DoesNotDelayTargetB()
    {
        using var targetAEntered = new ManualResetEventSlim(false);
        using var releaseTargetA = new ManualResetEventSlim(false);
        using var targetBDelivered = new ManualResetEventSlim(false);
        var targetBCount = 0;

        var provider = new DelegateProvider("Discord", async (target, notification, ct) =>
        {
            if (target.Id == "target-a")
            {
                if (notification.Title == "slow")
                {
                    targetAEntered.Set();
                    releaseTargetA.Wait(ct);
                    return true;
                }

                throw new InvalidOperationException("Boom on target A");
            }

            if (Interlocked.Increment(ref targetBCount) == 1)
                targetBDelivered.Set();

            await Task.CompletedTask;
            return true;
        });

        using var dispatcher = new NotificationDispatcher([provider], new CapturingLogger<NotificationDispatcher>());
        var targetA = Target("target-a", "Target A");
        var targetB = Target("target-b", "Target B");

        Assert.True(dispatcher.Enqueue(targetA, Notification("slow")));
        Assert.True(dispatcher.Enqueue(targetA, Notification("boom")));
        Assert.True(targetAEntered.Wait(TimeSpan.FromSeconds(5)));

        Assert.True(dispatcher.Enqueue(targetB, Notification("fast-b")));
        Assert.True(targetBDelivered.Wait(TimeSpan.FromSeconds(5)));

        releaseTargetA.Set();
        await dispatcher.CompleteAndDrainAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(1, targetBCount);
    }

    [Fact]
    public async Task Enqueue_PreservesStrictFifoOrderPerTarget()
    {
        var received = new ConcurrentQueue<string>();
        var provider = new DelegateProvider("Discord", async (_, notification, _) =>
        {
            await Task.Delay(5);
            received.Enqueue(notification.Title);
            return true;
        });

        using var dispatcher = new NotificationDispatcher([provider], new CapturingLogger<NotificationDispatcher>());
        var target = Target("target-fifo", "FIFO Target");

        for (var i = 1; i <= 10; i++)
            Assert.True(dispatcher.Enqueue(target, Notification($"msg-{i}")));

        await dispatcher.CompleteAndDrainAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(Enumerable.Range(1, 10).Select(i => $"msg-{i}"), received);
    }

    [Fact]
    public async Task ReconcileLanes_RemovesDisabledAndDeletedTargetLanes()
    {
        var provider = new DelegateProvider("Discord", (_, _, _) => Task.FromResult(true));
        using var dispatcher = new NotificationDispatcher([provider], new CapturingLogger<NotificationDispatcher>());

        var targetA = Target("a", "A");
        var targetB = Target("b", "B");
        dispatcher.Enqueue(targetA, Notification("1"));
        dispatcher.Enqueue(targetB, Notification("2"));
        Assert.Equal(2, dispatcher.ActiveLaneCount);

        dispatcher.ReconcileLanes([targetA, Target("b", "B", enabled: false)]);
        Assert.Equal(1, dispatcher.ActiveLaneCount);

        dispatcher.ReconcileLanes([]);
        Assert.Equal(0, dispatcher.ActiveLaneCount);

        await dispatcher.CompleteAndDrainAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task CompleteAndDrainAsync_WhenLaneExceedsTimeout_CancelsRemainingWork()
    {
        using var started = new ManualResetEventSlim(false);
        var cancelled = false;
        var provider = new DelegateProvider("Discord", async (_, _, ct) =>
        {
            started.Set();
            try
            {
                await Task.Delay(Timeout.Infinite, ct);
            }
            catch (OperationCanceledException)
            {
                cancelled = true;
                throw;
            }

            return true;
        });

        var logger = new CapturingLogger<NotificationDispatcher>();
        using var dispatcher = new NotificationDispatcher([provider], logger);
        dispatcher.Enqueue(Target("stuck", "Stuck"), Notification("hang"));
        Assert.True(started.Wait(TimeSpan.FromSeconds(5)));

        await dispatcher.CompleteAndDrainAsync(TimeSpan.FromMilliseconds(100));

        Assert.Contains(logger.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains("Timed out", StringComparison.Ordinal));
        Assert.True(SpinWait.SpinUntil(() => cancelled, TimeSpan.FromSeconds(2)));
    }

    [Fact]
    public async Task Enqueue_WhenChannelExceedsCapacity_DropsAndLogsWarning()
    {
        using var started = new ManualResetEventSlim(false);
        using var release = new ManualResetEventSlim(false);
        var provider = new DelegateProvider("Discord", (_, _, ct) =>
        {
            started.Set();
            release.Wait(ct);
            return Task.FromResult(true);
        });

        var logger = new CapturingLogger<NotificationDispatcher>();
        using var dispatcher = new NotificationDispatcher([provider], logger);
        var target = Target("full", "Full Target");

        Assert.True(dispatcher.Enqueue(target, Notification("blocker")));
        Assert.True(started.Wait(TimeSpan.FromSeconds(5)));

        // DropWrite returns true from TryWrite while dropping excess items via the channel's itemDropped callback.
        for (var i = 0; i < NotificationDispatcher.ChannelCapacity + 20; i++)
            Assert.True(dispatcher.Enqueue(target, Notification($"item-{i}")));

        Assert.Single(logger.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains("queue for target", StringComparison.OrdinalIgnoreCase));
        release.Set();
        await dispatcher.CompleteAndDrainAsync(TimeSpan.FromSeconds(5));

        Assert.Contains(logger.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains("Dropped 20 notifications", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Enqueue_TrimsProviderIdAndTargetType_DeliversNotification()
    {
        var delivered = new ConcurrentQueue<string>();
        var provider = new DelegateProvider(" Discord ", (_, notification, _) =>
        {
            delivered.Enqueue(notification.Title);
            return Task.FromResult(true);
        });

        var logger = new CapturingLogger<NotificationDispatcher>();
        using var dispatcher = new NotificationDispatcher([provider], logger);
        var target = new NotificationTargetConfiguration { Id = "padded", Name = "Padded Target", Type = "  Discord  ", Enabled = true };

        Assert.True(dispatcher.Enqueue(target, Notification("hello")));
        await dispatcher.CompleteAndDrainAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(["hello"], delivered);
        Assert.DoesNotContain(logger.Entries, e => e.Level == LogLevel.Warning);
    }

    [Fact]
    public void IsTargetDeliverable_ChecksIdAndProviderValidation()
    {
        var provider = new DelegateProvider(
            "Discord",
            (_, _, _) => Task.FromResult(true),
            validate: (target, _, errors) =>
            {
                if (string.IsNullOrWhiteSpace(target.Discord?.WebhookUrl))
                    errors["Discord.WebhookUrl"] = ["Webhook URL is required."];
            });

        using var dispatcher = new NotificationDispatcher([provider], new CapturingLogger<NotificationDispatcher>());

        Assert.False(dispatcher.IsTargetDeliverable(new NotificationTargetConfiguration { Id = " ", Type = "Discord", Enabled = true }));
        Assert.False(dispatcher.IsTargetDeliverable(new NotificationTargetConfiguration { Id = "missing-url", Type = "Discord", Enabled = true }));
        Assert.True(dispatcher.IsTargetDeliverable(new NotificationTargetConfiguration
        {
            Id = "valid",
            Type = "Discord",
            Enabled = true,
            Discord = new DiscordTargetSettings { WebhookUrl = "https://discord.com/api/webhooks/1/token" },
        }));
        Assert.True(dispatcher.IsTargetDeliverable(new NotificationTargetConfiguration { Id = "unknown", Type = "Slack", Enabled = true }));
    }

    private static NotificationTargetConfiguration Target(string id, string name, bool enabled = true) =>
        new() { Id = id, Name = name, Type = "Discord", Enabled = enabled };

    private static RenderedNotification Notification(string title) =>
        new() { EventType = "EpisodeMatched", Title = title };

    private sealed class DelegateProvider(
        string id,
        Func<NotificationTargetConfiguration, RenderedNotification, CancellationToken, Task<bool>> send,
        Action<NotificationTargetConfiguration, string, IDictionary<string, IReadOnlyList<string>>>? validate = null)
        : INotificationProvider
    {
        public string Id => id;
        public string DisplayName => id;
        public void Validate(NotificationTargetConfiguration target, string propertyPrefix, IDictionary<string, IReadOnlyList<string>> errors) =>
            validate?.Invoke(target, propertyPrefix, errors);
        public Task<bool> SendAsync(NotificationTargetConfiguration target, RenderedNotification notification, CancellationToken cancellationToken = default) =>
            send(target, notification, cancellationToken);
    }

    private sealed class CapturingLogger<T> : ILogger<T>
    {
        public ConcurrentQueue<(LogLevel Level, string Message)> Entries { get; } = new();
        public IDisposable BeginScope<TState>(TState state) where TState : notnull => NullScope.Instance;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Entries.Enqueue((logLevel, formatter(state, exception)));

        private sealed class NullScope : IDisposable
        {
            public static readonly NullScope Instance = new();
            public void Dispose() { }
        }
    }
}

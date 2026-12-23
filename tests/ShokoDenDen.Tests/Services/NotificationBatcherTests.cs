using Shoko.Abstractions.Metadata.Enums;
using ShokoDenDen.Configuration;
using ShokoDenDen.Services;
using ShokoDenDen.Templates;

namespace ShokoDenDen.Tests.Services;

public class NotificationBatcherTests
{
    [Fact]
    public void Add_SingleEpisodeBelowMinimumBatchSize_FlushesSingleItemAfterWindow()
    {
        var timeProvider = new FakeTimeProvider();
        var singles = new List<EpisodeBatchItem>();
        var batchCalls = 0;
        using var batcher = new NotificationBatcher<EpisodeBatchItem>(
            singles.Add,
            _ => batchCalls++,
            timeProvider);

        var settings = new ShokoDenDenConfiguration.BatchingConfiguration
        {
            Enabled = true,
            WindowSeconds = 15,
            MaxWaitSeconds = 60,
            MinimumBatchSize = 2,
        };

        var single = CreateItem(seriesId: 10, episodeNumber: 1);
        batcher.Add(single, settings);

        timeProvider.Advance(TimeSpan.FromSeconds(14));
        Assert.Empty(singles);

        timeProvider.Advance(TimeSpan.FromSeconds(1));
        Assert.Same(single, Assert.Single(singles));
        Assert.Equal(0, batchCalls);
    }

    [Fact]
    public void Add_MultipleEpisodesForSameSeries_ResetsDebounceWindowAndEmitsOneBatch()
    {
        var timeProvider = new FakeTimeProvider();
        var singles = new List<EpisodeBatchItem>();
        var batches = new List<IReadOnlyList<EpisodeBatchItem>>();
        using var batcher = new NotificationBatcher<EpisodeBatchItem>(
            singles.Add,
            items => batches.Add([.. items]),
            timeProvider);

        var settings = new ShokoDenDenConfiguration.BatchingConfiguration
        {
            Enabled = true,
            WindowSeconds = 15,
            MaxWaitSeconds = 60,
            MinimumBatchSize = 2,
        };

        batcher.Add(CreateItem(seriesId: 42, episodeNumber: 1), settings);
        timeProvider.Advance(TimeSpan.FromSeconds(10));
        Assert.Empty(batches);

        batcher.Add(CreateItem(seriesId: 42, episodeNumber: 2), settings);
        timeProvider.Advance(TimeSpan.FromSeconds(10));
        Assert.Empty(batches);

        batcher.Add(CreateItem(seriesId: 42, episodeNumber: 3), settings);
        timeProvider.Advance(TimeSpan.FromSeconds(14));
        Assert.Empty(batches);

        timeProvider.Advance(TimeSpan.FromSeconds(1));
        var batch = Assert.Single(batches);
        Assert.Equal(3, batch.Count);
        Assert.Empty(singles);
    }

    [Fact]
    public void Add_SeparateSeries_BatchAndFlushIndependently()
    {
        var timeProvider = new FakeTimeProvider();
        var batches = new List<string>();
        using var batcher = new NotificationBatcher<EpisodeBatchItem>(
            _ => { },
            items => batches.Add($"Series {items[0].SeriesId}: {items.Count}"),
            timeProvider);

        var settings = new ShokoDenDenConfiguration.BatchingConfiguration
        {
            Enabled = true,
            WindowSeconds = 10,
            MaxWaitSeconds = 60,
            MinimumBatchSize = 2,
        };

        batcher.Add(CreateItem(seriesId: 1, episodeNumber: 1), settings);
        batcher.Add(CreateItem(seriesId: 1, episodeNumber: 2), settings);
        timeProvider.Advance(TimeSpan.FromSeconds(6));

        batcher.Add(CreateItem(seriesId: 2, episodeNumber: 1), settings);
        batcher.Add(CreateItem(seriesId: 2, episodeNumber: 2), settings);

        timeProvider.Advance(TimeSpan.FromSeconds(4));
        Assert.Equal("Series 1: 2", Assert.Single(batches));

        timeProvider.Advance(TimeSpan.FromSeconds(6));
        Assert.Equal(["Series 1: 2", "Series 2: 2"], batches);
    }

    [Fact]
    public void Add_ContinuousArrivals_ForcesFlushAtMaxWaitSecondsCeiling()
    {
        var timeProvider = new FakeTimeProvider();
        var batches = new List<IReadOnlyList<EpisodeBatchItem>>();
        using var batcher = new NotificationBatcher<EpisodeBatchItem>(
            _ => { },
            items => batches.Add([.. items]),
            timeProvider);

        var settings = new ShokoDenDenConfiguration.BatchingConfiguration
        {
            Enabled = true,
            WindowSeconds = 10,
            MaxWaitSeconds = 25,
            MinimumBatchSize = 2,
        };

        // Arrive at t=0, 8, 16, 24 — each resets the 10s debounce past t=25, so MaxWaitSeconds must trigger at t=25.
        batcher.Add(CreateItem(seriesId: 99, episodeNumber: 1), settings);
        timeProvider.Advance(TimeSpan.FromSeconds(8));
        batcher.Add(CreateItem(seriesId: 99, episodeNumber: 2), settings);
        timeProvider.Advance(TimeSpan.FromSeconds(8));
        batcher.Add(CreateItem(seriesId: 99, episodeNumber: 3), settings);
        timeProvider.Advance(TimeSpan.FromSeconds(8));
        batcher.Add(CreateItem(seriesId: 99, episodeNumber: 4), settings);

        Assert.Empty(batches);

        timeProvider.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(4, Assert.Single(batches).Count);
    }

    [Fact]
    public void Add_FiftyItemsSafetyCap_FlushesImmediatelyAndStartsFreshBatch()
    {
        var timeProvider = new FakeTimeProvider();
        var singles = new List<EpisodeBatchItem>();
        var batches = new List<IReadOnlyList<EpisodeBatchItem>>();
        using var batcher = new NotificationBatcher<EpisodeBatchItem>(
            singles.Add,
            items => batches.Add([.. items]),
            timeProvider);

        var settings = new ShokoDenDenConfiguration.BatchingConfiguration
        {
            Enabled = true,
            WindowSeconds = 15,
            MaxWaitSeconds = 60,
            MinimumBatchSize = 2,
        };

        for (var i = 1; i <= NotificationBatcher<EpisodeBatchItem>.MaxBatchSize; i++)
            batcher.Add(CreateItem(seriesId: 50, episodeNumber: i), settings);

        Assert.Equal(50, Assert.Single(batches).Count);
        Assert.Empty(singles);

        var item51 = CreateItem(seriesId: 50, episodeNumber: 51);
        batcher.Add(item51, settings);
        Assert.Empty(singles);

        timeProvider.Advance(TimeSpan.FromSeconds(15));
        Assert.Single(batches);
        Assert.Same(item51, Assert.Single(singles));
    }

    [Fact]
    public void FlushAll_DrainsPendingBatchesRespectingMinimumBatchSize()
    {
        var timeProvider = new FakeTimeProvider();
        var singles = new List<EpisodeBatchItem>();
        var batches = new List<string>();
        using var batcher = new NotificationBatcher<EpisodeBatchItem>(
            singles.Add,
            items => batches.Add($"Batched {items[0].SeriesId}: {items.Count}"),
            timeProvider);

        var settings = new ShokoDenDenConfiguration.BatchingConfiguration
        {
            Enabled = true,
            WindowSeconds = 15,
            MaxWaitSeconds = 60,
            MinimumBatchSize = 2,
        };

        var singleSeries2 = CreateItem(seriesId: 2, episodeNumber: 1);
        batcher.Add(CreateItem(seriesId: 1, episodeNumber: 1), settings);
        batcher.Add(CreateItem(seriesId: 1, episodeNumber: 2), settings);
        batcher.Add(singleSeries2, settings);

        batcher.FlushAll();

        Assert.Equal(["Batched 1: 2"], batches);
        Assert.Same(singleSeries2, Assert.Single(singles));

        // Advancing time later should not double-emit.
        timeProvider.Advance(TimeSpan.FromSeconds(60));
        Assert.Single(batches);
        Assert.Single(singles);
    }

    [Fact]
    public void Dispose_CancelsPendingTimersAndIgnoresLateAdds()
    {
        var timeProvider = new FakeTimeProvider();
        var emitted = 0;
        var batcher = new NotificationBatcher<EpisodeBatchItem>(
            _ => emitted++,
            _ => emitted++,
            timeProvider);

        var settings = new ShokoDenDenConfiguration.BatchingConfiguration
        {
            Enabled = true,
            WindowSeconds = 15,
            MaxWaitSeconds = 60,
            MinimumBatchSize = 2,
        };

        batcher.Add(CreateItem(seriesId: 10, episodeNumber: 1), settings);
        batcher.Dispose();

        batcher.Add(CreateItem(seriesId: 10, episodeNumber: 2), settings);
        timeProvider.Advance(TimeSpan.FromSeconds(60));

        Assert.Equal(0, emitted);
    }

    [Fact]
    public async Task FlushAll_WaitsForInFlightTimerEmitBeforeReturning()
    {
        var timeProvider = new FakeTimeProvider();
        var batchCount = 0;
        using var flushEntered = new ManualResetEventSlim(false);
        using var allowFlushFinish = new ManualResetEventSlim(false);

        using var batcher = new NotificationBatcher<EpisodeBatchItem>(
            _ => { },
            _ =>
            {
                flushEntered.Set();
                Assert.True(allowFlushFinish.Wait(TimeSpan.FromSeconds(5)));
                Interlocked.Increment(ref batchCount);
            },
            timeProvider);

        var settings = new ShokoDenDenConfiguration.BatchingConfiguration
        {
            Enabled = true,
            WindowSeconds = 15,
            MaxWaitSeconds = 60,
            MinimumBatchSize = 2,
        };

        batcher.Add(CreateItem(seriesId: 15, episodeNumber: 1), settings);
        batcher.Add(CreateItem(seriesId: 15, episodeNumber: 2), settings);

        var advanceTask = Task.Run(() => timeProvider.Advance(TimeSpan.FromSeconds(15)));
        Assert.True(flushEntered.Wait(TimeSpan.FromSeconds(5)));

        var flushTask = Task.Run(() => batcher.FlushAll());
        Assert.NotSame(flushTask, await Task.WhenAny(flushTask, Task.Delay(50)));

        allowFlushFinish.Set();
        await advanceTask;
        await flushTask;

        Assert.Equal(1, batchCount);
    }

    private static EpisodeBatchItem CreateItem(int seriesId, int episodeNumber) =>
        new(
            seriesId,
            [(EpisodeType.Episode, episodeNumber)],
            1_000_000,
            "SubsPlease",
            "1080p",
            $"Series {seriesId}",
            [],
            $"Episode {episodeNumber}",
            [],
            new Dictionary<string, string?> { ["series.title"] = $"Series {seriesId}" },
            null,
            null,
            null);
}

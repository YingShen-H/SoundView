using System.Collections.Concurrent;
using AFMedia.Services;
using SoundView.Core.Models;

namespace AFMedia.Core.Tests;

[TestClass]
public sealed class MonitorCatalogServiceTests
{
    private static readonly TimeSpan TestTimeout = TimeSpan.FromSeconds(10);

    [TestMethod]
    public async Task RefreshPublishesSnapshotAndKeepsItCached()
    {
        var reads = 0;
        var monitor = CreateMonitor("DISPLAY1");
        var source = new List<MonitorInfo> { monitor };
        var service = new MonitorCatalogService(() =>
        {
            Interlocked.Increment(ref reads);
            return source;
        });

        Assert.IsFalse(service.IsReady);
        Assert.IsFalse(service.IsInitialized);
        Assert.IsEmpty(service.Current);
        Assert.AreEqual(0L, service.Generation);
        Assert.AreEqual(service.Generation, service.Version);

        await service.RefreshAsync().WaitAsync(TestTimeout);
        source.Clear();

        Assert.IsTrue(service.IsReady);
        Assert.IsTrue(service.IsInitialized);
        Assert.IsFalse(service.IsRefreshing);
        Assert.AreEqual(monitor, service.Current.Single());
        await service.RefreshAsync().WaitAsync(TestTimeout);
        Assert.AreEqual(1, reads);
        Assert.AreEqual(0L, service.Generation);
        Assert.AreEqual(service.Generation, service.Version);
    }

    [TestMethod]
    public async Task ConcurrentRefreshesShareOneBackgroundRead()
    {
        var reads = 0;
        var started = CreateSignal();
        using var release = new ManualResetEventSlim();
        var service = new MonitorCatalogService(() =>
        {
            Interlocked.Increment(ref reads);
            started.TrySetResult();
            WaitForRelease(release);
            return [CreateMonitor("DISPLAY1")];
        });
        var refresh = service.RefreshAsync();
        try
        {
            await started.Task.WaitAsync(TestTimeout);
            var requests = new Task[16];
            Parallel.For(0, requests.Length, index => requests[index] = service.RefreshAsync());

            Assert.IsFalse(refresh.IsCompleted);
            Assert.IsTrue(service.IsRefreshing);
            Assert.IsTrue(requests.All(request => ReferenceEquals(refresh, request)));
            Assert.AreEqual(1, reads);
        }
        finally
        {
            release.Set();
            await refresh.WaitAsync(TestTimeout);
        }

        Assert.IsTrue(service.IsReady);
        Assert.IsTrue(service.IsInitialized);
        Assert.IsFalse(service.IsRefreshing);
        Assert.AreEqual(1, reads);
    }

    [TestMethod]
    public async Task InvalidationClearsReadySnapshotAndNotifiesBeforeReplacementCompletes()
    {
        var reads = 0;
        var invalidations = 0;
        var replacementStarted = CreateSignal();
        using var releaseReplacement = new ManualResetEventSlim();
        var service = new MonitorCatalogService(() =>
        {
            if (Interlocked.Increment(ref reads) == 1)
            {
                return [CreateMonitor("DISPLAY1")];
            }

            replacementStarted.TrySetResult();
            WaitForRelease(releaseReplacement);
            return [CreateMonitor("DISPLAY2")];
        }, () => Interlocked.Increment(ref invalidations));
        await service.RefreshAsync().WaitAsync(TestTimeout);
        var changes = new ConcurrentQueue<(long Generation, bool IsReady, int Count)>();
        service.Changed += (_, _) => changes.Enqueue((
            service.Generation, service.IsReady, service.Current.Count));

        var refresh = service.RefreshAsync(invalidate: true);
        try
        {
            Assert.AreEqual(1, invalidations);
            Assert.AreEqual(1L, service.Generation);
            Assert.AreEqual(service.Generation, service.Version);
            Assert.IsFalse(service.IsReady);
            Assert.IsFalse(service.IsInitialized);
            Assert.IsTrue(service.IsRefreshing);
            Assert.IsEmpty(service.Current);
            CollectionAssert.AreEqual(new[] { (1L, false, 0) }, changes.ToArray());
            await replacementStarted.Task.WaitAsync(TestTimeout);
        }
        finally
        {
            releaseReplacement.Set();
            await refresh.WaitAsync(TestTimeout);
        }

        Assert.AreEqual("DISPLAY2", service.Current.Single().Id);
        CollectionAssert.AreEqual(new[] { (1L, false, 0), (1L, true, 1) }, changes.ToArray());
    }

    [TestMethod]
    public async Task InvalidationsDiscardOldReadAndMergeIntoOneLatestRead()
    {
        var reads = 0;
        var invalidations = 0;
        var activeReads = 0;
        var overlappingReads = 0;
        var oldReadStarted = CreateSignal();
        var latestReadStarted = CreateSignal();
        using var releaseOldRead = new ManualResetEventSlim();
        using var releaseLatestRead = new ManualResetEventSlim();
        var service = new MonitorCatalogService(() =>
        {
            if (Interlocked.Increment(ref activeReads) != 1)
            {
                Interlocked.Increment(ref overlappingReads);
            }

            try
            {
                if (Interlocked.Increment(ref reads) == 1)
                {
                    oldReadStarted.TrySetResult();
                    WaitForRelease(releaseOldRead);
                    return [CreateMonitor("DISCONNECTED")];
                }

                latestReadStarted.TrySetResult();
                WaitForRelease(releaseLatestRead);
                return [CreateMonitor("CURRENT")];
            }
            finally
            {
                Interlocked.Decrement(ref activeReads);
            }
        }, () => Interlocked.Increment(ref invalidations));
        var changes = new ConcurrentQueue<(long Generation, bool IsReady)>();
        service.Changed += (_, _) => changes.Enqueue((service.Generation, service.IsReady));
        var initialRefresh = service.RefreshAsync();
        try
        {
            await oldReadStarted.Task.WaitAsync(TestTimeout);
            var firstInvalidation = service.RefreshAsync(invalidate: true);
            var secondInvalidation = service.RefreshAsync(invalidate: true);

            Assert.AreSame(initialRefresh, firstInvalidation);
            Assert.AreSame(initialRefresh, secondInvalidation);
            Assert.AreSame(initialRefresh, service.RefreshAsync());
            Assert.AreEqual(2L, service.Generation);
            Assert.AreEqual(2, invalidations);
            releaseOldRead.Set();
            await latestReadStarted.Task.WaitAsync(TestTimeout);

            Assert.IsFalse(service.IsReady);
            Assert.IsEmpty(service.Current);
            Assert.AreEqual(2, reads);
            CollectionAssert.AreEqual(new[] { (1L, false), (2L, false) }, changes.ToArray());
        }
        finally
        {
            releaseOldRead.Set();
            releaseLatestRead.Set();
            await initialRefresh.WaitAsync(TestTimeout);
        }

        Assert.IsTrue(service.IsReady);
        Assert.IsTrue(service.IsInitialized);
        Assert.IsFalse(service.IsRefreshing);
        Assert.AreEqual("CURRENT", service.Current.Single().Id);
        Assert.AreEqual(2, reads);
        Assert.AreEqual(0, overlappingReads);
        CollectionAssert.AreEqual(new[] { (1L, false), (2L, false), (2L, true) }, changes.ToArray());
    }

    [TestMethod]
    public async Task FailedReadCompletesWithoutFaultAndNextRefreshRetries()
    {
        var reads = 0;
        var changes = 0;
        var service = new MonitorCatalogService(() =>
        {
            if (Interlocked.Increment(ref reads) == 1)
            {
                throw new InvalidOperationException("Expected monitor enumeration failure.");
            }

            return [CreateMonitor("RECOVERED")];
        });
        service.Changed += (_, _) => Interlocked.Increment(ref changes);

        await service.RefreshAsync().WaitAsync(TestTimeout);

        Assert.IsFalse(service.IsReady);
        Assert.IsFalse(service.IsRefreshing);
        Assert.IsEmpty(service.Current);
        Assert.AreEqual(1, reads);
        Assert.AreEqual(0, changes);
        await service.RefreshAsync().WaitAsync(TestTimeout);

        Assert.IsTrue(service.IsReady);
        Assert.IsTrue(service.IsInitialized);
        Assert.IsFalse(service.IsRefreshing);
        Assert.AreEqual("RECOVERED", service.Current.Single().Id);
        Assert.AreEqual(2, reads);
        Assert.AreEqual(1, changes);
    }

    [TestMethod]
    public async Task FailureInInvalidatedReadStillRefreshesLatestGeneration()
    {
        var reads = 0;
        var started = CreateSignal();
        using var release = new ManualResetEventSlim();
        var service = new MonitorCatalogService(() =>
        {
            if (Interlocked.Increment(ref reads) == 1)
            {
                started.TrySetResult();
                WaitForRelease(release);
                throw new InvalidOperationException("Expected stale enumeration failure.");
            }

            return [CreateMonitor("CURRENT")];
        });
        var refresh = service.RefreshAsync();
        try
        {
            await started.Task.WaitAsync(TestTimeout);
            Assert.AreSame(refresh, service.RefreshAsync(invalidate: true));
        }
        finally
        {
            release.Set();
            await refresh.WaitAsync(TestTimeout);
        }

        Assert.IsTrue(service.IsReady);
        Assert.IsTrue(service.IsInitialized);
        Assert.IsFalse(service.IsRefreshing);
        Assert.AreEqual(1L, service.Generation);
        Assert.AreEqual("CURRENT", service.Current.Single().Id);
        Assert.AreEqual(2, reads);
    }

    [TestMethod]
    public async Task EmptySnapshotCompletesAsReadyAndDoesNotPollAgain()
    {
        var reads = 0;
        var changes = 0;
        var service = new MonitorCatalogService(() =>
        {
            Interlocked.Increment(ref reads);
            return [];
        });
        service.Changed += (_, _) => Interlocked.Increment(ref changes);

        await service.RefreshAsync().WaitAsync(TestTimeout);
        await service.RefreshAsync().WaitAsync(TestTimeout);

        Assert.IsTrue(service.IsReady);
        Assert.IsTrue(service.IsInitialized);
        Assert.IsFalse(service.IsRefreshing);
        Assert.IsEmpty(service.Current);
        Assert.AreEqual(1, reads);
        Assert.AreEqual(1, changes);
    }

    [TestMethod]
    public async Task HardwareInvalidationFailureDoesNotFaultRefresh()
    {
        var service = new MonitorCatalogService(
            () => [CreateMonitor("CURRENT")],
            () => throw new InvalidOperationException("Expected hardware cache invalidation failure."));

        await service.RefreshAsync(invalidate: true).WaitAsync(TestTimeout);

        Assert.IsTrue(service.IsReady);
        Assert.IsTrue(service.IsInitialized);
        Assert.IsFalse(service.IsRefreshing);
        Assert.AreEqual(1L, service.Generation);
        Assert.AreEqual("CURRENT", service.Current.Single().Id);
    }

    [TestMethod]
    public async Task ThrowingChangeSubscriberDoesNotBlockOtherSubscribersOrFaultRefresh()
    {
        var notifications = 0;
        var service = new MonitorCatalogService(() => [CreateMonitor("CURRENT")]);
        service.Changed += (_, _) => throw new InvalidOperationException("Expected subscriber failure.");
        service.Changed += (_, _) => Interlocked.Increment(ref notifications);

        await service.RefreshAsync().WaitAsync(TestTimeout);
        await service.RefreshAsync(invalidate: true).WaitAsync(TestTimeout);

        Assert.IsTrue(service.IsReady);
        Assert.IsTrue(service.IsInitialized);
        Assert.IsFalse(service.IsRefreshing);
        Assert.AreEqual(3, notifications);
    }

    [TestMethod]
    public async Task ChangeSubscriberCanRequestAnotherGeneration()
    {
        var reads = 0;
        var service = new MonitorCatalogService(() => [CreateMonitor($"DISPLAY{Interlocked.Increment(ref reads)}")]);
        Task? nextRefresh = null;
        var requestNextRefresh = true;
        service.Changed += (_, _) =>
        {
            if (service.IsReady && requestNextRefresh)
            {
                requestNextRefresh = false;
                nextRefresh = service.RefreshAsync(invalidate: true);
            }
        };

        await service.RefreshAsync().WaitAsync(TestTimeout);
        Assert.IsNotNull(nextRefresh);
        await nextRefresh.WaitAsync(TestTimeout);

        Assert.IsTrue(service.IsReady);
        Assert.IsTrue(service.IsInitialized);
        Assert.IsFalse(service.IsRefreshing);
        Assert.AreEqual(1L, service.Generation);
        Assert.AreEqual("DISPLAY2", service.Current.Single().Id);
        Assert.AreEqual(2, reads);
    }

    private static MonitorInfo CreateMonitor(string name) => new(
        name, name, 0, 0, 1920, 1080, true);

    private static TaskCompletionSource CreateSignal() => new(
        TaskCreationOptions.RunContinuationsAsynchronously);

    private static void WaitForRelease(ManualResetEventSlim release)
    {
        if (!release.Wait(TestTimeout))
        {
            throw new TimeoutException("The monitor enumeration test did not release its read.");
        }
    }
}

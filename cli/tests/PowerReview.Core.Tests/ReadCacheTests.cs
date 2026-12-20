using PowerReview.Core.Configuration;
using PowerReview.Core.Services;
using PowerReview.Core.Store;

namespace PowerReview.Core.Tests;

public class ReadCacheTests : IDisposable
{
    private readonly PowerReviewConfig _config = new() { DataDir = Directory.CreateTempSubdirectory("pr-reads-").FullName };
    public void Dispose() => Directory.Delete(_config.DataDir!, true);

    [Fact]
    public async Task ConcurrentClientsCoalesceButReturnIndependentObjectsAndHonorForce()
    {
        var count = 0;
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task<List<int>> Fetch(CancellationToken ct)
        {
            Interlocked.Increment(ref count);
            await release.Task.WaitAsync(ct);
            return [count];
        }
        var clients = Enumerable.Range(0, 4).Select(_ => new ReviewReadCache(_config)).ToArray();
        var tasks = clients.Select(c => c.ReadAsync("resource", Fetch, default, new())).ToArray();
        release.SetResult();
        var values = await Task.WhenAll(tasks);
        Assert.Equal(1, count);
        values[0].Clear();
        Assert.Equal([1], values[1]);
        Assert.Equal([2], await clients[2].ReadAsync("resource", Fetch, default, new(ReadFreshness.ForceRefresh)));
        Assert.Equal([2], await clients[0].ReadAsync("resource", Fetch, default, new(ReadFreshness.CachedOnly)));
        Assert.Equal([3], await clients[1].ReadAsync("other-account", Fetch, default, new(ReadFreshness.PreferCached)));
    }

    [Fact]
    public async Task FailureCancellationExpiryAndSizeDoNotPoisonOtherReaders()
    {
        var clock = new Clock();
        _config.Cache.DiskLimitMb = 1;
        _config.Cache.MemoryLimitMb = 0;
        var a = new ReviewReadCache(_config, clock);
        Task<string> Never(CancellationToken _) => throw new InvalidOperationException();
        var only = new ReadOptions(ReadFreshness.CachedOnly);
        await Assert.ThrowsAsync<InvalidOperationException>(() => a.ReadAsync("x", Never, default));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => a.ReadAsync("x", Never, new(true)));
        await Assert.ThrowsAsync<ReviewServiceException>(() => a.ReadAsync("x", Never, default, only));
        await a.ReadAsync("x", _ => Task.FromResult("ok"), default);
        Assert.Equal("ok", await new ReviewReadCache(_config, clock).ReadAsync("x", Never, default, only));
        clock.Now += TimeSpan.FromDays(15);
        await Assert.ThrowsAsync<ReviewServiceException>(() => a.ReadAsync("x", Never, default, only));
        await a.ReadAsync("x", _ => Task.FromResult(new string('x', 1100000)), default);
        await Assert.ThrowsAsync<ReviewServiceException>(() => a.ReadAsync("x", Never, default, only));
        _config.Cache.Scope = "other";
        await Assert.ThrowsAsync<ReviewServiceException>(() => new ReviewReadCache(_config).ReadAsync("x", Never, default, only));
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }
}

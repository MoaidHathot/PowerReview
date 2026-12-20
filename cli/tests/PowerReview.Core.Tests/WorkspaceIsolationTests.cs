using PowerReview.Core.Configuration;
using PowerReview.Core.Models;
using PowerReview.Core.Services;
using PowerReview.Core.Store;

namespace PowerReview.Core.Tests;

public sealed class WorkspaceIsolationTests : IDisposable
{
    private readonly PowerReviewConfig _config = new() { DataDir = Directory.CreateTempSubdirectory("pr-workspaces-").FullName };
    public void Dispose() => Directory.Delete(_config.DataDir!, true);

    [Fact]
    public async Task IndependentStoresAndSimultaneousReviewersShareOnlyExplicitState()
    {
        var a = new SessionStore(_config);
        var b = new SessionStore(_config.ForWorkspace("Other"));
        var stores = new[] { a, b };
        foreach (var store in stores) store.Save(new ReviewSession { Id = "test", Files = [new() { Path = "a" }] });
        Assert.NotEqual(a.GetSessionPath("test"), b.GetSessionPath("test"));
        Assert.NotEqual(a.Load("test")!.BranchPrefix, b.Load("test")!.BranchPrefix);
        Assert.NotEqual(_config.ManagedWorktreeDir, _config.ForWorkspace("Other").ManagedWorktreeDir);
        await Task.WhenAll(Enumerable.Range(0, 8).Select(i => Task.Run(() =>
            new SessionService(stores[i % 2]).CreateDraftComment("test", new() { FilePath = "a", Body = $"Draft {i}" }))));
        new SessionService(a).ApproveAllDrafts("test");
        Assert.Equal(4, b.Load("test")!.DraftOperations.Count);
        Assert.All(b.Load("test")!.DraftOperations.Values, op => Assert.Equal(DraftStatus.Draft, op.Status));
        Assert.Throws<InvalidOperationException>(() => b.Save(a.Load("test")!));
        a.Clean();
        Assert.Single(b.List());
        Assert.Empty(a.List());
    }
}

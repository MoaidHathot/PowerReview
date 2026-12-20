using System.Text.Json;
using PowerReview.Core.Configuration;
using PowerReview.Core.Models;
using PowerReview.Core.Services;
using PowerReview.Core.Store;

namespace PowerReview.Core.Tests;

public sealed class WorkLedgerTests : IDisposable
{
    private readonly PowerReviewConfig _cfg = new() { DataDir = Directory.CreateTempSubdirectory("pr-work-").FullName };
    private readonly WorkIdentity _work = new("resource", "scope", "comparison", "unit");
    public void Dispose() => Directory.Delete(_cfg.DataDir!, true);

    [Fact]
    public async Task SingleWinnerWithIndependentKeysAndNoRestrictionOnManualReview()
    {
        var db = new DiscoveryStore(_cfg);
        var winners = await Task.WhenAll(Enumerable.Range(0, 6).Select(n => Task.Run(() =>
            new DiscoveryStore(_cfg).UpdateWork(_work, "acquire", "worker" + n))));
        Assert.Single(winners, w => w.State == "acquired");
        Assert.Single(winners, w => w.LeaseId != null);
        foreach (var different in new[] { _work with { EventKey = "reply1" }, _work with { Key = "other" },
            _work with { Scope = "independent" }, _work with { Revision = "next" } })
            Assert.Equal("acquired", db.UpdateWork(different, "acquire", "w").State);
        Assert.Equal(4, db.ListWork("resource", "scope").Length);
        Assert.Equal("available", new DiscoveryStore(_cfg.ForWorkspace("other")).GetWork(_work).State);
        var sessions = new SessionStore(_cfg);
        sessions.Save(new ReviewSession { Id = "resource" });
        new SessionService(sessions).CreateDraftComment("resource", new() { Body = "independent" });
        Assert.Single(sessions.Load("resource")!.DraftOperations);
    }

    [Fact]
    public void OnlyCurrentLeaseCanRenewReleaseOrCommitAndCompletionRequiresNoReviewerRoster()
    {
        var db = new DiscoveryStore(_cfg);
        var now = DateTimeOffset.UtcNow;
        var a = db.UpdateWork(_work, "acquire", "one", minutes: 1, clock: now);
        Assert.Throws<ReviewServiceException>(() => db.UpdateWork(_work, "heartbeat", "other", a.LeaseId));
        db.UpdateWork(_work, "heartbeat", "one", a.LeaseId, minutes: 2, clock: now);
        Assert.Equal("expired", db.GetWork(_work, now.AddMinutes(3)).State);
        var b = db.UpdateWork(_work, "acquire", "one", minutes: 2, clock: now.AddMinutes(3));
        Assert.Throws<ReviewServiceException>(() => db.UpdateWork(_work, "complete", "one", a.LeaseId, clock: now.AddMinutes(3)));
        db.UpdateWork(_work, "release", "one", b.LeaseId, retryMinutes: 1, clock: now.AddMinutes(3));
        Assert.Equal("deferred", db.UpdateWork(_work, "acquire", "two", clock: now.AddMinutes(3)).State);
        var c = db.UpdateWork(_work, "acquire", "two", clock: now.AddMinutes(5));
        db.UpdateWork(_work, "complete", "two", c.LeaseId, result: JsonSerializer.SerializeToElement(new { reference = 42 }), clock: now.AddMinutes(6));
        var receipt = db.UpdateWork(_work, "acquire", "three", clock: now.AddMinutes(7));
        Assert.Equal("already_completed", receipt.State);
        Assert.Equal(42, receipt.Receipt!.Result!.Value.GetProperty("reference").GetInt32());
        Assert.Equal(3, receipt.Attempt);
        Assert.Equal(6, db.WorkHistory(_work).Length);
    }

    [Fact]
    public async Task ReplayedCreationIsScopedAtomicAndCannotResurrectDeletedDrafts()
    {
        var store = new SessionStore(_cfg);
        store.Save(new() { Id = "sample" });
        var request = new CreateDraftOperationRequest { Body = "identical", ClientOperationId = "same-key" };
        var ids = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => Task.Run(() =>
            new SessionService(new SessionStore(_cfg)).CreateDraftComment("sample", request).Id)));
        var only = Assert.Single(ids.Distinct());
        Assert.Equal(2, store.Load("sample")!.Revision);
        var svc = new SessionService(store);
        request.Body = "different";
        Assert.Throws<SessionServiceException>(() => svc.CreateDraftComment("sample", request));
        request.Body = "identical";
        svc.DeleteDraft("sample", only);
        Assert.Throws<SessionServiceException>(() => svc.CreateDraftComment("sample", request));
        _cfg.Origin = new("test", "second");
        var other = new SessionService(new SessionStore(_cfg));
        Assert.NotEqual(only, other.CreateDraftComment("sample", request).Id);
        var batch = new[] { new CreateDraftOperationRequest { Body = "a" }, new CreateDraftOperationRequest { Body = "a" } };
        var result = svc.CreateDraftBatch("sample", batch, DraftAuthor.Ai, clientOperationId: "batch");
        Assert.NotEqual(result[0], result[1]);
        Assert.Equal(result, svc.CreateDraftBatch("sample", batch, DraftAuthor.Ai, clientOperationId: "batch"));
    }
}

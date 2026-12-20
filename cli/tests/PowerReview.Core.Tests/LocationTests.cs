using PowerReview.Core.Auth;
using PowerReview.Core.Configuration;
using PowerReview.Core.Models;
using PowerReview.Core.Services;
using PowerReview.Core.Store;

namespace PowerReview.Core.Tests;

public class LocationTests : IDisposable
{
    private const string Url = "https://dev.azure.com/org/p/_git/test/pullrequest/3";
    private readonly PowerReviewConfig _cfg = new() { DataDir = Directory.CreateTempSubdirectory("pr-locations-").FullName };
    private readonly ReviewSession _s = new()
    {
        PullRequest = new() { Id = 3, Url = Url },
        Id = ReviewSession.ComputeId(ProviderType.AzDo, "org", "p", "test", 3),
        Iteration = new() { SourceCommit = "right", CommonCommit = "left", Id = 3 },
    };
    public void Dispose() => Directory.Delete(_cfg.DataDir!, true);
    private Task<LocationPage> Get(string kind)
    {
        var store = new SessionStore(_cfg);
        store.Save(_s);
        var service = new ReviewService(store, new(store), _cfg, new AuthResolver(_cfg.Auth));
        return service.GetCommentLocationsAsync(Url, new(kind));
    }
    private static DraftOperation At(int start, int end, string file = "a/b", string side = "right") =>
        new() { FilePath = file, LineStart = start, LineEnd = end, ReviewedCommit = "right", Side = side };

    [Fact]
    public async Task IntersectionsAreNotTransitiveOrSemanticAndOrderingDoesNotDependOnInsertion()
    {
        _s.DraftOperations = new() { ["z"] = At(118, 130), ["x"] = At(100, 110), ["y"] = At(108, 120, "a\\b") };
        var first = await Get("overlap");
        Assert.Equal(2, first.Total);
        Assert.Equal(["x", "y"], first.Items[0].Members.Select(m => m.DraftId));
        _s.DraftOperations = _s.DraftOperations.Reverse().ToDictionary();
        _s.DraftOperations["y"].Body = "entirely different";
        Assert.Equal(first.Items.Select(g => g.Id), (await Get("overlap")).Items.Select(g => g.Id));
        Assert.Equal(3, (await Get("exact")).Total);
        Assert.Equal(1, (await Get("file")).Total);
    }

    [Fact]
    public async Task SidePathCaseAndUnverifiedHistoryStayDistinctAndRepliesStayWithTheirThread()
    {
        _s.DraftOperations = new() { ["a"] = At(1, 1), ["b"] = At(1, 1, "A/b"), ["c"] = At(1, 1, side: "left"),
            ["unknown"] = At(1, 1), ["reply"] = new() { OperationType = DraftOperationType.Reply, ThreadId = 7 },
            ["sent"] = new() { Status = DraftStatus.Submitted, PublishedThreadId = 7 } };
        _s.DraftOperations["unknown"].ReviewedCommit = null;
        _s.Threads.Items = [new() { Id = 7, FilePath = "a/b", LineStart = 1 }];
        var result = await Get("overlap");
        Assert.Equal(4, result.Total);
        var discussion = Assert.Single(result.Items.SelectMany(g => g.Members), m => m.Kind == "thread");
        Assert.Equal("reply", Assert.Single(discussion.DraftReplies).DraftId);
        Assert.Equal("sent", Assert.Single(discussion.LinkedDraftIds));
        Assert.Contains(result.Items, g => g.Kind == "unverified");
        Assert.Equal(6, result.DistinctItems);
        var store = new SessionStore(_cfg);
        var service = new ReviewService(store, new(store), _cfg, new AuthResolver(_cfg.Auth));
        var drafts = await service.GetCommentLocationsAsync(Url, new("overlap", IncludePublished: false, Details: true));
        Assert.Equal(5, drafts.DistinctItems);
        var parent = Assert.Single(drafts.Items.SelectMany(g => g.Members), m => m.Kind == "thread-reference");
        Assert.Single(parent.DraftReplies);
        Assert.Null(parent.Discussion);
    }
}

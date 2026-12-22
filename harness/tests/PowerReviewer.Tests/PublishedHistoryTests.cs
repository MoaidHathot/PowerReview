using PowerReview.Core.Configuration;
using PowerReview.Core.Models;
using PowerReview.Core.Services;
using PowerReview.Core.Store;
using PowerReview.Harness.PullRequests;
using PowerReviewer.Strategies;

namespace PowerReviewer.Tests;

/// <summary>Exercise both sides of the real PR bridge without an Azure connection.</summary>
public sealed class PublishedHistoryTests : IReviewModule, IReviewStrategy, IDisposable
{
    private const string Url = "https://dev.azure.com/contoso/App/_git/Orders/pullrequest/42";
    private readonly string _directory = Directory.CreateTempSubdirectory().FullName;
    private Subject _subject = null!;
    private long _revision;
    public string Name => "pr";
    public void Dispose() => Directory.Delete(_directory, true);
    public Task<Subject> CaptureAsync(ReviewTarget target, CancellationToken ct) => Task.FromResult(_subject);
    public Task<ReviewReport> ReviewAsync(ReviewContext context, CancellationToken ct)
    {
        var concern = new Concern("Orders", "Empty list", "Incorrect branch", "Unexpected error", "Check empty", Severity.Medium,
            "correctness", new("x.cs", 1, 1, "right"), ["p1"]);
        return Task.FromResult(new ReviewReport(context.Header.Id, context.Header.Reviewer, _subject.Version, _subject.Snapshot,
            "concerns", "Review", new("intent", []), [new("p1", CoverageState.Reviewed)], [],
            [new("f1", concern, FindingState.Confirmed, "observed", .9, [], [])], [new("f1", "Check empty")], [], _revision));
    }

    [Fact]
    public async Task PublishedIdentitySurvivesEditsResolutionAndASecondIteration()
    {
        var config = new PowerReviewConfig { DataDir = _directory };
        var store = new SessionStore(config);
        var runs = new RunStore(Path.Combine(_directory, "runs"));
        using var publisher = new PullRequestModule(config, runs: runs);
        var id = ReviewSession.ComputeId(ProviderType.AzDo, "contoso", "App", "Orders", 42);
        var s = new ReviewSession { Id = id, Provider = new() { Type = ProviderType.AzDo, Organization = "contoso", Project = "App", Repository = "Orders" },
            PullRequest = new() { Url = Url, Id = 42 }, Files = [new() { Path = "x.cs" }],
            Iteration = new() { Id = 1, SourceCommit = new string('a', 40), TargetCommit = new string('b', 40), CommonCommit = new string('b', 40) } };
        store.Save(s);
        async Task<Subject> Pin()
        {
            var snapshot = await publisher.Reviews.PrepareReviewSnapshotAsync(Url);
            return new(snapshot.Comparison, snapshot.Id, "orders", "", [], [], new()
            {
                ["workspace"] = "default", ["url"] = Url, ["resource"] = id, ["source"] = snapshot.Iteration.SourceCommit!
            });
        }
        _subject = await Pin();
        _revision = s.Revision;
        var settings = new HarnessOptions("team", new(), new(), "config");
        var harness = new ReviewHarness(runs, settings, [this], this, new Dictionary<string, IAgentRuntime>(), publisher: publisher);
        var request = new ReviewRequest(new("pr", Url), Delivery: DeliveryMode.Drafts);
        var report = await harness.Start(request).Completion;
        var draftId = Assert.Single(report.Receipt!.DraftIds);
        runs.Open(report.RunId).Rate("f1", RatingKind.Useful);
        s = store.Load(id)!;
        var op = s.DraftOperations[draftId];
        op.Body = "Edited before approval";
        op.Status = DraftStatus.Submitted;
        op.PublishedThreadId = 365;
        op.PublishedCommentId = 5;
        s.Threads.Items.Add(new() { Id = 365, Status = ThreadStatus.WontFix,
            Comments = [new() { Id = 5, Body = op.Body }, new() { Id = 7, Body = "Not needed." }] });
        s.Iteration.Id++;
        s.Iteration.SourceCommit = new string('c', 40);
        store.Save(s);
        var next = await Pin();
        var header = new RunHeader("next", DateTimeOffset.UtcNow.AddSeconds(1), request, "team", "config");
        var history = await publisher.HistoryAsync(header, next, s.Revision, default);
        var old = Assert.Single(history.Findings);
        Assert.Equal(RatingKind.Useful, old.Rating?.Rating);
        Assert.True(old.Revisit);
        Assert.Equal("WontFix", old.Feedback!.ThreadState);
        Assert.True(old.Feedback.CanReopen);
        Assert.False(old.Feedback.CanReply);
        Assert.Equal("Not needed.", old.Feedback.Conversation.Last().Body);
        Assert.Equal("Edited before approval", old.Feedback.Body);
        Assert.Empty((await publisher.HistoryAsync(header with { Reviewer = "other" }, next, s.Revision, default)).Findings);
        Assert.Empty((await publisher.HistoryAsync(header with { Request = request with { Independent = true } }, next, s.Revision, default)).Findings);
        var proposal = report with
        {
            RunId = header.Id, Version = next.Version, Snapshot = next.Snapshot, DiscussionRevision = s.Revision, Findings = [], Receipt = null,
            Drafts = [new(old.Key, "Still reproduced", "thread:365", true, old.Key)],
            FollowUps = [new(old.Key, "Orders", null, FollowUpOutcome.StillApplies, FollowUpAction.Reopen,
                "Evidence", .96, ["p1"], "thread:365", "WontFix", "Still reproduced", [])]
        };
        var saved = await publisher.DeliverAsync(next, proposal, DeliveryMode.Drafts, default);
        s = store.Load(id)!;
        var proposed = s.DraftOperations[Assert.Single(saved.DraftIds)];
        Assert.Equal(DraftOperationType.ThreadStatusChange, proposed.OperationType);
        Assert.Equal(DraftStatus.Draft, proposed.Status);
        Assert.Equal(ThreadStatus.WontFix, s.Threads.Items[0].Status);
        Assert.Equal(ThreadStatus.Active, proposed.ToThreadStatus);
        var later = await publisher.HistoryAsync(header, next, s.Revision, default);
        Assert.False(Assert.Single(later.Findings).Feedback!.CanReopen);
    }
}

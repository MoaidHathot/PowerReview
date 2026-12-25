using System.Text.Json;
using PowerReviewer.Strategies;

namespace PowerReviewer.Tests;

public sealed class ContinuityTests : IAgentRuntime, IReviewHistorySource, IReviewPublisher, IReviewModule, IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory().FullName;
    private readonly Location _where = new("Orders.cs", 1, 1, "right");
    private string _status = "Fixed";
    private bool _canAct = true;
    private FollowUpAction _request = FollowUpAction.Reopen;
    private bool _cite = true;
    public string Name => "fixture";
    public void Dispose() => Directory.Delete(_dir, true);
    public Task<Subject> CaptureAsync(ReviewTarget target, CancellationToken ct) => Task.FromResult(new Subject(
        "version", "snapshot", "test", "", [new("p1", _where, "return seconds;")], [], []));

    public Task<ReviewHistory> HistoryAsync(RunHeader header, Subject subject, long revision, CancellationToken ct)
    {
        var issue = new Concern("Clock", "Orders", "Seconds", "Expire early", "Use milliseconds", Severity.Medium, "contract", _where, [], null);
        var old = new PriorFinding("r0:f1", "r0", "f1", issue, FindingState.Confirmed, false, "shifted", _where,
            new("d", "Submitted", "Original", null, "thread:14", "31", _status, [new("32", "Author", "Addressed", null, false)], [],
                _canAct && _status == "Active", _canAct && _status != "Active"), [], true, true);
        return Task.FromResult(new ReviewHistory([new("r0", "before", "s", "concerns", "Review", DateTimeOffset.UtcNow, "1")], [old]));
    }

    public Task<Discussions> DiscussionsAsync(Subject subject, CancellationToken ct) => Task.FromResult(new Discussions(42, []));
    public Task<DeliveryReceipt> DeliverAsync(Subject subject, ReviewReport report, DeliveryMode mode, CancellationToken ct) => throw new InvalidOperationException();

    public Task<AgentResponse> ExecuteAsync(AgentAssignment a, CancellationToken ct)
    {
        if (a.Role != "followup") return Task.FromResult(new AgentResponse(ReviewJson.Write(new Inspection("checked", ["p1"], []))));
        using var input = JsonDocument.Parse(a.Input);
        var issue = Assert.Single(input.RootElement.GetProperty("issues").EnumerateArray());
        Assert.Equal(_status, issue.GetProperty("feedback").Required("thread_state"));
        Assert.Contains("Addressed", a.Input);
        return Task.FromResult(new AgentResponse(ReviewJson.Write(new FollowUpChecks([new(FollowUpOutcome.StillApplies, _request,
            "The current line still returns seconds.", .98, [_cite ? "p1: Orders.cs:1" : "old-part"], Message: "The new code still returns seconds.",
            Issue: issue.GetProperty("issue").GetInt32())]))));
    }

    private Task<ReviewReport> Review() => new ReviewHarness(new(_dir), new("test", new(), new(), "test"), [this], new VerifiedReview(),
        new Dictionary<string, IAgentRuntime> { ["copilot"] = this }, publisher: this).Start(new(new(Name, "resource"))).Completion;

    [Theory]
    [InlineData("Fixed", FollowUpAction.Reopen)]
    [InlineData("ByDesign", FollowUpAction.Reopen)]
    [InlineData("Active", FollowUpAction.Reply)]
    public async Task SeparatesObservedThreadStatusFromCurrentJudgment(string state, FollowUpAction action)
    {
        _status = state;
        _request = action;
        var report = await Review();
        var follow = Assert.Single(report.FollowUps!);
        Assert.Equal(FollowUpOutcome.StillApplies, follow.Outcome);
        Assert.Equal(["p1"],follow.Evidence);
        Assert.Equal(state, follow.ThreadState);
        var draft = Assert.Single(report.Drafts);
        Assert.Equal("thread:14", draft.ReplyTo);
        Assert.Equal(action == FollowUpAction.Reopen, draft.Reopen);
        _canAct = false;
        Assert.Empty((await Review()).Drafts);
        _canAct = true;
        _cite = false;
        var uncertain = await Review();
        Assert.Empty(uncertain.Drafts);
        Assert.Equal(FollowUpOutcome.NeedsHuman, Assert.Single(uncertain.FollowUps!).Outcome);
    }
}

using System.Collections.Concurrent;
using System.Text.Json;
using PowerReviewer.Strategies;

namespace PowerReviewer.Tests;

/// <summary>Rechecking earlier work adds to a review that is already complete. It has to
/// stay proportionate, and it must never cost the review itself.</summary>
public sealed class FollowUpTests : IAgentRuntime, IReviewHistorySource, IReviewPublisher, IReviewModule, IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory().FullName;
    private readonly ConcurrentQueue<string> _inputs = new();
    private readonly List<PriorFinding> _history = [];
    private PersonalThread[] _threads = [];
    private bool _stuck;
    private int _running, _together;
    public string Name => "fixture";
    public void Dispose() => Directory.Delete(_dir, true);

    public Task<Subject> CaptureAsync(ReviewTarget target, CancellationToken ct) => Task.FromResult(new Subject("version", "snapshot", "test", "",
        [new("p1", new("Orders.cs", 1, 200, "right"), "return seconds;"), new("p2", new("Other.cs", 1, 200, "right"), "return minutes;")], [], []));
    public Task<ReviewHistory> HistoryAsync(RunHeader header, Subject subject, long revision, CancellationToken ct) => Task.FromResult(
        new ReviewHistory([new("r0", "before", "s", "concerns", "Review", DateTimeOffset.UtcNow, "1")], _history.ToArray()));
    public Task<Discussions> DiscussionsAsync(Subject subject, CancellationToken ct) => Task.FromResult(new Discussions(42, [], _threads));
    public Task<DeliveryReceipt> DeliverAsync(Subject subject, ReviewReport report, DeliveryMode mode, CancellationToken ct) =>
        Task.FromResult(new DeliveryReceipt(report.Drafts.Select(d => "draft:" + d.Finding).ToArray(), "assessment"));

    public async Task<AgentResponse> ExecuteAsync(AgentAssignment a, CancellationToken ct)
    {
        if (a.Role == "planner") return new(ReviewJson.Write(new ReviewPlan("Check the clock", [])));
        if (a.Role == "verifier") return new(ReviewJson.Write(new Verification(FindingState.Confirmed, "Reproduced", .95, ["p1"])));
        if (a.Role != "followup") return new(ReviewJson.Write(new Inspection("checked", ["p1", "p2"], a.Role != "whole" ? [] :
            [new("Clock", "New orders", "Seconds", "Expire early", "Use milliseconds", Severity.High, "contract", new("Orders.cs", 9, 9, "right"), ["p1"])])));
        if (_stuck) await Task.Delay(Timeout.Infinite, ct);
        _inputs.Enqueue(a.Input);
        int now = Interlocked.Increment(ref _running);
        for (int seen = _together; now > seen; seen = _together) Interlocked.CompareExchange(ref _together, now, seen);
        await Task.Delay(120, ct);
        Interlocked.Decrement(ref _running);
        using var input = JsonDocument.Parse(a.Input);
        // Answer out of order. Each verdict must still reach the issue it is about.
        return new(ReviewJson.Write(new FollowUpChecks(input.RootElement.GetProperty("issues").EnumerateArray().Reverse().Select(issue =>
        {
            var concern = issue.GetProperty("concern");
            var part = concern.GetProperty("location").Required("resource") == "Orders.cs" ? "p1" : "p2";
            return new FollowUpCheck(FollowUpOutcome.StillApplies, FollowUpAction.None, "About " + concern.Required("title"), .9, [part],
                Issue: issue.GetProperty("issue").GetInt32());
        }).ToArray())));
    }

    private PriorFinding Add(string title, int line, FindingState state = FindingState.Confirmed, string file = "Orders.cs",
        string? feedback = null, string? thread = null, string? last = null, RatingKind? rating = null)
    {
        var where = new Location(file, line, line, "right");
        var item = new PriorFinding("r0:" + title, "r0", title, new(title, "New orders", "Seconds", "Expire early", "Use milliseconds", Severity.Medium,
            "contract", where, []), state, false, "unchanged", where, feedback == null ? null : new("d-" + title, feedback, "Original", null, thread, null,
            thread == null ? null : "Active", [], [], thread != null, false), [], true, true, last, null,
            rating == null ? null : new(title, rating.Value, null, null, DateTimeOffset.UtcNow));
        _history.Add(item);
        return item;
    }

    private async Task<(ReviewReport Report, ReviewRun Run)> Review(Budget? budget = null)
    {
        var harness = new ReviewHarness(new(_dir), new("test", budget ?? new(), new(), "test"), [this], new VerifiedReview(),
            new Dictionary<string, IAgentRuntime> { ["copilot"] = this }, publisher: this);
        var report = await harness.Start(new(new(Name, "resource"), Delivery: DeliveryMode.Drafts)).Completion;
        return (report, harness.Open(report.RunId));
    }

    [Fact]
    public async Task OnlyEarlierWorkThatStillMattersIsRecheckedAndAgentsShareIt()
    {
        var expected = new List<PriorFinding>();
        for (int i = 0; i < 14; i++)
        {
            // Unconfirmed leads never left the earlier report.
            Add($"lead {i}", 5 + i, i % 5 == 0 ? FindingState.Question : FindingState.Lead);
            expected.Add(Add($"issue {i}", 100 - i, feedback: i % 2 == 0 ? "Outdated" : null));
        }
        Add("turned down", 20, feedback: "Deleted");
        Add("not a problem", 21, feedback: "Outdated", rating: RatingKind.Incorrect);
        Add("fixed before", 22, last: "Addressed");
        expected.Add(Add("fixed but still open in Azure", 23, feedback: "Submitted", thread: "thread:7", last: "Addressed"));
        for (int i = 0; i < 4; i++) expected.Add(Add($"other {i}", 10 + i, file: "Other.cs"));

        var (report, run) = await Review();
        Assert.Equal(expected.Select(p => p.Key), report.FollowUps!.Select(f => f.Previous));
        Assert.All(report.FollowUps!, f => Assert.Equal(("About " + f.Title, FollowUpOutcome.StillApplies), (f.Reason, f.Outcome)));
        Assert.Equal(4, _inputs.Count);
        Assert.InRange(_together, 2, new Budget().Parallelism);
        Assert.All(_inputs, i => { Assert.DoesNotContain("lead ", i); Assert.False(i.Contains("issue 1") && i.Contains("other ")); });
        Assert.Empty(report.Limitations);
        Assert.Contains(run.Events(), e => e.Kind == "revisiting" && e.Step == $"19 of {_history.Count} earlier findings");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AVerifiedReviewIsDeliveredEvenIfRecheckingEarlierWorkNeverFinishes(bool discussions)
    {
        _stuck = true;
        for (int i = 0; i < 20; i++) Add($"issue {i}", i + 1);
        if (discussions) _threads = [new(7, new("Orders.cs", 3, 3, "right"), 1, "Active", true, "v", [new(1, "Me", true, "Check the unit.", "", false)], false)];
        // A tenth of this is all the report gets, so leave room for a busy computer.
        var limit = TimeSpan.FromSeconds(9);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var (report, run) = await Review(new(Seconds: (int)limit.TotalSeconds));
        Assert.True(clock.Elapsed < limit, $"Finished after {clock.Elapsed}");
        Assert.Equal(FindingState.Confirmed, Assert.Single(report.Findings).State);
        Assert.Equal("draft:f1", Assert.Single(report.Receipt!.DraftIds));
        Assert.Contains(report.Limitations, l => l.StartsWith("followup: 20 of 20 earlier findings not rechecked. Time limit"));
        Assert.Equal(20, report.FollowUps!.Length);
        Assert.All(report.FollowUps, f => Assert.Equal((FollowUpOutcome.NeedsHuman, "Reassessment incomplete."), (f.Outcome, f.Reason)));
        if (discussions) Assert.Equal("incomplete", Assert.Single(report.ThreadReviews!).EvidenceIssue);
        Assert.DoesNotContain(run.Events(), e => e.Kind is "timed_out" or "retry_without_tools");
        Assert.Equal("completed", run.Status.Latest?.Kind);
    }
}

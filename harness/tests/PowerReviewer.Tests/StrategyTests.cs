using System.Collections.Concurrent;
using System.Text.Json;
using PowerReviewer.Strategies;

namespace PowerReviewer.Tests;

public sealed class StrategyTests : IDisposable, IReviewModule, IAgentRuntime, IReviewPublisher, IContextProvider
{
    public string Name => "changes";
    private readonly string _root = Directory.CreateTempSubdirectory().FullName;
    private readonly ConcurrentQueue<AgentAssignment> _calls = new();
    private bool _missing, _peer, _private, _delegate, _readPart, _markdown, _recover, _subset, _timeout;
    private FindingState _decision = FindingState.Confirmed;
    private string _citation = "order";
    private bool _selectSpecialists;
    private readonly Location _anchor = new("Orders.cs", 5, 5, "right");
    public void Dispose() => Directory.Delete(_root, true);
    public Task<Subject> CaptureAsync(ReviewTarget target, CancellationToken ct) => Task.FromResult(new Subject(
        "v42", "s1", "Order expiry", "Verify the order expiry contract.", [
            new("order", _anchor, "expires = OrderClock.Now + 60;"),
            new("api", new("Contracts.fs", 9, 10, "right"), "OrderClock.Now returns Unix seconds. Expiry uses milliseconds."),
            new("docs", new(_markdown ? "other.md" : "other.txt", 501, 501, "right"), "Independent change.")
        ], [new("private", "company:standards", "Private implementation")], new() { ["provider"] = "AzDo", ["kind"] = "pr" }));

    public Task<IReadOnlyList<ReviewTool>> ToolsAsync(string runId, Subject subject, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<ReviewTool>>([new("source_read", "read", (args, _) =>
        {
            var lines = Enumerable.Range(args.GetProperty("offset").GetInt32(), args.GetProperty("limit").GetInt32())
                .Select(n => $"line {n} " + new string('x', 260));
            return Task.FromResult(new ToolResult("other.md", ReviewJson.Write(new { content = string.Join('\n', lines) })));
        })]);

    public async Task<AgentResponse> ExecuteAsync(AgentAssignment assignment, CancellationToken ct)
    {
        _calls.Enqueue(assignment);
        if (_timeout && assignment.Role == "whole" && assignment.Tools.Length > 0) throw new TimeoutException();
        object result;
        switch (assignment.Role)
        {
            case "planner":
                if (_selectSpecialists)
                {
                    Assert.Contains("performance", assignment.Input);
                    result = new ReviewPlan("Investigate different risks", [new("Latency", ["api"], "performance"),
                        new("Throughput", ["api"], "performance"), new("Compatibility", ["api"], "contracts")]);
                    break;
                }
                // Deliberately omit docs and supply a nonexistent unit and an unapproved role.
                result = new ReviewPlan("Contract change", [new("Order expiry", ["api", "order", "fake"], "arbitrary")]);
                break;
            case "verifier":
                if (_readPart)
                    await assignment.Tools.Single(t => t.Name == "part_read").Call(JsonSerializer.SerializeToElement(new { id = "docs" }), ct);
                if (_private)
                    await assignment.Tools.Single(t => t.Name == "context_read").Call(JsonSerializer.SerializeToElement(new { name = "private" }), ct);
                result = new Verification(_decision, "Seconds vs milliseconds", .92, [_citation]);
                break;
            case "reconciler":
                result = assignment.Id switch
                {
                    "consolidate" => new Links([new("f2", "f1", "covered_by", "The broader fix covers the narrow case.")]),
                    "reconcile" when _subset => new Links([new("whole:1", "slice-1:1", "related_to", "Different scope")]),
                    "reconcile" => new Links([new("whole:1", "slice-1:1", "corroborates", "Same root cause.")]),
                    _ => new Links([new("f1", "thread:17", "already_discussed", "Same contract mismatch.")])
                };
                break;
            case "editor":
                result = new Prose("Guaranteed 2000000x faster!");
                break;
            default:
            {
                using var input = JsonDocument.Parse(assignment.Input);
                var ids = input.RootElement.GetProperty("parts").EnumerateArray().Select(p => p.Required("id")).ToArray();
                bool reports = assignment.Role != "integrator" && ids.Contains("order") && ids.Contains("api");
                var skip = _missing && (!_recover || assignment.Role != "coverage");
                result = new Inspection("Checked", skip ? ids.Except(["docs"]).ToArray() : ids, reports ?
                    [new("Unit error", "At checkout,", assignment.Role == "whole" ? "expiry is in seconds." : "the units disagree.",
                        "Orders expire immediately.", "Convert using 1000.", Severity.High, "contract", _anchor, ["order", "api"],
                        "expires = (OrderClock.Now + 60) * 1000;")] : [], _delegate ?
                        [new("Confirm source", ["api"], "extra"), new("Unauthorized", ["order"], "forbidden")] : null);
                break;
            }
        }
        return new(ReviewJson.Write(result));
    }

    [Fact]
    public async Task PlannerCanSelectMultipleSpecialistsWithoutForcingEveryAvailableRole()
    {
        _selectSpecialists = true;
        var options = new StrategySettings(PlannerSpecialists: [new("performance", "Check costs"),
            new("contracts", "Check API"), new("optional", "Check extras")]);
        var harness = new ReviewHarness(new(_root), new("agent", new(), new(), "source"), [this],
            new VerifiedReview(options), new Dictionary<string, IAgentRuntime> { ["copilot"] = this });
        var handle = harness.Start(new(new(Name, "target")));
        var report = await handle.Completion;
        var latency = Assert.Single(report.Plan.Slices, s => s.Role == "performance");
        Assert.Contains("Throughput", latency.Topic);
        Assert.Contains(_calls, c => c.Role == "contracts");
        Assert.DoesNotContain(_calls, c => c.Role == "optional");
        Assert.Equal(report.Plan.Slices.Length, harness.Open(handle.Id).Plan!.Slices.Length);
    }

    public Task<Discussions> DiscussionsAsync(Subject subject, CancellationToken ct) => Task.FromResult(new Discussions(1,
        _peer ? [new("thread:17", _anchor, "Seconds used here instead of milliseconds.", "Active", true)] : []));
    public Task<DeliveryReceipt> DeliverAsync(Subject subject, ReviewReport report, DeliveryMode mode, CancellationToken ct) =>
        throw new InvalidOperationException("A report-only run must not deliver.");

    private ReviewHarness Harness(PlanningMode planning = PlanningMode.Adaptive) => new(new(_root),
        new("fixture", new(), new(), "version"), [this], new VerifiedReview(new(Planning: planning,
            Editorial: [new("editor", "Concise")])), new Dictionary<string, IAgentRuntime> { ["copilot"] = this }, publisher: this);
    private static readonly ReviewRequest Request = new(new("changes", "fixture"));

    [Fact]
    public async Task WholeAndCrossFilePassesCoexistRecoverOmissionsAndConsolidateBeforeRendering()
    {
        var harness = Harness();
        var report = await harness.Start(Request).Completion;
        Assert.Equal(2, report.Observations.Length);
        Assert.Equal(2, report.Plan.Slices.Length);
        Assert.Contains(report.Plan.Slices, s => s.Parts.SequenceEqual(["api", "order"]));
        Assert.DoesNotContain(_calls, c => c.Role == "arbitrary");
        Assert.Contains(_calls, c => c.Role == "integrator");
        Assert.All(report.Coverage, c => Assert.Equal(CoverageState.Reviewed, c.State));
        Assert.Single(report.Findings);
        var comment = Assert.Single(report.Drafts);
        Assert.Contains("```suggestion", comment.Body);
        Assert.DoesNotContain("2000000x", comment.Body);
        Assert.Single(_calls, c => c.Role == "verifier");
        _calls.Clear();
        var rerender = await harness.Start(Request with { Parent = report.RunId, From = ReplayStage.Render }).Completion;
        Assert.Equal(comment, Assert.Single(rerender.Drafts));
        Assert.Equal("editor", Assert.Single(_calls).Role);
        _decision = FindingState.Dismissed;
        var newCheck = await harness.Start(Request with { Parent = report.RunId, From = ReplayStage.Verify }).Completion;
        Assert.Empty(newCheck.Drafts);
        Assert.Equal(FindingState.Dismissed, Assert.Single(newCheck.Findings).State);
        Assert.DoesNotContain(_calls, c => c.Role == "investigator");
    }

    [Fact]
    public async Task DelegationUsesAllowedRolesBoundedDepthAndOneWorkerWithoutDeadlocking()
    {
        _delegate = true;
        var harness = new ReviewHarness(new(_root), new("nested", new(Parallelism: 1, MaxDelegationDepth: 1),
            new() { ["default"] = new(DelegateTo: ["extra"]) }, "profile"), [this], new VerifiedReview(),
            new Dictionary<string, IAgentRuntime> { ["copilot"] = this });
        var result = await harness.Start(Request).Completion.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal("whole", Assert.Single(result.Plan.Slices, s => s.Role == "extra").Parent);
        Assert.Single(_calls, a => a.Role == "extra");
        Assert.DoesNotContain(_calls, a => a.Role == "forbidden");
    }

    [Fact]
    public async Task TimeoutRecoveryDoesNotReissueToolsOrSilentlyCountUnacknowledgedInputs()
    {
        _timeout = _missing = true;
        var report = await Harness(PlanningMode.WholeOnly).Start(Request).Completion;
        Assert.Equal(1, report.Usage!.RecoveredWithoutTools);
        Assert.Empty(_calls.Last(c => c.Role == "whole").Tools);
        Assert.Contains(report.Coverage, p => p.Part == "docs" && p.State == CoverageState.Outstanding);
        Assert.Contains("incomplete", report.Summary);
    }

    [Fact]
    public async Task RecoveryReassignsOnlyUnacknowledgedPartsAndRequiresAcknowledgment()
    {
        _missing = _recover = true;
        var report = await Harness().Start(Request).Completion;
        var retry = Assert.Single(report.Plan.Slices, s => s.Role == "coverage");
        Assert.Equal("docs", Assert.Single(retry.Parts));
        Assert.All(report.Coverage, p => Assert.Equal(CoverageState.Reviewed, p.State));
        Assert.Single(_calls, a => a.Role == "coverage");
    }

    [Fact]
    public async Task NarrowerConcernKeepsItsVerificationButDoesNotProduceDuplicatedProse()
    {
        _subset = true;
        var result = await Harness().Start(Request).Completion;
        Assert.Equal(2, result.Findings.Length);
        Assert.All(result.Findings, f => Assert.Equal(FindingState.Confirmed, f.State));
        Assert.Equal("f1", Assert.Single(result.Drafts).Finding);
        Assert.Contains(result.Findings[1].Relations, r => r.Kind == "covered_by" && r.Target == "f1");
    }

    [Fact]
    public async Task LongMarkdownUsesBoundedValidContextAroundTheHunk()
    {
        _markdown = true;
        var report = await Harness().Start(Request).Completion;
        Assert.Empty(report.Limitations);
        var request = Assert.Single(_calls, c => c.Role == "article");
        using var input = JsonDocument.Parse(request.Input);
        Assert.Contains("line 501 ", input.RootElement.GetProperty("related")[0].GetProperty("text").GetString());
    }

    [Fact]
    public async Task CitationOfAPartRequiresACorrespondingRead()
    {
        _citation = "docs";
        var unread = await Harness().Start(Request).Completion;
        Assert.Equal(FindingState.Lead, Assert.Single(unread.Findings).State);
        _readPart = true;
        var read = await Harness().Start(Request).Completion;
        var finding = Assert.Single(read.Findings);
        Assert.Equal(FindingState.Confirmed, finding.State);
        Assert.Contains("docs", finding.Concern.Evidence);
    }

    [Fact]
    public async Task IndependentRunDoesNotReadDiscussionsOrAllowDelivery()
    {
        _peer = true;
        var harness = Harness();
        var report = await harness.Start(Request with { Independent = true }).Completion;
        Assert.Null(report.DiscussionRevision);
        Assert.Single(report.Drafts);
        Assert.Null(report.Receipt);
        Assert.DoesNotContain(_calls, c => c.Id.StartsWith("discussions:"));
        Assert.Throws<ArgumentException>(() => harness.Start(Request with { Independent = true, Delivery = DeliveryMode.Drafts }));
    }

    [Fact]
    public async Task PrivateEvidenceAndPriorFeedbackAreRetainedWithoutRedrafting()
    {
        _private = true;
        var report = await Harness().Start(Request).Completion;
        Assert.True(Assert.Single(report.Findings).Private);
        Assert.Empty(report.Drafts);
        _private = false;
        _peer = true;
        var peer = await Harness().Start(Request).Completion;
        Assert.Contains(Assert.Single(peer.Findings).Relations, x => x.Target == "thread:17");
        Assert.Empty(peer.Drafts);
        Assert.Equal("concerns", peer.Conclusion);
    }

    [Fact]
    public async Task UnknownCitationsCannotPromoteFindingsAndUnexaminedWorkIsReported()
    {
        _missing = true;
        _citation = "invented-id";
        var report = await Harness(PlanningMode.Related).Start(Request).Completion;
        Assert.Contains(report.Plan.Slices, s => s.Parts.Contains("api") && s.Parts.Contains("order"));
        Assert.Single(report.Coverage, c => c.State == CoverageState.Outstanding);
        Assert.Equal(FindingState.Lead, Assert.Single(report.Findings).State);
        Assert.Empty(report.Drafts);
        Assert.Equal("incomplete", report.Conclusion);
    }
}

using System.Text.Json;
using PowerReview.Harness.Articles;

namespace PowerReviewer.Tests;

public sealed class ExecutionTests : IDisposable
{
    private readonly string _temp = Directory.CreateTempSubdirectory().FullName;
    public void Dispose() => Directory.Delete(_temp, true);

    private sealed class ParallelProbe(int slots, int seconds) : IReviewStrategy, IAgentRuntime
    {
        private readonly TaskCompletionSource _full = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _started;

        public async Task<AgentResponse> ExecuteAsync(AgentAssignment assignment, CancellationToken ct)
        {
            Assert.Equal(TimeSpan.FromSeconds(seconds), assignment.Timeout);
            if (Interlocked.Increment(ref _started) == slots) _full.SetResult();
            await _release.Task.WaitAsync(ct);
            return new("true");
        }

        public async Task<ReviewReport> ReviewAsync(ReviewContext c, CancellationToken ct)
        {
            var work = Enumerable.Range(1, slots + 1)
                .Select(i => c.AskAsync<bool>($"slice-{i}", "investigator", "Inspect", new { i }, ct)).ToArray();
            try
            {
                // No worker can finish until all available slots have actually run.
                await _full.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
                Assert.Equal(slots, Volatile.Read(ref _started));
                Assert.Equal(slots, c.Run.Status.Progress.Active.Length);
            }
            finally { _release.TrySetResult(); }
            await Task.WhenAll(work);
            Assert.Equal(slots + 1, _started);
            return new(c.Header.Id, c.Options.Reviewer, c.Subject.Version, c.Subject.Snapshot, "ok", "parallel", new("check", []), [], [], [], [], []);
        }
    }

    [Theory]
    [InlineData(3, 2400)]
    [InlineData(2, 15)]
    public async Task IndependentAssignmentsOverlapUpToTheConfiguredLimit(int slots, int seconds)
    {
        var probe = new ParallelProbe(slots, seconds);
        var path = Path.Combine(_temp, "parallel.md");
        await File.WriteAllTextAsync(path, "Parallel review");
        var options = new HarnessOptions("test", new(Parallelism: slots, AgentSeconds: seconds), new(), "parallel");
        var harness = new ReviewHarness(new(_temp), options, [new ArticleModule()], probe,
            new Dictionary<string, IAgentRuntime> { ["copilot"] = probe });
        var report = await harness.Start(new(new("article", path))).Completion;
        Assert.Equal(slots + 1, report.Usage!.AgentCalls);
    }

    private sealed class FairUse : IReviewStrategy, IAgentRuntime
    {
        public async Task<AgentResponse> ExecuteAsync(AgentAssignment assignment, CancellationToken ct)
        {
            var tool = Assert.Single(assignment.Tools);
            var input = JsonSerializer.SerializeToElement(new { });
            await tool.Call(input, ct);
            await Assert.ThrowsAsync<ReviewLimitException>(() => tool.Call(input, ct));
            return new("true");
        }

        public async Task<ReviewReport> ReviewAsync(ReviewContext c, CancellationToken ct)
        {
            await c.AskAsync<bool>("slice-1", "reader", "read", new { }, ct);
            await c.AskAsync<bool>("verify:f1", "reader", "verify", new { }, ct);
            return new(c.Header.Id, c.Options.Reviewer, c.Subject.Version, c.Subject.Snapshot, "ok", "test", new("check", []), [], [], [], [], []);
        }
    }

    [Fact]
    public async Task FirstAssignmentCannotSpendSecondAssignmentsAllowance()
    {
        var strategy = new FairUse();
        var path = Path.Combine(_temp, "one.md");
        await File.WriteAllTextAsync(path, "Test case");
        var harness = new ReviewHarness(new(_temp), new("reader", new(MaxTools: 2, MaxToolsPerAgent: 1),
            new() { ["reader"] = new(Tools: ["context_list"]) }, "config"), [new ArticleModule()], strategy,
            new Dictionary<string, IAgentRuntime> { ["copilot"] = strategy });
        var report = await harness.Start(new(new("article", path))).Completion;
        var status = harness.Open(report.RunId).Status;
        Assert.Equal(2, status.Progress.ToolCalls);
        Assert.Equal(1, status.Progress.PlannedSlices);
        Assert.Equal(1, status.Progress.CompletedSlices);
        Assert.Empty(status.Progress.Active);
    }

    private sealed class Runtime : IAgentRuntime
    {
        public int Calls;
        public async Task<AgentResponse> ExecuteAsync(AgentAssignment request, CancellationToken ct)
        {
            Interlocked.Increment(ref Calls);
            var tool = Assert.Single(request.Tools);
            Assert.Equal("measure", tool.Name);
            var args = JsonSerializer.SerializeToElement(new { sample = 1, environment = "test" });
            var same = JsonSerializer.SerializeToElement(new { environment = "test", sample = 1 });
            var pair = await Task.WhenAll(tool.Call(args, ct), tool.Call(same, ct));
            Assert.Equal(pair[0], pair[1]);
            return new("true", 10, 2);
        }
    }

    private sealed class Strategy : IReviewStrategy, IContextProvider, IReviewPublisher
    {
        public int Measured;
        public bool Block = true;
        public int Reviews;
        public int Deliveries;
        public bool Conflict;

        public Task<Discussions> DiscussionsAsync(Subject subject, CancellationToken ct) =>
            Task.FromResult(new Discussions(1, []));

        public Task<DeliveryReceipt> DeliverAsync(Subject subject, ReviewReport report, DeliveryMode mode, CancellationToken ct)
        {
            if (++Deliveries == 1)
            {
                if (Conflict) throw new FeedbackChangedException("New feedback", new IOException());
                throw new IOException("Lost response");
            }
            return Task.FromResult(new DeliveryReceipt([], report.RunId));
        }
        public TaskCompletionSource Reached = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<IReadOnlyList<ReviewTool>> ToolsAsync(string runId, Subject subject, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<ReviewTool>>([new("measure", "Measure", async (_, token) =>
            {
                Interlocked.Increment(ref Measured);
                await Task.Yield();
                return new("test", "private result", Private: true);
            }, Experiment: true, Roles: ["test"])]);

        public async Task<ReviewReport> ReviewAsync(ReviewContext c, CancellationToken ct)
        {
            Reviews++;
            var result = await c.AskAsync<bool>("agent1", "test", "test", c.Subject, ct);
            Assert.True(result.Private);
            Reached.TrySetResult();
            if (Block) await Task.Delay(Timeout.Infinite, ct);
            return new(c.Header.Id, c.Options.Reviewer, c.Subject.Version, c.Subject.Snapshot, "ok", "test", new("check", []), [], [], [], [], []);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ResumeReconcilesOnlyKnownConflictsAndRetriesUncertainPayloadExactly(bool conflict)
    {
        var runtime = new Runtime();
        var strategy = new Strategy { Block = false, Conflict = conflict };
        var article = Path.Combine(_temp, "contract.md");
        await File.WriteAllTextAsync(article, "# Example");
        var harness = new ReviewHarness(new(_temp), new("reader", new(), new() { ["test"] = new(Tools: ["measure"]) }, "config1"),
            [new ArticleModule()], strategy, new Dictionary<string, IAgentRuntime> { ["copilot"] = runtime }, [strategy], strategy);
        var run = harness.Start(new(new("article", article), Delivery: DeliveryMode.Assessment));
        if (conflict) await Assert.ThrowsAsync<FeedbackChangedException>(() => run.Completion);
        else await Assert.ThrowsAsync<IOException>(() => run.Completion);
        var saved = await harness.ResumeAsync(run.Id);
        Assert.Equal(run.Id, saved.Receipt?.AssessmentId);
        Assert.Equal(conflict ? 2 : 1, strategy.Reviews);
        Assert.Equal(1, runtime.Calls);
        Assert.Equal(2, strategy.Deliveries);
    }

    [Fact]
    public async Task WallClockDeadlineIsDistinctFromOperatorCancellation()
    {
        var runtime = new Runtime();
        var strategy = new Strategy();
        var path = Path.Combine(_temp, "deadline.md");
        await File.WriteAllTextAsync(path, "# Example");
        var harness = new ReviewHarness(new(_temp), new("reader", new(Seconds: 1), new() { ["test"] = new(Tools: ["measure"]) }, "deadline"),
            [new ArticleModule()], strategy, new Dictionary<string, IAgentRuntime> { ["copilot"] = runtime }, [strategy]);
        var handle = harness.Start(new(new("article", path)));
        await Assert.ThrowsAsync<ReviewDeadlineException>(() => handle.Completion);
        var run = harness.Open(handle.Id);
        Assert.Equal("timed_out", run.Status.Latest?.Kind);
        Assert.False(run.Completed);
        Assert.DoesNotContain(run.Events(), e => e.Kind == "cancelled");
    }

    [Fact]
    public async Task CancelResumeAndReplayUsePinnedContentAndDoNotRepeatSuccessfulWork()
    {
        var runtime = new Runtime();
        var strategy = new Strategy();
        var path = Path.Combine(_temp, "a.md");
        await File.WriteAllTextAsync(path, "# First\nA\n# Second\nB");
        var request = new ReviewRequest(new("article", path));
        var harness = new ReviewHarness(new(_temp), new("reader", new(), new() { ["test"] = new(Tools: ["measure"]) }, "config1"),
            [new ArticleModule()], strategy, new Dictionary<string, IAgentRuntime> { ["copilot"] = runtime }, [strategy]);
        var handle = harness.Start(request);
        await Task.WhenAny(strategy.Reached.Task, handle.Completion).WaitAsync(TimeSpan.FromSeconds(10));
        var run = harness.Open(handle.Id);
        run.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => handle.Completion);
        Assert.False(run.Running);
        strategy.Block = false;
        File.Delete(path);
        await harness.ResumeAsync(handle.Id);
        Assert.Equal(2, run.Subject.Parts.Length);
        Assert.Equal(1, runtime.Calls);
        Assert.Equal(1, strategy.Measured);
        Assert.Equal(1, run.Report.Usage!.Experiments);
        Assert.Contains(run.Events(), e => e.Kind == "restored");
        var replay = await harness.Start(request with { Parent = handle.Id }).Completion;
        Assert.Equal(run.Report.Snapshot, replay.Snapshot);
        Assert.Equal(2, runtime.Calls);
        Assert.Equal(2, strategy.Measured);
        Assert.Throws<ArgumentException>(() => harness.Open("../outside"));
        Assert.Throws<ArgumentException>(() => run.GetEvidence("../run"));
    }
}

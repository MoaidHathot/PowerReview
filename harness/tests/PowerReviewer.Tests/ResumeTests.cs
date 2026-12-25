using System.Text.Json;

namespace PowerReviewer.Tests;

/// <summary>Saved steps are hours of work. A used-up allowance must not lose them.</summary>
public sealed class ResumeTests : IReviewModule, IContextProvider, IReviewStrategy, IAgentRuntime, IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory().FullName;
    private int _looks, _answers;
    private bool _finish;
    private Exception? _refused;
    public string Name => "fixture";
    public void Dispose() => Directory.Delete(_dir, true);
    public Task<Subject> CaptureAsync(ReviewTarget target, CancellationToken ct) => Task.FromResult(
        new Subject("version", "snapshot", "test", "", [new("p1", new("a.cs", 1, 1, "right"), "code")], [], []));
    public Task<IReadOnlyList<ReviewTool>> ToolsAsync(string runId, Subject subject, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<ReviewTool>>([new("look", "Look around", (_, _) => Task.FromResult(new ToolResult("a.cs", $"look {++_looks}")))]);
    public Task<AgentResponse> ExecuteAsync(AgentAssignment a, CancellationToken ct) => Task.FromResult(new AgentResponse(++_answers > 0 ? "true" : "false"));

    public async Task<ReviewReport> ReviewAsync(ReviewContext context, CancellationToken ct)
    {
        Task<Evidence> Look(int at) => context.ObserveAsync("reader", "look", JsonSerializer.SerializeToElement(new { at }), ct);
        // The saved step only matches if it is offered the same observation again.
        var seen = await Look(1);
        await context.AskAsync<bool>("check", "reader", "Is it right?", new { seen.Result.Content }, ct);
        if (!_finish) throw new IOException("Connection lost");
        _refused = await Record.ExceptionAsync(() => Look(2));
        return new(context.Header.Id, context.Header.Reviewer, "version", "snapshot", "ok", "done", new("check", []), [], [], [], [], []);
    }

    [Fact]
    public async Task AResumedReviewStillReadsWhatIsOnFileAfterItsCallsAreUsedUp()
    {
        var harness = new ReviewHarness(new(_dir), new("reader", new(MaxTools: 1), new(), "config"), [this], this,
            new Dictionary<string, IAgentRuntime> { ["copilot"] = this });
        var run = harness.Start(new(new(Name, "resource")));
        await Assert.ThrowsAsync<IOException>(() => run.Completion);
        _finish = true;
        await harness.ResumeAsync(run.Id, 60, 30, parallelism: 5);
        Assert.Equal((1, 1), (_looks, _answers));
        Assert.IsType<ReviewLimitException>(_refused);
        Assert.Single(harness.Open(run.Id).Events(), e => e.Kind == "restored");
    }
}

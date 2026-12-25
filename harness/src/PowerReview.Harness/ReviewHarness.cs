namespace PowerReview.Harness;

public sealed record RunHandle(string Id, Task<ReviewReport> Completion);

public interface IReviewHarness
{
    RunHandle Start(ReviewRequest request, CancellationToken ct = default);
    Task<ReviewReport> ResumeAsync(string runId, CancellationToken ct = default);
    ReviewRun Open(string runId);
}

/// <summary>The SDK has no dependency on any review platform, AI runtime, or module.</summary>
public sealed class ReviewHarness : IReviewHarness
{
    private readonly RunStore _store;
    private readonly HarnessOptions _options;
    private readonly Dictionary<string, IReviewModule> _modules;
    private readonly IReviewStrategy _strategy;
    private readonly IReadOnlyDictionary<string, IAgentRuntime> _runtimes;
    private readonly IContextProvider[] _providers;
    private readonly IReviewPublisher? _publisher;
    private readonly Action<ReviewEvent>[] _hooks;

    public ReviewHarness(RunStore store, HarnessOptions options, IEnumerable<IReviewModule> modules,
        IReviewStrategy strategy, IReadOnlyDictionary<string, IAgentRuntime> runtimes,
        IEnumerable<IContextProvider>? providers = null, IReviewPublisher? publisher = null,
        IEnumerable<Action<ReviewEvent>>? hooks = null)
    {
        options.Budget.Validate();
        if (options.Retries is < 0 or > 3) throw new ArgumentOutOfRangeException(nameof(options));
        _store = store;
        _options = options;
        _modules = modules.ToDictionary(m => m.Name);
        _strategy = strategy;
        _runtimes = runtimes;
        _providers = providers?.ToArray() ?? [];
        _publisher = publisher;
        _hooks = hooks?.ToArray() ?? [];
    }

    public ReviewRun Open(string runId) => _store.Open(runId);

    public RunHandle Start(ReviewRequest request, CancellationToken ct = default)
    {
        if (!_modules.ContainsKey(request.Target.Module)) throw new ArgumentException("Unknown review module.");
        if (request.Delivery != DeliveryMode.Report && (_publisher == null || request.Question != null || request.Parent != null || request.PlanOnly || request.Independent))
            throw new ArgumentException("Only original reviews with a publisher can deliver assessments.");
        if (request.Overlay != null && request.Question == null) throw new ArgumentException("Overlays require a question.");
        if (request.Parent == null && request.From != ReplayStage.Investigate) throw new ArgumentException("Replay requires a parent run.");
        var run = _store.Create(request, _options);
        return new(run.Header.Id, ExecuteAsync(run, ct));
    }

    public Task<ReviewReport> ResumeAsync(string runId, CancellationToken ct = default) => ExecuteAsync(Open(runId), ct);

    // Only the pace can be reset: the clocks and how many steps run at once. Step
    // identity, pinned input, tool permissions, delivery identity and cumulative
    // call budgets still belong to this run.
    public Task<ReviewReport> ResumeAsync(string runId, int seconds, int agentSeconds, CancellationToken ct = default, int? parallelism = null)
    {
        var limits = _options.Budget with { Seconds = seconds, AgentSeconds = agentSeconds, Parallelism = parallelism ?? _options.Budget.Parallelism };
        limits.Validate();
        return ExecuteAsync(Open(runId), ct, limits);
    }

    private async Task<ReviewReport> ExecuteAsync(ReviewRun run, CancellationToken cancellationToken, Budget? clocks = null)
    {
        var options = clocks == null ? _options : _options with { Budget = clocks };
        using var writer = run.Acquire();
        var header = run.Header;
        var request = header.Request;
        // An omitted profile budget has the same fingerprint across upgrades.
        // Pin cumulative allowances even when newer defaults have increased.
        var original = header.Execution;
        var b = options.Budget;
        options = options with { Budget = b with {
            MaxAgents = Math.Min(b.MaxAgents, original?.MaxAgents ?? (options.ImplicitBudget ? 64 : b.MaxAgents)),
            MaxTools = Math.Min(b.MaxTools, original?.MaxTools ?? (options.ImplicitBudget ? 128 : b.MaxTools))
        } };
        if (header.ConfigurationId != _options.ConfigurationId || header.Reviewer != _options.Reviewer)
            throw new InvalidOperationException("Reviewer configuration changed. Start a new run or replay the original.");
        if (run.Has("report")) return run.Report;
        run.ClearCancellation();
        run.Emit("started", request.Target.Module);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(options.Budget.Seconds));
        using var scope = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, deadline.Token);
        await using var monitor = new Timer(_ => { if (run.Has("cancel")) scope.Cancel(); }, null, 100, 200);
        var ct = scope.Token;
        try
        {
            await Task.Yield();
            var module = _modules[request.Target.Module];
            // Reimburse actual service backoff, not model runtime or a retry's
            // ordinary execution time. Parallel waits can overlap; never add
            // more time than has elapsed since the last credit.
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var limit = TimeSpan.FromSeconds(options.Budget.Seconds);
            var cap = TimeSpan.FromSeconds(Math.Min(900, options.Budget.Seconds / 4));
            var credited = TimeSpan.Zero;
            var last = TimeSpan.Zero;
            var clockGate = new Lock();
            // The first-party module may be wrapped with repository references;
            // its publisher still owns the underlying Azure transport.
            using var delays = (module as IServiceWaitSource ?? _publisher as IServiceWaitSource)?.ObserveWaits(duration =>
            {
                lock (clockGate)
                {
                    var now = watch.Elapsed;
                    var extra = TimeSpan.FromTicks(Math.Min((cap - credited).Ticks, Math.Min(duration.Ticks, (now - last).Ticks)));
                    if (extra <= TimeSpan.Zero || ct.IsCancellationRequested || now >= limit + credited) return;
                    last = now;
                    credited += extra;
                    deadline.CancelAfter(limit + credited - now);
                    run.Emit("service_wait", ((int)credited.TotalSeconds).ToString(System.Globalization.CultureInfo.InvariantCulture));
                }
            });
            var parent = request.Parent == null ? null : _store.Open(request.Parent);
            if (parent != null && parent.Header.Request.Target != request.Target)
                throw new InvalidOperationException("Replay target must match the parent run.");
            if (!run.Has("subject"))
            {
                var captured = parent?.Subject ?? await module.CaptureAsync(request.Target, ct);
                if (captured.Parts.Select(p => p.Id).Distinct().Count() != captured.Parts.Length)
                    throw new InvalidDataException("Review part IDs must be unique.");
                run.Write("subject", captured);
            }
            var subject = run.Subject;
            var tools = ReferenceTools.For(subject).ToList();
            if (!run.Has("prepared") && request.From != ReplayStage.Render && !request.PlanOnly)
            {
                if (module is IContextProvider source) tools.AddRange(await source.ToolsAsync(header.Id, subject, ct));
                foreach (var provider in _providers) tools.AddRange(await provider.ToolsAsync(header.Id, subject, ct));
            }
            if (parent != null && request.From != ReplayStage.Investigate)
                foreach (var item in parent.Evidence()) run.Write("evidence/" + item.Id, item);
            if (parent != null && request.Question != null && parent.Completed)
            {
                var evidence = parent.Report.Findings.SelectMany(f => f.Concern.Evidence).Where(id => id.Length == 64).ToHashSet();
                if (evidence.Count > 0) tools.Add(new("original_evidence",
                    "Read a cited observation from the original review, using the original evidence ID. Input: {id}. Never publish private evidence.",
                    (args, _) =>
                    {
                        var id = args.Required("id");
                        if (!evidence.Contains(id)) throw new ArgumentException("Choose a citation from this review.");
                        return Task.FromResult(parent.GetEvidence(id).Result);
                    }));
            }
            using var context = new ReviewContext(header, run, parent, subject, options, _runtimes,
                tools.ToDictionary(t => t.Name), _hooks, request.Independent ? null : _publisher,
                () => { lock (clockGate) return limit + credited - watch.Elapsed; });
            if (request.Question != null && parent?.History is { } prior) context.BindHistory(prior);
            var result = run.Has("prepared") ? run.Read<ReviewReport>("prepared") : await _strategy.ReviewAsync(context, ct);
            if (result.RunId != header.Id || result.Snapshot != subject.Snapshot || result.Version != subject.Version)
                throw new InvalidOperationException("The strategy returned a report for a different subject or run.");
            result = result with { Usage = context.Usage() };
            if (request.Delivery != DeliveryMode.Report)
            {
                ct.ThrowIfCancellationRequested();
                if (_publisher == null || request.Parent != null || request.Question != null || request.Independent)
                    throw new InvalidOperationException("No publisher is available for this run.");
                // Freeze the exact input to delivery before the first attempt, including rendered prose.
                run.Write("prepared", result);
                run.Emit("delivering", "publish");
                try
                {
                    var receipt = await _publisher.DeliverAsync(subject, result, request.Delivery, ct);
                    result = result with { Receipt = receipt };
                }
                catch (FeedbackChangedException)
                {
                    // A definite precondition rejection may be re-planned on resume.
                    // An uncertain failure must always reuse the exact prepared payload.
                    run.DiscardUncommittedDelivery();
                    throw;
                }
            }
            run.Write("report", result);
            run.Emit("completed", result.Conclusion);
            return result;
        }
        catch (OperationCanceledException ex) when (deadline.IsCancellationRequested && !cancellationToken.IsCancellationRequested && !run.Has("cancel"))
        {
            run.Emit("timed_out", $"{options.Budget.Seconds}s review limit");
            throw new ReviewDeadlineException(options.Budget.Seconds, ex);
        }
        catch (Exception e)
        {
            run.Emit(e is OperationCanceledException ? "cancelled" : "failed", e.GetType().Name);
            throw;
        }
    }
}

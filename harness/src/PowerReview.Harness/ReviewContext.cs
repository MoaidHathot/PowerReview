using System.Collections.Concurrent;
using System.Text.Json;

namespace PowerReview.Harness;

/// <summary>Run-scoped services shared by strategy steps. Checkpoint keys bind the exact
/// assignment and its settings. Child assignments share the same budgets and evidence.</summary>
public sealed class ReviewContext : IDisposable
{
    public RunHeader Header { get; }
    public ReviewRun Run { get; }
    public ReviewRun? Parent { get; }
    public Subject Subject { get; }
    public HarnessOptions Options { get; }
    public IReviewPublisher? Publisher { get; }
    public Budget Budget => Options.Budget;
    public IReadOnlyCollection<string> Tools => _tools.Keys;
    private readonly IReadOnlyDictionary<string, IAgentRuntime> _runtimes;
    private readonly Dictionary<string, ReviewTool> _tools;
    private readonly Action<ReviewEvent>[] _hooks;
    private readonly ConcurrentDictionary<string, Lazy<Task<Evidence>>> _pending = new();
    private readonly SemaphoreSlim _parallel;
    private readonly Func<TimeSpan> _clock;
    private int _agents, _calls, _experiments;

    /// <summary>Time before the review's deadline, including any credit for service waits.</summary>
    public TimeSpan Remaining => _clock();

    private static bool Claim(ref int used, int limit)
    {
        while (true)
        {
            int n = Volatile.Read(ref used);
            if (n >= limit) return false;
            if (Interlocked.CompareExchange(ref used, n + 1, n) == n) return true;
        }
    }

    internal ReviewContext(RunHeader header, ReviewRun run, ReviewRun? parent, Subject subject, HarnessOptions options,
        IReadOnlyDictionary<string, IAgentRuntime> runtimes, Dictionary<string, ReviewTool> tools,
        Action<ReviewEvent>[] hooks, IReviewPublisher? publisher, Func<TimeSpan> clock)
    {
        (Header, Run, Parent, Subject, Options, _runtimes, _tools, _hooks, Publisher, _clock) =
            (header, run, parent, subject, options, runtimes, tools, hooks, publisher, clock);
        _parallel = new(Budget.Parallelism);
        var events = Run.Events().ToArray();
        _agents = events.Count(e => e.Kind == "agent");
        _calls = events.Count(e => e.Kind == "tool");
        _experiments = events.Count(e => e.Kind == "experiment");
    }

    public void Dispose() => _parallel.Dispose();

    public async Task<ReviewHistory?> LoadHistoryAsync(long revision, CancellationToken ct)
    {
        if (Publisher is not IReviewHistorySource history || Header.Request.Parent != null || Header.Request.Independent)
            return null;
        var snapshot = await history.HistoryAsync(Header, Subject, revision, ct);
        Run.Write("history", snapshot);
        BindHistory(snapshot);
        Emit("history", $"{snapshot.Reviews.Length} assessments, {snapshot.Findings.Length} prior findings");
        return snapshot;
    }

    internal void BindHistory(ReviewHistory history)
    {
        if (history.Reviews.Length == 0 || Header.Request.Independent) return;
        string[] roles = ["followup", "ask"];
        _tools.Add("review_history", new("review_history", "This reviewer's previous assessments and issue keys. Input: {}.",
            (_, _) => Task.FromResult(new ToolResult("review-history", ReviewJson.Write(new
            {
                history.Reviews, issues = history.Findings.Where(f => !f.Private).Select(f => new { f.Key, f.Concern.Title, threadState = f.Feedback?.ThreadState })
            }), Subject.Snapshot)), Roles: roles));
        _tools.Add("prior_finding", new("prior_finding", "Look up one prior issue with draft history, replies and evidence. Input: {key}.",
            (args, _) =>
            {
                var key = args.Required("key");
                var item = history.Findings.SingleOrDefault(f => f.Key == key && !f.Private)
                    ?? throw new ArgumentException("Unknown prior finding.");
                return Task.FromResult(new ToolResult(key, ReviewJson.Write(item), Subject.Snapshot,
                    item.Experiments.Any(e => e.Private)));
            }, Roles: roles));
    }

    public void Emit(string kind, string step, long input = 0, long output = 0)
    {
        var item = Run.Emit(kind, step, input, output);
        foreach (var hook in _hooks) hook(item);
    }

    public void RecordPlan(ReviewPlan plan)
    {
        Run.Write("plan", plan);
        Emit("planned", $"{plan.Slices.Length} slices");
    }

    internal RunUsage Usage()
    {
        var events = Run.Events().ToArray();
        int Count(string kind) => events.Count(e => e.Kind == kind);
        var elapsed = TimeSpan.Zero;
        DateTimeOffset? start = null;
        foreach (var e in events)
        {
            if (e.Kind == "started") start = e.At;
            if (start.HasValue && e.Kind is "failed" or "timed_out" or "cancelled" or "completed")
            {
                elapsed += e.At - start.Value;
                start = null;
            }
        }
        if (start.HasValue) elapsed += DateTimeOffset.UtcNow - start.Value;
        return new(Count("agent"), Count("tool"), Count("experiment"), events.Sum(e => e.InputTokens),
            events.Sum(e => e.OutputTokens), elapsed.TotalSeconds, Count("recovered_without_tools"));
    }

    public Task<TOut> StepAsync<TIn, TOut>(string key, TIn input, IReviewStep<TIn, TOut> step, CancellationToken ct) =>
        CheckpointAsync(key, input, token => step.ExecuteAsync(input, this, token), ct);

    public async Task<T> CheckpointAsync<T>(string step, object? input, Func<CancellationToken, Task<T>> execute, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var key = "steps/" + ReviewJson.Hash(new { step, input, Subject.Snapshot, Header.ConfigurationId });
        if (Run.Has(key))
        {
            Emit("restored", step);
            return Run.Read<T>(key);
        }
        Emit("begin", step);
        try
        {
            var result = await execute(ct);
            Run.Write(key, result);
            Emit("end", step);
            return result;
        }
        catch
        {
            Emit("interrupted", step);
            throw;
        }
    }

    private const string OutOfTime = "Time limit reached (the rest is reserved for writing the report).";

    public AgentSettings Settings(string role) => Options.Agents.GetValueOrDefault(role)
        ?? Options.Agents.GetValueOrDefault("default") ?? new();

    private IEnumerable<ReviewTool> Allowed(string role) => _tools.Values.Where(tool =>
        (tool.Roles == null || tool.Roles.Contains(role)) &&
        (Settings(role).Tools == null || Settings(role).Tools!.Contains(tool.Name)));

    /// <param name="reserveTime">Share of the review's time that belongs to later stages. The
    /// assignment gives way with a <see cref="ReviewLimitException"/> instead of using it.</param>
    public Task<AgentResult<T>> AskAsync<T>(string id, string role, string instructions, object input,
        CancellationToken ct, bool tools = true, Func<T, bool>? validate = null, int? toolLimit = null,
        int reserveAgents = 0, int reserveTools = 0, double reserveTime = 0, Company? company = null)
    {
        var settings = Settings(role);
        if (!_runtimes.TryGetValue(settings.Runtime, out var runtime))
            throw new InvalidOperationException($"Unknown runtime '{settings.Runtime}' for {role}.");
        string schema = ReviewJson.Schema<T>();
        string payload = company == null ? ReviewJson.Write(input) : ReviewJson.WriteReadable(input);
        if (payload.Length + instructions.Length + schema.Length > Budget.MaxInputChars)
            throw new ReviewLimitException($"Input limit: {payload.Length + instructions.Length + schema.Length} characters for '{id}', maximum {Budget.MaxInputChars}.");
        return CheckpointAsync(id, new { role, instructions, payload, schema, settings, tools }, async token =>
        {
            await _parallel.WaitAsync(token);
            var seat = new Seat(_parallel);
            try
            {
                int used = 0;
                string? repair = null;
                bool inputOnly = false;
                int allowance = Math.Min(Budget.MaxToolsPerAgent, toolLimit ?? Budget.MaxToolsPerAgent);
                for (int attempt = 0; ; attempt++)
                {
                    var attemptLimit = TimeSpan.FromSeconds(Budget.AgentSeconds);
                    var allowed = reserveTime > 0 ? Remaining - TimeSpan.FromSeconds(Budget.Seconds * reserveTime) : TimeSpan.MaxValue;
                    if (allowed <= TimeSpan.Zero) throw new ReviewLimitException(OutOfTime);
                    bool givesWay = allowed < attemptLimit;
                    if (givesWay) attemptLimit = allowed;
                    if (!Claim(ref _agents, Budget.MaxAgents - Math.Clamp(reserveAgents, 0, Budget.MaxAgents)))
                        throw new ReviewLimitException(reserveAgents > 0 ? $"Agent call allowance reached ({reserveAgents} of {Budget.MaxAgents} reserved for later stages)." : $"Agent call limit reached ({Budget.MaxAgents}).");
                    Emit("agent", id);
                    Emit("role", $"{id}: {role} ({settings.Runtime}/{settings.Model}, effort {settings.Effort ?? "default"})");
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                    timeout.CancelAfter(attemptLimit);
                    var reads = new ConcurrentDictionary<string, bool>();
                    int remaining = Math.Min(allowance - used, Budget.MaxTools - Math.Max(0, reserveTools) - Volatile.Read(ref _calls));
                    var available = tools && !inputOnly && remaining > 0 ? Allowed(role).Select(tool => new AgentTool(tool.Name, tool.Description,
                        async (args, callToken) =>
                        {
                            int count = Interlocked.Increment(ref used);
                            if (count > allowance)
                            {
                                if (count == allowance + 1) Emit("tool_limit", id);
                                throw new ReviewLimitException("Tool allowance reached. Finish with the available evidence.");
                            }
                            using var linked = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token, callToken);
                            Evidence evidence;
                            try { evidence = await ObserveAsync(role, tool.Name, args, linked.Token, id, reserveTools); }
                            catch (Exception ex) when (tool.Name is "mcp_catalog" or "mcp_research" &&
                                !linked.IsCancellationRequested && ex is not ReviewLimitException)
                            {
                                // Do not log tool arguments, response bodies or identity details.
                                var source = args.ValueKind == JsonValueKind.Object && args.TryGetProperty("server", out var server) &&
                                    server.ValueKind == JsonValueKind.String ? server.GetString() : null;
                                if (source == null || source.Length > 64 || source.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '-')) source = "MCP";
                                var issue = ex is ArgumentException && ex.Message.Contains("sign-in", StringComparison.OrdinalIgnoreCase)
                                    ? "sign-in required" : "research unavailable";
                                Emit("connection_issue", $"{source}: {issue}");
                                throw;
                            }
                            reads[evidence.Id] = evidence.Result.Private;
                            var result = evidence.Result;
                            var told = new { evidence.Id, result = result with { Assets = result.Assets?.Select(a => a with { Data = null }).ToArray() } };
                            return company == null ? ReviewJson.Write(told) : ReviewJson.WriteReadable(told);
                        })).ToArray() : [];
                    // Asking a colleague is no observation. It has its own record, and its own calls count.
                    if (tools && !inputOnly && company?.Colleagues is { } colleagues)
                        available = [.. available, .. colleagues.Select(c => new AgentTool(c.Name, c.Description, (args, callToken) =>
                            seat.LendAsync(() => c.Call(args, callToken), timeout.Token)))];
                    var prompt = instructions + repair;
                    if (inputOnly) prompt += "\nThe previous attempt timed out. Use only the supplied input. Explicitly report missing evidence, " +
                        "do not count unexamined parts or confirm claims requiring external verification.";
                    if (available.Length > 0) prompt += $"\nYou have up to {remaining} individual tool calls, including parallel calls. Use the supplied inputs first.";
                    try
                    {
                        var assignment = new AgentAssignment(id, role, settings, prompt, payload, schema, available)
                            { Timeout = attemptLimit, Persona = company?.Persona, Images = company?.Images ?? [] };
                        var answer = await runtime.ExecuteAsync(assignment, timeout.Token);
                        Emit("response", id, answer.InputTokens, answer.OutputTokens);
                        var value = ReviewJson.ReadReply<T>(answer.Content);
                        if (validate != null && !validate(value)) throw new JsonException("Invalid assignment result.");
                        if (inputOnly) Emit("recovered_without_tools", id);
                        return new AgentResult<T>(value, reads.Keys.Order().ToArray(), reads.Values.Any(v => v)) { WithoutTools = inputOnly };
                    }
                    catch (JsonException e) when (attempt >= Options.Retries) { throw new AgentOutputException($"Invalid JSON result from '{id}'.", e); }
                    catch (Exception e) when (!token.IsCancellationRequested && givesWay && timeout.IsCancellationRequested &&
                        e is OperationCanceledException or TimeoutException)
                    {
                        throw new ReviewLimitException(OutOfTime);
                    }
                    catch (Exception e) when (!token.IsCancellationRequested && attempt < Options.Retries && !inputOnly &&
                        available.Length > 0 && e is OperationCanceledException or TimeoutException)
                    {
                        // Never repeat an uncertain external operation. A fresh, tool-free
                        // assignment still has the pinned parts and must validate its output.
                        inputOnly = true;
                        Emit("retry_without_tools", id);
                    }
                    catch (Exception e) when (attempt < Options.Retries && e is JsonException or HttpRequestException)
                    {
                        if (e is JsonException invalid)
                            repair = $"\nThe previous response failed validation at {invalid.Path ?? "$"}. Use the exact JSON property names, enum strings and value types from the schema. Return only the JSON value.";
                        Emit("retry", id);
                        await Task.Delay(TimeSpan.FromMilliseconds(200 * (attempt + 1)), token);
                    }
                    catch (OperationCanceledException) when (!token.IsCancellationRequested)
                    {
                        throw new TimeoutException($"Assignment '{id}' timed out.");
                    }
                }
            }
            finally { await seat.DisposeAsync(); }
        }, ct);
    }

    /// <summary>The place an agent works at. While it waits for colleagues they can have it, so one place is enough for all of
    /// them. Otherwise an agent would wait for somebody who waits for its place.</summary>
    private sealed class Seat(SemaphoreSlim places) : IAsyncDisposable
    {
        private readonly SemaphoreSlim _door = new(1);
        private readonly CancellationTokenSource _gone = new();
        private int _waiting;
        private bool _taken = true;

        public async Task<string> LendAsync(Func<Task<string>> work, CancellationToken ct)
        {
            await _door.WaitAsync(ct);
            try
            {
                if (_waiting++ == 0 && _taken)
                {
                    _taken = false;
                    places.Release();
                }
            }
            finally { _door.Release(); }
            bool patient = true;
            try { return await work(); }
            // Whoever gave up waiting goes on right away, and gets a place as soon as there is one.
            catch (OperationCanceledException) { patient = false; throw; }
            finally
            {
                var back = ReturnAsync();
                if (patient) await back;
            }
        }

        private async Task ReturnAsync()
        {
            await _door.WaitAsync();
            try
            {
                if (--_waiting > 0 || _taken) return;
                await places.WaitAsync(_gone.Token);
                _taken = true;
            }
            // It has left. Nobody needs the place any more.
            catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException) { }
            finally { _door.Release(); }
        }

        public async ValueTask DisposeAsync()
        {
            _gone.Cancel();
            await _door.WaitAsync();
            if (_taken) places.Release();
            _taken = false;
            _door.Release();
        }
    }

    public async Task<Evidence> ObserveAsync(string role, string name, JsonElement input, CancellationToken ct, string? assignment = null, int reserveTools = 0)
    {
        ct.ThrowIfCancellationRequested();
        var tool = Allowed(role).FirstOrDefault(t => t.Name == name) ?? throw new InvalidOperationException($"Tool '{name}' unavailable to {role}.");
        if (input.ValueKind != JsonValueKind.Object || input.GetRawText().Length > Budget.MaxInputChars)
            throw new ArgumentException("Expected a bounded tool input object.");
        var id = ReviewJson.Hash(new { Subject.Snapshot, Header.ConfigurationId, name, input = ReviewJson.Canonical(input),
            nonce = tool.Cache ? null : Guid.NewGuid().ToString() });
        // What is on file costs nothing. A resumed review may have no calls left,
        // yet its saved steps only match if they get the context they had before.
        if (!Claim(ref _calls, Budget.MaxTools - Math.Clamp(reserveTools, 0, Budget.MaxTools)))
            return Run.Has("evidence/" + id) ? Run.GetEvidence(id) :
                throw new ReviewLimitException($"Tool call limit reached ({Budget.MaxTools} total, {reserveTools} reserved for later stages).");
        Emit("tool", name);
        // Somebody is watching a conversation, and wants to know which of its agents is doing what.
        bool watched = Header.Request.Dialogue != null;
        var who = assignment ?? role;
        if (watched) Emit("using", $"{who}\t{name}");
        Evidence Seen(Evidence evidence)
        {
            if (watched) Emit("used", $"{who}\t{evidence.Id}");
            return evidence;
        }
        if (Run.Has("evidence/" + id)) return Seen(Run.GetEvidence(id));
        var task = _pending.GetOrAdd(id, _ => new(() => CaptureAsync(id, tool, input.Clone(), assignment ?? role, ct)));
        try { return Seen(await task.Value.WaitAsync(ct)); }
        finally
        {
            if (task.IsValueCreated && task.Value.IsCompleted) _pending.TryRemove(new(id, task));
        }
    }

    private async Task<Evidence> CaptureAsync(string id, ReviewTool tool, JsonElement input, string assignment, CancellationToken ct)
    {
        if (Run.Has("evidence/" + id)) return Run.GetEvidence(id);
        if (tool.Experiment)
        {
            if (Interlocked.Increment(ref _experiments) > Budget.MaxExperiments)
                throw new ReviewLimitException("Experiment budget exhausted.");
            Emit("experiment", tool.Name);
        }
        var result = tool.ExecuteForAssignment == null ? await tool.Execute(input, ct) : await tool.ExecuteForAssignment(assignment, input, ct);
        if (result.Content.Length > Budget.MaxEvidenceChars)
            result = result with { Content = result.Content[..Budget.MaxEvidenceChars] + "\n[truncated]" };
        var evidence = new Evidence(id, tool.Name, input, result, DateTimeOffset.UtcNow, assignment);
        Run.Write("evidence/" + id, evidence);
        Emit("evidence", id);
        return evidence;
    }
}

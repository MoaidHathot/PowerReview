using System.Collections.Concurrent;

namespace PowerReviewer.Studio;

public sealed partial class StudioDesk
{
    private readonly ConcurrentDictionary<string, RunTrace> _traces = [];

    /// <summary>What a finished review came to. A review has hundreds of event files; reading this instead
    /// keeps Studio's start independent of how many reviews there ever were.</summary>
    private sealed record TraceSummary(int Format, int Sequence, DateTime Report, string? Terminal, DateTimeOffset Last,
        DateTimeOffset? Started, int Attempts, bool Incomplete, JsonElement Detail)
    {
        public const int Current = 1;
        public static DateTime ReportOf(ReviewRun run) => File.GetLastWriteTimeUtc(Path.Combine(run.Path, "report.json"));

        // A resumed review has more events than this knows, and may write its report again.
        public bool Covers(ReviewRun run) => Report == ReportOf(run) && (Terminal == "completed" || !run.Events(Sequence).Any());
    }

    private RunTrace TraceOf(string run)
    {
        var key = "trace-" + run;
        TraceSummary? known = null;
        try { known = _files.Read<TraceSummary?>(key, null); }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { /* Work it out again. */ }
        return new(known, summary =>
        {
            try { _files.Write(key, summary); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* The next start can do it. */ }
        });
    }

    // The harness writes immutable numbered events. Read only the new tail when
    // the UI refreshes. Do not stream prompts, evidence bodies or private inputs.
    private sealed class RunTrace(TraceSummary? known, Action<TraceSummary> keep)
    {
        private TraceSummary? _known = known is { Format: TraceSummary.Current } ? known : null;
        private readonly Lock _gate = new();
        private readonly Dictionary<string, string> _tasks = [];
        private readonly Dictionary<string, string> _roles = [];
        private readonly HashSet<string> _recovering = [];
        private int _sequence, _planned, _tools, _agents, _experiments, _retries, _restored;
        private string _phase = "Preparing snapshot";
        private ReviewPlan? _plan;
        private Dictionary<string, string>? _locations;
        private DateTimeOffset _last;
        public DateTimeOffset? Started { get; private set; }
        public int Attempts { get; private set; }
        private string? _iteration;
        private string? _comparison, _source;
        private int? _reviewed, _total, _excluded;
        private int _waitSeconds;
        public bool Incomplete { get; private set; }
        private bool _checkedReport;
        private string? _terminal;
        private object? _finished;

        public (object Detail, string? Terminal, DateTimeOffset Last) Snapshot(ReviewRun run, bool finished)
        {
            lock (_gate)
            {
                if (_known is { } summary)
                {
                    if (finished && summary.Covers(run))
                    {
                        (Started, Attempts, Incomplete) = (summary.Started, summary.Attempts, summary.Incomplete);
                        return (summary.Detail, summary.Terminal, summary.Last);
                    }
                    // Read it again from the start.
                    (_known, Started, Attempts, Incomplete) = (null, null, 0, false);
                }
                if (finished && _finished != null && (_terminal == "completed" || !run.Events(_sequence).Any()))
                    return (_finished, _terminal, _last);
                _finished = null;
                foreach (var e in run.Events(_sequence))
                {
                    _sequence = e.Sequence;
                    _last = e.At;
                    switch (e.Kind)
                    {
                        case "started":
                            Started = e.At;
                            Attempts++;
                            _waitSeconds = 0;
                            _tasks.Clear();
                            _recovering.Clear();
                            _roles.Clear();
                            _terminal = null;
                            _restored = 0;
                            _phase = _planned > 0 ? "Restoring saved work" : "Preparing snapshot";
                            break;
                        case "planned":
                            _plan = run.Plan;
                            _planned = int.TryParse(e.Step.Split(' ')[0],out var n) ? n : 0;
                            _phase = "Investigating";
                            break;
                        case "role":
                            var separator = e.Step.IndexOf(": ", StringComparison.Ordinal);
                            if (separator > 0) _roles[e.Step[..separator]] = e.Step[(separator+2)..].Split(' ')[0];
                            break;
                        case "agent":
                            _agents++;
                            _tasks[e.Step] = _recovering.Contains(e.Step) ? "retrying" : "running";
                            _phase = e.Step switch
                            {
                                "plan" => "Planning", "integration" => "Checking interactions", "whole" => "Reviewing the whole change",
                                _ when e.Step.StartsWith("slice-") => "Investigating",
                                _ when e.Step.StartsWith("verify") => "Verifying findings",
                                _ when e.Step.StartsWith("my-threads:") => "Reassessing your discussions",
                                _ when e.Step.StartsWith("follow") => "Checking prior feedback",
                                _ when e.Step.StartsWith("render") => "Writing feedback",
                                _ => "Reconciling findings"
                            };
                            break;
                        case "retry": case "retry_without_tools":
                            _retries++;
                            _recovering.Add(e.Step);
                            _tasks[e.Step] = "retrying";
                            break;
                        case "tool": _tools++; break;
                        case "service_wait": int.TryParse(e.Step,out _waitSeconds); break;
                        case "experiment": _experiments++; break;
                        case "restored": _restored++; _tasks[e.Step] = "done"; break;
                        case "end": _tasks[e.Step] = "done"; break;
                        case "interrupted": _tasks[e.Step] = "interrupted"; break;
                        case "delivering": _phase = "Saving assessment and drafts"; break;
                        case "completed": case "failed": case "cancelled": case "timed_out":
                            _terminal = e.Kind;
                            break;
                    }
                }
                // v0.1 persisted the planner's proposal in its checkpoint, before
                // the effective plan was recorded separately. Only reuse it if
                // every planned slot is accounted for; avoid guessing later roles.
                if (finished && _plan == null && _planned > 0)
                {
                    if (run.Completed) _plan = run.Report.Plan;
                    else _plan = LegacyPlan(run, _planned);
                }
                if (_locations == null && run.HasSubject)
                {
                    var subject = run.Subject;
                    _comparison = subject.Version;
                    _source = subject.Metadata.GetValueOrDefault("source");
                    _iteration = subject.Metadata.GetValueOrDefault("iteration");
                    _locations = subject.Parts.ToDictionary(p => p.Id, p =>
                        Path.GetFileName(p.Location.Resource) + (p.Location.Start is int line ? $":{line}" : ""));
                }
                if (finished && !_checkedReport && run.Completed)
                {
                    var report = run.Report;
                    _checkedReport = true;
                    _comparison = report.Version;
                    _reviewed = report.Coverage.Count(p => p.State == CoverageState.Reviewed);
                    _excluded = report.Coverage.Count(p => p.State == CoverageState.Excluded);
                    _total = report.Coverage.Length;
                    _iteration ??= run.HasSubject ? run.Subject.Metadata.GetValueOrDefault("iteration") : null;
                    Incomplete = report.Conclusion == "incomplete" || report.Limitations.Length > 0 ||
                        report.Coverage.Any(p => p.State is CoverageState.Outstanding or CoverageState.Unavailable);
                }
                var slices = Enumerable.Range(1, _planned).Select(i =>
                {
                    var id = "slice-" + i;
                    var slice = _plan?.Slices.ElementAtOrDefault(i - 1);
                    return new { id, topic = slice?.Topic ?? $"Investigation {i}", role = _roles.GetValueOrDefault(id) ?? slice?.Role,
                        parts = slice?.Parts.Where(p=>p!=null).Select(p=>_locations?.GetValueOrDefault(p)??p).Distinct().Take(16),
                        state = _tasks.GetValueOrDefault(id) ?? (finished ? "skipped" : "waiting") };
                }).ToArray();
                var detail = new { phase = _phase, last = _last, planned = _planned, restored = _restored, completed = slices.Count(s => s.state == "done"),
                    active = _tasks.Where(k => k.Value is "running" or "retrying").Select(k => k.Key).ToArray(),
                    whole = _tasks.GetValueOrDefault("whole"), agents = _agents, tools = _tools, experiments = _experiments, retries = _retries,
                    iteration = _iteration, comparison = _comparison, source = _source, reviewed = _reviewed, total = _total,
                    excluded = _excluded, waitSeconds = _waitSeconds, intent = _plan?.Intent, slices };
                if (finished)
                {
                    _finished = detail;
                    if (_sequence > 0) keep(new(TraceSummary.Current, _sequence, TraceSummary.ReportOf(run), _terminal, _last,
                        Started, Attempts, Incomplete, JsonSerializer.SerializeToElement(detail, ReviewJson.Options)));
                }
                return (detail, _terminal, _last);
            }
        }

        private static ReviewPlan? LegacyPlan(ReviewRun run, int expected)
        {
            var steps = Path.Combine(run.Path,"steps");
            if (!Directory.Exists(steps)) return null;
            foreach (var path in Directory.EnumerateFiles(steps,"*.json").Take(80))
            {
                if (new FileInfo(path).Length > 500_000) continue;
                using var doc = JsonDocument.Parse(File.ReadAllText(path));
                if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty("value",out var result) ||
                    result.ValueKind != JsonValueKind.Object || !result.TryGetProperty("slices",out var slices) ||
                    slices.ValueKind != JsonValueKind.Array || slices.GetArrayLength()!=expected) continue;
                return ReviewJson.Read<ReviewPlan>(result.GetRawText());
            }
            return null;
        }
    }

    private object Describe(QueueItem job, HashSet<string> seen, StoredReview? linked = null)
    {
        object? progress = null;
        var state = job.State;
        var error = job.Error;
        var started = job.Started;
        var ended = job.Ended;
        var attempt = job.Attempt;
        var hasReport = false;
        var incomplete = job.Outcome == "incomplete";
        int? maxAgents = job.Assignment.MaxAgents, maxTools = job.Assignment.MaxTools;
        var estimatedLimits = false;
        var profile = job.Assignment.Profile ?? _files.Reviewer.DefaultProfile;
        var limits = _files.Reviewer.Profiles?.GetValueOrDefault(profile)?.Budget ?? new();
        var seconds = job.Assignment.Seconds ?? limits.Seconds;
        var agentSeconds = job.Assignment.AgentSeconds ?? limits.AgentSeconds;
        var model = job.Assignment.Model;
        var effort = job.Assignment.Effort;
        var depth = job.Assignment.Depth;
        if (job.Run is { } id)
        {
            try
            {
                var run = linked?.Run ?? _api.Store.Open(id);
                var header = linked?.Header ?? run.Header;
                estimatedLimits = header.Execution?.MaxAgents == null && !maxAgents.HasValue;
                maxAgents ??= header.Execution?.MaxAgents ?? 64;
                maxTools ??= header.Execution?.MaxTools ?? 128;
                profile = header.Request.Profile;
                depth = header.Request.Depth ?? depth;
                if (job.Attempt == 1) started = header.Started;
                seconds = job.ResumeSeconds ?? header.Execution?.Seconds ?? job.Assignment.Seconds ?? PreviousReviewSeconds;
                agentSeconds = job.ResumeAgentSeconds ?? header.Execution?.AgentSeconds ?? job.Assignment.AgentSeconds ?? PreviousAgentSeconds;
                model ??= header.Execution?.Model ?? "auto";
                effort ??= header.Execution?.Effort;
                var reader = _traces.GetOrAdd(id, TraceOf);
                var trace = reader.Snapshot(run, state != "running");
                progress = trace.Detail;
                incomplete |= reader.Incomplete;
                if (linked != null)
                {
                    attempt = Math.Max(1, reader.Attempts);
                    started = reader.Started ?? header.Started;
                    if (state != "running") ended = trace.Last == default ? started : trace.Last;
                    if (state == "interrupted")
                    {
                        if (trace.Terminal is "cancelled" or "failed" or "timed_out") state = trace.Terminal;
                        error = $"External review {state.Replace('_', ' ')}. Inspect it with PowerReviewer status {id}.";
                    }
                }
                hasReport = state == "complete" && run.Completed;
                // Legacy versions stored deadlines as generic task cancellations.
                // Only reinterpret failures at the deadline, never an operator cancellation.
                if (state == "failed" && trace.Terminal == "cancelled" && job.Started == null &&
                    Math.Abs((trace.Last - header.Started).TotalSeconds - seconds) < 3)
                {
                    state = "timed_out";
                    error = $"Review hit the {TimeSpan.FromSeconds(seconds):g} time limit. Check for saved steps to resume.";
                }
            }
            catch (Exception e) when (e is IOException or JsonException or ArgumentException) { /* Older run removed. */ }
        }
        if (error?.Contains("Reasoning effort is not supported when using the", StringComparison.OrdinalIgnoreCase) == true)
            error = "Copilot Auto chooses its own reasoning. Choose a specific model before overriding effort.";
        if (OperatingSystem.IsWindows() && job.Attempt > 1 && error == "Azure CLI (az) is not installed or not in PATH.")
            error = "The previous attempt could not locate Azure CLI. Resume review will check Azure DevOps again.";
        return new { job.Id, job.Assignment, job.Run, job.Created, ended, job.Activity, job.Warnings, job.Outcome, state, error, started,
            attempt, profile, depth, seconds, agentSeconds, model, effort, progress, hasReport, incomplete, maxAgents, maxTools, estimatedLimits,
            ready = hasReport && job.Run != null && !seen.Contains(job.Run), external = linked != null,
            documentPath = linked?.Header.Request.Target.Module == "article" ? linked.Header.Request.Target.Address : null };
    }
}

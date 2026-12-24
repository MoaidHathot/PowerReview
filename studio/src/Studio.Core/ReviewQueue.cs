namespace PowerReviewer.Studio;

public sealed record Assignment(string Address, string Title, string? Profile = null, string? Agent = null,
    string? Strategy = null, string? Model = null, string? Effort = null, string Mode = "drafts", string? SinceRun = null,
    string[]? Specialists = null, int? Seconds = null, int? AgentSeconds = null, int? MaxAgents = null, int? MaxTools = null,
    string? Depth = null, bool? AllowCsharp = null);
public sealed record QueueItem(string Id, Assignment Assignment, DateTimeOffset Created, string State = "queued",
    string? Run = null, string? Activity = null, string? Error = null, DateTimeOffset? Ended = null,
    DateTimeOffset? Started = null, string[]? Warnings = null, string? Outcome = null,
    int Attempt = 1, int? ResumeSeconds = null, int? ResumeAgentSeconds = null);

/// <summary>One machine-local queue per workspace. Different PRs can run concurrently;
/// one PR cannot race itself. A lost running job requires an explicit retry.</summary>
public sealed class ReviewQueue : IAsyncDisposable
{
    public delegate Task<ReviewReport> Handler(QueueItem job, Action<string> started, Action<string> progress, CancellationToken ct);
    private readonly Handler _execute;
    private readonly StudioFiles _files;
    private readonly Lock _gate = new();
    private readonly List<QueueItem> _rows;
    private readonly Dictionary<string, CancellationTokenSource> _active = [];
    private readonly List<Task> _jobs = [];
    private bool _disposed;
    public ReviewQueue(StudioFiles files, Handler execute)
    {
        _files = files;
        _execute = execute;
        _rows = files.Read<List<QueueItem>>("queue", []).Select(i => i.State == "running"
            ? i with { State = "interrupted", Error = "Studio closed during the run. Inspect the run before retrying." } : i).ToList();
        Pump();
    }

    public QueueItem[] Items { get { lock (_gate) return _rows.OrderByDescending(r => r.Created).ToArray(); } }
    public QueueItem Enqueue(Assignment request)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var existing = _rows.FirstOrDefault(r => r.State is "queued" or "running" &&
                ReviewJson.Write(r.Assignment) == ReviewJson.Write(request));
            if (existing != null) return existing;
            var result = new QueueItem(Guid.NewGuid().ToString("N"), request, DateTimeOffset.UtcNow);
            _rows.Add(result);
            Save();
            Pump();
            return result;
        }
    }

    public QueueItem Resume(QueueItem prior, int seconds, int agentSeconds)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            int index = _rows.FindIndex(r => r.Id == prior.Id);
            if (index < 0 || _rows[index] != prior || prior.State is not ("failed" or "cancelled" or "interrupted" or "timed_out") ||
                prior.Run == null || _active.ContainsKey(prior.Id) || _rows.Any(r => r.Run == prior.Run && r.State is "running" or "queued"))
                throw new InvalidOperationException("This review has already resumed or is no longer available.");
            var next = prior with
            {
                State = "queued", Created = DateTimeOffset.UtcNow, Started = null, Ended = null, Warnings = null,
                Error = null, Activity = "Waiting to resume", Attempt = prior.Attempt + 1,
                ResumeSeconds = seconds, ResumeAgentSeconds = agentSeconds
            };
            _rows.RemoveAt(index);
            _rows.Add(next);
            Save();
            Pump();
            return next;
        }
    }
    public void Pump()
    {
        lock (_gate)
        {
            _jobs.RemoveAll(t => t.IsCompleted);
            while (!_disposed && _active.Count < _files.Settings.Concurrency)
            {
                var next = _rows.FirstOrDefault(r => r.State == "queued" && !_rows.Any(a => a.State == "running" &&
                    string.Equals(a.Assignment.Address, r.Assignment.Address, StringComparison.OrdinalIgnoreCase)));
                if (next == null) return;
                var source = _active[next.Id] = new();
                Update(next.Id, r => r with { State = "running", Activity = next.Run == null ? "Preparing review" : "Restoring review", Started = DateTimeOffset.UtcNow });
                _jobs.Add(Task.Run(() => RunAsync(next, source)));
            }
        }
    }
    private async Task RunAsync(QueueItem job, CancellationTokenSource source)
    {
        try
        {
            var report = await _execute(job, id => Update(job.Id, r => r with { Run = id }),
                text =>
                {
                    if (text.StartsWith("warning:", StringComparison.Ordinal))
                        Update(job.Id, r => r with { Warnings = (r.Warnings ?? []).Append(text[8..]).Distinct().Take(24).ToArray() });
                    else Update(job.Id, r => r with { Activity = text }, false);
                }, source.Token);
            Update(job.Id, r => r with { State = "complete", Activity = report.Summary, Outcome = report.Conclusion, Ended = DateTimeOffset.UtcNow });
        }
        catch (Exception ex)
        {
            Update(job.Id, r => r with
            {
                State = source.IsCancellationRequested ? _disposed ? "interrupted" : "cancelled" :
                    ex is TimeoutException ? "timed_out" : "failed",
                Activity = null, Ended = DateTimeOffset.UtcNow,
                Error = source.IsCancellationRequested ? _disposed ? "Studio closed while this review was running." : "Cancelled from Studio."
                    : ex is OperationCanceledException ? "A provider or external process interrupted the request. Check the run details and connections." : ex.Message
            });
        }
        finally
        {
            lock (_gate) _active.Remove(job.Id);
            source.Dispose();
            Pump();
        }
    }

    private void Save() => _files.Write("queue", _rows);
    private void Update(string id, Func<QueueItem, QueueItem> update, bool persist = true)
    {
        lock (_gate)
        {
            int i = _rows.FindIndex(r => r.Id == id);
            if (i < 0) return;
            _rows[i] = update(_rows[i]);
            if (persist) Save();
        }
    }
    public void Cancel(string id)
    {
        lock (_gate)
        {
            if (_active.TryGetValue(id, out var cancellation)) cancellation.Cancel();
            else Update(id, r => r.State == "queued" ? r with { State = "cancelled", Ended = DateTimeOffset.UtcNow } : r);
        }
    }
    public async ValueTask DisposeAsync()
    {
        Task[] jobs;
        lock (_gate)
        {
            _disposed = true;
            foreach (var source in _active.Values) source.Cancel();
            jobs = _jobs.ToArray();
        }
        await Task.WhenAll(jobs);
    }
}

namespace PowerReviewer.Studio;

public sealed partial class StudioDesk
{
    // CLI and Studio share a workspace run store. Observe those runs in place;
    // never insert a second copy into Studio's persistent scheduler.
    private readonly Lock _runIndexGate = new();
    private readonly Dictionary<string, StoredReview?> _catalog = [];

    private sealed class StoredReview(ReviewRun run, RunHeader header, string address)
    {
        public ReviewRun Run => run;
        public RunHeader Header => header;
        public string Address => address;
        private string? _title;
        private QueueItem? _completed;

        public QueueItem AsExternalJob()
        {
            if (_completed != null) return _completed;
            var request = header.Request;
            var running = run.Running;
            var report = !running && run.Completed ? run.Report : null;
            if (_title == null && run.HasSubject) _title = run.Subject.Title;
            var assignment = new Assignment(address, _title ?? request.Target.Address, request.Profile,
                Model: header.Execution?.Model, Effort: header.Execution?.Effort,
                Mode: request.Independent ? "independent" : request.Delivery.ToString().ToLowerInvariant(), Depth:request.Depth);
            var job = new QueueItem("external:" + header.Id, assignment, header.Started,
                running ? "running" : report != null ? "complete" : "interrupted", header.Id,
                Activity: report?.Summary, Outcome: report?.Conclusion, Started: header.Started);
            if (report != null) _completed = job;
            return job;
        }
    }

    private StoredReview[] StoredReviews()
    {
        lock (_runIndexGate)
        {
            var reviews = new List<StoredReview>();
            foreach (var id in _api.Store.Ids())
            {
                try
                {
                    if (!_catalog.TryGetValue(id, out var review))
                    {
                        var run = _api.Store.Open(id);
                        var h = run.Header;
                        var t = h.Request.Target;
                        if (h.Id == id && t.Workspace == _files.Workspace && h.Request.Question == null && !h.Request.PlanOnly)
                        {
                            if (t.Module == "pr") review = new(run, h, t.Address);
                            else if (t.Module == "article" && Path.IsPathFullyQualified(t.Address))
                                review = new(run, h, DocumentAddress(t.Address));
                        }
                        _catalog[id] = review;
                    }
                    if (review != null) reviews.Add(review);
                }
                catch (Exception ex) when (ex is IOException or JsonException or ArgumentException)
                { /* Skip missing or incompatible headers; retry next poll. */ }
            }
            return [.. reviews.OrderByDescending(r => r.Header.Started)];
        }
    }

    // Describing every review can take a while the first time. Never hold the index
    // for it: opening a pull request needs that too.
    private object[] QueueViews()
    {
        var seen = _files.Read<HashSet<string>>("seen-reviews", []);
        var reviews = StoredReviews();
        var jobs = _queue.Items;
        var owned = jobs.Select(j => j.Run).ToHashSet();
        // A run exists on disk a moment before the queue learns its ID. Until then
        // it would look like somebody else reviewing the same pull request.
        var starting = jobs.Where(j => j.State == "running" && j.Run == null).ToArray();
        (DateTimeOffset Created, object View)? External(StoredReview review)
        {
            try
            {
                if (starting.Any(j => review.Header.Started >= j.Started && SameSubject(review.Address, j.Assignment.Address))) return null;
                var job = review.AsExternalJob();
                return (job.Created, Describe(job, seen, review));
            }
            catch (Exception ex) when (ex is IOException or JsonException or ArgumentException)
            { return null; /* A missing or incompatible report shouldn't hide the entire queue. */ }
        }
        // A review that hasn't been summed up yet means reading hundreds of small files.
        var own = jobs.AsParallel().AsOrdered().Select((DateTimeOffset Created, object View)? (j) => (j.Created, Describe(j, seen))).ToArray();
        var others = reviews.Where(r => !owned.Contains(r.Header.Id)).AsParallel().AsOrdered().Select(External).ToArray();
        return own.Concat(others).OfType<(DateTimeOffset Created, object View)>()
            .OrderByDescending(row => row.Created).Select(row => row.View).ToArray();
    }

    private object MarkSeen(string id)
    {
        var run = _api.Store.Open(id);
        var request = run.Header.Request;
        if (request.Target.Workspace != _files.Workspace || request.Question != null || request.PlanOnly || !run.Completed)
            throw new ArgumentException("Choose a finished review in this workspace.");
        _files.Change<HashSet<string>>("seen-reviews", [], seen => seen.Add(id));
        return true;
    }
}

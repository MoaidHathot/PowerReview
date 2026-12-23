using System.Runtime.CompilerServices;

namespace PowerReview.Harness;

public sealed record RunExecution(int Seconds, int AgentSeconds, string Model, string? Effort,
    int? MaxAgents = null, int? MaxTools = null);
public sealed record RunHeader(string Id, DateTimeOffset Started, ReviewRequest Request, string Reviewer, string ConfigurationId,
    RunExecution? Execution = null);
public sealed record ReviewEvent(int Sequence, DateTimeOffset At, string Kind, string Step, long InputTokens = 0, long OutputTokens = 0);
public sealed record ReviewStatus(RunHeader Run, ReviewEvent? Latest, bool Running, RunProgress Progress);
public sealed record RunProgress(int PlannedSlices, int CompletedSlices, string[] Active, int AgentCalls,
    int ToolCalls, int Experiments, long InputTokens, long OutputTokens, double ElapsedSeconds)
{
    internal static RunProgress From(ReviewEvent[] events, bool running, DateTimeOffset started)
    {
        int planned = 0;
        var active = new HashSet<string>();
        var completed = new HashSet<string>();
        var slices = new HashSet<string>();
        foreach (var e in events)
        {
            if (e.Kind == "started") active.Clear();
            if (e.Kind == "planned" && int.TryParse(e.Step.Split(' ')[0], out var n)) planned = n;
            if (e.Kind == "agent") active.Add(e.Step); // 'begin' also includes work queued for a slot.
            if (e.Kind is "end" or "interrupted" or "restored" or "retry" or "retry_without_tools") active.Remove(e.Step);
            if (e.Step.StartsWith("slice-", StringComparison.Ordinal) && int.TryParse(e.Step.AsSpan(6), out _))
            {
                slices.Add(e.Step);
                if (e.Kind is "end" or "restored") completed.Add(e.Step);
            }
        }
        // A resume gets a fresh clock. Never charge the time between invocations.
        var invocation = events.LastOrDefault(e => e.Kind == "started")?.At ?? started;
        var until = running ? DateTimeOffset.UtcNow : events.LastOrDefault()?.At ?? invocation;
        return new(Math.Max(planned, slices.Count), completed.Count, running ? active.Order().ToArray() : [],
            events.Count(e => e.Kind == "agent"), events.Count(e => e.Kind == "tool"), events.Count(e => e.Kind == "experiment"),
            events.Sum(e => e.InputTokens), events.Sum(e => e.OutputTokens), (until - invocation).TotalSeconds);
    }
}

/// <summary>One directory per run, one writer. Evidence, checkpoints and notifications
/// are immutable after publication; the report and delivery intent are atomic replacements.</summary>
public sealed class RunStore(string directory)
{
    public string Root { get; } = Path.GetFullPath(directory);

    public ReviewRun Create(ReviewRequest request, HarnessOptions options)
    {
        var id = Guid.NewGuid().ToString("N");
        var run = new ReviewRun(Path.Combine(Root, id));
        Directory.CreateDirectory(run.Path);
        var agent = options.Agents.GetValueOrDefault("default") ?? new();
        run.Write("run", new RunHeader(id, DateTimeOffset.UtcNow, request, options.Reviewer, options.ConfigurationId,
            new(options.Budget.Seconds, options.Budget.AgentSeconds, agent.Model, agent.Effort, options.Budget.MaxAgents, options.Budget.MaxTools)));
        return run;
    }

    public ReviewRun Open(string id)
    {
        if (!Guid.TryParseExact(id, "N", out var parsed)) throw new ArgumentException("Expected a run ID.");
        var run = new ReviewRun(Path.Combine(Root, parsed.ToString("N")));
        if (!run.Has("run")) throw new FileNotFoundException("Review run not found.");
        return run;
    }

    // Poll for new runs without deserializing every historical header and chat.
    public IEnumerable<string> Ids() => !Directory.Exists(Root) ? [] : Directory.EnumerateDirectories(Root)
        .Where(dir => Guid.TryParseExact(Path.GetFileName(dir), "N", out _) && File.Exists(Path.Combine(dir, "run.json")))
        .Select(dir => Path.GetFileName(dir));

    public IEnumerable<RunHeader> List() => Ids().Select(id => new ReviewRun(Path.Combine(Root, id)).Header)
        .OrderByDescending(header => header.Started);
}

public sealed partial class ReviewRun
{
    private readonly Lock _gate = new();
    private int? _sequence;
    public string Path { get; }
    internal ReviewRun(string path) => Path = path;
    public RunHeader Header => Read<RunHeader>("run");
    public bool HasSubject => Has("subject");
    public Subject Subject => Read<Subject>("subject");
    public bool Completed => Has("report");
    public bool Prepared => Has("prepared") && !Completed;
    public int CheckpointCount
    {
        get
        {
            var directory = System.IO.Path.Combine(Path, "steps");
            return Directory.Exists(directory) ? Directory.EnumerateFiles(directory, "*.json").Count() : 0;
        }
    }
    public ReviewReport Report => Read<ReviewReport>("report");
    public ReviewPlan? Plan => Has("plan") ? Read<ReviewPlan>("plan") : null;
    public ReviewHistory? History => Has("history") ? Read<ReviewHistory>("history") : null;
    private string FileName(string key) => System.IO.Path.Combine(Path, key + ".json");
    internal bool Has(string key) => File.Exists(FileName(key));
    internal T Read<T>(string key)
    {
        using var reader = new StreamReader(new FileStream(FileName(key), FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete));
        return ReviewJson.Read<T>(reader.ReadToEnd());
    }

    internal void Write<T>(string key, T value)
    {
        var path = FileName(key);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        var temp = path + $".{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(temp, ReviewJson.Write(value));
            File.Move(temp, path, true);
        }
        finally { File.Delete(temp); }
    }

    internal FileStream Acquire()
    {
        var stream = new FileStream(System.IO.Path.Combine(Path, "writer.lock"), FileMode.OpenOrCreate,
            FileAccess.Write, FileShare.None);
        _sequence = null;
        return stream;
    }

    public bool Running
    {
        get
        {
            var file = System.IO.Path.Combine(Path, "writer.lock");
            if (!File.Exists(file)) return false;
            try { using var stream = File.Open(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite); return false; }
            catch (IOException) { return true; }
        }
    }

    public void Cancel() => Write("cancel", true);
    internal void ClearCancellation() => File.Delete(FileName("cancel"));
    internal void DiscardUncommittedDelivery() => File.Delete(FileName("prepared"));
    public ReviewStatus Status
    {
        get
        {
            var header = Header;
            bool running = Running;
            var events = Events().ToArray();
            return new(header, events.LastOrDefault(), running, RunProgress.From(events, running, header.Started));
        }
    }
    public Evidence GetEvidence(string id) => id.Length == 64 && id.All(char.IsAsciiHexDigit)
        ? Read<Evidence>("evidence/" + id) : throw new ArgumentException("Expected an evidence ID.");
    public IEnumerable<Evidence> Evidence()
    {
        var dir = System.IO.Path.Combine(Path, "evidence");
        return Directory.Exists(dir) ? Directory.EnumerateFiles(dir, "*.json").Order()
            .Select(file => GetEvidence(System.IO.Path.GetFileNameWithoutExtension(file))) : [];
    }

    internal ReviewEvent Emit(string kind, string step, long input = 0, long output = 0)
    {
        lock (_gate)
        {
            _sequence ??= Events().LastOrDefault()?.Sequence ?? 0;
            int next = _sequence.Value + 1;
            var item = new ReviewEvent(next, DateTimeOffset.UtcNow, kind, step, input, output);
            Write($"events/{next:D8}", item);
            _sequence = next;
            return item;
        }
    }

    public IEnumerable<ReviewEvent> Events(int since = 0)
    {
        for (int seq = Math.Max(0, since) + 1; seq > 0 && Has($"events/{seq:D8}"); seq++)
            yield return Read<ReviewEvent>($"events/{seq:D8}");
    }

    public async IAsyncEnumerable<ReviewEvent> WatchAsync(int since = 0, [EnumeratorCancellation] CancellationToken ct = default)
    {
        do
        {
            bool running = Running;
            foreach (var item in Events(since))
            {
                ct.ThrowIfCancellationRequested();
                since = item.Sequence;
                yield return item;
            }
            if (!running) yield break;
            await Task.Delay(150, ct);
        } while (true);
    }
}

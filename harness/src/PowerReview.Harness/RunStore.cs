using System.Runtime.CompilerServices;

namespace PowerReview.Harness;

public sealed record RunHeader(string Id, DateTimeOffset Started, ReviewRequest Request, string Reviewer, string ConfigurationId);
public sealed record ReviewEvent(int Sequence, DateTimeOffset At, string Kind, string Step, long InputTokens = 0, long OutputTokens = 0);
public sealed record ReviewStatus(RunHeader Run, ReviewEvent? Latest, bool Running);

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
        run.Write("run", new RunHeader(id, DateTimeOffset.UtcNow, request, options.Reviewer, options.ConfigurationId));
        return run;
    }

    public ReviewRun Open(string id)
    {
        if (!Guid.TryParseExact(id, "N", out var parsed)) throw new ArgumentException("Expected a run ID.");
        var run = new ReviewRun(Path.Combine(Root, parsed.ToString("N")));
        if (!run.Has("run")) throw new FileNotFoundException("Review run not found.");
        return run;
    }

    public IEnumerable<RunHeader> List() => !Directory.Exists(Root) ? [] : Directory.EnumerateDirectories(Root)
        .Where(dir => Guid.TryParseExact(Path.GetFileName(dir), "N", out _) && File.Exists(Path.Combine(dir, "run.json")))
        .Select(dir => new ReviewRun(dir).Header).OrderByDescending(header => header.Started);
}

public sealed class ReviewRun
{
    private readonly Lock _gate = new();
    private int? _sequence;
    public string Path { get; }
    internal ReviewRun(string path) => Path = path;
    public RunHeader Header => Read<RunHeader>("run");
    public Subject Subject => Read<Subject>("subject");
    public ReviewReport Report => Read<ReviewReport>("report");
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
    public ReviewStatus Status => new(Header, Events().LastOrDefault(), Running);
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

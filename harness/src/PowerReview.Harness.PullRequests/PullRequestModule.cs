using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using PowerReview.Core.Auth;
using PowerReview.Core.Configuration;
using PowerReview.Core.Git;
using PowerReview.Core.Models;
using PowerReview.Core.Services;
using PowerReview.Core.Store;

namespace PowerReview.Harness.PullRequests;

/// <summary>Adapts an opened PowerReview resource to immutable, addressable parts.
/// Live drafts and conclusions are available to reconciliation, never to discovery.</summary>
public sealed partial class PullRequestModule : IReviewModule, IContextProvider, IReviewPublisher, IReviewHistorySource, IServiceWaitSource, IDisposable
{
    private readonly PowerReviewConfig _config;
    private readonly GitObjectReader _objects = new();
    private readonly string[] _guidance;
    private readonly string[] _peerWorkspaces;
    private readonly RunStore? _runs;
    public ReviewService Reviews { get; }
    public string Name => "pr";
    public IDisposable ObserveWaits(Action<TimeSpan> credit) => PowerReview.Core.Providers.AzureDevOps.AzureTraffic.ObserveWaits(credit);

    public PullRequestModule(PowerReviewConfig config, string[]? guidance = null, string[]? peerWorkspaces = null, RunStore? runs = null)
    {
        _config = config;
        _guidance = guidance ?? [];
        _peerWorkspaces = peerWorkspaces ?? [];
        _runs = runs;
        var store = new SessionStore(config);
        Reviews = new(store, new(store), config, new AuthResolver(config.Auth), new(store, config), objects: _objects);
    }

    public void Dispose() => _objects.Dispose();

    public async Task<Subject> CaptureAsync(ReviewTarget target, CancellationToken ct)
    {
        if (PowerReviewConfig.NormalizeWorkspace(target.Workspace) != _config.Workspace)
            throw new ArgumentException("Target workspace does not match the PowerReview store.");
        var url = target.Address;
        var id = target.Snapshot ?? (await Reviews.PrepareReviewSnapshotAsync(url, ct: ct)).Id;
        var snap = Reviews.GetReviewSnapshot(url, id);
        if (!string.Equals(url, snap.PullRequest.Url, StringComparison.Ordinal))
            throw new ArgumentException("Use the exact URL returned by PowerReview.");
        var meta = new Dictionary<string, string>
        {
            ["kind"] = Name, ["resource"] = snap.Resource, ["url"] = url, ["workspace"] = snap.Workspace,
            ["iteration"] = snap.Iteration.Id?.ToString() ?? "",
            ["provider"] = snap.Provider.Type.ToString(), ["organization"] = snap.Provider.Organization,
            ["project"] = snap.Provider.Project, ["repository"] = snap.Provider.Repository,
            ["source"] = snap.Iteration.SourceCommit!, ["target"] = snap.Iteration.TargetCommit!,
            ["base"] = snap.Iteration.CommonCommit ?? "", ["target_branch"] = snap.PullRequest.TargetBranch
        };
        var references = new List<Reference>();
        var overview = new StringBuilder().AppendLine(snap.PullRequest.Title)
            .AppendLine($"{snap.PullRequest.SourceBranch} -> {snap.PullRequest.TargetBranch}")
            .AppendLine(snap.PullRequest.Description).AppendLine(ReviewJson.Write(snap.PullRequest.WorkItems));
        if (snap.Checks != null) references.Add(new("checks", id, ReviewJson.Write(snap.Checks), false));
        foreach (var file in new[] { ".powerreview/review.md", ".powerreview/conventions.md", ".powerreview/config.json" }.Concat(_guidance).Distinct())
        {
            var required = _guidance.Contains(file);
            try
            {
                var read = await Reviews.GetSnapshotFileAsync(url, id, file, "target", limit: 2000, ct: ct);
                if (read.IsError || read.Content is null || read.Content.Length > 65536 || read.TotalLines > 2000)
                    throw new InvalidDataException("Invalid or oversized guidance: " + file);
                references.Add(new(file, $"{meta["target"]}:{file}", read.Content, false));
                overview.AppendLine($"Repository guidance ({file}, target): {read.Content}");
            }
            catch (GitException e) when (!required && e.Message.StartsWith("File not found at revision:", StringComparison.Ordinal)) { }
        }
        HashSet<string>? changed = null;
        if (target.Since != null)
        {
            var delta = Reviews.GetSnapshotChanges(url, target.Since, id);
            changed = [.. delta.AddedFiles, .. delta.ChangedFiles, .. delta.UnverifiedFiles];
            overview.AppendLine($"Re-review since {target.Since}. No longer in change: {string.Join(", ", delta.RemovedFiles)}.");
        }
        var parts = new List<ReviewPart>();
        var hostedWithoutGit = snap.Provider.Type != ProviderType.Local && !Reviews.GetBrief(url).Capabilities.RepositoryAccess;
        foreach (var file in snap.Files)
        {
            ct.ThrowIfCancellationRequested();
            var topic = $"{file.ChangeType} {file.OriginalPath ?? file.Path}";
            if (changed != null && !changed.Contains(file.Path))
            {
                parts.Add(new($"p{parts.Count + 1}", new(file.Path), "", Excluded: "Unchanged since selected snapshot", Topic: topic));
                continue;
            }
            try
            {
                if (hostedWithoutGit)
                {
                    await AddHostedFileAsync(parts, url, id, file, topic, ct);
                    continue;
                }
                var hunks = await Reviews.GetSnapshotHunksAsync(url, id, file.Path, ct);
                foreach (var hunk in hunks) AddHunk(parts, file.Path, topic, hunk.Patch);
                if (hunks.Length == 0)
                    parts.Add(new($"p{parts.Count + 1}", new(file.Path), topic,
                        file.ChangeType == ChangeType.Rename ? null : "No text hunk (binary, metadata or empty file)", Topic: topic));
            }
            catch (Exception e) when (e is GitException or ReviewServiceException or InvalidDataException or HttpRequestException)
            {
                parts.Add(new($"p{parts.Count + 1}", new(file.Path), topic, "Pinned patch unavailable: " + e.GetType().Name, Topic: topic));
            }
        }
        return new(snap.Comparison, id, snap.PullRequest.Title, overview.ToString(), parts.ToArray(), references.ToArray(), meta);
    }

    // The hosted provider can serve blobs at immutable revisions without a local
    // repository. Show both complete versions explicitly; don't invent a patch.
    private async Task AddHostedFileAsync(List<ReviewPart> parts, string url, string id, ChangedFile file, string topic, CancellationToken ct)
    {
        var versions = new List<(string side, string content)>();
        async Task Read(string side, string path)
        {
            var text = await Reviews.GetSnapshotFileAsync(url, id, path, side, ct: ct);
            if (text.IsError || text.Content == null) throw new InvalidDataException("Unavailable text.");
            versions.Add((side, text.Content));
        }
        if (file.ChangeType != ChangeType.Add) await Read("left", file.OriginalPath ?? file.Path);
        if (file.ChangeType != ChangeType.Delete) await Read("right", file.Path);
        foreach (var (side, content) in versions)
        {
            var lines = content.ReplaceLineEndings("\n").Split('\n');
            int number = 1;
            while (number <= lines.Length)
            {
                int first = number;
                var block = new StringBuilder();
                do
                {
                    string line = lines[number - 1];
                    if (line.Length > 6000) throw new InvalidDataException("Oversized source line.");
                    block.Append(number++).Append(": ").AppendLine(line);
                } while (number <= lines.Length && block.Length + lines[number - 1].Length < 6000);
                parts.Add(new($"p{parts.Count + 1}", new(file.Path, first, number - 1, side), block.ToString(),
                    Topic: topic + " (hosted full " + side + " version, absolute lines; compare with other side)"));
            }
        }
    }

    // Split large hunks on whole diff lines. A deletion retains its original-side
    // coordinates even for a renamed file; IDs address pieces, not entire paths.
    internal static void AddHunk(List<ReviewPart> parts, string path, string topic, string patch)
    {
        var lines = patch.ReplaceLineEndings("\n").Split('\n');
        var header = Regex.Match(lines[0], @"^@@ -(\d+)(?:,\d+)? \+(\d+)(?:,\d+)? @@(.*)$");
        if (!header.Success) throw new InvalidDataException("Invalid diff header.");
        int left = int.Parse(header.Groups[1].Value), right = int.Parse(header.Groups[2].Value);
        int firstLeft = left, firstRight = right;
        var text = new StringBuilder();
        bool oversized = false;
        void Flush()
        {
            if (text.Length == 0) return;
            Location? a = left > firstLeft ? new(path, firstLeft, left - 1, "left") : null;
            Location? b = right > firstRight ? new(path, firstRight, right - 1, "right") : null;
            if (a != null || b != null)
                parts.Add(new($"p{parts.Count + 1}", b ?? a!, text.ToString(), oversized ? "Oversized diff line" : null,
                    Topic: topic + header.Groups[3].Value, Alternate: b == null ? null : a));
            firstLeft = left;
            firstRight = right;
            text.Clear();
            oversized = false;
        }
        foreach (var line in lines.Skip(1))
        {
            if (line.Length == 0 || line[0] == '\\') continue;
            if (text.Length + line.Length > 6000) Flush();
            if (line.Length > 6000) oversized = true;
            text.Append(line[0]).Append(' ').Append(line[0] == '+' ? "-" : (left++).ToString())
                .Append(':').Append(line[0] == '-' ? "-" : (right++).ToString()).Append(' ')
                .AppendLine(line[1..Math.Min(line.Length, 6000)]);
        }
        Flush();
    }

    public string? Repository(Subject subject)
    {
        var s = Reviews.Session(subject.Metadata["url"]);
        if (s.Id != subject.Metadata["resource"] || s.Workspace != subject.Metadata["workspace"])
            throw new InvalidOperationException("Workspace mismatch.");
        return s.Git.RepoPath ?? s.Git.WorktreePath;
    }

    public Task<IReadOnlyList<ReviewTool>> ToolsAsync(string runId, Subject subject, CancellationToken ct)
    {
        var url = subject.Metadata["url"];
        var root = Repository(subject);
        var snap = Reviews.GetReviewSnapshot(url, subject.Snapshot);
        var tools = new List<ReviewTool>
        {
            new("source_read", "Read any pinned repository file. {path, side?:right|left|target, offset?:1, limit?:100}. left is merge base.", async (args, token) =>
            {
                string side = args.Optional("side") ?? "right", path = args.Required("path");
                if (side == "left") path = snap.Files.FirstOrDefault(f => f.Path == path)?.OriginalPath ?? path;
                var offset = args.TryGetProperty("offset", out var start) ? Math.Max(1, start.GetInt32()) : 1;
                var limit = args.TryGetProperty("limit", out var count) ? Math.Clamp(count.GetInt32(), 1, 500) : 100;
                var result = await Reviews.GetSnapshotFileAsync(url, subject.Snapshot, path, side, offset, limit, token);
                if (result.IsError) throw new InvalidDataException(result.ErrorMessage);
                return new(path, ReviewJson.Write(result), subject.Metadata[side switch { "left" => "base", "target" => "target", _ => "source" }]);
            })
        };
        if (root != null)
        {
            tools.Add(new("source_search", "Search repository contents for a literal or list paths containing it. {query, paths?:true, side?:right|left|target, offset?:0}. Returns up to 100 matches.", async (args, token) =>
            {
                var query = args.Required("query");
                var rev = subject.Metadata[(args.Optional("side") ?? "right") switch
                {
                    "right" => "source", "left" => "base", "target" => "target", _ => throw new ArgumentException("Invalid side.")
                }];
                if (rev.Length == 0) throw new InvalidOperationException("Missing revision.");
                var paths = args.TryGetProperty("paths", out var names) && names.GetBoolean();
                var offset = args.TryGetProperty("offset", out var start) ? Math.Max(0, start.GetInt32()) : 0;
                string[] command = paths ? ["ls-tree", "-r", "--name-only", "-z", rev] :
                    ["grep", "--no-textconv", "-n", "-I", "-F", "-e", query, rev, "--"];
                var text = await GitOperations.RunAsync(command, root, ct: token, raw: true, maxChars: 8000000, diffExitCode: !paths);
                var results = text.Split(paths ? '\0' : '\n', StringSplitOptions.RemoveEmptyEntries)
                    .Where(s => !paths || s.Contains(query, StringComparison.OrdinalIgnoreCase)).Skip(offset).Take(100);
                return new("git:" + rev, string.Join('\n', results), rev);
            }));
        }
        return Task.FromResult<IReadOnlyList<ReviewTool>>(tools);
    }
}

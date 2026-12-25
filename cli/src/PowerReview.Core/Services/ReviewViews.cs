using System.Text.Json;
using System.Text.RegularExpressions;
using PowerReview.Core.Git;
using PowerReview.Core.Models;
using PowerReview.Core.Providers.AzureDevOps;

namespace PowerReview.Core.Services;

// Public, presentation-independent read models shared by interactive clients and MCP.
public record ReviewCapabilities(bool Local, bool Remote, bool Iterations, bool InlineSuggestions,
    bool Reactions, bool RequiredReviewers, bool BuildPolicies, bool Proposals, bool RepositoryAccess);
public record ReviewReadiness(bool Ready, List<string> Blockers, List<string> Warnings);
public record DiffSide(string Path, string Revision, string? Text, bool Missing, bool Binary);
public record DiffView(DiffSide Left, DiffSide Right, string Path, int? Iteration, int? BaseIteration);
public record FileProgress(ChangedFile File, bool Reviewed, bool Changed, int Unread, int Active, int Drafts);
public record ReviewDelta(string? Commit, int? Iteration, FileProgress[] Files, NewRepliesResult Replies,
    string[] Outdated, string[] Revisit, int NewCommits, ReviewReadiness Readiness);
public record ReviewBrief(string Id, string Url, string Title, string Author, string Source, string Target, long Revision,
    IterationMeta Iteration, ReviewMetadata Metadata, ReviewCapabilities Capabilities, ReviewReadiness Readiness,
    int Unread, Dictionary<string, int> Agents, string? WorkingDirectory, string? Warning, string Workspace = "default");
public record ReviewRules(string[]? Ignore = null, string[]? Focus = null, string? MinimumSeverity = null,
    Dictionary<string, string>? Templates = null);
public record ReviewInstructions(ReviewRules Review, string? Instructions, string? Conventions);
public record DiffHunk(int Index, string Patch);
public record ResultPage<T>(int Total, int Offset, T[] Items)
{
    public static ResultPage<T> From(IEnumerable<T> source, int offset, int limit)
    {
        if (offset < 0 || limit is < 1 or > 500) throw new ArgumentException("Use offset >= 0 and limit 1..500.");
        var all = source.ToArray();
        return new(all.Length, offset, all.Skip(offset).Take(limit).ToArray());
    }
}

public sealed partial class ReviewService
{
    public static ReviewCapabilities Capabilities(ReviewSession session)
    {
        var local = session.Provider.Type == ProviderType.Local;
        var git = Directory.Exists(session.Git.RepoPath);
        return new(local, !local, session.Iteration.Id.HasValue, !local, !local, !local, !local,
            git && !local && session.PullRequest.ForkUrl == null, git);
    }

    public static ReviewReadiness Readiness(ReviewSession session)
    {
        var blockers = new List<string>();
        var warnings = new List<string>();
        var m = session.Metadata;
        var pr = session.PullRequest;
        if (pr.IsDraft) blockers.Add("Draft PR");
        if (pr.Status != PullRequestStatus.Active) blockers.Add($"PR is {pr.Status}");
        if (m.State.HasMergeConflicts) blockers.Add("Merge conflicts");
        if (m.Reviewers.RequiredPending > 0) blockers.Add($"{m.Reviewers.RequiredPending} required reviewer(s) pending");
        if (pr.Reviewers.Any(r => r.IsRequired && r.Vote < 0)) blockers.Add("Required reviewer requested changes");
        if (session.DraftOperations.Values.Any(o => o.Finding?.Blocking == true && o.Status != DraftStatus.Submitted))
            blockers.Add("Blocking findings pending");
        var active = ActiveThreads(session).Count();
        if (active > 0) warnings.Add($"{active} active discussions");
        if (session.Threads.SyncedAt == null && session.LocalReview == null) warnings.Add("Discussions have not been synced");
        if (m.Review.ReviewedFiles < m.Files.Total) warnings.Add($"{m.Files.Total - m.Review.ReviewedFiles} files to review");
        if (session.DraftOperations.Values.Any(o => o.Outdated)) warnings.Add("Outdated drafts");
        if (session.Git.Warning != null) warnings.Add(session.Git.Warning);
        if (session.Checks is { } report && report.Commit == session.Iteration.SourceCommit)
        {
            warnings.AddRange(report.Warnings);
            foreach (var item in report.Items.Where(i => i.State.ToLowerInvariant() is not ("approved" or "succeeded" or "passed" or "notapplicable" or "skipped")))
                (item.Required ? blockers : warnings).Add($"{item.Name}: {item.State}");
        }
        else if (session.LocalReview == null) warnings.Add("Checks not fetched for this commit");
        return new(blockers.Count == 0 && warnings.Count == 0, blockers, warnings);
    }

    // A single compact entry benefits status polling without retaining full PR
    // graphs. Rehydrate a private copy for callers, and recheck local availability.
    private sealed record CachedBrief(string Id, string Stamp, string? Repo, bool Available, byte[] Json);
    private volatile CachedBrief? _brief;

    public ReviewBrief GetBrief(string url)
    {
        var id = SessionIdFor(url);
        return _store.ReadView<ReviewBrief>(id, stamp =>
        {
            var hit = _brief;
            return hit?.Id == id && hit.Stamp == stamp && Directory.Exists(hit.Repo) == hit.Available
                ? JsonSerializer.Deserialize<ReviewBrief>(hit.Json) : null;
        }, (stamp, s) =>
        {
            var brief = Brief(s);
            var bytes = JsonSerializer.SerializeToUtf8Bytes(brief);
            if (bytes.Length <= 64 * 1024)
                _brief = new(id, stamp, s.Git.RepoPath, brief.Capabilities.RepositoryAccess, bytes);
            return brief;
        }) ?? throw new ReviewServiceException($"No session found for PR {url}. Run 'powerreview open --pr-url {url}' first.");
    }

    private static ReviewBrief Brief(ReviewSession s)
    {
        var pr = s.PullRequest;
        return new(s.Id, pr.Url, pr.Title, pr.Author.Name, pr.SourceBranch, pr.TargetBranch, s.Revision,
            s.Iteration, s.Metadata, Capabilities(s), Readiness(s), Replies(s, "all").TotalComments,
            s.Review.AgentCheckpoints.Keys.ToDictionary(name => name, name => s.Files.Count(f => IsReviewed(s, f, name))),
            s.Git.WorktreePath ?? s.Git.RepoPath, s.Git.Warning, s.Workspace);
    }

    public async Task<ReviewDelta> CatchUpAsync(string url, string? agent = null, CancellationToken ct = default)
    {
        var s = ResolveSession(url);
        var replies = Replies(s, "all");
        var unread = replies.Threads.ToLookup(t => t.FilePath);
        var active = ActiveThreads(s).ToLookup(t => t.FilePath);
        var drafts = s.DraftOperations.Values.Where(o => o.Status != DraftStatus.Submitted).ToLookup(o => o.FilePath);
        var reviewed = agent == null ? s.Review.ReviewedFiles.ToHashSet() : null;
        var changed = agent == null ? s.Review.ChangedSinceReview.ToHashSet() : null;
        var files = s.Files.Select(file =>
            {
                var done = reviewed?.Contains(file.Path) ?? IsReviewed(s, file, agent);
                return new FileProgress(file, done, changed?.Contains(file.Path) ?? (!done && Checkpoint(s, file.Path, agent) != null),
                    unread[file.Path].Sum(t => t.Comments.Count), active[file.Path].Count(), drafts[file.Path].Count());
            })
            .Where(f => !f.Reviewed || f.Unread > 0 || f.Active > 0 || f.Drafts > 0).OrderByDescending(f => f.Changed).ToArray();
        var affected = files.Where(f => f.Changed).Select(f => f.File.Path).ToHashSet();
        var baseline = agent == null ? s.Review.ReviewedSourceCommit : s.Review.AgentCheckpoints.GetValueOrDefault(agent)?.Values.MaxBy(p => p.At)?.Commit;
        int count = 0;
        if (baseline != null && baseline != s.Iteration.SourceCommit && s.Git.RepoPath != null && s.LocalReview?.Mode is not ("staged" or "working-tree"))
        {
            var log = await GitOperations.TryRunAsync(["rev-list", "--count", $"{baseline}..{s.Iteration.SourceCommit}"], s.Git.RepoPath, ct: ct);
            int.TryParse(log.Stdout, out count);
        }
        return new(s.Iteration.SourceCommit, s.Iteration.Id, files, replies,
            s.DraftOperations.Where(p => p.Value.Outdated).Select(p => p.Key).ToArray(),
            s.DraftOperations.Where(p => p.Value.Status == DraftStatus.Submitted && affected.Contains(p.Value.FilePath))
                .Select(p => p.Key).ToArray(), count, Readiness(s));
    }

    public static IEnumerable<CommentThread> ActiveThreads(ReviewSession s) => s.Threads.Items
        .Where(t => !t.IsDeleted && t.Status is ThreadStatus.Active or ThreadStatus.Pending);

    public ReviewInstructions GetInstructions(string url) => GetInstructions(ResolveSession(url));

    private static ReviewInstructions GetInstructions(ReviewSession s)
    {
        var root = s.Git.WorktreePath ?? s.Git.RepoPath;
        string? Read(string name)
        {
            if (root == null) return null;
            var file = new FileInfo(Path.Combine(root, ".powerreview", name));
            if (!file.Exists || file.LinkTarget != null || file.Directory?.LinkTarget != null) return null;
            if (file.Length > 64 * 1024) throw new ReviewServiceException($"Review file too large: {name}");
            return File.ReadAllText(file.FullName);
        }
        var rules = Read("config.json") is { } json ? JsonSerializer.Deserialize<ReviewInstructions>(json,
            new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower })?.Review : null;
        return new(rules ?? new(), Read("review.md"), Read("conventions.md"));
    }

    public Task<ReadFileResult> ReadSnapshotAsync(string url, string path, int offset = 1, int? limit = null, CancellationToken ct = default)
        => ReadFileAsync(ResolveSession(url), path, offset, limit, ct);

    private async Task<ReadFileResult> ReadFileAsync(ReviewSession s, string path, int offset, int? limit, CancellationToken ct)
    {
        if (limit < 0) throw new ArgumentException("Line limit must be non-negative.");
        var root = s.Git.RepoPath ?? s.Git.WorktreePath;
        path = path.Replace('\\', '/');
        if (path.StartsWith('/') || path.Split('/').Any(segment => segment is "" or "." or ".."))
            throw new ArgumentException("Use a relative path within the review.");
        if (s.Iteration.SourceCommit == null)
            return root == null ? ReadFileResult.Error("No revision available.") : WorktreeFileService.ReadFile(root, path, offset, limit);
        offset = Math.Max(1, offset);
        using var owned = _objects == null ? new GitObjectReader() : null;
        var window = await ReadWindowAsync(_objects ?? owned!, s, root, s.Iteration.SourceCommit, path, new(offset, limit), ct)
            ?? throw new GitException($"File not found at revision: {path}");
        if (window.Binary) return ReadFileResult.Error($"Cannot read binary file: '{path}'");
        return new()
        {
            Path = path,
            Content = string.Join('\n', window.Lines),
            TotalLines = window.Total,
            Offset = offset,
            Limit = limit
        };
    }

    private async Task<string> RemoteBlobAsync(AzDoProvider azure, ReviewSession s, string path, string revision, CancellationToken ct)
    {
        Task<string> Fetch(CancellationToken token) => azure.GetBlobAsync(path, revision, _config.MaxDiffChars, token);
        if (!_config.Cache.Enabled || !_config.Cache.CacheRemoteContent || !IsObjectId(revision)) return await Fetch(ct);
        var user = await VerifyCacheIdentityAsync(s, azure, ct);
        return await _reads.ReadAsync(new { kind = "azure-blob", s.Provider, s.PullRequest.RepositoryId,
            collection = _connections.Resolve(s.Provider.Organization).Collection, account = user.Id, revision, path, _config.MaxDiffChars }, Fetch, ct);
    }

    private async Task<TextWindow?> ReadWindowAsync(GitObjectReader objects, ReviewSession session, string? root, string revision,
        string path, LineRange range, CancellationToken ct)
    {
        if (root != null) return (await objects.ReadAsync(root, revision, path, _config.MaxDiffChars, ct, range, _reads, CacheGit))?.Window;
        try
        {
            var text = await RemoteBlobAsync((await RemoteAsync(session.PullRequest.Url, ct, session)).Azure, session, path, revision, ct);
            return await TextWindow.ReadAsync(new StringReader(text), range, _config.MaxDiffChars, ct);
        }
        catch (HttpRequestException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound) { return null; }
    }

    public async Task<ListFilesResult> SnapshotFilesAsync(string url, string? directory, string? pattern, bool recursive, CancellationToken ct,
        int offset = 0, int? limit = null)
    {
        if (offset < 0 || limit < 0) throw new ArgumentException("Offset and limit must be non-negative.");
        var session = ResolveSession(url);
        var root = session.Git.RepoPath ?? session.Git.WorktreePath ?? throw new ReviewServiceException("A local checkout is required to list files.");
        if (session.Iteration.SourceCommit == null) return WorktreeFileService.ListFiles(root, directory, pattern, recursive, offset, limit, ct);
        var dir = (directory ?? "").Replace('\\', '/').Trim('/');
        if (dir == ".") dir = "";
        if (dir.Split('/').Contains("..")) throw new ArgumentException("Use a repository-relative directory.");
        var tree = session.Iteration.SourceCommit + (dir == "" ? "" : ":" + dir);
        var args = new List<string> { "ls-tree", "-z" };
        if (recursive) args.Add("-r");
        args.Add(tree);
        var entries = new List<FileEntry>();
        var count = 0;
        await GitOperations.RunAsync(args, root, ct: ct, nullTerminatedRecord: record =>
        {
            var separator = record.IndexOf('\t');
            if (separator < 0) throw new GitException("Invalid ls-tree entry.");
            var path = record.AsSpan(separator + 1);
            var name = path[(path.LastIndexOf('/') + 1)..];
            var isDirectory = record.AsSpan(0, separator).Contains(" tree ", StringComparison.Ordinal);
            if (!isDirectory && pattern != null && !System.IO.Enumeration.FileSystemName.MatchesSimpleExpression(pattern, name)) return;
            if (count++ < offset || entries.Count >= limit) return;
            entries.Add(new() { Path = dir == "" ? path.ToString() : string.Concat(dir, "/", path), Name = name.ToString(), Type = isDirectory ? "directory" : "file" });
        });
        return new() { BasePath = dir == "" ? "." : dir, Entries = entries, TotalCount = count };
    }

    public string Permalink(string url, string? path = null, int? line = null, int? end = null, int? threadId = null, string side = "right")
    {
        var s = ResolveSession(url);
        if (s.LocalReview != null) throw new ReviewServiceException("Local reviews have no web permalink.");
        var canonical = new UriBuilder(s.PullRequest.Url.Contains("://") ? s.PullRequest.Url : "https://" + s.PullRequest.Url) { Fragment = "", Query = "" };
        if (threadId != null) canonical.Query = $"discussionId={threadId}";
        else if (path != null)
        {
            canonical.Query = $"path={Uri.EscapeDataString("/" + RequireFile(s, path).Path)}" +
                (line != null ? $"&line={line}&lineEnd={(end ?? line) + 1}&lineStyle=plain&lineSide={side}" : "") +
                (s.Iteration.Id == null ? "" : $"&iteration={s.Iteration.Id}");
        }
        return canonical.Uri.AbsoluteUri;
    }

    public IEnumerable<ChangedFile> Unreviewed(string url, string? agent = null, bool includeIgnored = false)
    {
        var s = ResolveSession(url);
        var patterns = includeIgnored ? [] : GetInstructions(s).Review.Ignore ?? [];
        var reviewed = agent == null ? s.Review.ReviewedFiles.ToHashSet() : null;
        return s.Files.Where(f => !(reviewed?.Contains(f.Path) ?? IsReviewed(s, f, agent)) && !patterns.Any(p => Glob(p, f.Path)));
    }

    private static bool Glob(string pattern, string path)
    {
        var glob = Regex.Escape(pattern).Replace(@"\*\*/", "(?:.*/)?").Replace(@"\*\*", ".*").Replace(@"\*", "[^/]*").Replace(@"\?", "[^/]");
        return Regex.IsMatch(path, "^" + glob + "$", RegexOptions.NonBacktracking, TimeSpan.FromMilliseconds(100));
    }

    public async Task<ChangedFile[]> ComparisonFilesAsync(string url, int? from, int? to, CancellationToken ct = default)
    {
        var s = ResolveSession(url);
        if (from == null && (to == null || to == s.Iteration.Id)) return s.Files.ToArray();
        var end = to ?? s.Iteration.Id ?? throw new ReviewServiceException("Choose a destination iteration.");
        if (end < 1 || from < 1 || from >= end) throw new ArgumentException("Choose an earlier base iteration.");
        var history = s.Review.Iterations.Append(s.Iteration).ToList();
        if (s.LocalReview == null && (history.All(i => i.Id != end) || from != null && history.All(i => i.Id != from)))
            history = await IterationsAsync(url, ct);
        var right = history.LastOrDefault(i => i.Id == end) ?? throw new ReviewServiceException("Unknown destination iteration.");
        var left = from.HasValue ? history.LastOrDefault(i => i.Id == from)?.SourceCommit : right.CommonCommit;
        if (s.LocalReview == null)
        {
            var (_, azure) = await RemoteAsync(url, ct, s);
            return (await azure.GetIterationChangesAsync(s.PullRequest.Id, end, from ?? 0, ct)).ToArray();
        }
        if (left == null || right.SourceCommit == null || s.Git.RepoPath == null) throw new ReviewServiceException("Local iteration unavailable.");
        return (await GitChangesAsync(s.Git.RepoPath, left, right.SourceCommit, ct)).ToArray();
    }

    public async Task<DiffView> GetDiffViewAsync(string url, string path, bool sinceReview = false, int? from = null,
        int? to = null, string? agent = null, CancellationToken ct = default)
    {
        var s = ResolveSession(url);
        var file = FindChangedFile(s, path);
        if (from.HasValue || to.HasValue && to != s.Iteration.Id)
            file = (await ComparisonFilesAsync(url, from, to, ct)).FirstOrDefault(f => f.Path == path);
        if (file == null) throw new ReviewServiceException("File not found in this review.");
        var dir = s.Git.RepoPath ?? s.Git.WorktreePath;
        IterationMeta At(int id) => s.Review.Iterations.LastOrDefault(i => i.Id == id)
            ?? throw new ReviewServiceException($"Iteration {id} unavailable. Refresh iteration history.");
        if (s.LocalReview == null && ((to.HasValue && s.Review.Iterations.All(i => i.Id != to)) ||
            (from.HasValue && s.Review.Iterations.All(i => i.Id != from))))
            s.Review.Iterations = await IterationsAsync(url, ct);
        var iteration = to.HasValue ? At(to.Value) : s.Iteration;
        var right = iteration.SourceCommit ?? throw new ReviewServiceException("No source revision.");
        string? left;
        if (from.HasValue) left = At(from.Value).SourceCommit;
        else if (sinceReview) left = Checkpoint(s, file.Path, agent)?.Commit
            ?? (agent == null ? s.Review.ReviewedSourceCommit : null);
        else
        {
            left = iteration.CommonCommit;
            if (left == null && dir != null && iteration.TargetCommit != null)
                left = await GitOperations.RunAsync(["merge-base", iteration.TargetCommit, right], dir, ct: ct);
        }
        if (left == null) throw new ReviewServiceException("Missing base revision. Review the full diff first.");
        if (left == right) throw new ReviewServiceException("No changes between these revisions.");
        using var owned = _objects == null ? new GitObjectReader() : null;
        var objects = _objects ?? owned!;
        AzDoProvider? azure = null;
        if (dir == null || (s.LocalReview == null && (!Directory.Exists(dir) ||
            !await objects.HasRevisionsAsync(dir, [left, right], ct))))
        {
            dir = null;
            azure = (await ResolveSessionAndProviderAsync(url, ct, s)).Provider as AzDoProvider;
        }
        async Task<DiffSide> Read(string revision, string name)
        {
            string text;
            if (dir != null)
            {
                var blob = await objects.ReadAsync(dir, revision, name, _config.MaxDiffChars, ct, shared: _reads, cache: CacheGit);
                if (blob == null) return new(name, revision, null, true, false);
                text = blob.Text!;
            }
            else if (azure != null)
            {
                try { text = await RemoteBlobAsync(azure, s, name, revision, ct); }
                catch (HttpRequestException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound) { return new(name, revision, null, true, false); }
            }
            else throw new ReviewServiceException("No repository available.");
            var binary = text.Contains('\0');
            return new(name, revision, binary ? null : text, false, binary);
        }
        var oldName = file.OriginalPath ?? file.Path;
        var a = await Read(left, oldName);
        if (a.Missing && oldName != file.Path) a = await Read(left, file.Path);
        var b = await Read(right, file.Path);
        if (b.Missing && oldName != file.Path) b = await Read(right, oldName);
        if (a.Missing && b.Missing) throw new ReviewServiceException("File absent from both revisions.");
        return new(a, b, file.Path, iteration.Id, from ?? (sinceReview ? Checkpoint(s, file.Path, agent)?.Iteration ?? s.Review.ReviewedIterationId : null));
    }

    /// <summary>One file as it was at a commit, read from the local clone when that has it. Null when the
    /// file did not exist there or isn't text.</summary>
    public async Task<string?> FileAtAsync(string url, string path, string revision, CancellationToken ct = default)
    {
        if (!IsObjectId(revision)) throw new ArgumentException("Expected a commit.");
        var s = ResolveSession(url);
        var dir = s.Git.RepoPath ?? s.Git.WorktreePath;
        using var owned = _objects == null ? new GitObjectReader() : null;
        var objects = _objects ?? owned!;
        string? text;
        if (dir != null && Directory.Exists(dir) && await objects.HasRevisionsAsync(dir, [revision], ct))
            text = (await objects.ReadAsync(dir, revision, path, _config.MaxDiffChars, ct, shared: _reads, cache: CacheGit))?.Text;
        else if (s.LocalReview != null) throw new ReviewServiceException("The commit is not in this repository.");
        else
        {
            try { text = await RemoteBlobAsync((await RemoteAsync(url, ct, s)).Azure, s, path, revision, ct); }
            catch (HttpRequestException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound) { return null; }
        }
        return text == null || text.Contains('\0') ? null : text;
    }

    public async Task<DiffHunk[]> GetHunksAsync(string url, string file, bool incremental = false, CancellationToken ct = default)
    {
        var patch = incremental ? await GetIterationDiffAsync(url, file, ct) : (await GetFileDiffWithPatchAsync(url, file, ct)).Diff;
        return SplitHunks(patch);
    }

    internal static DiffHunk[] SplitHunks(string patch) => Regex.Split(patch, "(?m)(?=^@@ )")
        .Where(p => p.StartsWith("@@ ")).Select((p, i) => new DiffHunk(i, p)).ToArray();

    public async Task<object> CodeContextAsync(string url, string file, int line, int radius = 10, string side = "right", CancellationToken ct = default)
    {
        if (line < 1 || radius is < 0 or > 250 || side is not ("left" or "right")) throw new ArgumentException("Invalid context request.");
        var session = ResolveSession(url);
        var change = RequireFile(session, file);
        var root = session.Git.RepoPath ?? session.Git.WorktreePath;
        var iteration = session.Iteration;
        var revision = iteration.SourceCommit ?? throw new ReviewServiceException("No source revision.");
        if (side == "left")
            revision = iteration.CommonCommit ?? (root != null && iteration.TargetCommit != null
                ? await GitOperations.RunAsync(["merge-base", iteration.TargetCommit, revision], root, ct: ct)
                : throw new ReviewServiceException("Missing base revision. Review the full diff first."));
        var path = side == "left" ? change.OriginalPath ?? change.Path : change.Path;
        var start = Math.Max(1, line - radius);
        var range = new LineRange(start, line - start + radius + 1, IncludeTrailingEmpty: true);
        using var owned = _objects == null ? new GitObjectReader() : null;
        var window = await ReadWindowAsync(_objects ?? owned!, session, root, revision, path, range, ct);
        if (window == null && change.OriginalPath != null && change.OriginalPath != change.Path)
        {
            path = side == "left" ? change.Path : change.OriginalPath;
            window = await ReadWindowAsync(_objects ?? owned!, session, root, revision, path, range, ct);
        }
        if (window == null || window.Binary) throw new ReviewServiceException("No text on this side.");
        return new { Path = path, Revision = revision, start, lines = window.Lines };
    }
}

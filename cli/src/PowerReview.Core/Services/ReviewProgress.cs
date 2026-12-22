using PowerReview.Core.Git;
using PowerReview.Core.Models;
using PowerReview.Core.Providers;
using PowerReview.Core.Providers.AzureDevOps;

namespace PowerReview.Core.Services;

public sealed partial class ReviewService
{
    private string? ResolveRepository(ParsedUrl parsed, string? repoPath)
    {
        var name = $"{parsed.Organization}/{parsed.Project}/{parsed.Repository}";
        return repoPath ?? _config.Git.Repositories.FirstOrDefault(p => p.Key.Equals(name, StringComparison.OrdinalIgnoreCase)).Value
            ?? _config.Git.RepoBasePath;
    }

    // An editor's current directory is only a hint, never an explicit repository
    // selection. An inbox can be opened from an entirely unrelated project.
    public async Task<string?> DiscoverRepositoryAsync(string url, string cwd, CancellationToken ct)
    {
        var parsed = UrlParser.Parse(url) ?? throw new ReviewServiceException("Invalid PR URL.");
        if (parsed.ProviderType == ProviderType.Local) return null;
        var configured = ResolveRepository(parsed, null);
        var canonical = RepositoryInventoryService.Key(parsed);
        if (configured != null)
        {
            if (Directory.Exists(configured)) await VerifyOriginAsync(parsed, configured, ct);
            return configured;
        }
        if (_config.Git.SearchRoots.Length > 0 || _config.Git.ReviewCloneRoot != null)
        {
            var inventory = new RepositoryInventoryService(_config);
            var match = (await inventory.ScanAsync(ct)).Items.Find(i => canonical.Equals(i.Key, StringComparison.OrdinalIgnoreCase));
            if (match?.Path != null) return match.Path;
            if (match?.Availability == "can_prepare" && _config.Git.AutoPrepareReviewClone) return await inventory.PrepareAsync(url, ct);
            if (match?.Availability is "ambiguous" or "wrong_origin" or "can_prepare") return null;
        }
        if (canonical.Equals(await RepositoryInventoryService.OriginAsync(cwd, ct), StringComparison.OrdinalIgnoreCase))
            return await GitOperations.GetRepoRootAsync(cwd, ct);
        return null;
    }

    private static async Task VerifyOriginAsync(ParsedUrl parsed, string path, CancellationToken ct)
    {
        if (!RepositoryInventoryService.Key(parsed).Equals(await RepositoryInventoryService.OriginAsync(path, ct), StringComparison.OrdinalIgnoreCase))
            throw new ReviewServiceException("Configured clone has a missing or mismatched origin. Run 'powerreview repos validate'.");
    }

    private static void VerifyExpected(IterationMeta iteration, string? source, string? target)
    {
        if (source != null && !source.Equals(iteration.SourceCommit, StringComparison.OrdinalIgnoreCase) ||
            target != null && !target.Equals(iteration.TargetCommit, StringComparison.OrdinalIgnoreCase))
            throw new ReviewServiceException("The source or target revision changed since discovery. Refresh before dispatching.");
    }

    internal static async Task EnsureCommitsAsync(string path, string source, string target, string? fork,
        IterationMeta iteration, CancellationToken ct)
    {
        foreach (var (branch, commit, remote) in new[] { (source, iteration.SourceCommit, fork ?? "origin"), (target, iteration.TargetCommit, "origin") })
        {
            if (commit == null || string.IsNullOrEmpty(branch)) continue;
            if ((await GitOperations.TryRunAsync(["cat-file", "-e", commit + "^{commit}"], path, ct: ct)).Success) continue;
            if (remote != "origin" && (!Uri.TryCreate(remote, UriKind.Absolute, out var uri) || uri.Scheme != "https"))
                throw new ReviewServiceException("Fork must be an HTTPS clone URL.");
            // A completed or force-pushed PR can retain a valid, fetchable commit
            // even when its old branch has gone away. Never substitute today's tip.
            var fetched = await GitOperations.TryRunAsync(["fetch", "--no-tags", remote, "refs/heads/" + branch], path, 60_000, ct);
            if (fetched.Success && (await GitOperations.TryRunAsync(["cat-file", "-e", commit + "^{commit}"], path, ct: ct)).Success)
                continue;
            if (IsObjectId(commit))
                await GitOperations.RunAsync(["fetch", "--no-tags", "--no-write-fetch-head", remote, commit], path, 60_000, ct);
            else if (!fetched.Success) throw new GitException(fetched.Stderr);
            await GitOperations.RunAsync(["cat-file", "-e", commit + "^{commit}"], path, ct: ct);
        }
    }

    private static ChangedFile RequireFile(ReviewSession session, string file) => FindChangedFile(session, file)
        ?? throw new ReviewServiceException($"File '{file}' is not in this review.");

    private static ReviewPoint? Checkpoint(ReviewSession session, string file, string? agent) =>
        (agent == null ? session.Review.Checkpoints : session.Review.AgentCheckpoints.GetValueOrDefault(agent))
            ?.GetValueOrDefault(file.Replace('\\', '/'));

    private static void Stamp(ReviewSession session, ChangedFile file, string? agent)
    {
        var r = session.Review;
        var point = new ReviewPoint(session.Iteration.Id, session.Iteration.SourceCommit, file.ObjectId, Timestamp());
        if (agent == null)
        {
            r.ReviewedIterationId = point.Iteration;
            r.ReviewedSourceCommit = point.Commit;
            r.Checkpoints[file.Path] = point;
        }
        else
        {
            r.AgentCheckpoints.TryAdd(agent, new());
            r.AgentCheckpoints[agent][file.Path] = point;
        }
        session.History.Add(new(point.At, agent == null ? "reviewed" : "agent_reviewed", file.Path, point.Commit, agent));
    }

    public ReviewState MarkAgentReviewed(string url, string agent, IEnumerable<string> files, string expectedCommit)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(agent);
        using var lck = _store.AcquireLock(SessionIdFor(url));
        var session = ResolveSession(url);
        if (session.Iteration.SourceCommit != expectedCommit) throw new ReviewServiceException("Review has advanced; request the new diff.");
        var start = session.History.Count;
        foreach (var file in files.Distinct()) Stamp(session, RequireFile(session, file), agent);
        _store.SaveProgress(session, start);
        return session.Review;
    }

    public static bool IsReviewed(ReviewSession s, ChangedFile file, string? agent)
    {
        if (agent == null) return s.Review.ReviewedFiles.Contains(file.Path);
        var point = Checkpoint(s, file.Path, agent);
        return point != null && (file.ObjectId != null ? point.ObjectId == file.ObjectId : point.Commit == s.Iteration.SourceCommit);
    }

    private static IterationCheckResult IterationResult(IterationMeta previous, ReviewSession s) => new()
    {
        HasNewIteration = previous.Id != s.Iteration.Id || previous.SourceCommit != s.Iteration.SourceCommit || previous.CommonCommit != s.Iteration.CommonCommit,
        OldIterationId = previous.Id,
        NewIterationId = s.Iteration.Id,
        Review = s.Review,
        ChangedFiles = s.Review.ChangedSinceReview.ToList(),
    };

    private async Task<IterationCheckResult> UpdateIterationAsync(ReviewSession old, List<ChangedFile> files,
        IterationMeta next, IProvider provider, CancellationToken ct, string? suggestedRoot = null, bool resume = false, string? observedAt = null)
    {
        var oldIteration = old.Iteration;
        var changed = oldIteration.Id != next.Id || oldIteration.SourceCommit != next.SourceCommit || oldIteration.CommonCommit != next.CommonCommit;
        var root = old.Git.RepoPath;
        if (resume && !Directory.Exists(root)) root = ResolveRepository(UrlParser.Parse(old.PullRequest.Url)!, suggestedRoot);
        if (root != null) root = Path.GetFullPath(root);
        var available = Directory.Exists(root);
        if (available && (changed || resume))
            await EnsureCommitsAsync(root!, old.PullRequest.SourceBranch, old.PullRequest.TargetBranch, old.PullRequest.ForkUrl, next, ct);

        HashSet<string>? touched = null;
        if (changed && oldIteration.SourceCommit != null && next.SourceCommit != null && available)
        {
            try
            {
                var between = await GitChangesAsync(root!, oldIteration.SourceCommit, next.SourceCommit, ct);
                touched = between.SelectMany(f => new[] { f.Path, f.OriginalPath ?? f.Path }).ToHashSet();
            }
            catch (GitException) { /* A force push may have removed the old base. */ }
        }
        if (changed && touched == null && oldIteration.Id is int from && next.Id is int to && from < to && provider is AzDoProvider azure)
            touched = (await azure.GetIterationChangesAsync(old.PullRequest.Id, to, from, ct)).Select(f => f.Path).ToHashSet();

        using var lck = _store.AcquireLock(old.Id);
        var s = _store.Load(old.Id) ?? throw new ReviewServiceException("Session closed during sync.");
        if (observedAt != null && string.CompareOrdinal(s.Threads.SyncedAt, observedAt) >= 0 ||
            s.Iteration.Id > next.Id || (s.Iteration.Id != oldIteration.Id && s.Iteration.Id != next.Id))
            return IterationResult(oldIteration, s);
        if (s.Iteration.Id != next.Id || s.Iteration.SourceCommit != next.SourceCommit || s.Iteration.CommonCommit != next.CommonCommit)
            Advance(s, files, next, touched);
        else
        {
            s.Files = files;
            s.Iteration = next;
        }
        if (available && (resume || changed))
        {
            s.Git.RepoPath = root;
            if (s.Git.Strategy == GitStrategy.Worktree && !Directory.Exists(s.Git.WorktreePath) && resume)
            {
                var manager = new WorktreeManager(root!, _config.ManagedWorktreeDir, _store.Workspace != "default" || _config.Git.AlwaysSeparateWorktree);
                var created = await manager.CreateAsync(s.PullRequest.SourceBranch, s.PullRequest.Id, ct, next.SourceCommit);
                s.Git.WorktreePath = created.ReusedMain ? null : created.WorktreePath;
            }
            if (s.Git.WorktreePath is string wt && Directory.Exists(wt) && next.SourceCommit is string commit)
            {
                var head = await GitOperations.RunAsync(["rev-parse", "HEAD"], wt, ct: ct);
                s.Git.Warning = null;
                if (head != commit && (head != s.Git.WorktreeCommit || await WorktreeManager.IsDirtyAsync(wt, ct)))
                    s.Git.Warning = "Local HEAD or edits preserved. Diff uses the PR snapshot.";
                else
                {
                    if (head != commit) await GitOperations.RunAsync(["checkout", "--detach", commit], wt, ct: ct);
                    s.Git.WorktreeCommit = commit;
                }
            }
        }
        if (resume || changed || s.Files.Count != old.Files.Count || next.TargetCommit != oldIteration.TargetCommit) _store.Save(s);
        return IterationResult(oldIteration, s);
    }

    private static void Advance(ReviewSession s, List<ChangedFile> files, IterationMeta iteration, HashSet<string>? touched)
    {
        var r = s.Review;
        if (s.Iteration.Id != null && r.Iterations.All(i => i.Id != s.Iteration.Id)) r.Iterations.Add(s.Iteration);
        var previous = s.Files.DistinctBy(f => f.Path).ToDictionary(f => f.Path);
        var current = files.DistinctBy(f => f.Path).ToDictionary(f => f.Path);
        bool Modified(ChangedFile f) => touched?.Contains(f.Path) ?? (f.ObjectId == null || !previous.TryGetValue(f.Path, out var before)
            || f.ObjectId != before.ObjectId || f.ChangeType != before.ChangeType);
        var changed = files.Where(f => Modified(f) || !previous.TryGetValue(f.Path, out var old) || old.ChangeType != f.ChangeType)
            .Select(f => f.Path).ToHashSet();
        foreach (var path in r.ReviewedFiles)
            r.Checkpoints.TryAdd(path, new(s.Iteration.Id, s.Iteration.SourceCommit, previous.GetValueOrDefault(path)?.ObjectId, s.UpdatedAt));
        var pending = r.ChangedSinceReview.Where(current.ContainsKey).ToHashSet();
        if (r.Checkpoints.Count > 0) pending.UnionWith(changed);
        // Preserve legacy marks without an iteration baseline until explicitly unmarked.
        r.ReviewedFiles.RemoveAll(f => changed.Contains(f) || (r.ReviewedIterationId != null && !current.ContainsKey(f)));
        r.ChangedSinceReview = pending.Order().ToList();
        foreach (var op in s.DraftOperations.Values.Where(o => o.OperationType == DraftOperationType.Comment && o.Status != DraftStatus.Submitted && o.FilePath.Length > 0))
        {
            if (changed.Contains(op.FilePath) || !current.ContainsKey(op.FilePath)) op.Outdated = true;
        }
        s.Checks = null;
        s.Files = files;
        s.Iteration = iteration;
        r.Iterations.RemoveAll(i => i.Id == iteration.Id);
        r.Iterations.Add(iteration);
        s.History.Add(new(Timestamp(), "iteration", Commit: iteration.SourceCommit));
    }
}

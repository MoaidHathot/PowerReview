using PowerReview.Core.Git;
using PowerReview.Core.Models;
using PowerReview.Core.Store;

namespace PowerReview.Core.Services;

public sealed partial class ReviewService
{
    private static SnapshotDescriptor DescribeSnapshot(ReviewSnapshot s, string id, string? warning = null) =>
        new(id, s.Resource, s.Workspace, s.Comparison, s.PullRequest.Url, s.PullRequest.Title, s.Iteration,
            s.Files.Length, s.Discussions.Length, s.DiscussionsAt, s.Checks?.CheckedAt, warning);

    public async Task<SnapshotDescriptor> PrepareReviewSnapshotAsync(string url, ReadOptions? options = null,
        string? expectedSource = null, string? expectedTarget = null, CancellationToken ct = default)
    {
        var current = ResolveSession(url);
        VerifyExpected(current.Iteration, expectedSource, expectedTarget);
        var warning = default(string);
        if (options != null && options.Freshness != ReadFreshness.CachedOnly)
        {
            var result = await SyncAsync(url, ct, options);
            warning = result.Warning;
            current = ResolveSession(url);
            VerifyExpected(current.Iteration, expectedSource, expectedTarget);
        }
        var comparison = ComparisonId(current);
        var it = current.Iteration;
        if (!IsObjectId(it.SourceCommit) || !IsObjectId(it.TargetCommit))
            throw new ReviewServiceException("A snapshot requires pinned source and target objects.");
        if (it.CommonCommit == null && (current.Git.RepoPath ?? current.Git.WorktreePath) is string root)
            it.CommonCommit = await GitOperations.RunAsync(["merge-base", it.TargetCommit!, it.SourceCommit!], root, ct: ct);
        if (current.Threads.SyncedAt == null && current.LocalReview == null) warning ??= "No verified discussion observation.";
        var snapshot = new ReviewSnapshot(current.Id, current.Workspace, current.LocalIdentity?.Id, comparison,
            current.Provider, current.PullRequest, it, current.Files.ToArray(), current.Threads.SyncedAt, current.Threads.Items.ToArray(),
            current.Checks?.Commit == it.SourceCommit ? current.Checks : null);
        ct.ThrowIfCancellationRequested();
        return DescribeSnapshot(snapshot, _store.SaveSnapshot(snapshot), warning);
    }

    public ReviewSnapshot GetReviewSnapshot(string url, string id) => _store.ReadSnapshot(SessionIdFor(url), id);

    /// <summary>Capture the code in an older comparison for a private investigation.
    /// Never advance the shared review or present its latest threads as historical.</summary>
    public async Task<SnapshotDescriptor> PrepareComparisonSnapshotAsync(string url, int? from, int to,
        string? expectedSource = null, CancellationToken ct = default)
    {
        var session = ResolveSession(url);
        if (to < 1 || from < 1 || from >= to || to > session.Iteration.Id)
            throw new ArgumentException("Invalid comparison endpoints.");
        if (from == null && to == session.Iteration.Id)
            return await PrepareReviewSnapshotAsync(url, expectedSource: expectedSource, ct: ct);
        var history = session.Review.Iterations.Append(session.Iteration).ToList();
        if (session.LocalReview == null && (history.All(i => i.Id != to) || from.HasValue && history.All(i => i.Id != from)))
            history = await IterationsAsync(url, ct);
        var end = history.LastOrDefault(i => i.Id == to) ?? throw new ReviewServiceException("Unknown iteration.");
        var basis = from.HasValue ? history.LastOrDefault(i => i.Id == from)?.SourceCommit : end.CommonCommit;
        VerifyExpected(end, expectedSource, null);
        if (!IsObjectId(basis) || !IsObjectId(end.SourceCommit) || !IsObjectId(end.TargetCommit))
            throw new ReviewServiceException("Comparison requires pinned commits.");
        var files = await ComparisonFilesAsync(url, from, to, ct);
        session.Iteration = new() { Id = to, SourceCommit = end.SourceCommit, TargetCommit = end.TargetCommit, CommonCommit = basis };
        var snapshot = new ReviewSnapshot(session.Id, session.Workspace, session.LocalIdentity?.Id, ComparisonId(session),
            session.Provider, session.PullRequest, session.Iteration, files, null, [], null);
        return DescribeSnapshot(snapshot, _store.SaveSnapshot(snapshot));
    }

    private ReviewSession Materialize(string url, string id)
    {
        var s = GetReviewSnapshot(url, id);
        var paths = _store.Project(s.Resource);
        return new ReviewSession
        {
            Id = s.Resource, Workspace = s.Workspace, Provider = s.Provider, PullRequest = s.PullRequest,
            LocalIdentity = s.Account == null ? null : new() { Id = s.Account },
            Iteration = s.Iteration, Files = s.Files.ToList(), Git = new() { RepoPath = paths?.Repo, WorktreePath = paths?.Worktree },
        };
    }

    public async Task<DiffHunk[]> GetSnapshotHunksAsync(string url, string id, string file, CancellationToken ct = default) =>
        SplitHunks((await PatchForAsync(Materialize(url, id), file, ct)).Diff);

    public Task<ReadFileResult> GetSnapshotContextAsync(string url, string id, string path, int offset = 1, int? limit = null,
        CancellationToken ct = default) => ReadFileAsync(Materialize(url, id), path, offset, limit, ct);

    /// <summary>Read a path (including paths outside the diff) at a pinned endpoint.</summary>
    public Task<ReadFileResult> GetSnapshotFileAsync(string url, string id, string path, string side,
        int offset = 1, int? limit = null, CancellationToken ct = default)
    {
        var session = Materialize(url, id);
        session.Iteration.SourceCommit = (side switch
        {
            "right" => session.Iteration.SourceCommit,
            "left" => session.Iteration.CommonCommit,
            "target" => session.Iteration.TargetCommit,
            _ => throw new ArgumentException("Choose left, right or target.")
        }) ?? throw new ReviewServiceException("The snapshot does not have the requested endpoint.");
        return ReadFileAsync(session, path, offset, limit, ct);
    }

    public SnapshotChanges GetSnapshotChanges(string url, string from, string to)
    {
        var before = GetReviewSnapshot(url, from);
        var after = GetReviewSnapshot(url, to);
        var a = before.Files.ToDictionary(f => f.Path, StringComparer.Ordinal);
        var b = after.Files.ToDictionary(f => f.Path, StringComparer.Ordinal);
        var old = before.Discussions.ToDictionary(t => t.Id);
        var next = after.Discussions.ToDictionary(t => t.Id);
        var changed = before.Comparison != after.Comparison;
        var common = a.Keys.Intersect(b.Keys).Order(StringComparer.Ordinal).ToArray();
        bool Different(string path) => DiscoveryState.Hash(a[path]) != DiscoveryState.Hash(b[path]);
        return new(from, to, changed, DiscoveryState.Hash(before.PullRequest) != DiscoveryState.Hash(after.PullRequest),
            DiscoveryState.Hash(new { before.Checks }) != DiscoveryState.Hash(new { after.Checks }),
            b.Keys.Except(a.Keys).Order(StringComparer.Ordinal).ToArray(), a.Keys.Except(b.Keys).Order(StringComparer.Ordinal).ToArray(),
            common.Where(Different).ToArray(), common.Where(k => changed && b[k].ObjectId == null && !Different(k)).ToArray(),
            next.Keys.Except(old.Keys).Order().ToArray(), next.Keys.Intersect(old.Keys)
                .Where(k => DiscoveryState.Hash(next[k]) != DiscoveryState.Hash(old[k])).Order().ToArray(),
            old.Keys.Except(next.Keys).Order().ToArray());
    }
}

using PowerReview.Core.Git;
using PowerReview.Core.Models;

namespace PowerReview.Core.Services;

public sealed partial class ReviewService
{
    public ReviewSession Session(string url) => ResolveSession(url);

    public ResultPage<ReviewEvent> Timeline(string url, HistoryQuery query)
    {
        if (query.SinceRevision < 0) throw new ArgumentException("Expected a nonnegative session revision.");
        var s = ResolveSession(url);
        return ResultPage<ReviewEvent>.From(s.History.Where(e =>
            (query.DraftId == null || query.DraftId == e.Id) && (query.Kind == null || query.Kind == e.Kind) &&
            (query.Client == null || query.Client == e.Origin?.ClientId) && (query.Reviewer == null || query.Reviewer == e.Origin?.ReviewerId) &&
            (query.Execution == null || query.Execution == e.Origin?.ExecutionId) &&
            (query.SinceRevision == null || e.Revision > query.SinceRevision)), query.Offset, query.Limit);
    }

    public string SelectSession(string? selector, string directory)
    {
        if (selector != null)
        {
            if (!int.TryParse(selector, out _))
            {
                if (_store.Project(selector)?.Summary is { } result) return result.PrUrl;
            }
            else
            {
                var matches = _store.Projections().Select(r => r.Summary).Where(x => x.Id == selector || x.PrId.ToString() == selector).Take(2).ToList();
                if (matches.Count == 1) return matches[0].PrUrl;
            }
            throw new ReviewServiceException("No unique session. Use --session with a full session ID.");
        }
        var cwd = Path.GetFullPath(directory);
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var candidates = new List<(string Url, int Length)>();
        foreach (var row in _store.Projections())
        {
            foreach (var path in new[] { row.Worktree, row.Repo, row.Fix })
            {
                if (string.IsNullOrEmpty(path)) continue;
                var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
                if (cwd.Equals(root, comparison) || cwd.StartsWith(Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar, comparison))
                    candidates.Add((row.Summary.PrUrl, root.Length));
            }
        }
        if (candidates.Count > 0)
        {
            var length = candidates.Max(x => x.Length);
            var urls = candidates.Where(x => x.Length == length).Select(x => x.Url).Distinct().ToArray();
            if (urls.Length == 1) return urls[0];
        }
        throw new ReviewServiceException("No unique review for this directory. Use --pr-url or --session.");
    }

    public object PreviewSubmit(string url, IReadOnlySet<string>? ids = null)
    {
        var s = ResolveSession(url);
        return new
        {
            s.Revision,
            remote = s.LocalReview == null,
            operations = s.DraftOperations.Where(p => p.Value.Status == DraftStatus.Pending && (ids == null || ids.Contains(p.Key)))
                .Select(p => new
                {
                    id = p.Key,
                    operation = p.Value,
                    blocked = p.Value.Outdated || p.Value.SubmissionInProgress ||
                    s.Proposals.Values.Any(f => f.ReplyDraftId == p.Key && f.Status != ProposalStatus.Applied)
                }),
        };
    }

    public DraftOperation Reconcile(string url, string id, bool published)
    {
        var sessionId = SessionIdFor(url);
        using var submit = _store.AcquireLock(sessionId + ".submit");
        using var lck = _store.AcquireLock(sessionId);
        var s = ResolveSession(url);
        if (!s.DraftOperations.TryGetValue(id, out var op) || !op.SubmissionInProgress)
            throw new ReviewServiceException("No uncertain submission for this draft.");
        op.Status = published ? DraftStatus.Submitted : DraftStatus.Draft;
        op.SubmissionInProgress = false;
        op.UpdatedAt = Timestamp();
        s.History.Add(new(op.UpdatedAt, "reconciled_" + op.Status, op.FilePath, s.Iteration.SourceCommit, "human", id));
        _store.Save(s);
        return op;
    }

    public DraftOperation FollowUp(string url, string id, string outcome, bool agent = false)
    {
        if (outcome is not ("addressed" or "partial" or "open" or "obsolete" or "needs_human"))
            throw new ReviewServiceException("Choose addressed, partial, open, obsolete or needs_human.");
        using var lck = _store.AcquireLock(SessionIdFor(url));
        var s = ResolveSession(url);
        if (!s.DraftOperations.TryGetValue(id, out var op) || !op.IsComment || agent && !op.IsAiAuthored)
            throw new ReviewServiceException("Finding not found for this author.");
        op.Finding = (op.Finding ?? new Finding("info", "general")) with { FollowUp = outcome };
        s.History.Add(new(Timestamp(), outcome, op.FilePath, s.Iteration.SourceCommit, agent ? "ai" : "human", id));
        _store.SaveDrafts(s, [id], 1);
        return op;
    }

    public async Task<object> TransferAsync(string source, string destination, CancellationToken ct)
    {
        var from = ResolveSession(source);
        var to = ResolveSession(destination);
        if (from.LocalReview == null || to.LocalReview != null) throw new ReviewServiceException("Select a local review and an opened destination PR.");
        var copied = new List<CreateDraftOperationRequest>();
        var skipped = new List<string>();
        foreach (var (id, op) in from.DraftOperations.Where(p => p.Value.IsComment && p.Value.Status != DraftStatus.Submitted))
        {
            if (op.Outdated || op.OperationType != DraftOperationType.Comment || FindChangedFile(to, op.FilePath) == null ||
                to.DraftOperations.Values.Any(other => other.FilePath == op.FilePath && other.Body == op.Body && other.LineStart == op.LineStart))
            { skipped.Add(id); continue; }
            var a = await GetDiffViewAsync(source, op.FilePath, ct: ct);
            var b = await GetDiffViewAsync(destination, op.FilePath, ct: ct);
            var original = op.Side == "left" ? a.Left : a.Right;
            var candidate = op.Side == "left" ? b.Left : b.Right;
            if (original.Text == null || candidate.Text != original.Text) { skipped.Add(id); continue; }
            copied.Add(new()
            {
                FilePath = op.FilePath,
                LineStart = op.LineStart,
                LineEnd = op.LineEnd,
                ColStart = op.ColStart,
                ColEnd = op.ColEnd,
                Body = op.Body,
                Side = op.Side,
                Author = op.Author,
                AuthorName = op.AuthorName,
                Finding = op.Finding
            });
        }
        return new { copied = _sessionService.CreateDraftBatch(to.Id, copied, null, to.Iteration.SourceCommit), skipped };
    }

    public async Task<object[]> WorktreesAsync(bool prune, bool dryRun, CancellationToken ct)
    {
        var entries = new List<object>();
        foreach (var row in _store.Projections())
        {
            var info = row.Summary;
            var revision = row.Revision;
            foreach (var (kind, path) in new[] { ("review", row.Worktree), ("fix", row.Fix) })
            {
                if (path == null) continue;
                var missing = !Directory.Exists(path);
                var dirty = !missing && await WorktreeManager.IsDirtyAsync(path, ct);
                var removed = false;
                // Prune stale pointers only. A clean checkout may still be in use by another client.
                if (missing && prune && !dryRun && Directory.Exists(row.Repo))
                {
                    using var lck = _store.AcquireLock(info.Id);
                    var current = _store.Load(info.Id);
                    if (current == null || current.Revision != revision || Directory.Exists(path) || current.Git.RepoPath != row.Repo ||
                        path != (kind == "fix" ? current.FixWorktree?.Path : current.Git.WorktreePath)) continue;
                    if (kind == "fix" && (current.FixWorktree?.OwnedBranches.Count > 0 || current.FixWorktree?.IntegrationCommit != null)) continue;
                    var manager = new WorktreeManager(row.Repo);
                    if ((await manager.ListAsync(ct)).Any(w => w.Path.Replace('\\', '/') == path.Replace('\\', '/')))
                        await GitOperations.RunAsync(["worktree", "remove", path], row.Repo, ct: ct);
                    if (kind == "review") current.Git.WorktreePath = null;
                    else current.FixWorktree = null;
                    _store.Save(current);
                    revision = current.Revision;
                    removed = true;
                }
                entries.Add(new { info.Id, kind, path, missing, dirty, removed });
            }
        }
        return entries.ToArray();
    }

    public string[] PruneSessions(int days, bool dryRun)
    {
        if (days < 1) throw new ArgumentException("Set --older-than to a positive number of days.");
        var expired = new List<string>();
        foreach (var row in _store.Projections())
        {
            var summary = row.Summary;
            if (row.Worktree != null || row.Fix != null || summary.DraftCount > 0 || !DateTimeOffset.TryParse(summary.UpdatedAt, out var updated) || updated >= DateTimeOffset.UtcNow.AddDays(-days)) continue;
            using var lck = _store.AcquireLock(summary.Id);
            var s = _store.Load(summary.Id);
            if (s == null || !DateTimeOffset.TryParse(s.UpdatedAt, out var date) || date >= DateTimeOffset.UtcNow.AddDays(-days) ||
                s.Git.WorktreePath != null || s.FixWorktree != null || s.DraftOperations.Values.Any(o => o.Status != DraftStatus.Submitted) ||
                s.Proposals.Values.Any(p => p.Status is ProposalStatus.Draft or ProposalStatus.Approved)) continue;
            if (dryRun || _store.Delete(summary.Id)) expired.Add(summary.Id);
        }
        return expired.ToArray();
    }
}

using PowerReview.Core.Models;
using PowerReview.Core.Providers.AzureDevOps;

namespace PowerReview.Core.Services;

public sealed record ReviewActivity(string CheckedAt, bool Changed, int[] Comments, int[] Resolved, int[] Reopened,
    bool ReviewersChanged, int? NewIteration, bool Superseded = false);

public sealed partial class ReviewService
{
    // Poll the open subject only. The editor and its drafts are pinned to the
    // displayed iteration until the user explicitly loads a newer comparison.
    public async Task<ReviewActivity> CheckActivityAsync(string url, bool discussion, bool metadata, CancellationToken ct = default)
    {
        if (!discussion && !metadata) throw new ArgumentException("Choose discussions or PR metadata.");
        var saved = ResolveSession(url);
        if (saved.Provider.Type != ProviderType.AzDo || saved.LocalReview != null)
            throw new ReviewServiceException("Live activity requires an Azure pull request.");
        var (_, provider) = await ResolveSessionAndProviderAsync(url, ct, saved);
        var when = Timestamp();
        var id = saved.PullRequest.Id;
        var identity = saved.LocalIdentity ?? await VerifyCacheIdentityAsync(saved,provider,ct);
        var threads = discussion ? await PositionedThreadsAsync(provider,id,saved.Iteration.Id,ct) : null;
        PullRequest? pr = null;
        int? newer = null;
        if (metadata)
        {
            if (provider is AzDoProvider azure)
            {
                pr = await azure.SummaryAsync(id,ct);
                var latest = (await azure.IterationsAsync(id,ct)).LastOrDefault();
                if (latest?.Id > saved.Iteration.Id) newer = latest.Id;
            }
            else pr = await provider.GetPullRequestAsync(id,ct);
            if (pr.Id != id) throw new ReviewServiceException("Unexpected PR in activity response.");
        }
        ct.ThrowIfCancellationRequested();
        using var guard = _store.AcquireLock(saved.Id);
        var current = ResolveSession(url);
        // In particular, a slower read must never undo a concurrent submission.
        if (current.Revision != saved.Revision || ComparisonId(current) != ComparisonId(saved))
            return new(when,false,[],[],[],false,null,true);
        var changed = current.LocalIdentity == null;
        current.LocalIdentity ??= identity;
        var comments = new List<int>();
        var resolved = new List<int>();
        var reopened = new List<int>();
        static bool Active(CommentThread t) => t.Status is ThreadStatus.Active or ThreadStatus.Pending;
        if (threads != null && (!current.Threads.SnapshotInitialized || DiscoveryState.Hash(current.Threads.Items) != DiscoveryState.Hash(threads)))
        {
            var previous = current.Threads.Items.ToDictionary(t=>t.Id);
            foreach (var t in threads.Where(t=>!t.IsDeleted))
            {
                var old = previous.GetValueOrDefault(t.Id);
                if (old != null && Active(t) != Active(old)) (Active(t) ? reopened : resolved).Add(t.Id);
                foreach (var c in t.Comments.Where(c=>!c.IsDeleted && !string.Equals(c.Author.Id,identity.Id,StringComparison.OrdinalIgnoreCase)))
                    if (old == null || !old.Comments.Any(o=>o.Id==c.Id && o.Body==c.Body && !o.IsDeleted)) comments.Add(t.Id);
            }
            ApplyClassifiedSync(current,threads,when);
            changed = true;
        }
        var reviewers = pr != null && DiscoveryState.Hash(current.PullRequest.Reviewers) != DiscoveryState.Hash(pr.Reviewers);
        if (pr != null && (reviewers || current.PullRequest.Status != pr.Status || current.PullRequest.IsDraft != pr.IsDraft))
        {
            current.PullRequest.Reviewers = pr.Reviewers;
            current.PullRequest.Status = pr.Status;
            current.PullRequest.IsDraft = pr.IsDraft;
            current.PullRequest.ClosedAt = pr.ClosedAt;
            var mine = pr.Reviewers.FirstOrDefault(r=>string.Equals(r.Id,identity.Id,StringComparison.OrdinalIgnoreCase));
            current.Vote = mine?.Vote is int vote && Enum.IsDefined((VoteValue)vote) ? (VoteValue)vote : null;
            changed = true;
        }
        // Quiet observations shouldn't change a revision checked by Submit or AI delivery.
        if (changed) _store.Save(current);
        return new(when,changed,[..comments],[..resolved],[..reopened],reviewers,newer);
    }
}

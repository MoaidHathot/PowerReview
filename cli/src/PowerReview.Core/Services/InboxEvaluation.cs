using PowerReview.Core.Configuration;
using PowerReview.Core.Models;
using PowerReview.Core.Providers.AzureDevOps;
using Pr = PowerReview.Core.Providers.AzureDevOps.AzDoApiModels.PullRequestResponse;

namespace PowerReview.Core.Services;

public sealed partial class InboxService
{
    private sealed record Candidate(Pr Pr, string Url, ReviewSession? Session, string Me, string? Account, HashSet<string> Teams,
        InboxItem? Previous, RepositoryPolicy? Rule, RepositoryMatch? Repo);

    private async Task<(InboxItem? Item, PolicyCache? Cache)> EvaluateAsync(Candidate c, string org, string project,
        AzDoProvider azure, PolicyCache? cached, bool probe, bool deep, DiscoveryQuery query, DateTimeOffset now, Action<string> deferred, CancellationToken ct)
    {
        var pr = c.Pr;
        var previous = c.Previous;
        var rule = c.Rule;
        var source = pr.LastMergeSourceCommit?.CommitId;
        var target = pr.LastMergeTargetCommit?.CommitId;
        var repo = pr.Repository!.Name!;
        var mine = Names.Equals(c.Me, pr.CreatedBy?.Id);
        var reviewers = (pr.Reviewers ?? []).Select(r => new DiscoveryReviewer(r.Id ?? "", r.DisplayName ?? "", r.UniqueName,
            r.Vote, r.IsRequired, r.IsContainer, r.HasDeclined)).OrderBy(r => r.Id, Names).ToArray();
        var direct = reviewers.FirstOrDefault(r => Names.Equals(c.Me, r.Id));
        var evidence = new List<DiscoveryReason>();
        var reasons = new List<string>();
        var stamp = now.ToString("O");
        bool partial = false;
        void Add(string reason, DiscoveryReason detail)
        {
            if (!reasons.Contains(reason)) reasons.Add(reason);
            evidence.Add(detail);
        }
        if (mine) Add("mine", new("authored"));
        else
        {
            if (direct != null && (rule?.Scope != "required" || direct.IsRequired))
                Add("assigned", new(direct.IsRequired ? "required_reviewer" : "optional_reviewer", Rule: direct.Id));
            var groups = reviewers.Where(r => c.Teams.Contains(r.Id) && rule?.Scope != "personal" && (rule?.Scope != "required" || r.IsRequired)).ToArray();
            foreach (var group in groups) Add("team", new("team", Rule: group.Id));
            if (direct?.IsRequired == true || groups.Any(g => g.IsRequired)) Add("required", new("required"));
            if (rule?.Scope == "all") Add("repository", new("repository", "subscription", repo));
        }

        var lastActivity = previous?.LatestActivity;
        var latestVote = previous?.LatestVote;
        var checkedAt = previous?.ActivityCheckedAt;
        var conversation = previous?.ConversationFingerprint;
        var mentions = previous?.Mentions ?? [];
        // A fast listing can see a new direct assignment before a paced activity
        // probe. A previous team membership says nothing about who added me.
        var origin = previous?.ReviewerOrigin is "manual" or "automatic" && Names.Equals(c.Me, previous.MyId) &&
            previous.Reviewers.Any(r => Names.Equals(c.Me, r.Id)) ? previous.ReviewerOrigin : null;
        if (probe)
        {
            try
            {
                var (threads, observedVote, assignedBy) = await azure.ReadDiscussionAsync(pr.PullRequestId, null, null, ct, direct == null ? null : c.Me);
                origin = assignedBy;
                latestVote = observedVote;
                var comments = threads.SelectMany(t => t.Comments).Where(m => !m.IsDeleted && !Names.Equals(c.Me, m.Author.Id))
                    .OrderBy(m => m.ThreadId).ThenBy(m => m.Id).ToArray();
                lastActivity = comments.MaxBy(m => Date(m.UpdatedAt))?.UpdatedAt;
                conversation = comments.Length == 0 ? null : DiscoveryState.Hash(comments.Select(m => new { m.ThreadId, m.Id, m.UpdatedAt, m.MentionedIds }));
                var known = mentions.ToDictionary(m => (m.ThreadId, m.CommentId, m.At));
                mentions = comments.Where(m => m.MentionedIds?.Contains(c.Me, Names) == true)
                    .Select(m => known.GetValueOrDefault((m.ThreadId, m.Id, m.UpdatedAt)) ??
                        new DiscoveryMention(m.ThreadId, m.Id, m.UpdatedAt, m.Author.Name, $"{c.Url}?discussionId={m.ThreadId}"))
                    .OrderBy(m => Date(m.At)).ToArray();
                checkedAt = stamp;
            }
            catch (Exception ex) when (Unavailable(ex, ct))
            {
                deferred("thread lookup deferred; retaining verified activity.");
                partial = true;
            }
        }
        foreach (var mention in mentions) Add("mentioned", new("mention", ThreadId: mention.ThreadId, CommentId: mention.CommentId));

        PolicyCache? match = null;
        if (!mine && rule?.Scope is "paths" or "topics" or "paths_or_topics")
        {
            // Keep description-only topic changes independent of the thread budget.
            if (deep)
            {
                try { match = await new SubscriptionMatcher(rule).EvaluateAsync(azure, pr, cached, config.MaxDiffChars, ct); }
                catch (Exception ex) when (Unavailable(ex, ct))
                {
                    deferred("subscription lookup deferred.");
                    partial = true;
                    match = cached;
                }
            }
            else if (cached != null)
            {
                match = cached;
                if (previous?.Commit != source || previous?.TargetCommit != target || previous?.Title != pr.Title)
                    partial = true;
            }
            if (match != null) foreach (var detail in match.Evidence) Add(detail.Kind, detail);
        }

        // Manual/session history must not on its own launch an automated review.
        if (partial && previous != null) return (previous with { Stale = true }, cached);
        if (query.Mode == "reviewer" && reasons.Count == 0) return (null, match);
        var session = c.Session;
        var reviewed = session?.Review.Checkpoints.Values.MaxBy(p => p.At)?.At;
        if (reviewed != null) Add("recent", new("reviewed", "session"));
        if (session?.Review.ReviewedSourceCommit is string baseline && (source != null && baseline != source || session.Review.ChangedSinceReview.Count > 0))
            Add("rereview", new("rereview", "session"));
        var unread = session?.Threads.Unread ?? session?.Threads.LastDeltas;
        var count = (unread?.ReplyToHuman.Count ?? 0) + (unread?.ReplyToAi.Count ?? 0);
        if (count > 0) Add("replies", new("replies", "session"));
        if (reasons.Count == 0) return (null, match);

        var latest = Date(lastActivity);
        var time = Date(pr.CreationDate);
        if (previous != null)
        {
            time = Date(previous.LastChangedAt);
            if (previous.Commit != source || previous.Draft != pr.IsDraft || previous.Title != pr.Title ||
                !previous.Reviewers.SequenceEqual(reviewers)) time = now;
        }
        if (latest > time) time = latest;
        var same = previous?.Commit == source && previous?.TargetCommit == target;
        var item = new InboxItem(c.Url, org, project, repo, pr.PullRequestId, pr.Title ?? "", pr.CreatedBy?.DisplayName ?? "",
            pr.IsDraft, pr.CreationDate ?? "", reviewed, reasons.ToArray(), count, direct?.Vote, source, same ? previous?.Build : null)
        {
            RepositoryId = pr.Repository.Id,
            ProjectId = pr.Repository.Project?.Id,
            AuthorId = pr.CreatedBy?.Id,
            ApiUrl = pr.Url,
            AuthorUniqueName = pr.CreatedBy?.UniqueName ?? (mine ? c.Account : null),
            MergeStatus = pr.MergeStatus,
            SourceRefName = pr.SourceRefName,
            TargetRefName = pr.TargetRefName,
            TargetCommit = target,
            Reviewers = reviewers,
            ObservedAt = stamp,
            LastChangedAt = (time == DateTimeOffset.MinValue ? now : time).ToString("O"),
            LatestActivity = lastActivity,
            MyId = c.Me,
            ReviewerOrigin = direct != null ? origin ?? "unknown" : reasons.Contains("team") ? "team" : null,
            LatestVote = latestVote != null && reviewers.Any(r => Names.Equals(r.Id, latestVote.Id) && r.Vote == latestVote.Vote)
                ? latestVote : null,
            Mentions = mentions,
            Evidence = evidence.ToArray(),
            ActivityCheckedAt = checkedAt,
            ConversationFingerprint = conversation,
            Availability = c.Repo?.Availability ?? "remote_only",
            RepoPath = c.Repo?.Path,
            ChecksAt = same ? previous?.ChecksAt : null,
            ChecksFingerprint = same ? previous?.ChecksFingerprint : null,
            PoliciesPassed = same ? previous?.PoliciesPassed : null,
            Stale = partial,
        };
        var report = session?.Checks;
        if (query.Checks)
        {
            report = await azure.ChecksAsync(new() { Id = item.Id, ProjectId = item.ProjectId, RepositoryId = item.RepositoryId }, source, false, ct);
            if (report.Warnings.Count > 0)
            {
                deferred("some build or policy data unavailable.");
                item = item with { Stale = true };
            }
        }
        if (source != null && report?.Commit == source && Date(report.CheckedAt) >= Date(item.ChecksAt))
        {
            var checks = report.Items.Where(i => i.Kind is "policy" or "status" or "build").OrderBy(i => i.Kind).ThenBy(i => i.Name).ToList();
            var builds = checks.Where(i => i.Kind == "build").ToArray();
            item = item with
            {
                ChecksAt = report.CheckedAt,
                ChecksFingerprint = DiscoveryState.Hash(checks.Select(i => new { i.Kind, i.Name, i.State, i.Required, i.Build })),
                Build = (builds.FirstOrDefault(b => b.State == "failed") ?? builds.FirstOrDefault(b => b.State != "succeeded") ?? builds.FirstOrDefault())?.State,
                PoliciesPassed = report.Warnings.Count == 0 ? checks.Where(i => i.Required).All(i => i.State is "approved" or "notApplicable" or "succeeded") : null,
            };
        }
        var (state, reason) = Classify(item, now, config.Discovery);
        item = item with { State = state, StateReason = reason };
        if (item.Stale) return (previous is null ? item : previous with { Stale = true }, cached);
        return (item with { Tokens = DiscoveryState.Tokens(item, previous) }, match);
    }

    private static DateTimeOffset Date(string? stamp) => DateTimeOffset.TryParse(stamp, out var date) ? date : DateTimeOffset.MinValue;

    internal static (string State, string Reason) Classify(InboxItem item, DateTimeOffset now, DiscoveryConfig config)
    {
        var mine = item.Reasons.Contains("mine");
        if (item.MergeStatus == "conflicts") return ("merge-conflict", "Source and target conflict");
        if (item.Build == "failed") return ("failing-build", "Build validation failed");
        if (item.MergeStatus == "rejectedByPolicy" || item.PoliciesPassed == false) return ("policy-blocked", "Branch policy not satisfied");
        if (item.MergeStatus == "failure") return ("merge-failed", "Merge evaluation failed");
        if (mine && item.Reviewers.Any(r => !r.IsContainer && r.Vote is -5 or -10 && !r.HasDeclined))
            return ("needs-response", "A reviewer requested changes");
        var idle = now - Date(item.LastChangedAt);
        if (item.Draft) return idle.TotalHours >= config.StaleDraftHours ? ("draft-stale", "Inactive draft") : ("draft", "Active draft");
        if (!mine)
        {
            if (item.Reasons.Contains("rereview")) return ("needs-rereview", "Code changed since review");
            if (item.Reviewers.Any(r => r.HasDeclined && item.Evidence.Any(e => e.Kind is "required_reviewer" or "optional_reviewer" && e.Rule == r.Id)))
                return ("declined", "Review declined");
            if (item.Reasons.Contains("assigned") && item.Vote == 0) return ("needs-review", "Review requested");
            return ("in-progress", "Active review");
        }
        var required = item.Reviewers.Where(r => r.IsRequired).ToList();
        var missing = required.Count(r => r.HasDeclined || r.Vote is not (5 or 10));
        if (missing > 0) return (idle.TotalHours >= config.StaleReviewerHours ? "blocked" : "waiting-reviewers", $"{missing} required approvals missing");
        if (item.MergeStatus == "succeeded" && item.PoliciesPassed == true && item.Build is null or "succeeded" && !item.Stale)
            return ("ready", "Merge clean and required approvals and checks passed");
        if (required.Count > 0 && item.MergeStatus == "succeeded") return ("approvals-complete", "Required approvals received; verify checks");
        return ("in-progress", "Active PR");
    }
}

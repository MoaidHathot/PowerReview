using PowerReview.Core.Configuration;
using Pr = PowerReview.Core.Providers.AzureDevOps.AzDoApiModels.PullRequestResponse;

namespace PowerReview.Core.Services;

public sealed partial class InboxService
{
    // Budget periodic reconciliation only. Hints, retries, sweep pages, first
    // observations and changed PRs must be verified even on a busy tick.
    private static HashSet<int> ScheduleActivity(IEnumerable<Pr> candidates, HashSet<int> mandatory,
        ProjectSnapshot old, ProjectSnapshot next, DateTimeOffset now, bool adaptive, DiscoveryConfig options)
    {
        var selected = new HashSet<int>();
        var due = new List<(DateTimeOffset Deadline, int Id)>();
        foreach (var pr in candidates)
        {
            var id = pr.PullRequestId;
            var previous = old.Items.GetValueOrDefault(id);
            var fingerprint = DiscoveryState.Hash(new
            {
                pr.Title, pr.Description, pr.IsDraft, pr.TargetRefName, pr.SourceRefName,
                source = pr.LastMergeSourceCommit?.CommitId, target = pr.LastMergeTargetCommit?.CommitId,
                repo = pr.Repository?.Id, author = pr.CreatedBy?.Id,
                reviewers = pr.Reviewers?.OrderBy(r => r.Id, Names).Select(r => new { r.Id, r.IsRequired, r.Vote, r.HasDeclined }),
            });
            if (!adaptive || mandatory.Contains(id) || previous?.Stale == true ||
                !old.Probes.TryGetValue(id, out var probe) || probe.Fingerprint != fingerprint || probe.CheckedAt > now)
            {
                selected.Add(id);
                next.Probes[id] = new(fingerprint, now);
                continue;
            }
            next.Probes[id] = probe;
            var active = previous != null && (previous.Reasons.Contains("required") || previous.Unread > 0 ||
                previous.Mentions.Any(m => !m.Acknowledged) || Date(previous.LatestActivity) >= now.AddDays(-1));
            var minutes = active ? options.ActiveMinutes
                : previous?.LastReviewed != null || previous?.Vote is not (null or 0) ? options.ReviewedMinutes
                : pr.IsDraft ? options.InactiveDraftMinutes
                : previous?.Reasons.Any(r => r is "mine" or "assigned" or "team") == true ? options.ActiveMinutes
                : options.SubscriptionMinutes;
            var deadline = probe.CheckedAt.AddMinutes(minutes);
            if (deadline <= now) due.Add((deadline, id));
        }
        // Oldest due first prevents a busy repository from starving others.
        foreach (var (_, id) in due.Order().Take(options.ActivityBudget))
        {
            next.Probes[id] = next.Probes[id] with { CheckedAt = now };
            selected.Add(id);
        }
        next.ReusedActivity = next.Probes.Count - selected.Count;
        next.BudgetDeferred = Math.Max(0, due.Count - options.ActivityBudget);
        return selected;
    }
}

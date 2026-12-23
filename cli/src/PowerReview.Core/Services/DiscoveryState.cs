using System.Security.Cryptography;
using System.Text.Json;
using PowerReview.Core.Models;

namespace PowerReview.Core.Services;

// Keep the original inbox properties for protocol-v1 clients. Evidence explains
// the short reason codes without forcing consumers to interpret human labels.
public record InboxItem(string Url, string Organization, string Project, string Repository, int Id,
    string Title, string Author, bool Draft, string Created, string? LastReviewed, string[] Reasons,
    int Unread, int? Vote, string? Commit, string? Build)
{
    public string? RepositoryId { get; init; }
    public string? ApiUrl { get; init; }
    public string? ProjectId { get; init; }
    public string? AuthorId { get; init; }
    public string? AuthorUniqueName { get; init; }
    public string? SourceRefName { get; init; }
    public string? TargetRefName { get; init; }
    public string? TargetCommit { get; init; }
    public string? MergeStatus { get; init; }
    public DiscoveryReviewer[] Reviewers { get; init; } = [];
    public string? MyId { get; init; }
    public string? ReviewerOrigin { get; init; }
    public VoteUpdate? LatestVote { get; init; }
    public DiscoveryReason[] Evidence { get; init; } = [];
    public DiscoveryMention[] Mentions { get; init; } = [];
    public string? LatestActivity { get; init; }
    public string? ActivityCheckedAt { get; init; }
    public string? ConversationFingerprint { get; init; }
    public string? ChecksFingerprint { get; init; }
    public string? ChecksAt { get; init; }
    public bool? PoliciesPassed { get; init; }
    public string Availability { get; init; } = "remote_only";
    public string? RepoPath { get; init; }
    public string ObservedAt { get; init; } = "";
    public string LastChangedAt { get; init; } = "";
    public string State { get; init; } = "";
    public string StateReason { get; init; } = "";
    public bool Stale { get; init; }
    public DiscoveryTokens? Tokens { get; init; }
}

public record InboxResult(List<InboxItem> Items, List<string> Warnings)
{
    public long Cursor { get; init; }
    public List<DiscoveryEvent> Events { get; init; } = [];
    public string Refresh { get; init; } = "fast";
    public int Pending { get; init; }
    public int ReusedActivity { get; init; }
    public int BudgetDeferred { get; init; }
    public int[]? PendingIds { get; init; }
    public DiscoverySweep? Sweep { get; init; }
    public string? LastRefresh { get; init; }
}

internal record PolicyCache(string Key, DiscoveryReason[] Evidence);
internal record ActivityProbe(string Fingerprint, DateTimeOffset CheckedAt);
internal sealed class ProjectSnapshot
{
    public required string Organization { get; init; }
    public required string Project { get; init; }
    public required string Owner { get; init; }
    public string? Account { get; init; }
    public long Version { get; set; }
    public string ObservedAt { get; set; } = "";
    public Dictionary<int, InboxItem> Items { get; set; } = [];
    public Dictionary<int, PolicyCache> Policies { get; set; } = [];
    // Negative checks matter too: most repository candidates don't match.
    public Dictionary<int, ActivityProbe> Probes { get; set; } = [];
    public int ReusedActivity { get; set; }
    public int BudgetDeferred { get; set; }
    public int SweepOffset { get; set; }
    public string? SweepBefore { get; set; }
    public int[] Pending { get; set; } = [];
    public string[] Warnings { get; set; } = [];
}

internal static class DiscoveryState
{
    // Tokens are derived from ordered inputs only. Observation timestamps, local
    // acknowledgements and agent dispatch attempts aren't remote activity.
    internal static string Hash(object value) => Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value)));

    internal static DiscoveryTokens Tokens(InboxItem item, InboxItem? old)
    {
        var revision = Hash(new { item.Commit, item.TargetCommit, item.TargetRefName });
        var conversation = item.ConversationFingerprint ?? "";
        var assignment = Hash(new { item.AuthorId, reasons = item.Evidence.Where(e => e.Source != "session" && e.Kind != "mention") });
        var health = Hash(new { item.State, item.MergeStatus, item.Build, item.ChecksFingerprint, votes = item.Reviewers.Select(r => new { r.Id, r.Vote }) });
        var availability = Hash(new { item.Availability, item.RepoPath });
        var discovery = Hash(new { revision, conversation, assignment, health, availability, item.Title, item.Draft });
        var prior = old?.Tokens;
        var sameEvent = prior != null && prior.RevisionToken == revision && prior.ConversationToken == conversation
            && prior.AssignmentToken == assignment && old!.Title == item.Title && old.Draft == item.Draft;
        // A -> B -> A is a new event. A checkout or vote change must not rerun a code review.
        var evt = sameEvent ? prior!.EventToken : Hash(new { item.Url, revision, conversation, assignment, item.Title, item.Draft, item.ObservedAt });
        var route = sameEvent && prior!.AvailabilityToken == availability ? prior.ChangeToken : Hash(new { evt, availability, item.ObservedAt });
        return new(revision, conversation, assignment, health, availability, discovery, evt, route);
    }

    internal static IEnumerable<DiscoveryEvent> Changes(ProjectSnapshot previous, ProjectSnapshot next)
    {
        foreach (var item in next.Items.Values.OrderBy(i => i.Id))
        {
            if (item.Stale) continue;
            var old = previous.Items.GetValueOrDefault(item.Id);
            DiscoveryEvent Event(string kind, string? before, string? after) => new(0, item.Url, kind, next.ObservedAt, item.Commit, before, after);
            if (old?.Tokens == null) yield return Event("discovered", null, item.State);
            else
            {
                var was = old.Tokens!;
                var current = item.Tokens!;
                if (was.RevisionToken != current.RevisionToken) yield return Event("new_iteration", old.Commit, item.Commit);
                if (old.Draft != item.Draft) yield return Event(item.Draft ? "drafted" : "published", null, item.Title);
                if (old.Title != item.Title) yield return Event("title_changed", old.Title, item.Title);
                if (was.AssignmentToken != current.AssignmentToken)
                    yield return Event(item.Reasons.Contains("assigned") && !old.Reasons.Contains("assigned") ? "review_requested" : "assignment_changed",
                        string.Join(',', old.Reasons), string.Join(',', item.Reasons));
                if (was.ConversationToken != current.ConversationToken && item.ActivityCheckedAt != null &&
                    (old.ActivityCheckedAt != null || item.LatestActivity != null)) yield return Event("conversation_changed", old.LatestActivity, item.LatestActivity);
                if (was.AvailabilityToken != current.AvailabilityToken) yield return Event("availability_changed", old.Availability, item.Availability);
                if (was.HealthToken != current.HealthToken) yield return Event("health_changed", old.State, item.State);
            }
            foreach (var mention in item.Mentions)
                if (old?.Tokens == null || !old.Mentions.Any(m => m.ThreadId == mention.ThreadId && m.CommentId == mention.CommentId && m.At == mention.At))
                    yield return Event("mentioned", null, mention.At) with { ThreadId = mention.ThreadId, CommentId = mention.CommentId };
        }
        foreach (var item in previous.Items.Values.Where(i => !next.Items.ContainsKey(i.Id)))
            yield return new(0, item.Url, "no_longer_eligible", next.ObservedAt, item.Commit, item.State, null);
    }
}

using PowerReview.Core.Models;

namespace PowerReviewer.Studio;

public sealed partial class StudioDesk
{
    private readonly Lock _attention = new();
    // Publish a new snapshot after each edit, never mutate one held by a refresh.
    private volatile Dictionary<string, Dismissal> _dismissed;
    private readonly Dictionary<string, int> _watchOffset = new(StringComparer.OrdinalIgnoreCase);

    // An Azure PR number is unique within its collection, even across repository
    // renames and dev.azure.com / visualstudio.com aliases.
    private static string PrKey(string org, int id) => $"{org.TrimEnd('/').ToUpperInvariant()}/{id}";
    private sealed record Dismissal(string Url, string Organization, string Project, string Repository, int Id,
        string Title, string? Author, string? Created, DateTimeOffset At, bool Assigned, string[] Mentions, DateTimeOffset ObservedThrough);
    private static bool Direct(InboxItem item) => item.Reasons.Contains("assigned") || item.MyId is { Length: > 0 } me &&
        item.Reviewers.Any(r => !r.IsContainer && string.Equals(r.Id, me, StringComparison.OrdinalIgnoreCase));
    private static string MentionKey(DiscoveryMention mention) => $"{mention.ThreadId}/{mention.CommentId}";

    // A dismissed PR can drop out of every normal discovery query (for example,
    // when a team is removed). Give Azure's existing activity scanner a bounded,
    // rotating set of hints so a later personal mention can still be observed.
    private int[]? DismissalHints(string? organization, string? project)
    {
        if (organization == null || project == null || _dismissed.Count == 0) return null;
        var ids = _dismissed.Values.Where(d =>
            string.Equals(d.Organization, organization, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(d.Project, project, StringComparison.OrdinalIgnoreCase) &&
            Settings.InboxRepositories?.Policy(RepositoryKey(d.Organization, d.Project, d.Repository)) != "hidden")
            .Select(d => d.Id).Order().ToArray();
        const int batch = 6;
        if (ids.Length <= batch) return ids;
        var scope = $"{organization}/{project}";
        var start = _watchOffset.GetValueOrDefault(scope) % ids.Length;
        _watchOffset[scope] = (start + batch) % ids.Length;
        return Enumerable.Range(0, batch).Select(i => ids[(start + i) % ids.Length]).ToArray();
    }

    private Dismissal[] SetDismissed(string[] urls, bool value)
    {
        lock (_attention)
        {
            var sessions = _sessions.List().Where(s => s.ProviderType == ProviderType.AzDo)
                .DistinctBy(s => PrKey(s.Organization, s.PrId)).ToDictionary(s => PrKey(s.Organization, s.PrId));
            var inbox = _lastInbox.DistinctBy(i => PrKey(i.Organization, i.Id)).ToDictionary(i => PrKey(i.Organization, i.Id));
            var now = DateTimeOffset.UtcNow;
            _dismissed = _files.Change<Dictionary<string, Dismissal>>("dismissed", [], entries =>
            {
                foreach (var url in urls)
                {
                    var pr = UrlParser.Parse(url);
                    if (pr?.ProviderType != ProviderType.AzDo) throw new ArgumentException("Choose an Azure PR.");
                    var key = PrKey(pr.Organization, pr.PrId);
                    if (!value) { entries.Remove(key); continue; }
                    if (entries.ContainsKey(key)) continue;
                    var item = inbox.GetValueOrDefault(key);
                    var session = sessions.GetValueOrDefault(key);
                    if (item == null && session == null) throw new ArgumentException("This PR is no longer in your inbox. Refresh and try again.");
                    var assigned = item != null ? Direct(item) : session!.MyId is { Length: > 0 } me &&
                        session.Reviewers.Any(r => string.Equals(r.Id, me, StringComparison.OrdinalIgnoreCase));
                    entries[key] = new(session?.PrUrl ?? item!.Url, pr.Organization, item?.Project ?? session!.Project,
                        item?.Repository ?? session!.Repository, pr.PrId, item?.Title ?? session!.PrTitle,
                        item?.Author ?? session?.Author, item?.Created ?? session?.PrCreatedAt, now,
                        assigned, item?.Mentions.Select(MentionKey).ToArray() ?? [], now);
                }
            });
            return [.. _dismissed.Values];
        }
    }

    private void CheckDismissals(List<InboxItem> items, List<DiscoveryEvent> removed, List<SessionSummary> sessions)
    {
        lock (_attention)
        {
            var entries = _files.Read<Dictionary<string, Dismissal>>("dismissed", []);
            if (entries.Count == 0) { _dismissed = entries; return; }
            bool changed = false;
            foreach (var s in sessions.Where(s => s.ProviderType == ProviderType.AzDo))
            {
                var key = PrKey(s.Organization, s.PrId);
                if (!entries.TryGetValue(key, out var old) || s.PrUrl == old.Url) continue;
                entries[key] = old with { Url = s.PrUrl };
                changed = true;
            }
            // A direct assignment can disappear from discovery altogether when
            // removed. Only an observed transition can re-arm that notification.
            foreach (var evt in removed)
            {
                if (UrlParser.Parse(evt.Url) is not { ProviderType: ProviderType.AzDo } pr) continue;
                var key = PrKey(pr.Organization, pr.PrId);
                if (entries.TryGetValue(key, out var old) && old.Assigned &&
                    DateTimeOffset.TryParse(evt.ObservedAt, out var at) && at > old.ObservedThrough)
                {
                    entries[key] = old with { Assigned = false, ObservedThrough = at };
                    changed = true;
                }
            }
            foreach (var item in items)
            {
                var key = PrKey(item.Organization, item.Id);
                if (!entries.TryGetValue(key, out var old) || item.Stale) continue;
                var mentioned = item.Mentions.Any(m => DateTimeOffset.TryParse(m.At, out var at) && at > old.At &&
                    !old.Mentions.Contains(MentionKey(m)));
                var transition = DateTimeOffset.TryParse(item.ObservedAt, out var observed) && observed > old.ObservedThrough &&
                    Direct(item) != old.Assigned;
                if (mentioned || transition && !old.Assigned)
                {
                    entries.Remove(key);
                    changed = true;
                }
                else if (transition)
                {
                    entries[key] = old with { Assigned = false, ObservedThrough = observed };
                    changed = true;
                }
            }
            if (changed) _files.Write("dismissed", entries);
            _dismissed = entries;
        }
    }
}

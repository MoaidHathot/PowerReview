using System.Globalization;
using PowerReview.Core.Models;

namespace PowerReviewer.Studio;

public sealed record ReviewChange(int Seq, string Kind, DateTimeOffset At, string? Actor = null, string? ActorId = null,
    int? Thread = null, int? Comment = null, string? From = null, string? To = null, bool Mine = false, bool ToMe = false);

public sealed partial class StudioDesk
{
    private const int JournalLimit = 300;
    private sealed record VoteFact(string Name, int Vote, bool Required, bool Declined);
    private sealed record CommentFact(string? Author, string? Updated, string[] Likes);
    private sealed record ThreadFact(string Status, Dictionary<int, CommentFact> Comments);
    private sealed record ReviewFacts(int? Iteration, string? Source, string Status, bool Draft, bool Conflicts, string Title,
        string Description, string Target, Dictionary<string, VoteFact> Reviewers, Dictionary<int, ThreadFact>? Threads);
    private sealed class Journal
    {
        public long Revision { get; set; } = -1;
        public int Seq { get; set; }
        public int Seen { get; set; }
        public DateTimeOffset? SeenAt { get; set; }
        public ReviewFacts? Facts { get; set; }
        public List<ReviewChange> Changes { get; set; } = [];
    }

    private readonly Lock _journalGate = new();
    private readonly Dictionary<string, Journal> _journals = [];

    private static bool Same(string? a, string? b) => a is { Length: > 0 } && string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    private static string JournalKey(string organization, int id) => "changes-" + ReviewJson.Hash(PrKey(organization, id));

    private Journal JournalFor(string key)
    {
        if (_journals.TryGetValue(key, out var known)) return known;
        Journal journal;
        try { journal = _files.Read(key, new Journal()); }
        catch (JsonException) { journal = new(); }
        return _journals[key] = journal;
    }

    // Compare what Azure shows now with the last state Studio observed, whoever
    // refreshed it: this window, the CLI, Neovim or an agent. Only facts are
    // stored here. Comment text stays in the session.
    private Journal? Observe(ReviewSession s, bool mine = false)
    {
        if (s.Provider.Type != ProviderType.AzDo) return null;
        lock (_journalGate)
        {
            var key = JournalKey(s.Provider.Organization, s.PullRequest.Id);
            var journal = JournalFor(key);
            if (journal.Revision == s.Revision && journal.Facts != null) return journal;
            var now = FactsOf(s);
            var before = journal.Facts;
            journal.Revision = s.Revision;
            if (before != null && ReviewJson.Write(before) == ReviewJson.Write(now)) return journal;
            // The first observation is a baseline. Nothing in it is news.
            if (before == null) journal.SeenAt = LastVisit(s.PullRequest.Url);
            else
            {
                foreach (var change in Compare(s, before, now))
                    journal.Changes.Add(change with { Seq = ++journal.Seq, Mine = mine || change.Mine });
                if (journal.Changes.Count > JournalLimit) journal.Changes.RemoveRange(0, journal.Changes.Count - JournalLimit);
            }
            journal.Facts = now.Threads == null ? now with { Threads = before?.Threads } : now;
            _files.Write(key, journal);
            return journal;
        }
    }

    // Azure has already accepted the change when this runs. A full disk or a
    // locked file must not make a confirmed submission look like a failed one.
    private void RecordOwn(string url)
    {
        try { Observe(Session(url), mine: true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        { System.Diagnostics.Trace.TraceWarning("Recording change history: {0}", e.Message); }
    }

    private DateTimeOffset? LastVisit(string url) =>
        DateTimeOffset.TryParse(_files.Visits.GetValueOrDefault(url)?.At, CultureInfo.InvariantCulture, out var at) ? at : null;

    private static ReviewFacts FactsOf(ReviewSession s)
    {
        var pr = s.PullRequest;
        // Sessions from older releases can hold discussions without a sync stamp.
        var synced = s.Threads.SnapshotInitialized || s.Threads.SyncedAt != null || s.Threads.Items.Count > 0;
        return new(s.Iteration.Id, s.Iteration.SourceCommit, pr.Status.ToString(), pr.IsDraft, pr.MergeStatus == MergeStatus.Conflicts,
            ReviewJson.Hash(pr.Title), ReviewJson.Hash(pr.Description ?? ""), pr.TargetBranch,
            pr.Reviewers.Where(r => r.Id is { Length: > 0 }).DistinctBy(r => r.Id!.ToLowerInvariant()).OrderBy(r => r.Id, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(r => r.Id!.ToLowerInvariant(), r => new VoteFact(r.Name, r.Vote ?? 0, r.IsRequired, r.HasDeclined)),
            !synced ? null : s.Threads.Items.Where(t => !t.IsDeleted).OrderBy(t => t.Id).ToDictionary(t => t.Id, t => new ThreadFact(t.Status.ToString(),
                t.Comments.Where(c => !c.IsDeleted).OrderBy(c => c.Id).ToDictionary(c => c.Id, c => new CommentFact(c.Author.Id, c.UpdatedAt,
                    (c.Likes ?? []).Select(l => l.Id?.ToLowerInvariant()).OfType<string>().Order().ToArray())))));
    }

    private static IEnumerable<ReviewChange> Compare(ReviewSession s, ReviewFacts before, ReviewFacts now)
    {
        var me = s.LocalIdentity?.Id;
        var authored = Same(me, s.PullRequest.Author.Id);
        var at = DateTimeOffset.UtcNow;
        static string? Version(int? id) => id?.ToString(CultureInfo.InvariantCulture);
        DateTimeOffset When(string? stamp) => DateTimeOffset.TryParse(stamp, CultureInfo.InvariantCulture, out var time) ? time : at;

        if (before.Source != now.Source && before.Source != null)
            yield return new(0, "pushed", at, From: Version(before.Iteration), To: Version(now.Iteration), Mine: authored);
        if (before.Status != now.Status)
            yield return new(0, now.Status switch { "Active" => "reactivated", var ended => ended.ToLowerInvariant() }, at, ToMe: authored);
        else if (before.Draft != now.Draft) yield return new(0, now.Draft ? "drafted" : "published", at, Mine: authored);
        if (before.Conflicts != now.Conflicts) yield return new(0, now.Conflicts ? "conflicts" : "conflicts_resolved", at, ToMe: authored);
        if (before.Title != now.Title) yield return new(0, "retitled", at, Mine: authored);
        if (before.Description != now.Description) yield return new(0, "described", at, Mine: authored);
        if (before.Target != now.Target) yield return new(0, "retargeted", at, From: before.Target, To: now.Target, Mine: authored);

        foreach (var (id, vote) in now.Reviewers)
        {
            var own = Same(me, id);
            if (!before.Reviewers.TryGetValue(id, out var old))
            {
                yield return new(0, "reviewer_added", at, vote.Name, id, To: vote.Required ? "required" : null, ToMe: own);
                if (vote.Vote != 0) yield return new(0, "voted", at, vote.Name, id, To: Version(vote.Vote), Mine: own, ToMe: authored);
                continue;
            }
            if (old.Vote != vote.Vote)
                yield return new(0, vote.Vote == 0 ? "vote_reset" : "voted", at, vote.Name, id, From: Version(old.Vote), To: Version(vote.Vote),
                    Mine: own && vote.Vote != 0, ToMe: authored || own);
            if (!old.Declined && vote.Declined) yield return new(0, "declined", at, vote.Name, id, Mine: own, ToMe: authored);
            if (old.Required != vote.Required) yield return new(0, vote.Required ? "required" : "optional", at, vote.Name, id, ToMe: own);
        }
        foreach (var (id, vote) in before.Reviewers)
            if (!now.Reviewers.ContainsKey(id)) yield return new(0, "reviewer_removed", at, vote.Name, id, ToMe: Same(me, id));

        if (before.Threads == null || now.Threads == null) yield break;
        var threads = s.Threads.Items.Where(t => !t.IsDeleted).ToDictionary(t => t.Id);
        foreach (var (id, fact) in now.Threads)
        {
            var thread = threads[id];
            var comments = thread.Comments.Where(c => !c.IsDeleted).ToDictionary(c => c.Id);
            var joined = fact.Comments.Values.Any(c => Same(me, c.Author));
            bool Mentions(int comment) => comments[comment].MentionedIds?.Any(m => Same(me, m)) == true;
            var previous = before.Threads.GetValueOrDefault(id);
            var first = fact.Comments.Count == 0 ? 0 : fact.Comments.Keys.Min();
            foreach (var (commentId, comment) in fact.Comments)
            {
                var author = comments[commentId].Author;
                var own = Same(me, comment.Author);
                if (previous?.Comments.GetValueOrDefault(commentId) is not { } old)
                    yield return new(0, previous == null && commentId == first ? "thread" : "reply", When(comments[commentId].CreatedAt), author.Name, author.Id,
                        id, commentId, Mine: own, ToMe: joined || authored || Mentions(commentId));
                else
                {
                    if (old.Updated != comment.Updated)
                        yield return new(0, "edited", When(comment.Updated), author.Name, author.Id, id, commentId, Mine: own, ToMe: joined || Mentions(commentId));
                    foreach (var liker in comment.Likes.Except(old.Likes))
                        yield return new(0, "liked", at, comments[commentId].Likes.FirstOrDefault(l => Same(l.Id, liker))?.Name, liker,
                            id, commentId, Mine: Same(me, liker), ToMe: own);
                }
            }
            if (previous == null || previous.Status == fact.Status) continue;
            // Azure doesn't say who changed a status. Studio, the CLI and Neovim
            // record their own submissions, so those need no announcement.
            var submitted = s.DraftOperations.Values.Any(d => d.Status == DraftStatus.Submitted && d.OperationType == DraftOperationType.ThreadStatusChange &&
                d.ThreadId == id && d.ToThreadStatus == thread.Status);
            yield return new(0, "status", at, Thread: id, From: previous.Status, To: fact.Status, Mine: submitted, ToMe: joined);
        }
    }

    private static object? Summary(Journal? journal, bool history)
    {
        if (journal == null) return null;
        var unseen = journal.Changes.Where(c => c.Seq > journal.Seen && !c.Mine).ToArray();
        return new { journal.Seq, journal.Seen, journal.SeenAt, unseen = unseen.Length,
            items = history ? journal.Changes.TakeLast(150).ToArray() : unseen.TakeLast(40).ToArray() };
    }

    private object MarkChangesSeen(string url, int through)
    {
        var s = Session(url);
        lock (_journalGate)
        {
            var journal = Observe(s) ?? throw new ArgumentException("Only Azure pull requests have a change history.");
            journal.Seen = Math.Max(journal.Seen, Math.Min(through, journal.Seq));
            journal.SeenAt = DateTimeOffset.UtcNow;
            _files.Write(JournalKey(s.Provider.Organization, s.PullRequest.Id), journal);
            return Summary(journal, true)!;
        }
    }

    private Dictionary<string, object?> InboxChanges(IEnumerable<SessionSummary> sessions)
    {
        var result = new Dictionary<string, object?>();
        foreach (var row in sessions.Where(s => s.ProviderType == ProviderType.AzDo))
        {
            Journal? journal;
            lock (_journalGate)
            {
                journal = JournalFor(JournalKey(row.Organization, row.PrId));
                if (journal.Revision != row.Revision || journal.Facts == null)
                {
                    try { journal = _sessions.Load(row.Id) is { } session ? Observe(session) : null; }
                    catch (Exception e) when (e is IOException or JsonException or InvalidDataException) { journal = null; }
                }
            }
            if (journal != null) result[row.PrUrl] = Summary(journal, false);
        }
        return result;
    }

    private void ForgetChanges(ReviewSession s)
    {
        if (s.Provider.Type != ProviderType.AzDo) return;
        var key = JournalKey(s.Provider.Organization, s.PullRequest.Id);
        lock (_journalGate)
        {
            _journals.Remove(key);
            _files.Remove(key);
        }
    }
}

using PowerReview.Core.Models;
using PowerReview.Core.Services;
using PowerReview.Core.Store;

namespace PowerReview.Harness.PullRequests;

public sealed partial class PullRequestModule
{
    public async Task<Discussions> DiscussionsAsync(Subject subject, CancellationToken ct)
    {
        var url = subject.Metadata["url"];
        if (subject.Metadata["provider"] != nameof(ProviderType.Local))
        {
            var sync = await Reviews.SyncAsync(url, ct, new(ReadFreshness.ForceRefresh));
            if (!string.IsNullOrEmpty(sync.Warning)) throw new ReviewServiceException("Cannot verify current discussions: " + sync.Warning);
        }
        var session = Reviews.Session(url);
        if (ReviewService.ComparisonId(session) != subject.Version)
            throw new InvalidOperationException("Review was superseded. Run against the new comparison.");
        var items = new List<Feedback>();
        var personal = new List<PersonalThread>();
        foreach (var thread in session.Threads.Items.Where(t => !t.IsDeleted))
        {
            bool left = thread.LineStart == null && thread.LeftLineStart != null;
            var anchor = new Location(thread.FilePath ?? "", left ? thread.LeftLineStart : thread.LineStart,
                left ? thread.LeftLineEnd : thread.LineEnd, left ? "left" : "right");
            var body = string.Join("\n", thread.Comments.Where(c => !c.IsDeleted).Select(c => c.Body));
            items.Add(new("thread:" + thread.Id, anchor, body, thread.Status.ToString(),
                thread.Status is ThreadStatus.Active or ThreadStatus.Pending));
            if (session.LocalReview == null && session.LocalIdentity?.Id is { Length: > 0 } me)
            {
                bool Mine(string? id) => string.Equals(id, me, StringComparison.OrdinalIgnoreCase);
                var messages = thread.Comments.Where(c=>!c.IsDeleted).Select(c => new ThreadMessage(c.Id,c.Author.Name,
                    Mine(c.Author.Id),c.Body,c.UpdatedAt,c.Likes.Any(l=>Mine(l.Id)))).ToArray();
                if (!messages.Any(m=>m.Mine)) continue;
                var pending = session.DraftOperations.Values.Any(d => d.ThreadId == thread.Id && d.Status != DraftStatus.Submitted);
                personal.Add(new(thread.Id,anchor,thread.Tracking?.OriginalIteration,thread.Status.ToString(),
                    thread.Status is ThreadStatus.Active or ThreadStatus.Pending,SessionService.DiscussionVersion(session,thread),messages,pending));
            }
        }
        void IncludeDrafts(ReviewSession current)
        {
            // An AI draft for an earlier version never reached the author, so it has settled
            // nothing. A problem this review confirms again needs a draft on the current lines.
            foreach (var (id, op) in current.DraftOperations.Where(p => p.Value.IsComment && p.Value.Status != DraftStatus.Submitted &&
                !(p.Value.Outdated && p.Value.IsAiAuthored)))
                items.Add(new($"draft:{current.Workspace}:{id}", new(op.FilePath, op.LineStart, op.LineEnd, op.Side),
                    op.Body ?? "", op.Outdated ? "outdated" : op.Status.ToString()));
        }
        IncludeDrafts(session);
        foreach (var name in _peerWorkspaces.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var store = new SessionStore(_config.ForWorkspace(name));
            if (store.Workspace != session.Workspace && store.Load(session.Id) is { } peer &&
                ReviewService.ComparisonId(peer) == subject.Version) IncludeDrafts(peer);
        }
        return new(session.Revision, items.ToArray(), personal.ToArray());
    }

    public Task<DeliveryReceipt> DeliverAsync(Subject subject, ReviewReport report, DeliveryMode mode, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (mode == DeliveryMode.Report || subject.Metadata["workspace"] != _config.Workspace || report.Version != subject.Version ||
            report.Snapshot != subject.Snapshot || report.DiscussionRevision == null)
            throw new InvalidOperationException("Reconcile this comparison before delivery.");
        var config = _config.ForWorkspace(_config.Workspace);
        config.Origin = new("powerreviewer", report.Reviewer, report.RunId);
        var service = new SessionService(new SessionStore(config));
        var drafts = new List<CreateDraftOperationRequest>();
        foreach (var draft in mode == DeliveryMode.Drafts ? report.Drafts : [])
        {
            int? thread = null;
            if (draft.ReplyTo != null)
                thread = draft.ReplyTo.StartsWith("thread:", StringComparison.Ordinal) && int.TryParse(draft.ReplyTo[7..], out var number)
                    ? number : throw new ArgumentException("Invalid thread reference.");
            if (draft.ThreadAction is { } action)
            {
                var judgment = report.ThreadReviews?.SingleOrDefault(t=>t.ThreadId==thread);
                if (judgment == null || judgment.Private || judgment.Revalidated || judgment.EvidenceIssue != null ||
                    judgment.Evidence.Length == 0 || judgment.Action == ThreadAction.None ||
                    judgment.Outcome == FollowUpOutcome.NeedsHuman || string.IsNullOrEmpty(judgment.ThreadVersion) ||
                    !(action == judgment.Action || action == ThreadAction.Reply && judgment.Action == ThreadAction.Reopen) ||
                    (action == ThreadAction.Reply ? judgment.Reply : judgment.Reason) != draft.Body ||
                    (action is ThreadAction.Reply or ThreadAction.Like && judgment.TargetComment != draft.TargetComment))
                    throw new InvalidOperationException("Missing evidence or a mismatched personal discussion decision.");
                var decision = new CreateDraftOperationRequest { ThreadId = thread, DiscussionVersion = judgment.ThreadVersion, Note = judgment.Reason };
                switch (action)
                {
                    case ThreadAction.Like when judgment.Outcome == FollowUpOutcome.Addressed:
                        decision.CommentId = draft.TargetComment; decision.Reaction = CommentReaction.Like; break;
                    case ThreadAction.Resolve when judgment.Outcome == FollowUpOutcome.Addressed: decision.ToThreadStatus = ThreadStatus.Fixed; break;
                    case ThreadAction.Close when judgment.Outcome == FollowUpOutcome.Obsolete: decision.ToThreadStatus = ThreadStatus.Closed; break;
                    case ThreadAction.Reopen when judgment.Outcome is FollowUpOutcome.PartiallyAddressed or FollowUpOutcome.StillApplies or FollowUpOutcome.Regressed:
                        decision.ToThreadStatus = ThreadStatus.Active; break;
                    case ThreadAction.Reply when judgment.Outcome is FollowUpOutcome.PartiallyAddressed or FollowUpOutcome.StillApplies or FollowUpOutcome.Regressed:
                        decision.ParentCommentId = draft.TargetComment; decision.Body = draft.Body; break;
                    default: throw new InvalidOperationException("The recommendation is inconsistent with the observed outcome.");
                }
                drafts.Add(decision);
                continue;
            }
            if (draft.Previous != null)
            {
                var expected = draft.Reopen ? FollowUpAction.Reopen : FollowUpAction.Reply;
                if (thread == null || report.FollowUps?.Any(f => !f.Private && f.Previous == draft.Previous &&
                    f.Outcome is FollowUpOutcome.StillApplies or FollowUpOutcome.PartiallyAddressed or FollowUpOutcome.Regressed &&
                    f.Action == expected && f.Message == draft.Body && f.Thread == draft.ReplyTo && f.Evidence.Length > 0) != true)
                    throw new InvalidOperationException("Missing verified follow-up for this discussion.");
                drafts.Add(draft.Reopen
                    ? new() { ThreadId = thread, ToThreadStatus = ThreadStatus.Active, Note = draft.Body }
                    : new() { ThreadId = thread, Body = draft.Body });
                continue;
            }
            var finding = report.Findings.Single(f => f.Id == draft.Finding);
            if (draft.Reopen || finding.Private || finding.State != FindingState.Confirmed)
                throw new InvalidOperationException("Only verified, shareable findings can be delivered.");
            var c = finding.Concern;
            var a = c.Location;
            drafts.Add(new()
            {
                ThreadId = thread, FilePath = a.Resource, LineStart = a.Start, LineEnd = a.End, Body = draft.Body,
                Side = a.Aspect ?? "right", ExpectedCommit = subject.Metadata["source"],
                Finding = new(c.Severity.ToString().ToLowerInvariant(), c.Category, finding.Confidence,
                    c.Severity >= Severity.High, draft.Body.Contains("```suggestion", StringComparison.Ordinal))
            });
        }
        var assessment = new Assessment(report.Snapshot, report.Version, report.Conclusion, report.Summary,
            report.Coverage.Count(c => c.State == CoverageState.Reviewed), report.Coverage.Length,
            report.Findings.Count(f => f.State == FindingState.Confirmed),
            report.Findings.Count(f => f.State is FindingState.Lead or FindingState.Question));
        try
        {
            var saved = service.RecordAssessment(subject.Metadata["resource"], assessment, drafts, report.DiscussionRevision.Value);
            return Task.FromResult(new DeliveryReceipt(saved.DraftIds, report.RunId));
        }
        catch (SessionServiceException e) when (e.ReconcileRequired)
        {
            throw new FeedbackChangedException($"Another reviewer updated the session. Run powerreviewer resume {report.RunId} to reconcile.", e);
        }
    }
}

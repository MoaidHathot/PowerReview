using System.Text.Json;
using PowerReview.Core.Git;
using PowerReview.Core.Models;
using PowerReview.Core.Services;

namespace PowerReview.Harness.PullRequests;

public sealed partial class PullRequestModule
{
    public async Task<ReviewHistory> HistoryAsync(RunHeader header, Subject subject, long revision, CancellationToken ct)
    {
        if (_runs == null || header.Request.Independent) return new([], []);
        var url = subject.Metadata["url"];
        var session = Reviews.Session(url);
        if (session.Workspace != header.Request.Target.Workspace || session.Id != subject.Metadata["resource"] ||
            session.Revision != revision || ReviewService.ComparisonId(session) != subject.Version)
            throw new InvalidOperationException("Session changed during follow-up. Resume to refresh feedback.");
        var previous = new List<PriorReview>();
        var findings = new Dictionary<string, PriorFinding>();
        var decisions = new Dictionary<string, FollowUp>();
        var seen = new HashSet<string>();
        bool created = DateTimeOffset.TryParse(session.CreatedAt, out var since);
        foreach (var candidate in _runs.List())
        {
            ct.ThrowIfCancellationRequested();
            var request = candidate.Request;
            if (candidate.Started >= header.Started || created && candidate.Started < since || candidate.Reviewer != header.Reviewer ||
                request.Independent || request.Parent != null || request.Question != null || request.PlanOnly ||
                request.Target.Address != url || request.Target.Workspace != session.Workspace || request.Target.Module != Name) continue;
            var run = _runs.Open(candidate.Id);
            if (!run.Completed) continue;
            var report = run.Report;
            var original = run.Subject;
            if (original.Metadata.GetValueOrDefault("resource") != session.Id) continue;
            previous.Add(new(candidate.Id, report.Version, report.Snapshot, report.Conclusion, report.Summary,
                candidate.Started, original.Metadata.GetValueOrDefault("iteration")));
            var priorChecks = report.FollowUps ?? [];
            foreach (var check in priorChecks) decisions.TryAdd(check.Previous, check);
            var ratings = run.Ratings;
            var receipt = session.Assessments?.FirstOrDefault(r => r.Origin == new ReviewOrigin("powerreviewer", header.Reviewer, candidate.Id)
                && r.Result.Snapshot == report.Snapshot);
            var experiments = run.Evidence().Where(e => e.Tool == "experiment").ToArray();
            foreach (var item in report.Findings.Where(f => f.State != FindingState.Dismissed))
            {
                var key = priorChecks.FirstOrDefault(f => f.CurrentFinding == item.Id)?.Previous ?? $"{candidate.Id}:{item.Id}";
                var index = Array.FindIndex(report.Drafts, d => d.Finding == item.Id && !d.Reopen);
                var feedback = receipt != null && index >= 0 && index < receipt.DraftIds.Length
                    ? FeedbackFor(session, receipt.DraftIds[index], receipt.Origin) : null;
                // Repeated blind-to-peers passes on one comparison can contain
                // identical observations. Preserve their one authoritative draft.
                var identity = ReviewJson.Hash(new { report.Version, item.Concern.Location, item.Concern.Claim, item.Concern.Condition });
                if (!seen.Add(identity) && feedback == null) continue;
                if (feedback != null)
                {
                    var earlier = findings.Values.FirstOrDefault(f => f.Feedback == null && f.Concern.Location == item.Concern.Location &&
                        f.Concern.Claim == item.Concern.Claim && f.Concern.Condition == item.Concern.Condition &&
                        previous.Any(r => r.RunId == f.RunId && r.Version == report.Version));
                    if (earlier != null) findings.Remove(earlier.Key);
                }
                if (findings.TryGetValue(key, out var newer))
                {
                    if (newer.Feedback == null && feedback != null) findings[key] = newer with { Feedback = feedback };
                    continue;
                }
                var location = item.Concern.Location;
                string movement = "unavailable";
                Location? mapped = null;
                if (location.Start is int start)
                {
                    try
                    {
                        var mapping = await Reviews.TrackLocationAsync(url, report.Snapshot, location.Resource, start, location.End,
                            location.Aspect ?? "right", ct);
                        movement = mapping.State;
                        if (mapping.Current is { File: not null } a) mapped = new(a.File, a.Start, a.End, a.Side);
                    }
                    catch (Exception e) when (e is IOException or ReviewServiceException or ArgumentException or InvalidDataException) { }
                }
                var assignments = report.Observations.Where(o => item.Observations.Contains(o.Id)).Select(o => o.Assignment).ToHashSet();
                var trials = new List<PreviousExperiment>();
                foreach (var experiment in experiments.Where(e => item.Concern.Evidence.Contains(e.Id) ||
                    e.Assignment != null && assignments.Contains(e.Assignment)))
                {
                    try
                    {
                        trials.Add(new(experiment.Id, ReviewJson.Read<ExperimentDefinition>(experiment.Input.GetRawText()),
                            ReviewJson.Read<ExperimentResult>(experiment.Result.Content), experiment.Result.Private));
                    }
                    catch (JsonException) { /* Truncated observations cannot be safely repeated. */ }
                }
                bool revisit = report.Version != subject.Version || feedback?.Thread != null || feedback?.FollowUp != null;
                string? delta = null;
                if (revisit && (session.Git.RepoPath ?? session.Git.WorktreePath) is { } repo && original.Metadata["source"] != subject.Metadata["source"])
                {
                    var args = new List<string> { "--literal-pathspecs", "diff", "--no-ext-diff", "--no-textconv", "--no-color", "-M",
                        original.Metadata["source"], subject.Metadata["source"], "--", location.Resource };
                    if (mapped != null && mapped.Resource != location.Resource) args.Add(mapped.Resource);
                    try { delta = await GitOperations.RunAsync(args, repo, ct: ct, raw: true, maxChars: 20000); }
                    catch (GitException) { /* A missing base is a gap, not a proof of resolution. */ }
                }
                findings.Add(key, new(key, candidate.Id, item.Id, item.Concern, item.State, item.Private, movement, mapped,
                    feedback, trials.ToArray(), candidate.ConfigurationId == header.ConfigurationId,
                    revisit, decisions.GetValueOrDefault(key)?.Outcome.ToString(), delta,
                    ratings.FirstOrDefault(r => r.Finding == item.Id)));
            }
        }
        return new(previous.ToArray(), findings.Values.ToArray());
    }

    private static PriorFeedback? FeedbackFor(ReviewSession session, string id, ReviewOrigin origin)
    {
        var draft = session.DraftOperations.GetValueOrDefault(id);
        var deleted = draft == null;
        draft ??= session.DeletedDrafts.GetValueOrDefault(id);
        if (draft != null && draft.Origin != origin) return null;
        var events = session.History.Where(e => e.Id == id).Select(e => $"{e.At}: {e.Kind}").ToArray();
        var threadId = draft?.PublishedThreadId ?? draft?.ThreadId;
        var thread = session.Threads.Items.FirstOrDefault(t => t.Id == threadId && !t.IsDeleted);
        bool published = !deleted && draft?.Status == DraftStatus.Submitted && draft.PublishedThreadId != null && thread != null &&
            draft.PublishedCommentId is int original && thread.Comments.Any(c => c.Id == original && !c.IsDeleted);
        bool active = thread?.Status is ThreadStatus.Active or ThreadStatus.Pending;
        var pending = session.DraftOperations.Values.Where(op => op.ThreadId == threadId && op.Status != DraftStatus.Submitted);
        var comments = thread?.Comments.Select(c => new DiscussionEntry(c.Id.ToString(), c.Author.Name,
            c.IsDeleted ? "" : c.Body, c.UpdatedAt, c.IsDeleted)).ToArray() ?? [];
        return new(id, deleted ? "Deleted" : draft!.Outdated ? "Outdated" : draft.Status.ToString(), draft?.Body,
            draft?.Finding?.FollowUp, threadId == null ? null : "thread:" + threadId,
            draft?.PublishedCommentId?.ToString(), thread?.Status.ToString() ?? (threadId == null ? null : "Unavailable"),
            comments, events, published && active && !pending.Any(op => op.OperationType == DraftOperationType.Reply),
            published && !active && !pending.Any(op => op.OperationType == DraftOperationType.ThreadStatusChange));
    }
}

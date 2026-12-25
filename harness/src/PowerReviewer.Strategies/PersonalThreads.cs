using System.Collections.Concurrent;

namespace PowerReviewer.Strategies;

public sealed record ThreadCheck(int ThreadId, FollowUpOutcome Outcome, ThreadAction Action,
    string Reason, double Confidence, string[]? Evidence = null, string? Reply = null, ThreadCitation[]? Citations = null)
{
    public IEnumerable<ThreadCitation> References() => (Evidence ?? []).Select(id => new ThreadCitation(id)).Concat(Citations ?? []);
}
public sealed record ThreadChecks(ThreadCheck[] Checks);
internal sealed record CitationRepair(int ThreadId, ThreadCitation[] Citations);
internal sealed record CitationRepairs(CitationRepair[] Repairs);

public sealed partial class VerifiedReview
{
    private static ReviewPart[] DiscussionParts(Subject subject, Location[] locations, int maxInputChars) =>
        Limited(subject.Parts.Where(p => p.Unavailable == null && p.Excluded == null &&
            locations.Any(t => t.Resource == p.Location.Resource || string.IsNullOrEmpty(t.Resource)))
            .OrderBy(p => locations.Min(t => p.Location.Resource != t.Resource ? long.MaxValue :
                Math.Abs((long)(p.Location.Start ?? 0) - (t.Start ?? 0)))), maxInputChars / 3);

    private async Task<ThreadJudgment[]> ReviewThreadsAsync(ReviewContext context, PersonalThread[] threads,
        ConcurrentQueue<string> limits, CancellationToken ct)
    {
        // Keep neighbouring discussions together, with a bounded input per call.
        var batches = threads.OrderBy(t => t.Location.Resource).ThenBy(t => t.Location.Start).Chunk(4);
        return (await Task.WhenAll(batches.Select(Reassess))).SelectMany(r => r).ToArray();

        async Task<ThreadJudgment[]> Reassess(PersonalThread[] batch)
        {
            var results = new List<ThreadJudgment>();
            var key = "my-threads:" + ReviewJson.Hash(batch)[..16];
            var parts = DiscussionParts(context.Subject, batch.Select(t => t.Location).ToArray(), context.Budget.MaxInputChars);
            var checks = new Dictionary<int, ThreadCheck>();
            var proofs = new Dictionary<int, CheckedCitations>();
            bool restricted = false;
            try
            {
                var response = await context.AskAsync<ThreadChecks>(key, "followup", Boundary + Judgment + Signal + """

                    Review each of my published discussions on the current pinned change. Return one check per thread_id.
                    Compare my request, the author's response and the actual implementation. Read pinned code where necessary.
                    A status change or author assurance is not proof. Identify partial fixes, regressions, bad tradeoffs,
                    unanswered objections and new issues caused by the fix. Cite current part or source evidence IDs.
                    In evidence use exact IDs only, for example ["p6"]. Put locations ONLY in citations, for example
                    [{"id":"p6","file":"src/App.cs","lines":"105,139-147","side":"right"}]. Do not cite a part_list.
                    Include a source for the discussion's file. If proof is unavailable, explain what is missing.
                    Choose addressed, partially_addressed, still_applies, regressed, obsolete, or needs_human.
                    Request reopen on a resolved issue that remains, reply for an incorrect or incomplete answer,
                    resolve on a verified fix, close for an obsolete request, like only for a helpful correct response,
                    or none. Include a concise respectful proposed reply for reply or reopen. Omit redundant responses.
                    For ambiguous or missing proof use needs_human and none. Do not issue commands or publish anything.
                    """, new
                {
                    iteration = context.Subject.Metadata.GetValueOrDefault("iteration"),
                    parts,
                    threads = batch.Select(t => new
                    {
                        threadId = t.Id,
                        t.Location,
                        t.OriginalIteration,
                        t.State,
                        messages = t.Messages.Take(1).Concat(t.Messages.Where(m => m.Mine).TakeLast(1)).Concat(t.Messages.TakeLast(6))
                            .DistinctBy(m => m.Id).OrderBy(m => m.Id).Select(m => m with { Body = ChangeMap.Clip(m.Body, 900) })
                    })
                }, ct, validate: x => x.Checks.Length == batch.Length && x.Checks.All(v => v != null &&
                    v.Confidence is >= 0 and <= 1 && !string.IsNullOrWhiteSpace(v.Reason) && (v.Evidence ?? []).All(e => e != null)) &&
                    x.Checks.Select(v => v.ThreadId).ToHashSet().SetEquals(batch.Select(t => t.Id)), toolLimit: 4,
                    reserveAgents: context.Budget.MaxAgents > 4 ? 1 : 0, reserveTime: KeepForReport);
                var reads = response.Evidence.Select(context.Run.GetEvidence).ToArray();
                var sources = new ThreadEvidence(context.Subject, parts, reads);
                restricted = response.Private || sources.Restricted;
                checks = response.Value.Checks.ToDictionary(c => c.ThreadId);
                foreach (var thread in batch)
                    proofs[thread.Id] = sources.Check(thread.Location, checks[thread.Id].References());
                var invalid = batch.Where(t => proofs[t.Id].Issue is not (null or "missing") &&
                    checks[t.Id].Confidence >= _settings.MinimumConfidence).ToArray();
                if (invalid.Length > 0 && context.Options.Retries > 0)
                {
                    // One bounded repair, scoped to malformed references. It cannot
                    // substitute a new verdict or introduce another source.
                    try
                    {
                        var repair = await context.AskAsync<CitationRepairs>("citations:" + key, "followup", Boundary + "\n" +
                            "Repair only the citations of these checks. Cite exact supplied IDs, with file, side and absolute lines separately. " +
                            "Use an empty citations list if no supplied source supports the stated reason. Never invent supporting evidence.",
                            new
                            {
                                parts,
                                reads = reads.Where(e => e.Tool is "source_read" or "part_read" or "source_search")
                                .Select(e => new { e.Id, e.Result.Source, text = ChangeMap.Clip(e.Result.Content, 3000) }),
                                threads = invalid.Select(t => new { threadId = t.Id, t.Location, checks[t.Id].Reason, error = proofs[t.Id].Issue })
                            },
                            ct, tools: false, validate: r => r.Repairs.All(c => c != null && invalid.Any(t => t.Id == c.ThreadId)) &&
                                r.Repairs.DistinctBy(c => c.ThreadId).Count() == r.Repairs.Length, reserveAgents: 1, reserveTime: KeepForReport);
                        foreach (var item in repair.Value.Repairs)
                        {
                            var corrected = sources.Check(invalid.Single(t => t.Id == item.ThreadId).Location, item.Citations);
                            if (corrected.Issue == null) proofs[item.ThreadId] = corrected;
                        }
                    }
                    catch (Exception e) when (!ct.IsCancellationRequested && (Recoverable(e) || e is IOException))
                    { context.Emit("citation_repair_unavailable", key); }
                }
            }
            catch (Exception ex) when (Recoverable(ex)) { limits.Enqueue($"{key}: {Limitation(ex)}"); }

            foreach (var thread in batch)
            {
                var check = checks.GetValueOrDefault(thread.Id);
                var last = thread.Messages.Last();
                var subject = ChangeMap.Clip(thread.Messages.Last(m => m.Mine).Body, 220);
                var proof = proofs.GetValueOrDefault(thread.Id);
                var issue = check == null || proof == null ? "incomplete" : proof.Issue ??
                    (check.Confidence < _settings.MinimumConfidence ? "low_confidence" : null);
                var reliable = issue == null;
                var outcome = reliable ? check!.Outcome : FollowUpOutcome.NeedsHuman;
                var reason = check?.Reason ?? "The review stopped before this discussion could be assessed.";
                var unresolved = outcome is FollowUpOutcome.StillApplies or FollowUpOutcome.Regressed or FollowUpOutcome.PartiallyAddressed;
                var reply = check?.Reply is { Length: > 0 and <= 4000 } text && Plain(text) && !text.Contains("@<") ? text : null;
                var action = restricted || thread.Pending || !reliable ? ThreadAction.None : check!.Action switch
                {
                    ThreadAction.Reopen when unresolved && !thread.Active => ThreadAction.Reopen,
                    ThreadAction.Reply when unresolved && reply != null && !last.Mine => ThreadAction.Reply,
                    ThreadAction.Resolve when outcome == FollowUpOutcome.Addressed && thread.Active => ThreadAction.Resolve,
                    ThreadAction.Close when outcome == FollowUpOutcome.Obsolete && thread.Active => ThreadAction.Close,
                    ThreadAction.Like when outcome == FollowUpOutcome.Addressed && !last.Mine && !last.Liked => ThreadAction.Like,
                    _ => ThreadAction.None
                };
                results.Add(new(thread.Id, thread.Version, thread.State, thread.Location, thread.OriginalIteration, subject, outcome,
                    reason, check?.Confidence ?? 0, proof?.Ids ?? [], action, action is ThreadAction.Reply or ThreadAction.Reopen ? reply : null,
                    last.Mine ? null : last.Id, restricted, proof?.Citations, issue));
            }
            return results.ToArray();
        }
    }

    private static IEnumerable<Draft> ThreadDrafts(ThreadJudgment[] judgments)
    {
        foreach (var j in judgments.Where(j => j.Action != ThreadAction.None && !j.Private && j.EvidenceIssue == null && !j.Revalidated))
        {
            var key = "thread:" + j.ThreadId;
            if (j.Action != ThreadAction.Reply)
                yield return new(key + ":decision", j.Reason, key, ThreadAction: j.Action, TargetComment: j.Action == ThreadAction.Like ? j.TargetComment : null);
            if (j.Reply != null)
                yield return new(key + ":reply", j.Reply, key, ThreadAction: ThreadAction.Reply, TargetComment: j.TargetComment);
        }
    }
}

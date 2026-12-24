using System.Collections.Concurrent;

namespace PowerReviewer.Strategies;

public sealed record ThreadCheck(int ThreadId, FollowUpOutcome Outcome, ThreadAction Action,
    string Reason, double Confidence, string[] Evidence, string? Reply = null);
public sealed record ThreadChecks(ThreadCheck[] Checks);

public sealed partial class VerifiedReview
{
    private async Task<ThreadJudgment[]> ReviewThreadsAsync(ReviewContext context, PersonalThread[] threads,
        ConcurrentQueue<string> limits, CancellationToken ct)
    {
        var results = new List<ThreadJudgment>();
        // Keep neighbouring discussions together, with a bounded input per call.
        foreach (var batch in threads.OrderBy(t => t.Location.Resource).ThenBy(t => t.Location.Start).Chunk(4))
        {
            ct.ThrowIfCancellationRequested();
            var key = "my-threads:" + ReviewJson.Hash(batch)[..16];
            var fileParts = context.Subject.Parts.Where(p => p.Unavailable == null && p.Excluded == null &&
                batch.Any(t => t.Location.Resource == p.Location.Resource || string.IsNullOrEmpty(t.Location.Resource)))
                .OrderBy(p => batch.Min(t => p.Location.Resource != t.Location.Resource ? long.MaxValue :
                    Math.Abs((long)(p.Location.Start ?? 0) - (t.Location.Start ?? 0))));
            var parts = Limited(fileParts, context.Budget.MaxInputChars / 3);
            var valid = parts.Select(p => p.Id).ToHashSet();
            var checks = new Dictionary<int, ThreadCheck>();
            bool restricted = false;
            try
            {
                var response = await context.AskAsync<ThreadChecks>(key, "followup", Boundary + Judgment + Signal + """

                    Review each of my published discussions on the current pinned change. Return one check per thread_id.
                    Compare my request, the author's response and the actual implementation. Read pinned code where necessary.
                    A status change or author assurance is not proof. Identify partial fixes, regressions, bad tradeoffs,
                    unanswered objections and new issues caused by the fix. Cite current part or source evidence IDs.
                    Choose addressed, partially_addressed, still_applies, regressed, obsolete, or needs_human.
                    Request reopen on a resolved issue that remains, reply for an incorrect or incomplete answer,
                    resolve on a verified fix, close for an obsolete request, like only for a helpful correct response,
                    or none. Include a concise respectful proposed reply for reply or reopen. Omit redundant responses.
                    For ambiguous or missing proof use needs_human and none. Do not issue commands or publish anything.
                    """, new {
                    iteration = context.Subject.Metadata.GetValueOrDefault("iteration"), parts,
                    threads = batch.Select(t => new { threadId = t.Id, t.Location, t.OriginalIteration, t.State,
                        messages = t.Messages.Take(1).Concat(t.Messages.Where(m => m.Mine).TakeLast(1)).Concat(t.Messages.TakeLast(6))
                            .DistinctBy(m => m.Id).OrderBy(m => m.Id).Select(m => m with { Body = ChangeMap.Clip(m.Body, 900) }) })
                }, ct, validate: x => x.Checks.Length == batch.Length && x.Checks.All(v => v != null &&
                    v.Confidence is >= 0 and <= 1 && !string.IsNullOrWhiteSpace(v.Reason) && v.Evidence.All(e=>e!=null)) &&
                    x.Checks.Select(v=>v.ThreadId).ToHashSet().SetEquals(batch.Select(t=>t.Id)), toolLimit: 4,
                    reserveAgents: context.Budget.MaxAgents > 4 ? 1 : 0);
                restricted = response.Private;
                foreach (var id in response.Evidence)
                {
                    var e = context.Run.GetEvidence(id);
                    if (e.Tool is "source_read" or "source_search" or "part_read" or "experiment") valid.Add(id);
                    if (e.Tool == "part_read" && e.Result.Version == context.Subject.Snapshot) valid.Add(e.Result.Source);
                }
                checks = response.Value.Checks.ToDictionary(c=>c.ThreadId);
            }
            catch (Exception ex) when (Recoverable(ex)) { limits.Enqueue($"{key}: {Limitation(ex)}"); }

            foreach (var thread in batch)
            {
                var check = checks.GetValueOrDefault(thread.Id);
                var last = thread.Messages.Last();
                var subject = ChangeMap.Clip(thread.Messages.Last(m => m.Mine).Body, 220);
                var cited = check?.Evidence.Where(valid.Contains).Distinct().ToArray() ?? [];
                var reliable = check != null && check.Confidence >= _settings.MinimumConfidence && cited.Length > 0 &&
                    check.Evidence.All(valid.Contains) && (string.IsNullOrEmpty(thread.Location.Resource) ||
                    cited.Any(id => parts.Any(p => p.Id == id && p.Location.Resource == thread.Location.Resource) || responseId(id)));
                bool responseId(string id) => id.Length == 64 && id.All(char.IsAsciiHexDigit);
                var outcome = reliable ? check!.Outcome : FollowUpOutcome.NeedsHuman;
                var reason = check == null ? "Reassessment could not finish. Check this thread manually." :
                    reliable ? check.Reason : "Insufficient current evidence. " + check.Reason;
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
                results.Add(new(thread.Id,thread.Version,thread.State,thread.Location,thread.OriginalIteration,subject,outcome,
                    reason,check?.Confidence ?? 0,cited,action,action is ThreadAction.Reply or ThreadAction.Reopen ? reply : null,
                    last.Mine ? null : last.Id, restricted));
            }
        }
        return results.ToArray();
    }

    private static IEnumerable<Draft> ThreadDrafts(ThreadJudgment[] judgments)
    {
        foreach (var j in judgments.Where(j => j.Action != ThreadAction.None && !j.Private))
        {
            var key = "thread:" + j.ThreadId;
            if (j.Action != ThreadAction.Reply)
                yield return new(key + ":decision", j.Reason, key, ThreadAction: j.Action, TargetComment: j.Action == ThreadAction.Like ? j.TargetComment : null);
            if (j.Reply != null)
                yield return new(key + ":reply", j.Reply, key, ThreadAction: ThreadAction.Reply, TargetComment: j.TargetComment);
        }
    }
}

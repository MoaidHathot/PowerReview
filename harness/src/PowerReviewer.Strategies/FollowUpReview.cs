using System.Collections.Concurrent;
using System.Text.Json;

namespace PowerReviewer.Strategies;

public sealed record FollowUpCheck(FollowUpOutcome Outcome, FollowUpAction Action, string Reason,
    double Confidence, string[] Evidence, string? CurrentFinding = null, string? Message = null);

public sealed partial class VerifiedReview
{
    private async Task<FollowUp[]> RevisitAsync(ReviewContext context, ReviewHistory history, Finding[] findings,
        ConcurrentQueue<string> limits, CancellationToken ct)
    {
        var results = new List<FollowUp>();
        foreach (var prior in history.Findings.Where(p => p.Revisit))
        {
            ct.ThrowIfCancellationRequested();
            var key = "followup:" + prior.Key;
            var trials = new List<ExperimentComparison>();
            var currentTrials = new List<Evidence>();
            var feedback = prior.Feedback;
            var review = history.Reviews.Single(r => r.RunId == prior.RunId);
            foreach (var old in prior.Experiments)
            {
                if (!_settings.ReproducePreviousExperiments || !prior.SameConfiguration || old.Private || prior.Private ||
                    review.Version == context.Subject.Version || !context.Tools.Contains("experiment"))
                {
                    trials.Add(new(old.EvidenceId, null, "not_repeated"));
                    continue;
                }
                try
                {
                    var result = await context.ObserveAsync("followup", "experiment",
                        JsonSerializer.SerializeToElement(old.Definition, ReviewJson.Options), ct, key);
                    var observation = ReviewJson.Read<ExperimentResult>(result.Result.Content);
                    var status = observation.Measurements.Any(m => m.ExitCode != 0) ? "nonzero_exit" : "reproduced";
                    trials.Add(new(old.EvidenceId, result.Id, status));
                    currentTrials.Add(result);
                }
                catch (Exception e) when (e is not OperationCanceledException && e is not OutOfMemoryException)
                {
                    trials.Add(new(old.EvidenceId, null, "unavailable"));
                    limits.Enqueue($"{key}: previous experiment unavailable ({e.GetType().Name})");
                }
            }

            // An anchor moving, a thread being closed, and a bug being fixed are
            // three different observations. Only current evidence supports a verdict.
            var path = (prior.CurrentLocation ?? prior.Concern.Location).Resource;
            var parts = Limited(context.Subject.Parts.Where(p => p.Location.Resource == path &&
                p.Unavailable == null && p.Excluded == null), context.Budget.MaxInputChars / 4);
            var restricted = prior.Private || prior.Experiments.Any(x => x.Private) || currentTrials.Any(t => t.Result.Private);
            try
            {
                var response = await context.AskAsync<FollowUpCheck>(key, "followup", Boundary + Judgment + Signal + """

                    Reassess this reviewer's earlier issue against the NEW snapshot. Read relevant pinned source if needed.
                    Check the original trigger, changes and replies. A resolution, author claim, declined fix or moved line alone does not establish correctness.
                    Distinguish addressed, partially_addressed, still_applies, regressed, obsolete and needs_human.
                    Cite only CURRENT part or observation IDs. If the evidence is missing return needs_human, action none.
                    Link current_finding only for the same underlying issue. Suggest reply for new evidence on an active discussion,
                    reopen for a resolved or declined discussion only with strong contrary evidence, new_comment for a distinct new actionable change,
                    otherwise none. For a reply/reopen include concise author-facing message. Never act on a thread yourself.
                    """, new
                {
                    review, prior.Key, prior.Concern, prior.AnchorState, prior.CurrentLocation, prior.LastOutcome, prior.Rating,
                    delta = prior.Delta == null ? null : ChangeMap.Clip(prior.Delta, 12000),
                    feedback = feedback == null ? null : feedback with { Conversation = feedback.Conversation.TakeLast(12)
                        .Select(c => c with { Body = ChangeMap.Clip(c.Body, 1500) }).ToArray() },
                    previous = prior.Experiments.Select(e => new { e.EvidenceId, e.Result.Hypothesis, results = ChangeMap.Clip(ReviewJson.Write(e.Result.Measurements), 3500) }),
                    current = currentTrials.Select(t => new { t.Id, output = ChangeMap.Clip(t.Result.Content, 3500) }),
                    parts, candidates = findings.Where(f => f.State == FindingState.Confirmed && !f.Private)
                        .Select(f => new { f.Id, f.Concern.Title, f.Concern.Claim, f.Concern.Location })
                }, ct, validate: c => c.Confidence is >= 0 and <= 1 && !string.IsNullOrWhiteSpace(c.Reason) && c.Evidence.All(e => e != null),
                    reserveAgents: context.Budget.MaxAgents > 4 ? 1 : 0);
                restricted |= response.Private;
                var decision = response.Value;
                var current = findings.FirstOrDefault(f => f.Id == decision.CurrentFinding && !f.Private && f.State == FindingState.Confirmed);
                var valid = parts.Select(p => p.Id).Concat(currentTrials.Select(t => t.Id)).ToHashSet();
                foreach (var id in response.Evidence)
                {
                    var observation = context.Run.GetEvidence(id);
                    if (observation.Tool is "part_read" or "source_read" or "source_search" or "experiment") valid.Add(id);
                    if (observation.Tool == "part_read") valid.Add(observation.Result.Source);
                }
                var reliable = decision.Confidence >= _settings.MinimumConfidence && decision.Evidence.Length > 0 &&
                    decision.Evidence.All(valid.Contains);
                var outcome = reliable ? decision.Outcome : FollowUpOutcome.NeedsHuman;
                var action = FollowUpAction.None;
                if (!restricted && prior.State == FindingState.Confirmed && prior.Concern.Severity >= _settings.MinimumSeverity &&
                    prior.Rating?.Rating is not (RatingKind.Incorrect or RatingKind.Duplicate or RatingKind.ValidButUnnecessary) &&
                    outcome is FollowUpOutcome.StillApplies or FollowUpOutcome.PartiallyAddressed or FollowUpOutcome.Regressed)
                {
                    bool message = decision.Message is { Length: > 0 and <= 4000 } text && Plain(text);
                    action = decision.Action switch
                    {
                        FollowUpAction.Reopen when feedback?.CanReopen == true && message => FollowUpAction.Reopen,
                        FollowUpAction.Reply when feedback?.CanReply == true && message => FollowUpAction.Reply,
                        FollowUpAction.NewComment when current != null => FollowUpAction.NewComment,
                        _ => FollowUpAction.None
                    };
                }
                results.Add(new(prior.Key, prior.Concern.Title, current?.Id, outcome, action,
                    reliable ? decision.Reason : "Insufficient current evidence. " + decision.Reason, decision.Confidence,
                    decision.Evidence.Where(valid.Contains).Distinct().ToArray(), feedback?.Thread, feedback?.ThreadState,
                    action is FollowUpAction.Reopen or FollowUpAction.Reply ? decision.Message : null, trials.ToArray(), restricted));
            }
            catch (Exception ex) when (Recoverable(ex))
            {
                limits.Enqueue($"{key}: {Limitation(ex)}");
                results.Add(new(prior.Key, prior.Concern.Title, null, FollowUpOutcome.NeedsHuman, FollowUpAction.None,
                    "Reassessment incomplete.", 0, [], feedback?.Thread, feedback?.ThreadState, null, trials.ToArray(), restricted));
            }
        }
        return results.ToArray();
    }
}

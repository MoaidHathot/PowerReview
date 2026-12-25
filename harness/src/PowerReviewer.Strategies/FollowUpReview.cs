using System.Collections.Concurrent;
using System.Text.Json;

namespace PowerReviewer.Strategies;

public sealed record FollowUpCheck(FollowUpOutcome Outcome, FollowUpAction Action, string Reason, double Confidence,
    string[] Evidence, string? CurrentFinding = null, string? Message = null, ThreadCitation[]? Citations = null, int Issue = 0);
public sealed record FollowUpChecks(FollowUpCheck[] Checks);

public sealed partial class VerifiedReview
{
    // Stages after verification only add to a review that is already complete. They
    // give way in time to write it up: a skipped recheck is a note in the report.
    private const double KeepForReport = .1, KeepForDelivery = .02;
    private const int IssuesPerAgent = 6;

    // Recheck what an earlier review stood behind, and whatever became feedback. Its
    // unconfirmed leads never left that report and this review has just looked at the
    // new version itself. What the user turned down stays turned down.
    private static bool WorthRevisiting(PriorFinding p) => p.Revisit &&
        p.Rating?.Rating is not (RatingKind.Incorrect or RatingKind.Duplicate or RatingKind.ValidButUnnecessary) &&
        (p.Feedback?.Thread != null || p.State == FindingState.Confirmed && p.Feedback?.State != "Deleted" &&
            p.LastOutcome is not (nameof(FollowUpOutcome.Addressed) or nameof(FollowUpOutcome.Obsolete)));

    private sealed record Revisited(PriorFinding Prior, ExperimentComparison[] Trials, Evidence[] Current)
    {
        public Location Where => Prior.CurrentLocation ?? Prior.Concern.Location;
        public bool Restricted => Prior.Private || Prior.Experiments.Any(x => x.Private) || Current.Any(t => t.Result.Private);

        public object Describe(int number) => new
        {
            issue = number, Prior.Concern, Prior.AnchorState, Prior.CurrentLocation, Prior.LastOutcome, Prior.Rating,
            feedback = Prior.Feedback == null ? null : Prior.Feedback with { Conversation = Prior.Feedback.Conversation.TakeLast(12)
                .Select(c => c with { Body = ChangeMap.Clip(c.Body, 1500) }).ToArray() },
            previous = Prior.Experiments.Select(e => new { e.EvidenceId, e.Result.Hypothesis, results = ChangeMap.Clip(ReviewJson.Write(e.Result.Measurements), 3500) }),
            current = Current.Select(t => new { t.Id, output = ChangeMap.Clip(t.Result.Content, 3500) })
        };
    }

    private async Task<FollowUp[]> RevisitAsync(ReviewContext context, ReviewHistory history, Finding[] findings,
        ConcurrentQueue<string> limits, CancellationToken ct)
    {
        var chosen = history.Findings.Where(WorthRevisiting).ToArray();
        if (chosen.Length == 0) return [];
        context.Emit("revisiting", $"{chosen.Length} of {history.Findings.Count(p => p.Revisit)} earlier findings");
        var issues = new List<Revisited>();
        foreach (var prior in chosen) issues.Add(await RepeatExperimentsAsync(context, prior, history, limits, ct));

        // One review's findings in one file share its source and its changes since
        // then. Private material never travels with findings that may be published.
        // If time runs short, open discussions and severe findings have gone first.
        var batches = issues.GroupBy(r => (r.Prior.RunId, r.Where.Resource, r.Restricted))
            .SelectMany(g => Pack(g.OrderBy(r => r.Where.Start ?? 0), context.Budget.MaxInputChars / 4))
            .OrderByDescending(b => b.Any(r => r.Prior.Feedback?.Thread != null)).ThenByDescending(b => b.Max(r => r.Prior.Concern.Severity));
        var skipped = new ConcurrentQueue<(int Count, string Reason)>();
        var checks = await Task.WhenAll(batches.Select(b => RecheckAsync(context,
            history.Reviews.Single(r => r.RunId == b[0].Prior.RunId), b, findings, skipped, ct)));
        foreach (var group in skipped.GroupBy(s => s.Reason))
            limits.Enqueue($"followup: {group.Sum(s => s.Count)} of {chosen.Length} earlier findings not rechecked. {group.Key}");
        var results = checks.SelectMany(c => c).ToDictionary(c => c.Previous);
        return chosen.Select(p => results[p.Key]).ToArray();
    }

    private static IEnumerable<Revisited[]> Pack(IEnumerable<Revisited> issues, int allowance)
    {
        var batch = new List<Revisited>();
        int used = 0;
        foreach (var issue in issues)
        {
            int size = ReviewJson.Write(issue.Describe(0)).Length;
            if (batch.Count == IssuesPerAgent || batch.Count > 0 && used + size > allowance)
            {
                yield return batch.ToArray();
                batch.Clear();
                used = 0;
            }
            batch.Add(issue);
            used += size;
        }
        if (batch.Count > 0) yield return batch.ToArray();
    }

    private async Task<Revisited> RepeatExperimentsAsync(ReviewContext context, PriorFinding prior, ReviewHistory history,
        ConcurrentQueue<string> limits, CancellationToken ct)
    {
        var key = "followup:" + prior.Key;
        var trials = new List<ExperimentComparison>();
        var current = new List<Evidence>();
        var review = history.Reviews.Single(r => r.RunId == prior.RunId);
        foreach (var old in prior.Experiments)
        {
            ct.ThrowIfCancellationRequested();
            if (!_settings.ReproducePreviousExperiments || !prior.SameConfiguration || old.Private || prior.Private ||
                review.Version == context.Subject.Version || !context.Tools.Contains("experiment") ||
                context.Remaining.TotalSeconds < context.Budget.Seconds * KeepForReport)
            {
                trials.Add(new(old.EvidenceId, null, "not_repeated"));
                continue;
            }
            try
            {
                var result = await context.ObserveAsync("followup", "experiment",
                    JsonSerializer.SerializeToElement(old.Definition, ReviewJson.Options), ct, key);
                var observation = ReviewJson.Read<ExperimentResult>(result.Result.Content);
                var status = observation.Measurements.Any(m => m.Problem != null) ? "could_not_run" :
                observation.Measurements.Any(m => m.ExitCode != 0) ? "nonzero_exit" : "reproduced";
                trials.Add(new(old.EvidenceId, result.Id, status));
                current.Add(result);
            }
            catch (Exception e) when (e is not OperationCanceledException && e is not OutOfMemoryException)
            {
                trials.Add(new(old.EvidenceId, null, "unavailable"));
                limits.Enqueue($"{key}: previous experiment unavailable ({e.GetType().Name})");
            }
        }
        return new(prior, trials.ToArray(), current.ToArray());
    }

    private async Task<FollowUp[]> RecheckAsync(ReviewContext context, PriorReview review, Revisited[] batch, Finding[] findings,
        ConcurrentQueue<(int, string)> skipped, CancellationToken ct)
    {
        var path = batch[0].Where.Resource;
        // Lines of the nearest issue outside this part; zero when it covers one.
        long Distance(ReviewPart part) => batch.Min(r => r.Where.Start is not int line || part.Location.Start is not int first ? 0 :
            line < first ? (long)first - line : Math.Max(0, (long)line - (part.Location.End ?? first)));
        var parts = Limited(context.Subject.Parts.Where(p => p.Location.Resource == path && p.Unavailable == null && p.Excluded == null)
            .OrderBy(Distance), context.Budget.MaxInputChars / 3).OrderBy(p => p.Location.Start ?? 0).ToArray();
        var ready = findings.Where(f => f.State == FindingState.Confirmed && !f.Private).ToArray();
        int allowance = context.Budget.MaxInputChars / 8;
        var candidates = ready.OrderByDescending(f => f.Concern.Location.Resource == path)
            .Select(f => new { f.Id, f.Concern.Title, claim = ChangeMap.Clip(f.Concern.Claim, 400), f.Concern.Location })
            .TakeWhile(c => (allowance -= ReviewJson.Write(c).Length) >= 0).ToArray();
        try
        {
            // An anchor moving, a thread being closed, and a bug being fixed are
            // three different observations. Only current evidence supports a verdict.
            var response = await context.AskAsync<FollowUpChecks>("followup:" + ReviewJson.Hash(batch.Select(r => r.Prior.Key))[..16], "followup",
                Boundary + Judgment + Signal + """

                Reassess each of this reviewer's earlier issues against the NEW snapshot. Return one check per issue with its number in issue.
                Judge every issue on its own trigger and evidence; one verdict does not settle another. Read relevant pinned source if needed.
                Check the original trigger, changes and replies. A resolution, author claim, declined fix or moved line alone does not establish correctness.
                Distinguish addressed, partially_addressed, still_applies, regressed, obsolete and needs_human.
                Cite only CURRENT part or observation IDs. Put file, side and lines separately in citations.
                If the evidence is missing return needs_human, action none.
                Link current_finding only for the same underlying issue. Suggest reply for new evidence on an active discussion,
                reopen for a resolved or declined discussion only with strong contrary evidence, new_comment for a distinct new actionable change,
                otherwise none. For a reply/reopen include concise author-facing message. Never act on a thread yourself.
                """, new
                {
                    review, delta = batch.Select(r => r.Prior.Delta).FirstOrDefault(d => d != null) is { } delta ? ChangeMap.Clip(delta, 12000) : null,
                    issues = batch.Select((r, i) => r.Describe(i + 1)), parts, candidates
                }, ct, validate: a => a.Checks.Length == batch.Length && a.Checks.All(c => c != null && c.Confidence is >= 0 and <= 1 &&
                        !string.IsNullOrWhiteSpace(c.Reason) && c.Evidence.All(e => e != null)) &&
                    a.Checks.Select(c => c.Issue).ToHashSet().SetEquals(Enumerable.Range(1, batch.Length)),
                reserveAgents: context.Budget.MaxAgents > 4 ? 1 : 0, reserveTime: KeepForReport);
            var reads = response.Evidence.Select(context.Run.GetEvidence).ToArray();
            return batch.Select((r, i) => Decide(context, r, response.Value.Checks.Single(c => c.Issue == i + 1), parts, reads, ready,
                r.Restricted || response.Private)).ToArray();
        }
        catch (Exception ex) when (Recoverable(ex))
        {
            skipped.Enqueue((batch.Length, Limitation(ex)));
            return batch.Select(r => new FollowUp(r.Prior.Key, r.Prior.Concern.Title, null, FollowUpOutcome.NeedsHuman, FollowUpAction.None,
                "Reassessment incomplete.", 0, [], r.Prior.Feedback?.Thread, r.Prior.Feedback?.ThreadState, null, r.Trials, r.Restricted)).ToArray();
        }
    }

    private FollowUp Decide(ReviewContext context, Revisited issue, FollowUpCheck decision, ReviewPart[] parts, Evidence[] reads,
        Finding[] ready, bool restricted)
    {
        var prior = issue.Prior;
        var feedback = prior.Feedback;
        var current = ready.FirstOrDefault(f => f.Id == decision.CurrentFinding);
        // Another issue's experiment is not evidence for this one.
        var sources = new ThreadEvidence(context.Subject, parts, issue.Current.Concat(reads));
        restricted |= sources.Restricted;
        var proof = sources.Check(issue.Where, decision.Evidence.Select(id => new ThreadCitation(id)).Concat(decision.Citations ?? []));
        var reliable = decision.Confidence >= _settings.MinimumConfidence && proof.Issue == null;
        var outcome = reliable ? decision.Outcome : FollowUpOutcome.NeedsHuman;
        var action = FollowUpAction.None;
        if (!restricted && prior.State == FindingState.Confirmed && prior.Concern.Severity >= _settings.MinimumSeverity &&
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
        var explanation = proof.Issue switch
        {
            "missing" => "No supporting source was cited. ",
            "unrelated_source" => "No matching current source for this file. ",
            "not_source" => "A reference did not contain usable code. ",
            not null => "A citation could not be verified. ",
            null when !reliable => "Below the confidence threshold. ",
            _ => ""
        };
        return new(prior.Key, prior.Concern.Title, current?.Id, outcome, action, explanation + decision.Reason, decision.Confidence,
            proof.Ids, feedback?.Thread, feedback?.ThreadState,
            action is FollowUpAction.Reopen or FollowUpAction.Reply ? decision.Message : null, issue.Trials, restricted);
    }
}

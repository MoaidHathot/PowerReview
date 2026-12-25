using System.Collections.Concurrent;
using System.Text.RegularExpressions;

namespace PowerReviewer.Strategies;

public sealed record Link(string First, string Second, string Kind, string Reason);
public sealed record Links(Link[] Pairs);

public sealed partial class VerifiedReview
{
    private static string Normalize(string text) => Regex.Replace(text.Trim(), @"\s+", " ").ToLowerInvariant();
    // Reconciliation compares claims, not complete verification packets. Omit
    // exhibits, replacement bodies and evidence arrays for oversized inputs.
    // The verifier still sees the full original observations and source.
    private static object CompareClaims(IEnumerable<(string Id, Concern Concern)> source, int allowance)
    {
        var rows = source.Select(x => new { x.Id, x.Concern }).ToArray();
        if (ReviewJson.Write(rows).Length <= allowance) return rows;
        var chars = Math.Clamp((allowance / Math.Max(1, rows.Length) - 240) / 5, 40, 400);
        return rows.Select(x => new { x.Id, concern = new {
            x.Concern.Location, x.Concern.Category,
            condition = ChangeMap.Clip(x.Concern.Condition,chars), claim = ChangeMap.Clip(x.Concern.Claim,chars*2),
            impact = ChangeMap.Clip(x.Concern.Impact,chars), recommendation = ChangeMap.Clip(x.Concern.Recommendation,chars)
        }}).ToArray();
    }
    private static string Key(Concern concern) => ReviewJson.Hash(new
    {
        concern.Location, concern.Category, condition = Normalize(concern.Condition), claim = Normalize(concern.Claim),
        impact = Normalize(concern.Impact)
    });

    private async Task<Finding[]> VerifyAsync(ReviewContext context, Observation[] observations,
        ConcurrentQueue<string> limits, CancellationToken ct)
    {
        if (observations.Length == 0) return [];
        var groups = observations.GroupBy(o => Key(o.Concern)).Select(g => g.ToList()).ToDictionary(g => g[0].Id);
        var relations = new List<Link>();
        if (_settings.SemanticReconciliation && groups.Count > 1)
        {
            try
            {
                var answers = await context.AskAsync<Links>("reconcile", "reconciler", Boundary + "\n" +
                    "Compare observations by triggering condition, cause, consequence and corrective action, across files. " +
                    "Return only strongly supported pairs. Use kind duplicate_of or corroborates ONLY when addressing one fixes both; " +
                    "otherwise use contradicts, related_to or caused_by. Do not merge on location or topic alone. Prefer the clearest first.",
                    CompareClaims(groups.Values.Select(g => (g[0].Id, g[0].Concern)),context.Budget.MaxInputChars*4/5), ct, tools: false,
                    validate: a => a.Pairs.All(p => p != null && p.First != p.Second && groups.ContainsKey(p.First) && groups.ContainsKey(p.Second)));
                relations.AddRange(answers.Value.Pairs.Where(p => p.Kind is "duplicate_of" or "corroborates" or "contradicts" or "related_to" or "caused_by"));
                var roots = groups.Keys.ToDictionary(id => id);
                foreach (var link in relations.Where(p => p.Kind is "duplicate_of" or "corroborates"))
                {
                    string first = roots[link.First], second = roots[link.Second];
                    if (first == second || relations.Any(r => r.Kind == "contradicts" &&
                        (roots[r.First] == first && roots[r.Second] == second || roots[r.First] == second && roots[r.Second] == first))) continue;
                    groups[first].AddRange(groups[second]);
                    groups.Remove(second);
                    foreach (var id in roots.Where(p => p.Value == second).Select(p => p.Key).ToArray()) roots[id] = first;
                }
            }
            catch (Exception e) when (Recoverable(e)) { limits.Enqueue("reconcile: " + Limitation(e)); }
        }

        async Task<Finding> Verify(List<Observation> group, int index)
        {
            string id = $"f{index + 1}";
            var ids = group.Select(o => o.Id).ToArray();
            var edges = relations.Where(l => ids.Contains(l.First) || ids.Contains(l.Second))
                .Select(l => new Relation(l.Kind, ids.Contains(l.First) ? l.Second : l.First, l.Reason)).ToList();
            foreach (var duplicate in group.Skip(1).Where(o => edges.All(e => e.Target != o.Id)))
                edges.Add(new("corroborates", duplicate.Id, "Same condition, location, claim and consequence"));
            var concern = group[0].Concern;
            var evidence = group.SelectMany(o => o.Concern.Evidence).Distinct().ToArray();
            var parts = context.Subject.Parts.Where(p => evidence.Contains(p.Id)).ToArray();
            var reads = evidence.Except(parts.Select(p => p.Id)).Select(context.Run.GetEvidence).ToArray();
            var restricted = group.Any(o => o.Private) || reads.Any(e => e.Result.Private);
            var anchor = parts.FirstOrDefault(p => Contains(p, concern.Location));
            if (anchor == null)
                return new(id, concern, FindingState.Lead, "Location was not supported by examined input.", 0, ids, edges.ToArray(), restricted);
            if (concern.Location.Aspect == null)
            {
                var aspect = Contains(anchor with { Alternate = null }, concern.Location) ? anchor.Location.Aspect : anchor.Alternate?.Aspect;
                concern = concern with { Location = concern.Location with { Aspect = aspect } };
            }
            try
            {
                var input = new
                {
                    context.Subject.Title, overview = ChangeMap.Clip(context.Subject.Overview, 4000),
                    observations = group.Take(8),
                    conflicts = observations.Where(o => edges.Any(e => e.Kind == "contradicts" && e.Target == o.Id)),
                    parts = Limited(parts.Prepend(anchor).Distinct(), context.Budget.MaxInputChars / 3),
                    evidence = reads.Take(8).Select(e => new { e.Id, e.Tool, e.Result.Source, content = ChangeMap.Clip(e.Result.Content, 3000) })
                };
                var answer = await context.AskAsync<Verification>("verify:" + id, "verifier", Boundary + Judgment + Signal + "\n" +
                    "Try to disprove this proposed finding and its fix. Verify the concrete input, surrounding contract and applicable revision. " +
                    "Trace whether a real caller can trigger it, or cite an explicit violated contract. A different implementation, " +
                    "a missing convenience or a hypothetical future requirement is insufficient. Consider contrary evidence. " +
                    "Confirm only if the PRIMARY claim, consequence, location and any proposed replacement are justified. " +
                    "Votes are not proof. Use state confirmed, dismissed, lead (uncertain) or question (missing requirement). " +
                    "Return exactly one object with state (string), reason (short factual string), confidence (number between 0 and 1) " +
                    "and evidence (array of exact existing part IDs or tool observation IDs, not paths or objects). " +
                    "Example shape: {\"state\":\"lead\",\"reason\":\"Missing contract\",\"confidence\":0.4,\"evidence\":[]}.", input, ct,
                    validate: v => v.Confidence is >= 0 and <= 1 && !string.IsNullOrWhiteSpace(v.Reason) && v.Evidence.All(e => e != null),
                    reserveAgents: context.Publisher == null ? 0 : Math.Min(12,context.Budget.MaxAgents / 5),
                    reserveTools: context.Publisher == null ? 0 : Math.Min(24,context.Budget.MaxTools / 6));
                var check = answer.Value;
                restricted |= answer.Private || input.conflicts.Any(o => o.Private);
                // A verifier can cite the part ID returned by part_read as well as
                // the tool record ID. Never accept a merely listed/unread part.
                var partReads = reads.Concat(answer.Evidence.Select(context.Run.GetEvidence))
                    .Where(e => e.Tool == "part_read" && e.Result.Version == context.Subject.Snapshot)
                    .Select(e => e.Result.Source);
                var known = evidence.Concat(answer.Evidence).Concat(partReads).Distinct().ToArray();
                var supported = check.Evidence.Length > 0 && check.Evidence.All(known.Contains);
                var state = check.State;
                var reason = check.Reason;
                if (state == FindingState.Confirmed && (!supported || check.Confidence < _settings.MinimumConfidence))
                {
                    state = FindingState.Lead;
                    reason = (!supported ? "Missing or unknown evidence. " : "Below confidence threshold. ") + reason;
                }
                var cited = evidence.Concat(check.Evidence.Where(known.Contains)).Distinct().ToArray();
                return new(id, concern with { Evidence = cited }, state, reason, check.Confidence, ids, edges.ToArray(), restricted);
            }
            catch (Exception e) when (Recoverable(e))
            {
                limits.Enqueue($"verify:{id}: {Limitation(e)}");
                return new(id, concern, FindingState.Lead, "Verification incomplete.", 0, ids, edges.ToArray(), restricted);
            }
        }
        var verified = await Task.WhenAll(groups.Values.Select(Verify));
        if (!_settings.SemanticReconciliation) return verified;
        return await ConsolidateAsync(context, verified, limits, ct);
    }

    // Keep separate evidence and scores when one verified comment already explains
    // a narrower issue. Only a positive, directional decision suppresses delivery.
    private static async Task<Finding[]> ConsolidateAsync(ReviewContext context, Finding[] findings,
        ConcurrentQueue<string> limits, CancellationToken ct)
    {
        var ready = findings.Where(f => f.State == FindingState.Confirmed && !f.Private).ToArray();
        var pairs = (from a in ready from b in ready
                     where string.CompareOrdinal(a.Id, b.Id) < 0 && a.Concern.Location.Resource == b.Concern.Location.Resource &&
                         a.Concern.Location.Aspect == b.Concern.Location.Aspect &&
                         (a.Concern.Location.Start == b.Concern.Location.Start || a.Relations.Any(r => r.Kind == "related_to" && b.Observations.Contains(r.Target)))
                     select (a.Id, Other: b.Id)).ToArray();
        if (pairs.Length == 0) return findings;
        var candidates = ready.Where(f => pairs.Any(p => p.Id == f.Id || p.Other == f.Id)).Select(f => new { f.Id, f.Concern, f.Reason });
        try
        {
            var result = await context.AskAsync<Links>("consolidate", "reconciler", Boundary + "\n" +
                "Compare verified recommendations, including narrower subsets of broader findings. Return kind covered_by ONLY if " +
                "the SECOND fully describes the first's failure and fixing the second also fixes the first. Keep different causes and " +
                "independent remedies separate. Shared lines or topics are insufficient. Prefer the most complete explanation.",
                new { candidates, pairs = pairs.Select(p => new[] { p.Id, p.Other }) }, ct, tools: false,
                validate: answer => answer.Pairs.All(l => l != null && pairs.Any(p =>
                    p.Id == l.First && p.Other == l.Second || p.Id == l.Second && p.Other == l.First)));
            var representatives = new HashSet<string>();
            var covered = new Dictionary<string, Relation>();
            foreach (var pair in result.Value.Pairs.Where(l => l.Kind == "covered_by" && !string.IsNullOrWhiteSpace(l.Reason)))
            {
                if (covered.ContainsKey(pair.Second) || representatives.Contains(pair.First)) continue;
                if (covered.TryAdd(pair.First, new("covered_by", pair.Second, pair.Reason))) representatives.Add(pair.Second);
            }
            return findings.Select(f => covered.TryGetValue(f.Id, out var link)
                ? f with { Relations = [.. f.Relations, link] } : f).ToArray();
        }
        catch (Exception e) when (Recoverable(e))
        {
            limits.Enqueue("consolidate: " + Limitation(e));
            return findings;
        }
    }

    private async Task<Finding[]> ReconcileDiscussionsAsync(ReviewContext context, Finding[] findings, Feedback[] feedback,
        ConcurrentQueue<string> limits, CancellationToken ct)
    {
        var actionable = findings.Where(f => !f.Private && f.State == FindingState.Confirmed).ToArray();
        if (actionable.Length == 0 || feedback.Length == 0) return findings;
        var links = new List<Link>();
        foreach (var finding in actionable)
        {
            var c = finding.Concern;
            foreach (var peer in feedback.Where(p => p.Location.Resource == c.Location.Resource && p.Location.Start == c.Location.Start &&
                p.Location.Aspect == c.Location.Aspect && Normalize(p.Body).Contains(Normalize(c.Claim), StringComparison.Ordinal) &&
                Normalize(p.Body).Contains(Normalize(c.Condition), StringComparison.Ordinal)))
                if (peer.Status is "Draft" or "Pending" or "Active")
                    links.Add(new(finding.Id, peer.Id, "already_discussed", "Matching condition and claim at this location."));
        }
        if (_settings.SemanticReconciliation)
        {
            try
            {
                var result = await context.AskAsync<Links>("discussions:" + ReviewJson.Hash(feedback)[..12], "reconciler", Boundary + "\n" +
                    "Compare findings (first ID) to prior feedback (second ID). Use already_discussed for the same active issue, " +
                    "additional_evidence only for new useful evidence on the same active issue, previously_addressed or regressed for historical feedback. " +
                    "A shared location alone is not a duplicate. Return only actual matches.",
                    new { findings = CompareClaims(actionable.Select(f => (f.Id, f.Concern)),context.Budget.MaxInputChars*2/5),
                        feedback = feedback.Select(p=>p with { Body = ChangeMap.Clip(p.Body,
                            Math.Max(128,context.Budget.MaxInputChars*2/5/feedback.Length-200)) }) }, ct, tools: false,
                    validate: a => a.Pairs.All(p => p != null && actionable.Any(f => f.Id == p.First) && feedback.Any(f => f.Id == p.Second)),
                    reserveTime: KeepForDelivery);
                links.AddRange(result.Value.Pairs.Where(p => p.Kind is "already_discussed" or "previously_addressed" or "regressed" ||
                    p.Kind == "additional_evidence" && feedback.Any(x => x.Id == p.Second && x.CanReply)));
            }
            catch (Exception e) when (Recoverable(e))
            {
                limits.Enqueue("discussions: " + Limitation(e));
                foreach (var finding in actionable.Where(f => feedback.Any(p => p.Location.Resource == f.Concern.Location.Resource)))
                    links.Add(new(finding.Id, "", "unchecked", "Review prior feedback manually."));
            }
        }
        return findings.Select(f => f with
        {
            Relations = [.. f.Relations, .. links.Where(p => p.First == f.Id).Select(p => new Relation(p.Kind, p.Second, p.Reason))]
        }).ToArray();
    }
}

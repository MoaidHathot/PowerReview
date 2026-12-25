using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace PowerReviewer.Strategies;

public sealed record Prose(string Text);
public sealed record Fidelity(bool Equivalent);

public sealed partial class VerifiedReview
{
    private static string[] ProtectedFacts(string text) => Regex.Matches(text, @"`[^`]+`|\d[\d.,]*\d|\d")
        .Select(m => m.Value).Order(StringComparer.Ordinal).ToArray();

    private static bool Plain(string text) => !string.IsNullOrWhiteSpace(text) && !text.Contains("```") &&
        !text.Contains("~~~") && !text.Contains("<!--") && !text.Contains('\0');

    private async Task<Draft[]> RenderAsync(ReviewContext context, Finding[] findings, FollowUp[] followUps,
        ConcurrentQueue<string> limits, CancellationToken ct)
    {
        var output = new List<Draft>();
        var handled = new HashSet<string>();
        var repeated = new HashSet<(string Resource,string Condition,string Claim,string Impact,string Fix)>();
        foreach (var check in followUps.Where(f => !f.Private && f.Thread != null && f.Message != null &&
            f.Action is FollowUpAction.Reply or FollowUpAction.Reopen))
        {
            if (!handled.Add(check.Thread!)) continue;
            output.Add(new(check.CurrentFinding ?? check.Previous, check.Message!, check.Thread,
                Reopen: check.Action == FollowUpAction.Reopen, Previous: check.Previous));
        }
        foreach (var finding in findings.Where(f => !f.Private && f.State == FindingState.Confirmed && f.Concern.Severity >= _settings.MinimumSeverity))
        {
            var prior = followUps.Where(f => f.CurrentFinding == finding.Id && f.Thread != null).ToArray();
            if (prior.Any(p => p.Action != FollowUpAction.NewComment)) continue;
            if (finding.Relations.Any(r => r.Kind is "already_discussed" or "unchecked" ||
                r.Kind == "previously_addressed" && !prior.Any(p => p.Action == FollowUpAction.NewComment && p.Thread == r.Target))) continue;
            string? thread = finding.Relations.FirstOrDefault(r => r.Kind == "additional_evidence")?.Target;
            if (thread != null && (!_settings.ReplyWithEvidence || !handled.Add(thread))) continue;
            var c = finding.Concern;
            if (_settings.Depth != null && thread == null && !repeated.Add((c.Location.Resource, Normalize(c.Condition),
                Normalize(c.Claim), Normalize(c.Impact), Normalize(c.Recommendation)))) continue;
            var body = string.Join(" ", new[] { c.Condition, c.Claim, c.Impact, c.Recommendation }.Where(s => !string.IsNullOrWhiteSpace(s)));
            if (!Plain(body) || body.Length > 8000) { limits.Enqueue($"render: invalid prose for {finding.Id}"); continue; }
            var original = body;
            var provider = context.Subject.Metadata.GetValueOrDefault("provider");
            int step = 0;
            foreach (var edit in _settings.Editorial ?? [])
            {
                if (edit.Minimum > c.Severity || edit.Provider != null && !string.Equals(edit.Provider, provider, StringComparison.OrdinalIgnoreCase)) continue;
                try
                {
                    var proposal = await context.AskAsync<Prose>($"edit:{finding.Id}:{++step}", edit.Role,
                        "Rewrite feedback to the author. Preserve all facts, qualifiers, numbers and inline code. Do not add links or fenced blocks. " +
                        edit.Instructions, new { body }, ct, tools: false, reserveTime: KeepForDelivery);
                    string rewritten = proposal.Value.Text;
                    if (!Plain(rewritten) || rewritten.Length > 8000 || !ProtectedFacts(original).SequenceEqual(ProtectedFacts(rewritten))) continue;
                    var checkedRewrite = await context.AskAsync<Fidelity>($"fidelity:{finding.Id}:{step}", "fidelity",
                        "Are the two texts semantically equivalent including qualifications and recommendation? Reject any new claim, link, mention or stronger conclusion.",
                        new { original, rewritten }, ct, tools: false, reserveTime: KeepForDelivery);
                    if (checkedRewrite.Value.Equivalent) body = rewritten;
                }
                catch (Exception e) when (Recoverable(e)) { context.Emit("editorial_fallback", finding.Id); }
            }
            var draft = new Draft(finding.Id, body, thread);
            foreach (var transform in _transforms)
                draft = await transform.ExecuteAsync(draft, context, ct);
            if (!Plain(draft.Body) || draft.Finding != finding.Id || draft.ReplyTo != thread)
                throw new InvalidOperationException("An editorial transform changed the delivery target or provided invalid prose.");
            if (thread == null && c.Location.Start.HasValue && c.Location.Aspect == "right" &&
                c.Replacement is { Length: > 0 and < 5000 } replacement && Plain(replacement))
            {
                string language = provider == "AzDo" ? "suggestion" : "text";
                draft = draft with { Body = $"{draft.Body}\n\n```{language}\n{replacement}\n```" };
            }
            output.Add(draft);
        }
        var proposed = output.Where(d => d.ReplyTo == null).Select(d => d.Finding).ToHashSet();
        output.RemoveAll(d => d.ReplyTo == null && findings.Single(f => f.Id == d.Finding).Relations
            .Any(r => r.Kind == "covered_by" && proposed.Contains(r.Target)));
        if (output.Count > 100) limits.Enqueue("render: draft limit reached; inspect remaining findings privately.");
        return output.Take(100).ToArray();
    }
}

public static class ReportRenderer
{
    public static string Markdown(ReviewReport report)
    {
        var body = new StringBuilder().AppendLine($"# {report.Reviewer}: {report.Conclusion}").AppendLine()
            .AppendLine(report.Summary).AppendLine().AppendLine($"Run: `{report.RunId}` · Snapshot: `{report.Snapshot}`").AppendLine();
        foreach (var item in report.Limitations) body.AppendLine("- " + item);
        if (report.Usage?.RecoveredWithoutTools > 0)
            body.AppendLine($"- {report.Usage.RecoveredWithoutTools} assignments recovered on pinned input only following a timeout.");
        if (report.ThreadReviews is { Length: > 0 })
        {
            body.AppendLine().AppendLine("## Your discussions");
            foreach (var thread in report.ThreadReviews)
            {
                body.AppendLine($"### Thread #{thread.ThreadId} · {thread.ThreadState} → {thread.Outcome}")
                    .AppendLine(thread.Subject);
                if (thread.EvidenceIssue != null) body.AppendLine("Assessment issue: " + thread.EvidenceIssue.Replace('_',' '));
                else if (thread.Revalidated) body.AppendLine("Citations rechecked against the saved snapshot.");
                body.AppendLine(thread.Reason)
                    .AppendLine($"Recommendation: {thread.Action} · Evidence: {string.Join(", ", thread.Evidence)}");
                foreach (var cite in thread.Citations ?? [])
                    if (cite.Lines != null) body.AppendLine($"- {cite.Id}: {cite.File}:{cite.Lines}");
                if (thread.Reply != null) body.AppendLine(thread.Reply);
            }
        }
        if (report.FollowUps is { Length: > 0 })
        {
            body.AppendLine().AppendLine("## Previous findings");
            foreach (var f in report.FollowUps)
            {
                body.AppendLine().AppendLine($"### {f.Title} — {f.Outcome}")
                    .AppendLine($"Prior `{f.Previous}` · {f.Thread ?? "unpublished"} {f.ThreadState} · suggestion: {f.Action}")
                    .AppendLine(f.Reason);
                if (f.Message != null) body.AppendLine().AppendLine(f.Message);
                foreach (var trial in f.Experiments) body.AppendLine($"- Experiment `{trial.Original}`: {trial.Status} {trial.Current}");
            }
        }
        foreach (var f in report.Findings)
        {
            var c = f.Concern;
            body.AppendLine().AppendLine($"## {f.Id} [{f.State} · {c.Severity}] {c.Title}")
                .AppendLine($"`{c.Location.Resource}:{c.Location.Start}` {c.Location.Aspect}").AppendLine()
                .AppendLine($"{c.Condition} {c.Claim} {c.Impact} {c.Recommendation}").AppendLine()
                .AppendLine($"Verification ({f.Confidence:P0}): {f.Reason}");
            foreach (var e in c.Evidence) body.AppendLine($"- Evidence: `{e}`");
            foreach (var r in f.Relations) body.AppendLine($"- {r.Kind}: {r.Target} — {r.Reason}");
            if (f.Private) body.AppendLine("- Private evidence; withheld from drafts.");
        }
        return body.ToString();
    }

    public static string Html(ReviewReport report) => "<!doctype html><meta charset='utf-8'><title>PowerReviewer</title>" +
        "<pre style='white-space:pre-wrap'>" + WebUtility.HtmlEncode(Markdown(report)) + "</pre>";
}

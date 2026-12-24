using System.Text.Json;
using System.Text.RegularExpressions;

namespace PowerReviewer.Strategies;

public sealed partial class VerifiedReview
{
    private const string LegacyPrefix = "Insufficient current evidence. ";

    // Older reports dropped both the original outcome and the decorated citation.
    // Recover a display-only opinion from the matching completed batch, never
    // change the run, the delivery receipt, the drafts or the remote discussion.
    public static ReviewReport RecheckSaved(ReviewRun run, ReviewReport report, StrategySettings? settings = null,
        int maxInputChars = 96000)
    {
        var rows = report.ThreadReviews;
        static bool Legacy(ThreadJudgment row) => row.Outcome == FollowUpOutcome.NeedsHuman && row.EvidenceIssue == null &&
            row.Reason.StartsWith(LegacyPrefix, StringComparison.Ordinal) && !row.Revalidated;
        if (rows == null || !rows.Any(Legacy) || !run.Completed || !run.HasSubject || report.RunId != run.Header.Id) return report;
        var subject = run.Subject;
        if (subject.Version != report.Version || subject.Snapshot != report.Snapshot) return report;
        var checks = ReadChecks(run).ToArray();
        var projected = new List<ThreadJudgment>();
        foreach (var batch in rows.Chunk(4))
        {
            if (!batch.Any(Legacy)) { projected.AddRange(batch); continue; }
            var candidates = checks.Where(c => c.Value.Checks.Length == batch.Length &&
                batch.All(row => c.Value.Checks.Any(v => v.ThreadId == row.ThreadId && v.Confidence == row.Confidence &&
                    (Legacy(row) ? LegacyPrefix + v.Reason : v.Reason) == row.Reason))).Take(2).ToArray();
            var step = candidates.Length == 1 ? candidates[0] : null;
            var reads = new List<Evidence>();
            if (step != null)
                foreach (var id in step.Evidence)
                {
                    try
                    {
                        var read = run.GetEvidence(id);
                        if (read.Id == id) reads.Add(read);
                    }
                    catch (Exception ex) when (ex is IOException or JsonException or ArgumentException) { }
                }
            var parts = DiscussionParts(subject, batch.Select(t => t.Location).ToArray(), maxInputChars);
            var sources = new ThreadEvidence(subject, parts, reads);
            foreach (var row in batch)
            {
                if (!Legacy(row)) { projected.Add(row); continue; }
                var original = step?.Value.Checks.Single(c => c.ThreadId == row.ThreadId);
                var proof = original == null ? null : sources.Check(row.Location, original.References());
                var issue = original == null ? "checkpoint_missing" : proof!.Issue ??
                    (original.Confidence < (settings?.MinimumConfidence ?? .75) ? "low_confidence" : null);
                // Never treat a policy rejection as a formatting problem. Only
                // a verified, located citation qualifies for a restored verdict.
                if (issue == null && original!.Evidence?.Any(e => e.Contains(':')) != true) issue = "not_verified";
                var outcome = issue == null ? original!.Outcome : FollowUpOutcome.NeedsHuman;
                var restricted = row.Private || step?.Private == true || sources.Restricted;
                var active = row.ThreadState is "Active" or "Pending";
                var action = issue != null || restricted ? ThreadAction.None : original!.Action switch
                {
                    ThreadAction.Reopen when !active && outcome is FollowUpOutcome.Regressed or FollowUpOutcome.StillApplies or FollowUpOutcome.PartiallyAddressed => ThreadAction.Reopen,
                    ThreadAction.Like when row.TargetComment != null && outcome == FollowUpOutcome.Addressed => ThreadAction.Like,
                    ThreadAction.Resolve when active && outcome == FollowUpOutcome.Addressed => ThreadAction.Resolve,
                    ThreadAction.Close when active && outcome == FollowUpOutcome.Obsolete => ThreadAction.Close,
                    ThreadAction.Reply when row.TargetComment != null && outcome is FollowUpOutcome.Regressed or FollowUpOutcome.StillApplies or FollowUpOutcome.PartiallyAddressed => ThreadAction.Reply,
                    _ => ThreadAction.None
                };
                projected.Add(row with
                {
                    Outcome = outcome,
                    Reason = row.Reason[LegacyPrefix.Length..],
                    Action = action,
                    Evidence = proof?.Ids ?? row.Evidence,
                    Citations = proof?.Citations,
                    EvidenceIssue = issue,
                    Revalidated = proof != null,
                    Private = restricted
                });
            }
        }
        var count = projected.Count(t => t.Action != ThreadAction.None);
        return report with
        {
            ThreadReviews = projected.ToArray(),
            Summary = Regex.Replace(report.Summary,
            @"(?<=personal discussions checked; )\d+ recommendations\.$", $"{count} recommendations.")
        };
    }

    private static IEnumerable<AgentResult<ThreadChecks>> ReadChecks(ReviewRun run)
    {
        var dir = Path.Combine(run.Path, "steps");
        if (!Directory.Exists(dir)) yield break;
        foreach (var path in Directory.EnumerateFiles(dir, "*.json"))
        {
            AgentResult<ThreadChecks>? saved;
            try
            {
                if (new FileInfo(path).Length > 512000) continue;
                var json = File.ReadAllText(path);
                if (!json.Contains("\"checks\"", StringComparison.Ordinal)) continue;
                saved = ReviewJson.Read<AgentResult<ThreadChecks>>(json);
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { continue; }
            if (saved.Value.Checks.All(c => c != null && c.Evidence?.All(e => e != null) == true) && saved.Evidence.All(id => id != null)) yield return saved;
        }
    }
}

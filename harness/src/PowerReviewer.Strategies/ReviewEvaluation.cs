namespace PowerReviewer.Strategies;

/// <summary>Human labels use stable issue keys across reviewers. A deleted draft,
/// a vote and the number of agents that agreed are not quality labels.</summary>
public sealed record FindingLabel(string Finding, string? Issue, bool Useful = false);
public sealed record ReviewLabels(string RunId, string[] KnownIssues, FindingLabel[] Labels, decimal? Cost = null);
public sealed record ReviewScore(string RunId, int Confirmed, int Unrated, int FalsePositives,
    int DuplicateFindings, string[] DistinctIssues, string[] UsefulIssues, string[] MissedKnownIssues,
    double? RatedPrecision, double? KnownRecall, decimal? CostPerUsefulIssue, RunUsage? Usage);

public static class ReviewEvaluation
{
    public static ReviewScore Score(ReviewReport report, ReviewLabels labels)
    {
        var confirmed = report.Findings.Where(f => f.State == FindingState.Confirmed).Select(f => f.Id).ToHashSet();
        var known = labels.KnownIssues.ToHashSet();
        if (labels.RunId != report.RunId || labels.Cost < 0 || known.Any(string.IsNullOrWhiteSpace) ||
            labels.Labels.Any(l => l == null || !confirmed.Contains(l.Finding) ||
                l.Issue == null && l.Useful || l.Issue != null && string.IsNullOrWhiteSpace(l.Issue)) ||
            labels.Labels.DistinctBy(l => l.Finding).Count() != labels.Labels.Length)
            throw new ArgumentException("Use one label per confirmed finding on the specified run; null issue means false positive.");
        var correct = labels.Labels.Where(l => l.Issue != null).ToArray();
        var unique = correct.Select(l => l.Issue!).Distinct().Order().ToArray();
        var useful = correct.Where(l => l.Useful).Select(l => l.Issue!).Distinct().Order().ToArray();
        var missed = known.Except(unique).Order().ToArray();
        return new(report.RunId, confirmed.Count, confirmed.Count - labels.Labels.Length, labels.Labels.Length - correct.Length,
            correct.Length - unique.Length, unique, useful, missed,
            labels.Labels.Length > 0 ? (double)correct.Length / labels.Labels.Length : null,
            known.Count > 0 && confirmed.Count == labels.Labels.Length ? 1.0 - (double)missed.Length / known.Count : null,
            useful.Length > 0 ? labels.Cost / useful.Length : null, report.Usage);
    }
}

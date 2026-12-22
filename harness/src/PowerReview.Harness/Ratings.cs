namespace PowerReview.Harness;

public enum RatingKind { Excellent, Useful, ValidButUnnecessary, Incorrect, Duplicate, NeedsInvestigation }
public sealed record HumanRating(string Finding, RatingKind Rating, string? Issue, string? Note, DateTimeOffset At);

public sealed partial class ReviewRun
{
    public HumanRating[] Ratings => Has("ratings") ? Read<HumanRating[]>("ratings") : [];

    public HumanRating Rate(string finding, RatingKind rating, string? issue = null, string? note = null)
    {
        if (issue?.Length > 256 || note?.Length > 4000 || (issue != null && string.IsNullOrWhiteSpace(issue)))
            throw new ArgumentException("Use a short issue key and a note of at most 4000 characters.");
        if (!Completed || !Report.Findings.Any(f => f.Id == finding)) throw new ArgumentException("Unknown finding in this report.");
        // Independent of run state: rating a finding must not restart it or alter its receipt.
        using var guard = new FileStream(System.IO.Path.Combine(Path, "ratings.lock"), FileMode.OpenOrCreate,
            FileAccess.Write, FileShare.None);
        var item = new HumanRating(finding, rating, issue, note, DateTimeOffset.UtcNow);
        Write("ratings", Ratings.Where(r => r.Finding != finding).Append(item).OrderBy(r => r.Finding).ToArray());
        return item;
    }
}

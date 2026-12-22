namespace PowerReviewer.Strategies;

public sealed record BaselineEntry(string RunId, string Reviewer, string Address, string Version, string Snapshot,
    string? Iteration, int Files, int Reviewed, int Total, int Outstanding, int Observations, int Confirmed, int Leads,
    int Dismissed, int Rated, int Useful, int Incorrect, int Duplicates, int Unnecessary, int NeedsInvestigation,
    string[] Limitations, RunUsage? Usage);

public sealed record QualityBaseline(BaselineEntry[] Runs, int Incomplete, int Confirmed, int Rated, int Unrated,
    int Useful, int Incorrect, int Duplicates, int Unnecessary, int NeedsInvestigation,
    double? RatedUsefulness, double? RatedPrecision, long InputTokens, long OutputTokens, double ElapsedSeconds)
{
    public string Markdown()
    {
        var output = new System.Text.StringBuilder("# PowerReviewer baseline\n\n");
        output.AppendLine($"{Runs.Length} reports · {Incomplete} incomplete · {Runs.Sum(r => r.Reviewed)}/{Runs.Sum(r => r.Total)} parts reviewed")
            .AppendLine($"{Confirmed} model-confirmed · {Runs.Sum(r => r.Leads)} leads/questions · {Runs.Sum(r => r.Dismissed)} dismissed")
            .AppendLine($"Human ratings: {Rated}/{Confirmed} · {Useful} useful · {Incorrect} incorrect · {Unnecessary} unnecessary · {Duplicates} duplicate · {NeedsInvestigation} need investigation")
            .AppendLine().AppendLine("| Subject | Iteration | Coverage | Findings | Leads | Limitations | Rated | Run |")
            .AppendLine("|---|---:|---:|---:|---:|---:|---:|---|");
        foreach (var row in Runs)
        {
            var address = row.Address.Replace("|", "\\|").ReplaceLineEndings(" ");
            string name = address.Contains("/pullrequest/", StringComparison.OrdinalIgnoreCase) ? address.Split('/').Last() : address;
            output.AppendLine($"| {name} | {row.Iteration} | {row.Reviewed}/{row.Total} | {row.Confirmed} | {row.Leads} | {row.Limitations.Length} | {row.Rated} | `{row.RunId}` |");
        }
        return output.ToString();
    }

    public static BaselineEntry Describe(ReviewRun run)
    {
        var header = run.Header;
        var subject = run.Subject;
        var report = run.Report;
        var confirmed = report.Findings.Where(f => f.State == FindingState.Confirmed).Select(f => f.Id).ToHashSet();
        var rated = run.Ratings.Where(l => confirmed.Contains(l.Finding)).ToArray();
        int Count(RatingKind rating) => rated.Count(r => r.Rating == rating);
        return new(header.Id, header.Reviewer, header.Request.Target.Address, report.Version, report.Snapshot,
            subject.Metadata.GetValueOrDefault("iteration"), subject.Parts.Select(p => p.Location.Resource).Distinct().Count(),
            report.Coverage.Count(p => p.State == CoverageState.Reviewed), report.Coverage.Length,
            report.Coverage.Count(p => p.State is CoverageState.Unavailable or CoverageState.Outstanding),
            report.Observations.Length, confirmed.Count, report.Findings.Count(f => f.State is FindingState.Lead or FindingState.Question),
            report.Findings.Count(f => f.State == FindingState.Dismissed), rated.Length,
            Count(RatingKind.Useful) + Count(RatingKind.Excellent), Count(RatingKind.Incorrect), Count(RatingKind.Duplicate),
            Count(RatingKind.ValidButUnnecessary), Count(RatingKind.NeedsInvestigation), report.Limitations, report.Usage);
    }

    public static QualityBaseline Summarize(IEnumerable<ReviewRun> runs)
    {
        var rows = runs.Where(r => r.Completed).Select(Describe).ToArray();
        var confirmed = rows.Sum(r => r.Confirmed);
        var rated = rows.Sum(r => r.Rated);
        var useful = rows.Sum(r => r.Useful);
        var incorrect = rows.Sum(r => r.Incorrect);
        var duplicates = rows.Sum(r => r.Duplicates);
        var pending = rows.Sum(r => r.NeedsInvestigation);
        var decided = rated - pending;
        // A duplicate can be factually correct. Don't silently classify it either way.
        return new(rows, rows.Count(r => r.Outstanding > 0 || r.Limitations.Length > 0 || r.Reviewed == 0),
            confirmed, rated, confirmed - rated, useful, incorrect, duplicates, rows.Sum(r => r.Unnecessary), pending,
            decided > 0 ? (double)useful / decided : null,
            decided > duplicates ? 1.0 - (double)incorrect / (decided - duplicates) : null,
            rows.Sum(r => r.Usage?.InputTokens ?? 0), rows.Sum(r => r.Usage?.OutputTokens ?? 0),
            rows.Sum(r => r.Usage?.ElapsedSeconds ?? 0));
    }
}

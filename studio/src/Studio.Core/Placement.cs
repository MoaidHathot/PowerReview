using System.Text.RegularExpressions;
using PowerReview.Core.Models;
using PowerReview.Core.Services;

namespace PowerReviewer.Studio;

/// <summary>Where a passage from an earlier version is now. <c>Same</c> means its words didn't change
/// and only one place fits.</summary>
public sealed record Passage(int Start, int End, bool Same);

internal static partial class Passages
{
    // Below this share of common words, two passages are about different things.
    private const double Alike = .55;

    [GeneratedRegex(@"[\p{L}\p{N}_]+")]
    private static partial Regex Word();

    public static Passage? Find(string before, string after, int start, int end)
    {
        string[] old = Lines(before), now = Lines(after);
        if (start < 1 || end < start || end > old.Length) return null;
        var block = old[(start - 1)..end];
        if (block.All(l => l.Length == 0)) return null;
        var home = start - 1;

        // Repeated lines look alike. The lines around them say which one is meant.
        int Company(int at) => Enumerable.Range(1, 3).Sum(i =>
            (Line(old, home - i) == Line(now, at - i) ? 1 : 0) +
            (Line(old, home + block.Length - 1 + i) == Line(now, at + block.Length - 1 + i) ? 1 : 0));
        var exact = Enumerable.Range(0, Math.Max(0, now.Length - block.Length + 1))
            .Where(at => now.AsSpan(at, block.Length).SequenceEqual(block)).Select(at => (at, company: Company(at)))
            .OrderByDescending(m => m.company).ThenBy(m => Math.Abs(m.at - home)).ToArray();
        if (exact.Length > 0)
            return new(exact[0].at + 1, exact[0].at + block.Length, exact.Length == 1 || exact[0].company > exact[1].company);

        var wanted = Count(block.SelectMany(Words));
        var size = wanted.Values.Sum();
        if (size < 4) return null;
        var words = now.Select(l => Words(l).ToArray()).ToArray();
        var window = new Dictionary<string, int>();
        int common = 0, total = 0, best = -1;
        double score = 0;
        for (var line = 0; line < now.Length; line++)
        {
            foreach (var word in words[line])
            {
                total++;
                if ((window[word] = window.GetValueOrDefault(word) + 1) <= wanted.GetValueOrDefault(word)) common++;
            }
            if (line >= block.Length)
                foreach (var word in words[line - block.Length])
                {
                    total--;
                    if (window[word]-- <= wanted.GetValueOrDefault(word)) common--;
                }
            var at = line - block.Length + 1;
            var likeness = 2.0 * common / (size + total);
            if (at < 0 || likeness < score || likeness == score && best >= 0 && Math.Abs(at - home) >= Math.Abs(best - home)) continue;
            (score, best) = (likeness, at);
        }
        if (score < Alike) return null;
        int first = best, last = best + block.Length - 1;
        while (first < last && now[first].Length == 0) first++;
        while (last > first && now[last].Length == 0) last--;
        return new(first + 1, last + 1, false);
    }

    // Indenting a passage doesn't change what it says.
    private static string[] Lines(string text) => text.ReplaceLineEndings("\n").Split('\n').Select(l => l.Trim()).ToArray();
    private static string Line(string[] lines, int at) => at < 0 ? "\0start" : at >= lines.Length ? "\0end" : lines[at];
    private static IEnumerable<string> Words(string line) => Word().Matches(line).Select(m => m.Value.ToLowerInvariant());
    private static Dictionary<string, int> Count(IEnumerable<string> words) => words.GroupBy(w => w).ToDictionary(g => g.Key, g => g.Count());
}

public sealed partial class StudioDesk
{
    // A push marks every draft on a changed file as outdated, even where its lines are
    // untouched. Compare the two versions of each file once and say where they went.
    private async Task<Dictionary<string, Passage>> PlacesAsync(string url, string[] ids, CancellationToken ct)
    {
        var places = new Dictionary<string, Passage>();
        if (IsDocument(url)) return places;
        var session = Session(url);
        if (session.Iteration.SourceCommit is not { Length: > 0 } latest) return places;
        var dated = from id in ids.Distinct().Take(200)
                    let draft = session.DraftOperations.GetValueOrDefault(id)
                    where draft is { OperationType: DraftOperationType.Comment, Outdated: true, Side: "right", LineStart: > 0 }
                    let commit = draft.Anchor?.Commit ?? draft.ReviewedCommit
                    where commit is { Length: > 0 } && commit != latest
                    group (Id: id, Draft: draft) by (draft.FilePath, Commit: commit);
        foreach (var file in dated.OrderByDescending(g => g.Count()).Take(4))
        {
            var current = (session.Files.FirstOrDefault(f => f.Path == file.Key.FilePath) ??
                session.Files.FirstOrDefault(f => f.OriginalPath == file.Key.FilePath))?.Path;
            if (current == null) continue;
            string? before, after;
            try
            {
                before = await Reviews.FileAtAsync(url, file.Key.FilePath, file.Key.Commit, ct);
                after = await Reviews.FileAtAsync(url, current, latest, ct);
            }
            catch (Exception e) when (!ct.IsCancellationRequested && e is ReviewServiceException or HttpRequestException or IOException or
                PowerReview.Core.Git.GitException or TaskCanceledException or InvalidOperationException)
            { continue; /* The reader can still pick the place by hand. */ }
            if (before == null || after == null) continue;
            foreach (var (id, draft) in file)
                if (Passages.Find(before, after, draft.LineStart!.Value, draft.LineEnd ?? draft.LineStart.Value) is { } place) places[id] = place;
        }
        return places;
    }
}

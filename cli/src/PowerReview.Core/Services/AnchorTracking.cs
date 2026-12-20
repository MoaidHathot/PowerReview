using PowerReview.Core.Git;
using PowerReview.Core.Models;

namespace PowerReview.Core.Services;

public sealed partial class ReviewService
{
    public Task<AnchorMapping> TrackDraftAsync(string url, string draftId, CancellationToken ct = default)
    {
        var s = ResolveSession(url);
        var op = s.DraftOperations.GetValueOrDefault(draftId) ?? throw new ReviewServiceException("Draft not found.");
        if (op.OperationType != DraftOperationType.Comment) throw new ArgumentException("Select a top-level draft comment.");
        return TrackAsync(s, op.Anchor ?? SessionService.AnchorFor(s, op), ct);
    }

    public Task<AnchorMapping> TrackLocationAsync(string url, string snapshotId, string file, int start, int? end = null,
        string side = "right", CancellationToken ct = default)
    {
        if (side is not ("left" or "right") || start < 1 || end < start) throw new ArgumentException("Expected a side and valid line range.");
        var old = GetReviewSnapshot(url, snapshotId);
        var path = LocationPath(file);
        var source = old.Files.SingleOrDefault(f => f.Path == path || side == "left" && f.OriginalPath == path)
            ?? throw new ReviewServiceException("No such changed file in this snapshot.");
        var left = side == "left";
        return TrackAsync(ResolveSession(url), new(left ? source.OriginalPath ?? source.Path : source.Path, side,
            start, end ?? start, null, null, left ? old.Iteration.CommonCommit : old.Iteration.SourceCommit, old.Iteration.Id, null, "snapshot"), ct);
    }

    private async Task<AnchorMapping> TrackAsync(ReviewSession session, ReviewAnchor original, CancellationToken ct)
    {
        AnchorMapping Unavailable(string message) => new("unavailable", original, null, message);
        var root = session.Git.RepoPath ?? session.Git.WorktreePath;
        var old = original.Commit;
        var current = original.Side == "left" ? session.Iteration.CommonCommit : session.Iteration.SourceCommit;
        if (original.File is not { Length: > 0 } path || original.Start is not int first || original.End is not int last ||
            first <= 0 || last < first || original.Basis == "unverified" || !IsObjectId(old) || !IsObjectId(current) || root == null)
            return Unavailable("A pinned range and both local objects are required.");
        try
        {
            using var owned = _objects == null ? new GitObjectReader() : null;
            var objects = _objects ?? owned!;
            async Task<string?> Read(string rev, string file) =>
                (await objects.ReadAsync(root, rev, file, _config.MaxDiffChars, ct, shared: _reads, cache: CacheGit))?.Text;
            var before = await Read(old!, path);
            if (before == null || before.Contains('\0')) return Unavailable("Original text unavailable.");
            var oldLines = before.ReplaceLineEndings("\n").Split('\n');
            if (last > oldLines.Length - (oldLines[^1] == "" ? 1 : 0)) return Unavailable("Original range outside file.");
            var dest = path;
            if (old != current)
            {
                var changes = await GitChangesAsync(root, old!, current!, ct);
                var renames = changes.Where(f => f.OriginalPath == path).ToArray();
                if (renames.Length > 1) return new("ambiguous", original, null, "Multiple rename targets.");
                if (renames.Length == 1) dest = renames[0].Path;
            }
            var after = await Read(current!, dest);
            if (after == null) return new("deleted", original, null, "Path no longer present.");
            if (after.Contains('\0')) return Unavailable("Current file is binary.");
            var shift = 0;
            if (before != after)
            {
                var patch = await GitOperations.RunAsync(["diff", "--no-ext-diff", "--no-textconv", "--no-color", "-U0",
                    "--diff-algorithm=myers", "--inter-hunk-context=0", $"{old}:{path}", $"{current}:{dest}"], root,
                    ct: ct, raw: true, maxChars: _config.MaxDiffChars);
                var ranges = EditRanges(patch).ToArray();
                if (ranges.Length == 0) return Unavailable("No usable text diff.");
                foreach (var edit in ranges)
                {
                    // Git's zero-length range names the line BEFORE the insertion.
                    var start = edit.Removed == 0 ? edit.Left : edit.Left - 1;
                    var end = start + edit.Removed;
                    if (end <= first - 1) shift += edit.Added - edit.Removed;
                    else if (start < last)
                        return new(start <= first - 1 && end >= last && edit.Added == 0 ? "deleted" : "modified", original, null);
                }
                var lines = after.ReplaceLineEndings("\n").Split('\n');
                var count = last - first + 1;
                var mapped = first - 1 + shift;
                if (mapped < 0 || mapped + count > lines.Length ||
                    !oldLines.AsSpan(first - 1, count).SequenceEqual(lines.AsSpan(mapped, count)))
                    return new("ambiguous", original, null, "Mapped text differs.");
                // Require an unambiguous match when intervening edits moved the range.
                if (shift != 0)
                {
                    var block = "\n" + string.Join('\n', oldLines, first - 1, count) + "\n";
                    var text = "\n" + string.Join('\n', lines) + "\n";
                    if (text.IndexOf(block, StringComparison.Ordinal) != text.LastIndexOf(block, StringComparison.Ordinal))
                        return new("ambiguous", original, null, "Anchored lines occur more than once.");
                }
            }
            var anchor = original with { File = dest, Commit = current, Iteration = session.Iteration.Id,
                BaseIteration = null, Start = first + shift, End = last + shift, Basis = "verified" };
            return new(path != dest ? "renamed" : shift == 0 ? "unchanged" : "shifted", original, anchor);
        }
        catch (Exception ex) when (ex is GitException or IOException) { return Unavailable(ex.Message); }
    }
}

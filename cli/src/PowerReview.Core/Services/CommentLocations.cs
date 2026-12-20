using System.Text.RegularExpressions;
using PowerReview.Core.Configuration;
using PowerReview.Core.Git;
using PowerReview.Core.Models;
using PowerReview.Core.Store;

namespace PowerReview.Core.Services;

public sealed partial class ReviewService
{
    public static string ComparisonId(ReviewSession session) => DiscoveryState.Hash(new
    {
        session.Id, session.Iteration.SourceCommit, session.Iteration.TargetCommit,
        session.Iteration.CommonCommit, iteration = session.Iteration.Id, session.PullRequest.TargetBranch,
    });

    private sealed record EditRange(int Left, int Removed, int Right, int Added);

    private static IEnumerable<EditRange> EditRanges(string patch)
    {
        foreach (Match m in Regex.Matches(patch, @"(?m)^@@ -(\d+)(?:,(\d+))? \+(\d+)(?:,(\d+))? @@"))
        {
            int Value(int i) => m.Groups[i].Success ? int.Parse(m.Groups[i].Value) : 1;
            yield return new(Value(1), Value(2), Value(3), Value(4));
        }
    }

    private static string? LocationPath(string? value) => string.IsNullOrEmpty(value) ? null : value.Replace('\\', '/').TrimStart('/');

    private static IEnumerable<LocationMember> Members(ReviewSession s, LocationQuery query)
    {
        var threads = s.Threads.Items.Where(t => !t.IsDeleted).ToDictionary(t => t.Id);
        var comparison = ComparisonId(s);
        var replies = new Dictionary<int, List<LocationMember>>();
        var links = new Dictionary<int, List<string>>();
        if (query.IncludeDrafts)
        {
            foreach (var (id, op) in s.DraftOperations.OrderBy(p => p.Key, StringComparer.Ordinal))
            {
                if (!op.IsComment || op.Status == DraftStatus.Submitted && !query.IncludePublished) continue;
                var tid = op.PublishedThreadId ?? op.ThreadId;
                var thread = tid.HasValue ? threads.GetValueOrDefault(tid.Value) : null;
                if (op.Status == DraftStatus.Submitted && thread != null && query.IncludePublished &&
                    (op.OperationType == DraftOperationType.Comment || thread.Comments.Any(c => c.Id == op.PublishedCommentId)))
                {
                    if (!links.TryGetValue(thread.Id, out var linked)) links[thread.Id] = linked = [];
                    linked.Add(id);
                    continue;
                }
                var isReply = op.OperationType == DraftOperationType.Reply;
                if (isReply && !query.IncludeDraftReplies) continue;
                var historical = op.Outdated || op.ReviewedCommit != null && op.ReviewedCommit != s.Iteration.SourceCommit ||
                    op.Anchor?.Comparison != null && op.Anchor.Comparison != comparison;
                var original = op.Anchor ?? SessionService.AnchorFor(s, op);
                var anchor = original with { File = LocationPath(original.File), Basis = historical ? "historical" : original.Basis };
                var member = new LocationMember($"{s.Workspace}:draft:{id}", isReply ? "reply" : "draft", s.Workspace,
                    op.Status.ToString(), anchor, op.AuthorName ?? op.Author.ToString(), query.Details ? op.Body : null,
                    tid, id, [], [], Operation: query.Details ? op : null);
                if (isReply && thread != null)
                {
                    if (!replies.TryGetValue(thread.Id, out var group)) replies[thread.Id] = group = [];
                    group.Add(member);
                }
                else yield return member;
            }
        }
        foreach (var t in threads.Values)
        {
            if (!query.IncludePublished && !replies.ContainsKey(t.Id)) continue;
            if (!query.IncludeResolved && t.Status is not (ThreadStatus.Active or ThreadStatus.Pending)) continue;
            var first = t.Comments.FirstOrDefault(c => !c.IsDeleted);
            LocationMember Row(bool left)
            {
                var start = left ? t.LeftLineStart : t.LineStart;
                var end = (left ? t.LeftLineEnd : t.LineEnd) ?? start;
                var track = t.Tracking;
                var iteration = track?.TrackedIteration is > 0 ? track.TrackedIteration : track?.OriginalIteration ?? s.Iteration.Id;
                var basis = track?.TrackedBase is > 0 ? track.TrackedBase : track?.OriginalBase;
                if (basis == iteration || basis <= 0) basis = null;
                var historical = iteration != s.Iteration.Id;
                var rev = historical ? s.Review.Iterations.LastOrDefault(i => i.Id == iteration) : s.Iteration;
                var commit = !left ? rev?.SourceCommit : basis.HasValue ? s.Review.Iterations.LastOrDefault(i => i.Id == basis)?.SourceCommit : rev?.CommonCommit;
                var path = LocationPath(t.FilePath);
                if (left && !historical) path = s.Files.FirstOrDefault(f => f.Path == path)?.OriginalPath ?? path;
                var anchor = new ReviewAnchor(path, left ? "left" : "right", start, end,
                    left ? t.LeftColStart : t.ColStart, left ? t.LeftColEnd : t.ColEnd, commit,
                    iteration, basis, historical ? "historical" : "reported");
                return new($"{s.Workspace}:thread:{t.Id}", query.IncludePublished ? "thread" : "thread-reference", s.Workspace, t.Status.ToString(), anchor,
                    query.IncludePublished ? first?.Author.Name : null, query.IncludePublished && query.Details ? first?.Body : null, t.Id, null,
                    links.GetValueOrDefault(t.Id)?.ToArray() ?? [], replies.GetValueOrDefault(t.Id)?.ToArray() ?? [], query.IncludePublished && query.Details ? t : null);
            }
            if (t.LeftLineStart != null) yield return Row(true);
            if (t.LineStart != null || t.LeftLineStart == null) yield return Row(false);
        }
    }

    // Sort on starts; the minimum end of the current group is its last
    // common line. A-B and B-C alone never imply a common A-B-C location.
    internal static IEnumerable<LocationMember[]> Partition(IEnumerable<LocationMember> members, int distance)
    {
        var group = new List<LocationMember>();
        long last = -1;
        foreach (var item in members.OrderBy(m => m.Anchor.Start).ThenBy(m => m.Anchor.End).ThenBy(m => m.Id, StringComparer.Ordinal))
        {
            if (group.Count != 0 && item.Anchor.Start > last + distance)
            {
                yield return group.ToArray();
                group.Clear();
            }
            var end = item.Anchor.End!.Value;
            last = group.Count == 0 ? end : Math.Min(last, end);
            group.Add(item);
        }
        if (group.Count > 0) yield return group.ToArray();
    }

    public async Task<LocationPage> GetCommentLocationsAsync(string url, LocationQuery query, CancellationToken ct = default)
    {
        if (query.GroupBy is not ("none" or "file" or "exact" or "overlap" or "nearby" or "hunk" or "thread") ||
            query.Distance is < 0 or > 1000 || query.Offset < 0 || query.Limit is < 1 or > 500 || query.Context is < 0 or > 250)
            throw new ArgumentException("Invalid grouping, distance (0..1000), context (0..250), offset or limit (1..500).");
        var workspaces = (query.Workspaces ?? [_store.Workspace]).Select(PowerReviewConfig.NormalizeWorkspace).Distinct().Order(StringComparer.Ordinal).ToArray();
        if (workspaces.Length == 0) throw new ArgumentException("Select at least one workspace.");
        var id = SessionIdFor(url);
        var sessions = workspaces.Select(name => (name == _store.Workspace ? _store : new SessionStore(_config.ForWorkspace(name))).Load(id)
            ?? throw new ReviewServiceException($"Session missing in workspace '{name}'.")).ToArray();
        var warnings = new SortedSet<string>(StringComparer.Ordinal);
        var groups = new List<CommentLocation>();
        var selectedFile = LocationPath(query.File);
        foreach (var comparison in sessions.GroupBy(ComparisonId))
        {
            var session = comparison.FirstOrDefault(s => Directory.Exists(s.Git.RepoPath)) ?? comparison.First();
            var members = comparison.SelectMany(s => Members(s, query)).Where(m => selectedFile == null || m.Anchor.File == selectedFile);
            foreach (var bucket in members.GroupBy(m => (m.Anchor.File, m.Anchor.Side, m.Anchor.Commit, m.Anchor.BaseIteration,
                Comparison: m.Anchor.Comparison ?? comparison.Key,
                Basis: m.Anchor.Basis is "reported" or "current" ? "current" : m.Anchor.Basis)))
            {
                ct.ThrowIfCancellationRequested();
                var (file, side, commit, basis, anchorComparison, confidence) = bucket.Key;
                var ordered = bucket.OrderBy(i => i.Anchor.Start).ThenBy(i => i.Anchor.End).ThenBy(i => i.Id, StringComparer.Ordinal).ToArray();
                void Emit(string kind, LocationMember[] items, int? start = null, int? end = null)
                {
                    if (items.Length == 0) return;
                    start ??= items.Min(m => m.Anchor.Start);
                    end ??= items.Max(m => m.Anchor.End);
                    var key = DiscoveryState.Hash(new { anchorComparison, file, side, commit, basis, kind, start, end, members = items.Select(m => m.Id) });
                    groups.Add(new(key, kind, anchorComparison, file, side, start, end, items));
                }
                if (query.GroupBy is "none" or "thread")
                {
                    foreach (var item in ordered) Emit(item.Kind, [item]);
                    continue;
                }
                if (file == null) { Emit("general", ordered); continue; }
                if (query.GroupBy == "file") { Emit("file", ordered); continue; }
                Emit("file-level", ordered.Where(m => m.Anchor.Start == null).ToArray());
                var inline = ordered.Where(m => m.Anchor.Start != null).ToArray();
                if (inline.Length == 0) continue;
                if (confidence != "current" || commit == null)
                    warnings.Add("Some locations have historical or unverified coordinates. They are separate from current anchors.");
                if (inline.Any(m => m.Anchor.Start <= 0 || m.Anchor.End < m.Anchor.Start))
                {
                    foreach (var invalid in inline.Where(m => m.Anchor.Start <= 0 || m.Anchor.End < m.Anchor.Start)) Emit("unverified", [invalid]);
                    inline = inline.Where(m => m.Anchor.Start > 0 && m.Anchor.End >= m.Anchor.Start).ToArray();
                }
                if (query.GroupBy == "exact")
                {
                    foreach (var same in inline.GroupBy(m => (m.Anchor.Start, m.Anchor.End, m.Anchor.Column, m.Anchor.EndColumn))) Emit("exact", same.ToArray());
                    continue;
                }
                if (query.GroupBy == "hunk" && confidence == "current" && commit != null && basis == null)
                {
                    try
                    {
                        var changed = session.Files.FirstOrDefault(f => LocationPath(f.Path) == file || side == "left" && LocationPath(f.OriginalPath) == file);
                        if (changed != null && session.Iteration.SourceCommit != null && session.Iteration.TargetCommit != null &&
                            (session.Git.WorktreePath ?? session.Git.RepoPath) != null)
                        {
                            var patch = await PatchForAsync(session, changed.Path, ct);
                            var windows = EditRanges(patch.Diff).Select(e => side == "left" ? (e.Left, e.Removed) : (e.Right, e.Added)).ToArray();
                            var unplaced = new List<LocationMember>();
                            var placed = new Dictionary<int, List<LocationMember>>();
                            int index = 0;
                            foreach (var item in inline)
                            {
                                while (index < windows.Length && windows[index].Item1 + windows[index].Item2 <= item.Anchor.Start) index++;
                                if (index >= windows.Length || windows[index].Item1 > item.Anchor.Start || item.Anchor.End >= windows[index].Item1 + windows[index].Item2)
                                { unplaced.Add(item); continue; }
                                if (!placed.TryGetValue(index, out var list)) placed[index] = list = [];
                                list.Add(item);
                            }
                            foreach (var (i, list) in placed) Emit("hunk", list.ToArray(), windows[i].Item1, windows[i].Item1 + windows[i].Item2 - 1);
                            inline = unplaced.ToArray();
                        }
                    }
                    catch (Exception ex) when (ex is GitException or ReviewServiceException or IOException)
                    { warnings.Add($"{file}: diff unavailable; using recorded locations."); }
                }
                foreach (var group in Partition(inline, query.GroupBy == "nearby" ? query.Distance : 0))
                    Emit(confidence != "current" ? confidence : query.GroupBy == "nearby" ? "nearby" : "overlap", group);
            }
        }
        var results = groups.Where(g => query.LocationId == null || g.Id == query.LocationId).OrderBy(g => g.File, StringComparer.Ordinal)
            .ThenBy(g => g.Side, StringComparer.Ordinal).ThenBy(g => g.Start).ThenBy(g => g.Id, StringComparer.Ordinal).ToArray();
        var page = results.Skip(query.Offset).Take(query.Limit).ToArray();
        if (query.Context.HasValue)
        {
            using var owned = _objects == null ? new GitObjectReader() : null;
            for (int i = 0; i < page.Length; i++)
            {
                var g = page[i];
                var member = g.Members[0];
                if (g.Start is not > 0 || g.File == null || member.Anchor.Commit == null || member.Anchor.Basis is "unverified" or "historical") continue;
                var s = sessions.Single(s => s.Workspace == member.Workspace);
                var path = g.Side == "left" ? s.Files.FirstOrDefault(f => f.Path == g.File)?.OriginalPath ?? g.File : g.File;
                var start = Math.Max(1, g.Start.Value - query.Context.Value);
                var count = (int)Math.Clamp((long)(g.End ?? g.Start.Value) - start + query.Context.Value + 1, 1, 500);
                try
                {
                    var window = await ReadWindowAsync(_objects ?? owned!, s, s.Git.RepoPath ?? s.Git.WorktreePath,
                        member.Anchor.Commit, path, new(start, count), ct);
                    if (window is { Binary: false }) page[i] = g with { Context = new(start, window.Lines) };
                    else warnings.Add($"{path}: no text available.");
                }
                catch (Exception ex) when (ex is GitException or IOException or ReviewServiceException or HttpRequestException)
                { warnings.Add($"{path}: context unavailable."); }
            }
        }
        var distinct = results.SelectMany(g => g.Members).SelectMany(m => m.Kind == "thread-reference" ? m.DraftReplies.AsEnumerable() : m.DraftReplies.Prepend(m));
        return new(results.Length, query.Offset, distinct.DistinctBy(m => m.Id).Count(),
            sessions.ToDictionary(s => s.Workspace, s => s.Revision), page, warnings.ToArray());
    }
}

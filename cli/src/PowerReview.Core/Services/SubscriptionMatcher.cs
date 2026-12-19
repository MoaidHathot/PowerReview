using System.Text;
using System.Text.RegularExpressions;
using PowerReview.Core.Configuration;
using PowerReview.Core.Git;
using PowerReview.Core.Models;
using PowerReview.Core.Providers.AzureDevOps;

namespace PowerReview.Core.Services;

internal sealed partial class SubscriptionMatcher
{
    private readonly RepositoryPolicy _rule;
    private readonly (DiscoveryTopic Topic, Regex Pattern)[] _topics;

    public SubscriptionMatcher(RepositoryPolicy rule)
    {
        _rule = rule;
        _topics = rule.Scope is "topics" or "paths_or_topics" ? rule.Topics.Select(t => (t, Compile(t))).ToArray() : [];
    }

    [GeneratedRegex("(?<=[a-z0-9])(?=[A-Z])|(?<=[A-Z])(?=[A-Z][a-z])")]
    private static partial Regex WordBreaks();

    private static Regex Compile(DiscoveryTopic topic)
    {
        var phrases = (topic.Keywords.Length == 0 ? [topic.Name] : topic.Keywords).Select(word =>
            string.Join(@"[\W_]*", Regex.Matches(WordBreaks().Replace(word, " "), @"[\p{L}\p{Nd}]+").Select(m => Regex.Escape(m.Value)))).ToList();
        if (phrases.Any(string.IsNullOrEmpty)) throw new ArgumentException("A topic keyword must contain words.");
        return new Regex(@"(?<![\p{L}\p{Nd}])(?:" + string.Join('|', phrases) + @")(?![\p{L}\p{Nd}])",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(200));
    }

    internal static bool MatchesPath(string path, string pattern)
    {
        path = path.Replace('\\', '/').TrimStart('/');
        pattern = pattern.Replace('\\', '/').Trim('/');
        if (pattern.IndexOfAny(['*', '?']) < 0) return path.Equals(pattern, StringComparison.OrdinalIgnoreCase)
            || path.StartsWith(pattern + "/", StringComparison.OrdinalIgnoreCase);
        if (!pattern.Contains('/')) path = Path.GetFileName(path);
        var glob = Regex.Escape(pattern).Replace(@"\*\*/", "(?:.*/)?").Replace(@"\*\*", ".*")
            .Replace(@"\*", "[^/]*").Replace(@"\?", "[^/]");
        return Regex.IsMatch(path, "^" + glob + "$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    }

    private DiscoveryReason? Topic(string? text, string where, string? file = null, int? line = null, string? side = null)
    {
        if (string.IsNullOrEmpty(text)) return null;
        var normalized = WordBreaks().Replace(text, " ");
        foreach (var (topic, pattern) in _topics)
        {
            if (!topic.Match.Contains(where) || where == "changed_lines" && !topic.FileTypes.Any(p => MatchesPath(file!, p))) continue;
            if (pattern.IsMatch(normalized)) return new("topic", "subscription", _rule.Repository, file, topic.Name, side ?? where, line);
        }
        return null;
    }

    internal async Task<PolicyCache> EvaluateAsync(AzDoProvider azure, AzDoApiModels.PullRequestResponse row,
        PolicyCache? previous, int limit, CancellationToken ct)
    {
        var source = row.LastMergeSourceCommit?.CommitId;
        var target = row.LastMergeTargetCommit?.CommitId;
        // Project list descriptions are truncated at 400 characters. Fetch full
        // metadata even on a cache hit to detect description-only edits.
        var full = _topics.Length > 0 ? await azure.DetailsAsync(row.PullRequestId, ct) : row;
        if (source != null && full.LastMergeSourceCommit?.CommitId is string live && live != source ||
            target != null && full.LastMergeTargetCommit?.CommitId is string current && current != target)
            throw new InvalidDataException("Source or target changed during discovery.");
        var key = DiscoveryState.Hash(new { source, target, full.Title, full.Description, _rule });
        if (source != null && previous?.Key == key) return previous;
        var reason = Topic(full.Title, "title") ?? Topic(full.Description, "description");
        if (reason != null) return new(key, [reason]);
        var (files, iteration) = await azure.GetChangedFilesAsync(row.PullRequestId, ct);
        if (iteration.Id == null || iteration.SourceCommit != null && source != null && iteration.SourceCommit != source)
            throw new InvalidDataException("Missing or changed iteration.");
        var searchable = new List<ChangedFile>();
        foreach (var file in files)
        {
            foreach (var path in new[] { file.Path, file.OriginalPath }.OfType<string>())
            {
                if (_rule.ExcludePaths.Any(p => MatchesPath(path, p))) continue;
                if (_rule.Scope is "paths" or "paths_or_topics" && _rule.Paths.FirstOrDefault(p => MatchesPath(path, p)) is { } match)
                    return new(key, [new("path", "subscription", match, path, Location: path == file.Path ? "path" : "original_path")]);
                if (Topic(path, "paths", path) is { } pathReason) return new(key, [pathReason]);
            }
            if (!_rule.ExcludePaths.Any(p => MatchesPath(file.Path, p)) && _topics.Any(t => t.Topic.Match.Contains("changed_lines") &&
                t.Topic.FileTypes.Any(glob => MatchesPath(file.Path, glob)))) searchable.Add(file);
        }
        foreach (var file in searchable)
        {
            var before = file.ChangeType == ChangeType.Add ? "" : await Content(file.OriginalObjectId, file.OriginalPath ?? file.Path, iteration.CommonCommit);
            var after = file.ChangeType == ChangeType.Delete ? "" : await Content(file.ObjectId, file.Path, iteration.SourceCommit);
            if (before.Contains('\0') || after.Contains('\0')) continue;
            var changed = await ChangedLinesAsync(before, after, file.Path, limit, ct);
            if (changed != null) return new(key, [changed]);
        }
        return new(key, []);

        Task<string> Content(string? blob, string path, string? revision)
        {
            if (!string.IsNullOrEmpty(blob)) return azure.ReadBlobAsync(blob, limit, ct);
            if (revision == null) throw new InvalidDataException("Missing revision for a changed file.");
            return azure.GetBlobAsync(path, revision, limit, ct);
        }
    }

    internal async Task<DiscoveryReason?> ChangedLinesAsync(string before, string after, string path, int limit, CancellationToken ct)
    {
        static string Normalize(string text)
        {
            var normalized = text.ReplaceLineEndings("\n");
            return normalized.Length > 0 && !normalized.EndsWith('\n') ? normalized + "\n" : normalized;
        }
        before = Normalize(before);
        after = Normalize(after);
        if (before == after) return null;
        var temp = Directory.CreateTempSubdirectory("powerreview-topic-");
        try
        {
            await File.WriteAllTextAsync(Path.Combine(temp.FullName, "before"), before, new UTF8Encoding(false), ct);
            await File.WriteAllTextAsync(Path.Combine(temp.FullName, "after"), after, new UTF8Encoding(false), ct);
            var diff = await GitOperations.RunAsync(["diff", "--no-index", "--no-color", "--no-ext-diff", "--no-textconv", "--text", "-U0", "--", "before", "after"],
                temp.FullName, ct: ct, raw: true, maxChars: checked(4 * limit), diffExitCode: true);
            int left = -1, right = -1;
            foreach (var line in diff.Split('\n'))
            {
                if (line.StartsWith("@@ ", StringComparison.Ordinal))
                {
                    var range = Regex.Match(line, @"^@@ -(\d+)(?:,\d+)? \+(\d+)");
                    left = int.Parse(range.Groups[1].Value);
                    right = int.Parse(range.Groups[2].Value);
                }
                else if (left >= 0 && line.Length > 0 && line[0] is '+' or '-')
                {
                    var added = line[0] == '+';
                    if (Topic(line[1..], "changed_lines", path, added ? right++ : left++, added ? "added_line" : "removed_line") is { } found)
                        return found;
                }
            }
            return null;
        }
        finally { temp.Delete(true); }
    }
}

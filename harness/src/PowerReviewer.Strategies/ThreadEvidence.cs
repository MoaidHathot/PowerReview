using System.Text.Json;
using System.Text.RegularExpressions;

namespace PowerReviewer.Strategies;

internal sealed record CheckedCitations(ThreadCitation[] Citations, string? Issue)
{
    public string[] Ids => Citations.Select(c => c.Id).Distinct().ToArray();
}

/// <summary>Evidence belongs to one assignment and one pinned subject. A tool
/// receipt or a filename alone does not establish that the reviewer read code.</summary>
internal sealed class ThreadEvidence
{
    private readonly Dictionary<string, Location[]> _sources = [];
    private readonly HashSet<string> _supporting = [];
    private readonly HashSet<string> _invalid = [];
    public bool Restricted { get; private set; }

    public ThreadEvidence(Subject subject, IEnumerable<ReviewPart> supplied, IEnumerable<Evidence> reads)
    {
        void AddPart(ReviewPart part)
        {
            if (part.Excluded != null || part.Unavailable != null || string.IsNullOrWhiteSpace(part.Text)) return;
            _sources[part.Id] = part.Alternate == null ? [part.Location] : [part.Location, part.Alternate];
        }
        foreach (var part in supplied) AddPart(part);
        foreach (var e in reads)
        {
            Restricted |= e.Result.Private;
            _invalid.Add(e.Id);
            if (e.Input.ValueKind != JsonValueKind.Object || string.IsNullOrWhiteSpace(e.Result.Content) ||
                e.Result.Content.EndsWith("\n[truncated]", StringComparison.Ordinal)) continue;
            if (e.Tool == "part_read" && e.Result.Version == subject.Snapshot)
            {
                var part = subject.Parts.FirstOrDefault(p => p.Id == e.Result.Source);
                if (part == null || part.Id != e.Input.Optional("id") || ReviewJson.Write(part) != e.Result.Content) continue;
                AddPart(part);
                if (_sources.TryGetValue(part.Id, out var locations)) _sources[e.Id] = locations;
            }
            else if (e.Tool == "experiment" && e.Result.Version == subject.Version)
            {
                try
                {
                    var result = ReviewJson.Read<ExperimentResult>(e.Result.Content);
                    if (result.Measurements.Length > 0 && result.Measurements.All(m => m.ExitCode == 0)) _supporting.Add(e.Id);
                }
                catch (JsonException) { /* A failed or unreadable trial cannot support a decision. */ }
            }
            else if (e.Tool is "source_read" or "source_search")
            {
                var side = e.Input.Optional("side") ?? "right";
                var revision = subject.Metadata.GetValueOrDefault(side switch { "right" => "source", "left" => "base", "target" => "target", _ => "" });
                if (string.IsNullOrEmpty(revision) || revision != e.Result.Version) continue;
                if (e.Tool == "source_read")
                {
                    try
                    {
                        using var doc = JsonDocument.Parse(e.Result.Content);
                        var root = doc.RootElement;
                        if (root.ValueKind != JsonValueKind.Object || root.Optional("content") is not { Length: > 0 } content ||
                            root.Optional("error_message") != null || !root.TryGetProperty("offset", out var offset) || !offset.TryGetInt32(out var first)) continue;
                        var last = (long)first + content.TrimEnd('\r', '\n').Count(c => c == '\n');
                        if (first > 0 && last <= int.MaxValue) _sources[e.Id] = [new(e.Result.Source, first, (int)last, side)];
                    }
                    catch (JsonException) { }
                }
                else if (!(e.Input.TryGetProperty("paths", out var paths) && paths.ValueKind == JsonValueKind.True))
                {
                    var hits = new List<Location>();
                    foreach (var row in e.Result.Content.Split('\n'))
                    {
                        var fields = row.Split(':', 4);
                        if (fields.Length == 4 && fields[0] == revision && int.TryParse(fields[2], out var n) && n > 0)
                            hits.Add(new(fields[1], n, n, side));
                    }
                    if (hits.Count != 0) _sources[e.Id] = hits.ToArray();
                }
            }
        }
    }

    // Accept the legacy "p6: path/to/file:105,139-147" form only after
    // validating every part of it. Do not strip arbitrary suffixes from IDs.
    private static ThreadCitation Expand(ThreadCitation cite)
    {
        var id = cite.Id.Trim();
        int colon = id.IndexOf(':'), last = id.LastIndexOf(':');
        if (colon < 1 || cite.File != null || cite.Lines != null) return cite with { Id = id };
        return new(id[..colon].Trim(), last == colon ? null : id[(colon + 1)..last].Trim(), id[(last + 1)..].Trim(), cite.Side);
    }

    private static bool InRange(Location loc, string? lines)
    {
        if (lines == null) return true;
        if (lines.Length is < 1 or > 256 || loc.Start == null) return false;
        foreach (var segment in lines.Split(','))
        {
            var match = Regex.Match(segment.Trim(), @"\A[Ll]?([0-9]+)(?:\s*[-–]\s*[Ll]?([0-9]+))?\z", RegexOptions.CultureInvariant);
            if (!match.Success || !int.TryParse(match.Groups[1].Value, out var first)) return false;
            int last = first;
            if (match.Groups[2].Success && !int.TryParse(match.Groups[2].Value, out last)) return false;
            if (first <= 0 || first < loc.Start || last < first || last > (loc.End ?? loc.Start)) return false;
        }
        return true;
    }

    public CheckedCitations Check(Location thread, IEnumerable<ThreadCitation> references)
    {
        string? issue = null;
        bool linked = false;
        var accepted = new List<ThreadCitation>();
        foreach (var raw in references)
        {
            if (raw == null || string.IsNullOrWhiteSpace(raw.Id) || raw.Id.Length > 2048) { issue = "invalid_citation"; continue; }
            var cite = Expand(raw);
            if (_supporting.Contains(cite.Id) && cite.File == null && cite.Side == null && cite.Lines == null)
            { accepted.Add(cite); continue; }
            if (!_sources.TryGetValue(cite.Id, out var locations))
            { issue ??= _invalid.Contains(cite.Id) ? "not_source" : "invalid_citation"; continue; }
            var matches = locations.Where(l => (cite.File == null || cite.File.TrimStart('/') == l.Resource) &&
                (cite.Side == null || cite.Side == l.Aspect) && InRange(l, cite.Lines)).ToArray();
            if (matches.Length == 0) { issue ??= "invalid_locator"; continue; }
            linked |= matches.Any(l => (string.IsNullOrEmpty(thread.Resource) || l.Resource == thread.Resource) &&
                (l.Aspect is "right" or null || l.Aspect == "left" && thread.Aspect == "left"));
            if (matches.Length == 1) cite = cite with { File = matches[0].Resource, Side = matches[0].Aspect };
            accepted.Add(cite);
        }
        issue ??= accepted.Count == 0 ? "missing" : !linked ? "unrelated_source" : null;
        return new(accepted.Distinct().ToArray(), issue);
    }
}

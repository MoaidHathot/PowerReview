using System.Text.RegularExpressions;

namespace PowerReviewer.Strategies;

public enum PlanningMode { Adaptive, Related, WholeOnly }
public enum ReviewDepth { Focused, Automatic, Deep }
public sealed record Specialist(string Role, string Focus, string[]? Extensions = null);
public sealed record EditorialStep(string Role, string Instructions, Severity Minimum = Severity.Info, string? Provider = null);
public sealed record StrategySettings(PlanningMode Planning = PlanningMode.Adaptive, int SliceChars = 24000,
    Specialist[]? Specialists = null, bool ArticleReview = true, bool IntegrationPass = true,
    bool SemanticReconciliation = true, bool ReplyWithEvidence = false,
    double MinimumConfidence = 0.75, Severity MinimumSeverity = Severity.Low, EditorialStep[]? Editorial = null,
    bool FollowUp = true, bool ReproducePreviousExperiments = false, int MaxRecoverySlices = 4,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    Specialist[]? PlannerSpecialists = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    ReviewDepth? Depth = null);

/// <summary>Small, bounded inverted index for planning hints. Edges are suggestions,
/// never proof of a dependency or authority to omit an isolated part.</summary>
internal sealed class ChangeMap
{
    private static readonly Regex Identifier = new(@"\b[A-Za-z_][A-Za-z_0-9]{4,}\b", RegexOptions.NonBacktracking);
    private readonly Dictionary<string, string[]> _words;
    private readonly Dictionary<string, List<string>> _postings = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, ReviewPart> _parts;
    public ReviewPart[] Parts { get; }
    public object Brief { get; }
    public int SliceChars { get; }

    public ChangeMap(ReviewContext context, StrategySettings settings)
    {
        Parts = context.Subject.Parts.Where(p => p.Excluded == null && p.Unavailable == null).ToArray();
        _parts = Parts.ToDictionary(p => p.Id);
        SliceChars = Math.Min(settings.SliceChars, Math.Max(1000, context.Budget.MaxInputChars / 3));
        _words = Parts.ToDictionary(p => p.Id, p => Identifier.Matches($"{p.Location.Resource} {p.Topic} {p.Text}")
            .Select(m => m.Value).Distinct(StringComparer.OrdinalIgnoreCase).Take(160).ToArray());
        foreach (var (id, words) in _words)
            foreach (var word in words)
            {
                if (!_postings.TryGetValue(word, out var list)) _postings[word] = list = [];
                list.Add(id);
            }
        int max = context.Budget.MaxInputChars / 4;
        var entries = new List<object>();
        foreach (var p in Parts)
        {
            var entry = new { p.Id, p.Location, topic = Clip(p.Topic ?? "", 150),
                related = Related(p.Id).Take(4), preview = Clip(p.Text, 240) };
            max -= ReviewJson.Write(entry).Length;
            if (max < 0) break;
            entries.Add(entry);
        }
        Brief = new { title = Clip(context.Subject.Title, 500),
            overview = Clip(context.Subject.Overview, Math.Min(10000, context.Budget.MaxInputChars / 8)),
            references = context.Subject.References.Select(r => r.Name), parts = entries, total = Parts.Length,
            omitted = Parts.Length - entries.Count };
    }

    public static string Clip(string text, int length) => text.Length <= length ? text : text[..length] + " [truncated]";

    private IEnumerable<string> Related(string id) => _words[id].Select(w => _postings[w])
        .Where(list => list.Count is > 1 and <= 32 && (Parts.Length <= 3 || list.Count < Parts.Length))
        .SelectMany(list => list.Where(k => k != id).Select(k => (key: k, weight: 1d / list.Count)))
        .GroupBy(pair => pair.key).OrderByDescending(group => group.Sum(pair => pair.weight))
        .ThenBy(group => group.Key, StringComparer.Ordinal).Select(group => group.Key);

    public IEnumerable<Slice> Pack(IEnumerable<string> ids, string topic, string role = "investigator")
    {
        var current = new List<string>();
        int n = 0;
        foreach (var id in ids.Distinct().Where(id => id != null && _parts.ContainsKey(id)))
        {
            int length = ReviewJson.Write(_parts[id]).Length;
            if (current.Count > 0 && n + length > SliceChars)
            {
                yield return new(topic, current.ToArray(), role);
                current.Clear();
                n = 0;
            }
            current.Add(id);
            n += length;
        }
        if (current.Count > 0) yield return new(topic, current.ToArray(), role);
    }

    public ReviewPart[] Select(Slice slice) => slice.Parts.Select(k => _parts[k]).ToArray();

    public ReviewPlan Complete(ReviewPlan? proposed, StrategySettings settings, bool mergeEquivalent = true)
    {
        var slices = new List<Slice>();
        var seen = new HashSet<string>();
        if (settings.Planning != PlanningMode.WholeOnly)
        {
            var approved = (settings.Specialists ?? []).Concat(settings.PlannerSpecialists ?? [])
                .Select(s => s.Role).Append("investigator").ToHashSet();
            foreach (var planned in proposed?.Slices ?? [])
            {
                if (planned?.Parts == null || string.IsNullOrWhiteSpace(planned.Topic)) continue;
                foreach (var s in Pack(planned.Parts, Clip(planned.Topic, 500), approved.Contains(planned.Role) ? planned.Role : "investigator"))
                {
                    if (!seen.Add(ReviewJson.Hash(new { s.Role, parts = s.Parts.Order(), s.Topic }))) continue;
                    // A single file can prompt many overlapping questions. Preserve
                    // different specialties but combine identical inputs for one role.
                    var match = mergeEquivalent ? slices.FindIndex(x => x.Role == s.Role && x.Parts.Order().SequenceEqual(s.Parts.Order())) : -1;
                    if (match >= 0) slices[match] = slices[match] with { Topic = Clip(slices[match].Topic + "; " + s.Topic, 1200) };
                    else slices.Add(s);
                }
            }
            // Fill omissions even when a planner returns an empty or incomplete plan.
            var assigned = slices.SelectMany(s => s.Parts).ToHashSet();
            foreach (var part in Parts)
            {
                if (!assigned.Add(part.Id)) continue;
                var neighbors = Related(part.Id).Where(k => !assigned.Contains(k)).Take(7).Prepend(part.Id);
                var s = Pack(neighbors, "Trace this behavior across its implementation, callers and tests.").First();
                slices.Add(s);
                assigned.UnionWith(s.Parts);
            }
        }
        foreach (var specialist in settings.Specialists ?? [])
            slices.AddRange(Pack(Parts.Where(p => specialist.Extensions == null ||
                specialist.Extensions.Contains(Path.GetExtension(p.Location.Resource), StringComparer.OrdinalIgnoreCase)).Select(p => p.Id),
                specialist.Focus, specialist.Role));
        return new(Clip(proposed?.Intent ?? "Assess the complete subject and trace interactions.", 2000), slices.ToArray());
    }
}

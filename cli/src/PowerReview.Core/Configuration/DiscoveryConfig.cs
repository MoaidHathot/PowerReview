using System.Text.Json;
using System.Text.Json.Serialization;

namespace PowerReview.Core.Configuration;

public sealed class DiscoveryConfig
{
    [JsonPropertyName("query_strategy")]
    public string QueryStrategy { get; set; } = "auto";
    [JsonPropertyName("repositories")]
    public RepositoryPolicy[] Repositories { get; set; } = [];
    [JsonPropertyName("mention_sweep_page_size")]
    public int MentionSweepPageSize { get; set; } = 40;
    [JsonPropertyName("concurrency")]
    public int Concurrency { get; set; } = 6;
    [JsonPropertyName("adaptive_refresh")]
    public bool AdaptiveRefresh { get; set; }
    [JsonPropertyName("activity_budget")]
    public int ActivityBudget { get; set; } = 40;
    [JsonPropertyName("active_minutes")]
    public int ActiveMinutes { get; set; } = 5;
    [JsonPropertyName("reviewed_minutes")]
    public int ReviewedMinutes { get; set; } = 15;
    [JsonPropertyName("subscription_minutes")]
    public int SubscriptionMinutes { get; set; } = 30;
    [JsonPropertyName("inactive_draft_minutes")]
    public int InactiveDraftMinutes { get; set; } = 90;
    [JsonPropertyName("include_drafts")]
    public bool IncludeDrafts { get; set; } = true;
    [JsonPropertyName("stale_reviewer_hours")]
    public int StaleReviewerHours { get; set; } = 24;
    [JsonPropertyName("stale_draft_hours")]
    public int StaleDraftHours { get; set; } = 168;
    [JsonPropertyName("review_profiles")]
    public Dictionary<string, string[]> ReviewProfiles { get; set; } = new();

    public void Validate()
    {
        if (QueryStrategy is not ("auto" or "targeted" or "project"))
            throw new ArgumentException("query_strategy must be auto, targeted or project.");
        if (MentionSweepPageSize is < 0 or > 100 || Concurrency is < 1 or > 16 || StaleReviewerHours < 1 || StaleDraftHours < 1)
            throw new ArgumentException("Discovery requires a sweep size of 0..100, concurrency 1..16 and positive stale thresholds.");
        if (ActivityBudget < 1 || new[] { ActiveMinutes, ReviewedMinutes, SubscriptionMinutes, InactiveDraftMinutes }.Any(m => m is < 1 or > 1440))
            throw new ArgumentException("Set a positive activity_budget and adaptive refresh intervals in 1..1440 minutes.");
        var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var rule in Repositories)
        {
            if (string.IsNullOrWhiteSpace(rule.Organization) || string.IsNullOrWhiteSpace(rule.Project) || string.IsNullOrWhiteSpace(rule.Repository)
                || !keys.Add(rule.Key)) throw new ArgumentException($"Invalid or duplicate discovery repository: {rule.Key}");
            if (!rule.Enabled) continue;
            if (rule.Scope is not ("all" or "personal" or "team" or "required" or "paths" or "topics" or "paths_or_topics" or "disabled")
                || rule.Scope == "paths" && rule.Paths.Length == 0 || rule.Scope == "topics" && rule.Topics.Length == 0
                || rule.Scope == "paths_or_topics" && rule.Paths.Length + rule.Topics.Length == 0)
                throw new ArgumentException($"Invalid or empty discovery scope for {rule.Key}.");
            foreach (var topic in rule.Topics)
            {
                if (string.IsNullOrWhiteSpace(topic.Name) || topic.Match.Any(m => m is not ("title" or "description" or "paths" or "changed_lines")))
                    throw new ArgumentException($"Invalid discovery topic for {rule.Key}.");
            }
        }
    }
}

public sealed class RepositoryPolicy
{
    [JsonPropertyName("organization")] public string Organization { get; set; } = "";
    [JsonPropertyName("project")] public string Project { get; set; } = "";
    [JsonPropertyName("repository")] public string Repository { get; set; } = "";
    [JsonPropertyName("scope")] public string Scope { get; set; } = "personal";
    [JsonPropertyName("enabled")] public bool Enabled { get; set; } = true;
    [JsonPropertyName("include_drafts")] public bool? IncludeDrafts { get; set; }
    [JsonPropertyName("target_branches")] public string[] TargetBranches { get; set; } = [];
    [JsonPropertyName("paths")] public string[] Paths { get; set; } = [];
    [JsonPropertyName("exclude_paths")] public string[] ExcludePaths { get; set; } = [];
    [JsonPropertyName("topics")] public DiscoveryTopic[] Topics { get; set; } = [];
    [JsonIgnore] public string Key => $"{Organization.TrimEnd('/')}/{Project}/{Repository}";
}

[JsonConverter(typeof(TopicConverter))]
public sealed class DiscoveryTopic
{
    public string Name { get; set; } = "";
    public string[] Keywords { get; set; } = [];
    public string[] FileTypes { get; set; } = ["*.md", "*.mdx", "*.txt", "*.rst", "*.adoc", "*.yaml", "*.yml"];
    public string[] Match { get; set; } = ["title", "description", "paths", "changed_lines"];
}

// Accept Orchestra's simple topic phrases and a more specific keyword/file rule.
internal sealed class TopicConverter : JsonConverter<DiscoveryTopic>
{
    public override DiscoveryTopic Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String) return new() { Name = reader.GetString()! };
        using var doc = JsonDocument.ParseValue(ref reader);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("name", out var name))
            throw new JsonException("A topic needs a name.");
        var topic = new DiscoveryTopic { Name = name.GetString() ?? "" };
        if (root.TryGetProperty("keywords", out var words)) topic.Keywords = words.Deserialize<string[]>() ?? [];
        if (root.TryGetProperty("file_types", out var files)) topic.FileTypes = files.Deserialize<string[]>() ?? [];
        if (root.TryGetProperty("match", out var match)) topic.Match = match.Deserialize<string[]>() ?? [];
        return topic;
    }

    public override void Write(Utf8JsonWriter writer, DiscoveryTopic value, JsonSerializerOptions options) =>
        JsonSerializer.Serialize(writer, new { name = value.Name, keywords = value.Keywords, file_types = value.FileTypes, match = value.Match }, options);
}

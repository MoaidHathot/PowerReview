using System.Text.Json.Nodes;

namespace PowerReviewer.Studio;

public sealed record SubscriptionChange(string Key, bool Subscribe);

// Subscriptions belong to PowerReview. The web view gets a summary and sends
// individual changes; it never gets the shared configuration or rewrites it.
internal sealed record RepositorySubscriptions(string? Original, string Text, RepositoryPolicy[] Repositories)
{
    internal static string Path => System.IO.Path.GetFullPath(ConfigLoader.GetConfigFilePath());
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNameCaseInsensitive = true, WriteIndented = true, NewLine = "\n"
    };

    private static bool Editable(RepositoryPolicy rule) => rule is { Enabled: true, Scope: "all", IncludeDrafts: null,
        TargetBranches.Length: 0, Paths.Length: 0, ExcludePaths.Length: 0, Topics.Length: 0 };

    internal static object Describe(RepositoryPolicy rule) => new
    {
        rule.Key, scope = rule.Enabled ? rule.Scope : "disabled", editable = Editable(rule)
    };

    internal static RepositorySubscriptions? Prepare(PowerReviewConfig platform, SubscriptionChange[] changes)
    {
        // Keep unrelated settings, including fields unknown to this version of PowerReview.
        var original = File.Exists(Path) ? File.ReadAllText(Path) : null;
        var root = JsonNode.Parse(original ?? "{}", new() { PropertyNameCaseInsensitive = true },
            new() { AllowDuplicateProperties = false })?.AsObject() ?? throw new InvalidDataException("Expected an object in powerreview.json.");
        var discovery = (root["discovery"] ??= new JsonObject()).AsObject();
        var rules = (discovery["repositories"] ??= new JsonArray()).AsArray();
        var current = discovery.Deserialize<DiscoveryConfig>(Options)!;
        current.Validate();
        if (ReviewJson.Write(current.Repositories) != ReviewJson.Write(platform.Discovery.Repositories))
            throw new InvalidOperationException("Subscriptions changed in powerreview.json. Reopen Studio before saving subscriptions.");

        var existing = current.Repositories.Select((rule, i) => (rule, node: rules[i]!.AsObject()))
            .ToDictionary(pair => pair.rule.Key, StringComparer.OrdinalIgnoreCase);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var changed = false;
        foreach (var change in changes)
        {
            var key = InboxRepositories.Normalize(change.Key);
            if (!seen.Add(key)) throw new ArgumentException($"Specify one subscription change for {key}.");
            if (existing.TryGetValue(key, out var entry))
            {
                // A future version may add fields to an otherwise plain "all" rule.
                // Refuse to remove those fields even though the typed reader ignores them.
                if (!Editable(entry.rule) || entry.node.Any(p => p.Key.ToLowerInvariant() is not ("organization" or "project" or
                    "repository" or "scope" or "enabled" or "include_drafts" or "target_branches" or "paths" or "exclude_paths" or "topics")))
                    throw new ArgumentException($"Edit the custom rule for {key} in powerreview.json.");
                if (change.Subscribe) continue;
                rules.Remove(entry.node);
            }
            else
            {
                if (!change.Subscribe) continue;
                var parts = key.Split('/');
                var organization = string.Join('/', parts[..^2]);
                if (key.Any(char.IsControl) || parts.Any(p => p is "." or ".."))
                    throw new ArgumentException("Enter a valid Azure organization, project and repository.");
                if (organization.Contains('/') && !platform.Providers.AzDo.Profiles.Any(p =>
                    string.Equals(p.Organization.TrimEnd('/'), organization, StringComparison.OrdinalIgnoreCase)))
                    throw new ArgumentException("Configure the HTTPS collection in providers.azdo.profiles before subscribing.");
                rules.Add(new JsonObject
                {
                    ["organization"] = organization, ["project"] = parts[^2], ["repository"] = parts[^1], ["scope"] = "all"
                });
            }
            changed = true;
        }
        if (!changed) return null;
        var next = discovery.Deserialize<DiscoveryConfig>(Options)!;
        next.Validate();
        return new(original, root.ToJsonString(Options) + "\n", next.Repositories);
    }
}

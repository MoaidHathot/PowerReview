using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using PowerReview.Core.Configuration;
using PowerReview.Harness.PullRequests;
using PowerReview.Harness.Sources;
using PowerReviewer.Strategies;

namespace PowerReviewer;

public sealed record ProfileBinding(string Profile, Dictionary<string, string> Match);
public sealed record ReferenceFile(string Name, string Path, bool Private = true);
public sealed record ReviewerProfile(string? Reviewer = null, StrategySettings? Strategy = null,
    Budget? Budget = null, Dictionary<string, AgentSettings>? Agents = null, ReferenceFile[]? References = null,
    string[]? Guidance = null, string[]? PeerWorkspaces = null, McpSourceSettings[]? Mcp = null,
    [property: JsonPropertyName("nuget")] NuGetSettings? NuGet = null, string[]? DocumentationHosts = null, ExperimentSettings? Experiments = null,
    string? CopilotPath = null, Dictionary<string, string[]>? Processes = null, int Retries = 1, uint MaxToolTurns = 12);

public sealed record ReviewerConfig(Dictionary<string, ReviewerProfile>? Profiles = null,
    ProfileBinding[]? Bindings = null, string DefaultProfile = "default")
{
    public static string DefaultFile => Path.Combine(ConfigLoader.GetConfigDir(), "powerreviewer.json");

    public static ReviewerConfig Load(string? file)
    {
        if (file == null && !File.Exists(DefaultFile)) return new();
        var path = Path.GetFullPath(file ?? DefaultFile);
        var options = new JsonSerializerOptions(ReviewJson.Options)
        {
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true
        };
        var config = JsonSerializer.Deserialize<ReviewerConfig>(File.ReadAllText(path), options)
            ?? throw new InvalidDataException("Invalid reviewer configuration.");
        string Resolve(string name) => Path.GetFullPath(name.StartsWith("~/", StringComparison.Ordinal)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), name[2..]) : name, Path.GetDirectoryName(path)!);
        var profiles = new Dictionary<string, ReviewerProfile>();
        foreach (var (key, profile) in config.Profiles ?? [])
        {
            if (profile == null || !Regex.IsMatch(key, @"\A[A-Za-z0-9_-]{1,64}\z")) throw new ArgumentException("Invalid profile.");
            var roles = new Dictionary<string, AgentSettings>();
            foreach (var (role, agent) in profile.Agents ?? [])
            {
                if (agent.Instructions?.StartsWith("file:", StringComparison.Ordinal) == true)
                    roles[role] = agent with { Instructions = File.ReadAllText(Resolve(agent.Instructions[5..])) };
                else roles[role] = agent;
            }
            profiles[key] = profile with
            {
                Agents = roles,
                References = profile.References?.Select(r => r with { Path = Resolve(r.Path) }).ToArray(),
                NuGet = profile.NuGet?.Directory is { } dir ? profile.NuGet with { Directory = Resolve(dir) } : profile.NuGet,
                CopilotPath = profile.CopilotPath == null ? null : Resolve(profile.CopilotPath)
            };
        }
        return config with { Profiles = profiles };
    }

    // Only host-supplied metadata is matched. Subject text and repository files
    // never configure commands, endpoints, identities or the granted tool set.
    public string Select(Dictionary<string, string> attributes, string? requested)
    {
        if (requested != null) return requested;
        foreach (var binding in Bindings ?? [])
            if (binding.Match.Count > 0 && binding.Match.All(pair => attributes.TryGetValue(pair.Key, out var value) &&
                string.Equals(value, pair.Value, StringComparison.OrdinalIgnoreCase))) return binding.Profile;
        return DefaultProfile;
    }

    public ReviewerProfile Resolve(string name) => Profiles?.GetValueOrDefault(name) ??
        (name == "default" ? new() : throw new ArgumentException("Unknown reviewer profile: " + name));
}

internal sealed class WithReferences(IReviewModule module, ReferenceFile[] files) : IReviewModule
{
    public string Name => module.Name;
    public async Task<Subject> CaptureAsync(ReviewTarget target, CancellationToken ct)
    {
        var subject = await module.CaptureAsync(target, ct);
        var all = subject.References.ToList();
        foreach (var file in files)
        {
            if (new FileInfo(file.Path).Length > 1_000_000) throw new InvalidDataException("Reference too large: " + file.Name);
            all.Add(new(file.Name, "user:" + file.Name, await File.ReadAllTextAsync(file.Path, ct), file.Private));
        }
        return subject with { References = all.ToArray() };
    }
}

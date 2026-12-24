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
    string? CopilotPath = null, Dictionary<string, string[]>? Processes = null, int Retries = 1, uint MaxToolTurns = 12,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? TempDirectory = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string[]? OpenCodeServers = null);

public sealed record ReviewerConfig(Dictionary<string, ReviewerProfile>? Profiles = null,
    ProfileBinding[]? Bindings = null, string DefaultProfile = "default", string? TempDirectory = null,
    string? OpenCodeConfig = null, string[]? OpenCodeServers = null, ServiceTimeouts? Timeouts = null)
{
    [JsonIgnore] public ServiceTimeouts Services => Timeouts ?? ServiceTimeouts.Default;
    [JsonIgnore] private string? OverrideDirectory { get; init; }
    public static string DefaultFile => Path.Combine(ConfigLoader.GetConfigDir(), "powerreviewer.json");
    public static string DefaultOpenCode
    {
        get
        {
            if (Environment.GetEnvironmentVariable("POWERREVIEWER_OPENCODE_CONFIG") is { Length: > 0 } path)
                return Path.GetFullPath(path);
            var catalog = Path.Combine(ConfigLoader.GetConfigDir(), "connections.json");
            if (File.Exists(catalog)) return catalog;
            var root = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME") ??
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config");
            var json = Path.GetFullPath(Path.Combine(root, "opencode", "opencode.json"));
            return !File.Exists(json) && File.Exists(json + "c") ? json + "c" : json;
        }
    }
    public OpenCodeSources Sources() => new(OpenCodeConfig ?? DefaultOpenCode, OpenCodeSources.Known,
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PowerReviewer", "connections"), Services);

    public static ReviewerConfig Load(string? file, string? tempDirectory = null)
    {
        tempDirectory ??= Environment.GetEnvironmentVariable("POWERREVIEWER_TEMP_DIR");
        if (!string.IsNullOrWhiteSpace(tempDirectory)) tempDirectory = Path.GetFullPath(tempDirectory);
        else tempDirectory = null;
        if (file == null && !File.Exists(DefaultFile)) return new(TempDirectory: tempDirectory);
        var path = Path.GetFullPath(file ?? DefaultFile);
        var options = new JsonSerializerOptions(ReviewJson.Options)
        {
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true
        };
        var config = JsonSerializer.Deserialize<ReviewerConfig>(File.ReadAllText(path), options)
            ?? throw new InvalidDataException("Invalid reviewer configuration.");
        config.Services.Validate();
        string Resolve(string name) => Path.GetFullPath(name.StartsWith("~/", StringComparison.Ordinal)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), name[2..]) : name, Path.GetDirectoryName(path)!);
        var profiles = new Dictionary<string, ReviewerProfile>();
        foreach (var (key, profile) in config.Profiles ?? [])
        {
            if (profile == null || !Regex.IsMatch(key, @"\A[A-Za-z0-9_-]{1,64}\z")) throw new ArgumentException("Invalid profile.");
            profile.Budget?.Validate();
            var roles = new Dictionary<string, AgentSettings>();
            foreach (var (role, agent) in profile.Agents ?? [])
            {
                if (agent.Instructions?.StartsWith("file:", StringComparison.Ordinal) == true)
                    roles[role] = agent with { Instructions = "file:" + Resolve(agent.Instructions[5..]) };
                else roles[role] = agent;
            }
            profiles[key] = profile with
            {
                Agents = roles,
                TempDirectory = profile.TempDirectory == null ? null : Resolve(profile.TempDirectory),
                References = profile.References?.Select(r => r with { Path = Resolve(r.Path) }).ToArray(),
                NuGet = profile.NuGet?.Directory is { } dir ? profile.NuGet with { Directory = Resolve(dir) } : profile.NuGet,
                CopilotPath = profile.CopilotPath == null ? null : Resolve(profile.CopilotPath)
            };
        }
        return config with { Profiles = profiles, OverrideDirectory = tempDirectory,
            OpenCodeConfig = config.OpenCodeConfig == null ? null : Resolve(config.OpenCodeConfig),
            TempDirectory = config.TempDirectory == null ? null : Resolve(config.TempDirectory) };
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

    public ReviewerProfile Resolve(string name)
    {
        var profile = Profiles?.GetValueOrDefault(name) ??
            (name == "default" ? new ReviewerProfile() : throw new ArgumentException("Unknown reviewer profile: " + name));
        var roles = profile.Agents?.ToDictionary(p => p.Key, p => p.Value.Instructions?.StartsWith("file:", StringComparison.Ordinal) == true
            ? p.Value with { Instructions = File.ReadAllText(p.Value.Instructions[5..]) } : p.Value);
        return profile with { Agents = roles, TempDirectory = OverrideDirectory ?? profile.TempDirectory ?? TempDirectory,
            OpenCodeServers = profile.OpenCodeServers ?? OpenCodeServers };
    }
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

using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using PowerReview.Core.Configuration;
using PowerReview.Harness.PullRequests;
using PowerReview.Harness.Sources;
using PowerReviewer.Strategies;

namespace PowerReviewer;

public sealed record ProfileBinding(Dictionary<string, string> Match, string? Profile = null, JsonElement? Overrides = null, string? Name = null);
public sealed record ResolvedReview(string Name, ReviewerProfile Profile, string[] Rules);
public sealed record ReferenceFile(string Name, string Path, bool Private = true);
public sealed record ReviewerProfile(string? Reviewer = null, StrategySettings? Strategy = null,
    Budget? Budget = null, Dictionary<string, AgentSettings>? Agents = null, ReferenceFile[]? References = null,
    string[]? Guidance = null, string[]? PeerWorkspaces = null, McpSourceSettings[]? Mcp = null,
    [property: JsonPropertyName("nuget")] NuGetSettings? NuGet = null, string[]? DocumentationHosts = null, ExperimentSettings? Experiments = null,
    string? CopilotPath = null, Dictionary<string, string[]>? Processes = null, int Retries = 1, uint MaxToolTurns = 12,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? TempDirectory = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string[]? OpenCodeServers = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? CsharpExperiments = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string[]? CheckLanguages = null);

public sealed record ReviewerConfig(Dictionary<string, ReviewerProfile>? Profiles = null,
    ProfileBinding[]? Bindings = null, string DefaultProfile = "default", string? TempDirectory = null,
    string? OpenCodeConfig = null, string[]? OpenCodeServers = null, ServiceTimeouts? Timeouts = null)
{
    [JsonIgnore] public ServiceTimeouts Services => Timeouts ?? ServiceTimeouts.Default;
    [JsonIgnore] private string? OverrideDirectory { get; init; }
    [JsonIgnore] private string? ConfigDirectory { get; init; }
    // Keep presence information. Deserializing an override into a complete
    // profile first would silently reset every omitted deadline and model.
    [JsonIgnore] private Dictionary<string,JsonObject> Declared { get; init; } = [];
    private static readonly JsonSerializerOptions Options = new(ReviewJson.Options)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };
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
        var json = File.ReadAllText(path);
        var config = JsonSerializer.Deserialize<ReviewerConfig>(json, Options)
            ?? throw new InvalidDataException("Invalid reviewer configuration.");
        config.Services.Validate();
        config = config with { ConfigDirectory = Path.GetDirectoryName(path), OverrideDirectory = tempDirectory };
        var root = JsonSerializer.Deserialize<JsonObject>(json, Options)!;
        var declarations = root.FirstOrDefault(p=>p.Key.Equals("profiles",StringComparison.OrdinalIgnoreCase)).Value as JsonObject;
        var profiles = new Dictionary<string, ReviewerProfile>();
        foreach (var (key, profile) in config.Profiles ?? [])
        {
            if (profile == null || !Regex.IsMatch(key, @"\A[A-Za-z0-9_-]{1,64}\z")) throw new ArgumentException("Invalid profile.");
            profile.Budget?.Validate();
            if (profile.CheckLanguages?.Except(ReviewPolicy.LanguageNames.Keys).FirstOrDefault() is { } unknown)
                throw new ArgumentException($"Unknown check language '{unknown}'. Use {string.Join(", ", ReviewPolicy.LanguageNames.Keys)}.");
            config.Declared.Add(key, declarations![key]!.AsObject());
            profiles[key] = config.Normalize(profile);
        }
        foreach (var rule in config.Bindings ?? [])
        {
            if (rule.Match.Count == 0 || rule.Match.Any(p=>string.IsNullOrWhiteSpace(p.Value)) ||
                rule.Profile == null && rule.Overrides == null || rule.Profile != null && !profiles.ContainsKey(rule.Profile) && rule.Profile != "default")
                throw new ArgumentException("Each binding needs a non-empty match and a known profile or overrides.");
            if (rule.Overrides is { } patch && patch.ValueKind != JsonValueKind.Object)
                throw new ArgumentException("Binding overrides must be an object.");
        }
        return config with { Profiles = profiles,
            OpenCodeConfig = config.OpenCodeConfig == null ? null : config.FullPath(config.OpenCodeConfig),
            TempDirectory = config.TempDirectory == null ? null : config.FullPath(config.TempDirectory) };
    }

    private string FullPath(string name) => Path.GetFullPath(name.StartsWith("~/", StringComparison.Ordinal)
        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), name[2..]) : name, ConfigDirectory ?? Environment.CurrentDirectory);

    private ReviewerProfile Normalize(ReviewerProfile profile) => profile with
    {
        Agents = (profile.Agents ?? []).ToDictionary(p=>p.Key,p=>p.Value.Instructions?.StartsWith("file:",StringComparison.Ordinal)==true
            ? p.Value with { Instructions = "file:" + FullPath(p.Value.Instructions[5..]) } : p.Value),
        TempDirectory = profile.TempDirectory == null ? null : FullPath(profile.TempDirectory),
        References = profile.References?.Select(r=>r with { Path=FullPath(r.Path) }).ToArray(),
        NuGet = profile.NuGet?.Directory is { } dir ? profile.NuGet with { Directory = FullPath(dir) } : profile.NuGet,
        CopilotPath = profile.CopilotPath == null ? null : FullPath(profile.CopilotPath)
    };

    private static void Merge(JsonObject target, JsonObject patch)
    {
        foreach (var (key,value) in patch)
            if (value is JsonObject nested && target[key] is JsonObject existing) Merge(existing,nested);
            else target[key] = value?.DeepClone(); // arrays, including explicit empty allow-lists, replace
    }

    // Rules come only from the user's trusted configuration. Repository text is
    // evidence, never a source of commands, models or permissions.
    public ResolvedReview Layer(Dictionary<string,string> attributes, string? requested)
    {
        var name = requested ?? DefaultProfile;
        var names = new List<string>();
        JsonObject Raw(string key) => Declared.GetValueOrDefault(key) ??
            (Profiles?.GetValueOrDefault(key) is { } profile ? JsonSerializer.SerializeToNode(profile,Options)!.AsObject() :
            key == "default" ? new JsonObject() : throw new ArgumentException("Unknown reviewer profile: " + key));
        var effective = Raw(name).DeepClone().AsObject();
        foreach (var rule in Bindings ?? [])
        {
            if (!rule.Match.All(pair => attributes.TryGetValue(pair.Key, out var value) &&
                string.Equals(value,pair.Value,StringComparison.OrdinalIgnoreCase))) continue;
            if (rule.Profile != null) Merge(effective, Raw(rule.Profile));
            if (rule.Overrides is { } patch) Merge(effective, JsonNode.Parse(patch.GetRawText(),documentOptions:new() {AllowTrailingCommas=true,CommentHandling=JsonCommentHandling.Skip})!.AsObject());
            names.Add(rule.Name ?? rule.Profile ?? string.Join(" / ", rule.Match.Values));
        }
        if (effective["agents"] is JsonObject agents && agents["default"] is JsonObject defaults)
            foreach (var (role,node) in agents)
                if (role != "default" && node is JsonObject settings)
                    foreach (var field in new[]{"model","effort","runtime","tools"})
                        if (!settings.ContainsKey(field) && defaults.ContainsKey(field)) settings[field] = defaults[field]?.DeepClone();
        var raw = effective.Deserialize<ReviewerProfile>(Options)!;
        var strategy = raw.Strategy ?? new();
        if (effective["strategy"] is not JsonObject options || !options.ContainsKey("minimum_severity"))
            strategy = strategy with { MinimumSeverity = Severity.Medium };
        raw.Budget?.Validate();
        return new(name, Materialize(Normalize(raw with { Strategy = strategy })), names.ToArray());
    }

    public ReviewerProfile Resolve(string name)
    {
        var profile = Profiles?.GetValueOrDefault(name) ??
            (name == "default" ? new ReviewerProfile() : throw new ArgumentException("Unknown reviewer profile: " + name));
        return Materialize(profile);
    }

    private ReviewerProfile Materialize(ReviewerProfile profile)
    {
        var roles = profile.Agents?.ToDictionary(p => p.Key, p => p.Value.Instructions?.StartsWith("file:", StringComparison.Ordinal) == true
            ? p.Value with { Instructions = File.ReadAllText(p.Value.Instructions[5..]) } : p.Value);
        return profile with { Agents = roles, TempDirectory = OverrideDirectory ?? profile.TempDirectory ?? TempDirectory,
            OpenCodeServers = profile.OpenCodeServers ?? OpenCodeServers };
    }
}

/// <summary>A conversation about anything. There is nothing to review, only what the user brings along.</summary>
internal sealed class ChatModule : IReviewModule
{
    public string Name => "chat";
    public Task<Subject> CaptureAsync(ReviewTarget target, CancellationToken ct) => Task.FromResult(new Subject("chat", target.Snapshot ?? "chat", "Conversation",
        "A conversation about anything. No pull request and no repository is attached.", [], [], new() { ["kind"] = "chat" }));
}

internal sealed class WithReferences(IReviewModule module, ReferenceFile[] files, IEnumerable<Reference>? attached = null) : IReviewModule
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
        // They are found by name, and two files can share one.
        foreach (var item in attached ?? [])
        {
            var name = item.Name;
            for (int n = 2; all.Any(r => r.Name == name); n++) name = $"{item.Name} ({n})";
            all.Add(item with { Name = name, Source = VerifiedReview.Attached + name });
        }
        return subject with { References = all.ToArray() };
    }
}

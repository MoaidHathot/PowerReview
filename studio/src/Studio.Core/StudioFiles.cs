using System.Text.Json.Serialization;
using PowerReviewer.Strategies;

namespace PowerReviewer.Studio;

public sealed record Defaults(string? Workspace = null, string[]? Projects = null, int Concurrency = 2,
    int RefreshMinutes = 5, string? ReviewerConfig = null, string? OpenCodeConfig = null, string[]? Connections = null,
    Dictionary<string, string>? Repositories = null, string? Theme = null);
public sealed record Preferences(string[] Projects, int Concurrency, int RefreshMinutes, string[] Connections, string Theme);
public sealed record Visit(string? Source, int? Iteration, string At, bool Saved = false);
public sealed record Document(string Address, string Path, string Title, string Version, string Updated);
public sealed record Message(string Id, string Speaker, string Text, DateTimeOffset At, string? Run = null,
    ConversationAnswer? Answer = null, string? Source = null);

public sealed class StudioFiles
{
    private readonly Lock _gate = new();
    public string DirectoryPath { get; }
    public string ConfigPath { get; }
    public Defaults Defaults { get; private set; }
    private string? _initialText;
    public PowerReviewConfig Platform { get; }
    public ReviewerConfig Reviewer { get; }
    public Preferences Settings { get; private set; }
    public string Workspace => Platform.Workspace;
    public string OpenCodeFile => Reviewer.OpenCodeConfig ?? ReviewerConfig.DefaultOpenCode;

    public StudioFiles(string? workspace = null, string? file = null)
    {
        ConfigPath = Path.GetFullPath(file ?? Environment.GetEnvironmentVariable("POWERREVIEW_STUDIO_CONFIG") ??
            Path.Combine(ConfigLoader.GetConfigDir(), "studio.json"));
        _initialText = File.Exists(ConfigPath) ? File.ReadAllText(ConfigPath) : null;
        Defaults = _initialText != null ? JsonSerializer.Deserialize<Defaults>(_initialText, new JsonSerializerOptions(ReviewJson.Options)
        { ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow })! : new();
        var cfg = ConfigLoader.Load();
        Platform = cfg.ForWorkspace(workspace ?? Defaults.Workspace ?? Environment.GetEnvironmentVariable("POWERREVIEW_WORKSPACE") ?? cfg.Workspace);
        Platform.Origin = new("studio", Environment.UserName, null);
        string Resolve(string path) => Path.GetFullPath(path, Path.GetDirectoryName(ConfigPath)!);
        foreach (var (name, path) in Defaults.Repositories ?? []) Platform.Git.Repositories[name] = Resolve(path);
        Reviewer = ReviewerConfig.Load(Defaults.ReviewerConfig == null ? null : Resolve(Defaults.ReviewerConfig));
        if (Defaults.OpenCodeConfig != null) Reviewer = Reviewer with { OpenCodeConfig = Resolve(Defaults.OpenCodeConfig) };
        var profiles = new Dictionary<string, ReviewerProfile>(Reviewer.Profiles ?? []);
        profiles.TryAdd("default", new());
        var configured = profiles.GetValueOrDefault(Reviewer.DefaultProfile) ?? profiles["default"];
        string[] roles = ["investigator", "whole", "verifier", "ask", "followup", "tests", "performance", "correctness", "compatibility"];
        profiles.TryAdd("quick", configured with { Strategy = new(PlanningMode.WholeOnly, ArticleReview: false, IntegrationPass: false), Experiments = null });
        var experimentSeconds = Reviewer.Services.ExperimentSeconds;
        profiles.TryAdd("local-csharp", configured with { Experiments = new(Runner: "local", Seconds: experimentSeconds, Roles: roles, ScratchRecipes: new()
            { ["csharp"] = ["dotnet", "run", "--file", "Program.cs"] }) });
        if (Platform.TestCommand.Count > 0) profiles.TryAdd("project-tests", configured with { Experiments = new(new()
            { ["test"] = Platform.TestCommand.ToArray() }, Runner: "local", Seconds: experimentSeconds, Roles: roles) });
        Reviewer = Reviewer with { Profiles = profiles };
        DirectoryPath = Path.Combine(ConfigLoader.GetWorkspaceDir(Platform), "studio");
        Directory.CreateDirectory(DirectoryPath);
        Settings = Read("preferences", new Preferences(Defaults.Projects ?? [], Math.Clamp(Defaults.Concurrency, 1, 12),
            Math.Clamp(Defaults.RefreshMinutes, 0, 1440), Defaults.Connections ?? Reviewer.OpenCodeServers ?? PowerReview.Harness.Sources.OpenCodeSources.Known,
            Defaults.Theme ?? "light"));
    }

    public Preferences Set(Preferences settings, Defaults? defaults = null)
    {
        if (settings.Concurrency is < 1 or > 12 || settings.RefreshMinutes is < 0 or > 1440 || settings.Theme is not ("dark" or "light"))
            throw new ArgumentException("Choose 1–12 reviews and 0–1440 minutes.");
        if (settings.Projects.Any(s => !s.Contains('/') || s.EndsWith('/') || s.StartsWith('/')))
            throw new ArgumentException("Enter projects as organization/project or https://server/collection/project.");
        lock (_gate)
        {
            if (defaults != null) SaveConfig(defaults with { Projects = settings.Projects, Concurrency = settings.Concurrency,
                RefreshMinutes = settings.RefreshMinutes, Connections = settings.Connections, Theme = settings.Theme });
            Write("preferences", settings);
            return Settings = settings;
        }
    }

    private void SaveConfig(Defaults defaults)
    {
        var directory = Path.GetDirectoryName(ConfigPath)!;
        if (defaults.Workspace != null) PowerReviewConfig.NormalizeWorkspace(defaults.Workspace);
        foreach (var (repo, path) in defaults.Repositories ?? [])
            if (string.IsNullOrWhiteSpace(repo) || string.IsNullOrWhiteSpace(path) || !Directory.Exists(Path.GetFullPath(path, directory)))
                throw new ArgumentException($"Choose an existing checkout folder for {repo}.");
        foreach (var path in new[] { defaults.ReviewerConfig, defaults.OpenCodeConfig }.OfType<string>())
            if (!File.Exists(Path.GetFullPath(path, directory))) throw new FileNotFoundException("Configuration file not found: " + path);
        if (defaults.ReviewerConfig != null) ReviewerConfig.Load(Path.GetFullPath(defaults.ReviewerConfig, directory));
        if (defaults.OpenCodeConfig != null) ValidateOpenCode(Path.GetFullPath(defaults.OpenCodeConfig, directory));
        if ((File.Exists(ConfigPath) ? File.ReadAllText(ConfigPath) : null) != _initialText)
            throw new InvalidOperationException("studio.json was changed outside this workspace. Reopen Studio before saving defaults.");
        var text = JsonSerializer.Serialize(defaults, new JsonSerializerOptions(ReviewJson.Options)
            { WriteIndented = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull }) + "\n";
        Directory.CreateDirectory(directory);
        var temp = ConfigPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try { File.WriteAllText(temp,text); File.Move(temp,ConfigPath,true); }
        finally { File.Delete(temp); }
        Defaults = defaults;
        _initialText = text;
    }

    private void ValidateOpenCode(string path)
    {
        // Parsing the definitions does not start any MCP command.
        var sources = (Reviewer with { OpenCodeConfig = path }).Sources();
        try { if (sources.Warning != null) throw new ArgumentException(sources.Warning); }
        finally { sources.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
    }

    private string FilePath(string key) => Path.Combine(DirectoryPath, key + ".json");
    internal T Read<T>(string key, T fallback)
    {
        lock (_gate) return File.Exists(FilePath(key)) ? ReviewJson.Read<T>(File.ReadAllText(FilePath(key))) : fallback;
    }
    internal void Write<T>(string key, T value)
    {
        lock (_gate)
        {
            var path = FilePath(key);
            var tmp = path + ".tmp";
            try { File.WriteAllText(tmp, ReviewJson.Write(value)); File.Move(tmp, path, true); }
            finally { File.Delete(tmp); }
        }
    }
    internal T Change<T>(string key, T initial, Action<T> action)
    {
        lock (_gate)
        {
            var data = Read(key, initial);
            action(data);
            Write(key, data);
            return data;
        }
    }
    internal Dictionary<string, Visit> Visits => Read<Dictionary<string, Visit>>("visits", []);
    internal Dictionary<string, Document> Documents => Read<Dictionary<string, Document>>("documents", []);
    public void Forget(string url)
    {
        lock (_gate)
        {
            File.Delete(FilePath("notes-" + ReviewJson.Hash(url)));
            foreach (var file in Directory.EnumerateFiles(DirectoryPath, ChatPrefix(url) + "*.json")) File.Delete(file);
        }
    }
    private static string ChatPrefix(string url) => "conversation-" + ReviewJson.Hash(url) + "-";
    private static string ChatKey(string url, string topic) => ChatPrefix(url) + ReviewJson.Hash(topic);
    public List<Message> Conversation(string url, string topic) => Read<List<Message>>(ChatKey(url, topic), []);
    public void Append(string url, string topic, Message message) => Change<List<Message>>(ChatKey(url, topic), [], list => list.Add(message));
}

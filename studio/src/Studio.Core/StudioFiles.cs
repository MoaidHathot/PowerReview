using System.Text.Json.Serialization;
using PowerReviewer.Strategies;

namespace PowerReviewer.Studio;

public sealed record Defaults(string? Workspace = null, string[]? Projects = null, int Concurrency = 2,
    int RefreshMinutes = 5, string? ReviewerConfig = null, string? OpenCodeConfig = null, string[]? Connections = null,
    Dictionary<string, string>? Repositories = null, string? Theme = null, InboxRepositories? InboxRepositories = null,
    int? DiscussionSeconds = null, int? MetadataSeconds = null, CommentLayout? CommentLayout = null, bool? CurrentFileOnly = null,
    bool? ContinuousChanges = null, bool? LocalExperiments = null, InboxView? InboxView = null, CommentSort? CommentSort = null,
    int? QuestionConcurrency = null, Writing? Writing = null, ConversationDefaults? Conversations = null);
public enum CommentLayout { Mixed, Sidebar, Inline, Floating, Markers }
public enum CommentSort { Relevance, Severity, Place, Newest }

/// <summary>How the review lists are arranged. Saved per workspace; studio.json can set the starting point.</summary>
public sealed record InboxView(string Group = "repository", string Sort = "attention", bool Descending = true, string[]? Collapsed = null)
{
    public InboxView Validated() => Group is "none" or "repository" or "author" or "status" &&
        Sort is "attention" or "title" or "author" or "signoff" or "changes" or "updated" or "created" && Collapsed is not { Length: > 200 } ? this :
        throw new ArgumentException("Group by none, repository, author or status. Sort by attention, title, author, signoff, changes, updated or created.");
}
public sealed record Preferences(string[] Projects, int Concurrency, int RefreshMinutes, string[] Connections, string Theme,
    InboxRepositories? InboxRepositories = null, int? DiscussionSeconds = null, int? MetadataSeconds = null, bool? LocalExperiments = null,
    int? QuestionConcurrency = null, Writing? Writing = null, ConversationDefaults? Conversations = null);

/// <summary>How conversations with agents start. What is changed in one of them stays there.</summary>
/// <param name="Layout">Where they open: docked beside the code, floating over it, or expanded over the whole review.</param>
/// <param name="Team">Whoever answers may ask other agents.</param>
/// <param name="Model">The model that answers. Without one, the model of the review profile.</param>
public sealed record ConversationDefaults(string Layout = "docked", bool Team = true, string? Model = null, string? Effort = null)
{
    public ConversationDefaults Validated() => Layout is "docked" or "floating" or "expanded" ? this : throw new ArgumentException("Conversations open docked, floating or expanded.");
}

/// <summary>How Studio helps while somebody writes a comment.</summary>
/// <param name="ApproveOnSave">What you save is ready to submit. Submitting stays a step of its own.</param>
/// <param name="Languages">Languages to check, such as en-US. Without any, the language of Windows and one for each other writing system.</param>
/// <param name="Completion">Offer names from the code, files and labels while typing.</param>
/// <param name="Snippets">Short names for what you write often, each with its text.</param>
/// <param name="Continuation">Ask the model how a sentence could go on whenever its writer pauses. Off, it only happens on request.</param>
/// <param name="Model">The model that rewords, finishes sentences and writes comments from conversations. Without one, the model of the review profile.</param>
public sealed record Writing(bool ApproveOnSave = false, bool Spelling = true, string[]? Languages = null, bool Completion = true,
    Dictionary<string, string>? Snippets = null, bool Continuation = false, string? Model = null, string? Effort = null)
{
    public Writing Validated() => Snippets is not { } snippets || snippets.Count <= 200 && snippets.All(s => s.Key.Trim() is { Length: > 0 and <= 40 } && s.Value is { Length: > 0 and <= 4000 }) ? this :
        throw new ArgumentException("Give each snippet a name of up to 40 characters and a text of up to 4000.");
}

// Studio's inbox is a view over shared PowerReview discovery and saved sessions.
// Keys include the project and organization (or the full Azure Server collection).
public sealed class InboxRepositories
{
    private readonly HashSet<string> _keys = new(StringComparer.OrdinalIgnoreCase);
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string[]? Include { get; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string[]? Exclude { get; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public Dictionary<string,string>? Policies { get; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public bool IncludeUnknown { get; }

    internal static string Normalize(string raw)
    {
        var key = raw?.Trim() ?? "";
        var server = key.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
        var parts = (server ? key[8..] : key).Split('/', StringSplitOptions.TrimEntries);
        if ((server ? parts.Length < 3 : parts.Length != 3) || parts.Any(string.IsNullOrEmpty) ||
            key.IndexOfAny(['\\', '?', '#']) >= 0 || parts.Contains("_git", StringComparer.OrdinalIgnoreCase))
            throw new ArgumentException("Enter inbox repositories as organization/project/repository or https://server/collection/project/repository.");
        return (server ? "https://" : "") + string.Join('/', parts);
    }

    public InboxRepositories(string[]? include = null, string[]? exclude = null, Dictionary<string,string>? policies = null, bool includeUnknown = false)
    {
        if (include != null && exclude != null)
            throw new ArgumentException("Use either include or exclude for inbox_repositories.");
        foreach (var raw in include ?? exclude ?? []) _keys.Add(Normalize(raw));
        if (include != null) Include = [.. _keys];
        else Exclude = [.. _keys];
        IncludeUnknown = includeUnknown;
        if (policies is {Count: > 0})
        {
            Policies = new(StringComparer.OrdinalIgnoreCase);
            foreach (var (key,value) in policies)
                if (value is not ("all" or "hidden" or "direct" or "personal" or "mentions") || !Policies.TryAdd(Normalize(key),value))
                    throw new ArgumentException("Use one inbox policy per repository: all, direct, personal, mentions or hidden.");
        }
    }

    public string Policy(string key) => Policies?.GetValueOrDefault(key) ?? (_keys.Contains(key) == (Include != null) ? "all" : "hidden");
    public bool Shows(string key, bool mentioned, bool direct, string? origin) => Policy(key) switch
    {
        "all" => true,
        "mentions" => mentioned,
        "direct" => mentioned || direct,
        "personal" => mentioned || direct && (origin == "manual" || IncludeUnknown && origin is null or "unknown"),
        _ => false
    };
}

public sealed record OpenTab(string Url, string Title, int? Number = null);
public sealed record Visit(string? Source, int? Iteration, string At, bool Saved = false);
public sealed record Document(string Address, string Path, string Title, string Version, string Updated);
/// <summary>Something said in a conversation, and everything needed to understand later why it was said.</summary>
/// <param name="Speaker">"You", or the name of an agent.</param>
/// <param name="Role">Which agent it is. Names can change.</param>
/// <param name="To">Whom you asked: an agent's role, or auto.</param>
/// <param name="Mode">explore, investigate or challenge.</param>
/// <param name="Shown">What the agent could see, by name.</param>
/// <param name="Reply">The answer whose question to you this answers.</param>
/// <param name="Resolved">What became of an agent's question to you: answered or dismissed.</param>
public sealed record Message(string Id, string Speaker, string Text, DateTimeOffset At, string? Run = null,
    ConversationAnswer? Answer = null, string? Source = null, Trial[]? Trials = null, bool CsharpRequested = false, string? Error = null,
    string? Role = null, string? To = null, string? Mode = null, string[]? Shown = null, Attachment[]? Attachments = null, string? Model = null, string? Effort = null,
    string? Version = null, double? Seconds = null, string? Reply = null, string? Resolved = null);
/// <param name="Id">The hash of its content. The same picture is stored once, however often it is attached.</param>
public sealed record Attachment(string Id, string Name, string Mime, long Size);
/// <param name="Problem">Why the program never answered, or empty when it did. Null in conversations from before this was noted.</param>
public sealed record Trial(string Evidence, string Recipe, bool? Succeeded, string? Problem = null);

public sealed class StudioFiles
{
    // "light" and "dark" stay valid so earlier preferences and studio.json files keep working.
    public static readonly string[] Themes = ["dark", "light", "graphite", "wine"];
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
    public string[] BaseProfiles { get; }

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
        // Old queue entries and checkpoint hashes still refer to the synthetic
        // profiles below. Only real user presets are selectable on new runs.
        BaseProfiles = profiles.Keys.Append(Reviewer.DefaultProfile).Distinct().OrderBy(k=>k!=Reviewer.DefaultProfile).ToArray();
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
        var saved = Read("preferences", new Preferences(Defaults.Projects ?? [], Math.Clamp(Defaults.Concurrency, 1, 12),
            Math.Clamp(Defaults.RefreshMinutes, 0, 1440), Defaults.Connections ?? Reviewer.OpenCodeServers ?? PowerReview.Harness.Sources.OpenCodeSources.Known,
            Defaults.Theme ?? "light"));
        // Preferences written by earlier releases inherit the new setting from studio.json.
        Settings = Effective(saved);
    }

    private Preferences Effective(Preferences value)
    {
        // Preserve explicitly offline workspaces from versions without live polling.
        var discussion = value.DiscussionSeconds ?? Defaults.DiscussionSeconds ?? (value.RefreshMinutes == 0 ? 0 : 60);
        var metadata = value.MetadataSeconds ?? Defaults.MetadataSeconds ?? (value.RefreshMinutes == 0 ? 0 : 180);
        if (discussion != 0 && discussion is < 30 or > 86400 || metadata != 0 && metadata is < 60 or > 86400)
            throw new ArgumentException("Use 0 to disable live checks, or 30–86400 seconds for discussions and 60–86400 for metadata.");
        var questions = value.QuestionConcurrency ?? Defaults.QuestionConcurrency ?? 3;
        if (questions is < 1 or > 8) throw new ArgumentException("Choose 1–8 questions to answer at once.");
        return value with { InboxRepositories = value.InboxRepositories ?? Defaults.InboxRepositories ?? new(),
            DiscussionSeconds = discussion, MetadataSeconds = metadata, QuestionConcurrency = questions, LocalExperiments = value.LocalExperiments ?? Defaults.LocalExperiments ?? true,
            Writing = (value.Writing ?? Defaults.Writing ?? new()).Validated(), Conversations = (value.Conversations ?? Defaults.Conversations ?? new()).Validated() };
    }

    public Preferences Set(Preferences settings, Defaults? defaults = null, SubscriptionChange[]? subscriptions = null)
    {
        if (settings.Concurrency is < 1 or > 12 || settings.RefreshMinutes is < 0 or > 1440 || !Themes.Contains(settings.Theme))
            throw new ArgumentException("Choose 1–12 reviews, 0–1440 minutes and an available appearance.");
        if (settings.Projects.Any(s => !s.Contains('/') || s.EndsWith('/') || s.StartsWith('/')))
            throw new ArgumentException("Enter projects as organization/project or https://server/collection/project.");
        lock (_gate)
        {
            settings = Effective(settings with { InboxRepositories = settings.InboxRepositories ?? Settings.InboxRepositories,
                LocalExperiments = settings.LocalExperiments ?? Settings.LocalExperiments,
                DiscussionSeconds = settings.DiscussionSeconds ?? Settings.DiscussionSeconds,
                MetadataSeconds = settings.MetadataSeconds ?? Settings.MetadataSeconds,
                QuestionConcurrency = settings.QuestionConcurrency ?? Settings.QuestionConcurrency, Writing = settings.Writing ?? Settings.Writing,
                Conversations = settings.Conversations ?? Settings.Conversations });
            var update = subscriptions is { Length: > 0 } ? RepositorySubscriptions.Prepare(Platform, subscriptions) : null;
            if (defaults != null) SaveConfig(defaults with { Projects = settings.Projects, Concurrency = settings.Concurrency,
                RefreshMinutes = settings.RefreshMinutes, Connections = settings.Connections, Theme = settings.Theme,
                InboxRepositories = settings.InboxRepositories, DiscussionSeconds = settings.DiscussionSeconds, MetadataSeconds = settings.MetadataSeconds,
                LocalExperiments = settings.LocalExperiments, QuestionConcurrency = settings.QuestionConcurrency, Writing = settings.Writing,
                Conversations = settings.Conversations, InboxView = InboxView with { Collapsed = null } });
            if (update != null)
            {
                SaveFile(RepositorySubscriptions.Path, update.Original, update.Text);
                Platform.Discovery.Repositories = update.Repositories;
            }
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
        var text = JsonSerializer.Serialize(defaults, new JsonSerializerOptions(ReviewJson.Options)
            { WriteIndented = true, NewLine = "\n", DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull }) + "\n";
        SaveFile(ConfigPath, _initialText, text);
        Defaults = defaults;
        _initialText = text;
    }

    private static void SaveFile(string path, string? original, string text)
    {
        // A dotfile may be linked to a source-controlled copy. Replace the target, keeping the link.
        if (original != null && File.ResolveLinkTarget(path, true) is { } target) path = target.FullName;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, text);
            if ((File.Exists(path) ? File.ReadAllText(path) : null) != original)
                throw new InvalidOperationException($"{Path.GetFileName(path)} was changed outside this workspace. Reopen Studio before saving.");
            if (original == null) File.Move(temp, path);
            else File.Replace(temp, path, null);
        }
        finally { File.Delete(temp); }
    }

    private void ValidateOpenCode(string path)
    {
        // Parsing the definitions does not start any MCP command.
        var sources = (Reviewer with { OpenCodeConfig = path }).Sources();
        try { if (sources.Warning != null) throw new ArgumentException(sources.Warning); }
        finally { sources.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
    }

    private string FilePath(string key) => Path.Combine(DirectoryPath, key + ".json");
    internal void Remove(string key) { lock (_gate) File.Delete(FilePath(key)); }
    public InboxView InboxView
    {
        get
        {
            try { return Read("inbox-view", Defaults.InboxView ?? new()).Validated(); }
            catch (Exception e) when (e is JsonException or ArgumentException) { return new(); }
        }
        set => Write("inbox-view", value.Validated());
    }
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
    private HashSet<string>? _words;
    /// <summary>Words the user has taught Studio. Kept here, not in the dictionary that all programs on this computer share.</summary>
    internal IReadOnlySet<string> Words { get { lock (_gate) return _words ??= new(Read<string[]>("words", []), StringComparer.OrdinalIgnoreCase); } }
    internal string[] Teach(string[] add, string[] remove)
    {
        lock (_gate)
        {
            var words = new HashSet<string>(Words, StringComparer.OrdinalIgnoreCase);
            words.UnionWith(add.Select(w => w.Trim()).Where(w => w.Length is > 1 and <= 80));
            words.ExceptWith(remove);
            if (words.Count > 5000) throw new ArgumentException("Your dictionary is full.");
            string[] sorted = [.. words.Order(StringComparer.CurrentCultureIgnoreCase)];
            if (add.Length + remove.Length > 0) { Write("words", sorted); _words = words; }
            return sorted;
        }
    }
    internal Dictionary<string, Visit> Visits => Read<Dictionary<string, Visit>>("visits", []);
    internal Dictionary<string, Document> Documents => Read<Dictionary<string, Document>>("documents", []);
    private static string LayoutKey(string url) => "layout-" + ReviewJson.Hash(url);
    private string? _lastPanes;
    internal object Layout(string url)
    {
        // Presentation files can be discarded independently of the session. A
        // damaged file must not prevent opening the review or a saved draft.
        Dictionary<string, JsonElement> ReadLayout(string key)
        {
            try { return Read<Dictionary<string, JsonElement>>(key, []); }
            catch (JsonException) { return []; }
        }
        lock (_gate)
        {
            var panes = ReadLayout("review-panes");
            if (Defaults.CommentLayout is { } mode) panes.TryAdd("layout", JsonSerializer.SerializeToElement(mode, ReviewJson.Options));
            if (Defaults.CommentSort is { } order) panes.TryAdd("sort", JsonSerializer.SerializeToElement(order, ReviewJson.Options));
            if (Defaults.CurrentFileOnly is { } scope) panes.TryAdd("fileOnly", JsonSerializer.SerializeToElement(scope));
            if (Defaults.ContinuousChanges is { } flow) panes.TryAdd("continuous", JsonSerializer.SerializeToElement(flow));
            return new { panes, review = ReadLayout(LayoutKey(url)) };
        }
    }
    internal bool Arrange(string url, JsonElement panes, JsonElement review)
    {
        var paneText = panes.GetRawText();
        if (panes.ValueKind != JsonValueKind.Object || review.ValueKind != JsonValueKind.Object ||
            paneText.Length > 4096 || review.GetRawText().Length > 2_000_000)
            throw new ArgumentException("Invalid review layout.");
        lock (_gate)
        {
            if (_lastPanes != paneText)
            {
                Write("review-panes", panes);
                _lastPanes = paneText;
            }
            Write(LayoutKey(url), review);
        }
        return true;
    }
    public void Forget(string url)
    {
        lock (_gate)
        {
            File.Delete(FilePath("notes-" + ReviewJson.Hash(url)));
            File.Delete(FilePath(LayoutKey(url)));
            foreach (var file in Directory.EnumerateFiles(DirectoryPath, ChatPrefix(url) + "*.json")) File.Delete(file);
            if (File.Exists(FilePath("unsent")))
                Change<Dictionary<string, string>>("unsent", [], unsent =>
                { foreach (var key in unsent.Keys.Where(k => k.StartsWith(ChatPrefix(url), StringComparison.Ordinal)).ToArray()) unsent.Remove(key); });
            if (File.Exists(FilePath("conversations")))
                Change<Dictionary<string, Talk>>("conversations", [], talks =>
                {
                    foreach (var key in talks.Where(t => string.Equals(t.Value.Url, url, StringComparison.OrdinalIgnoreCase)).Select(t => t.Key).ToArray()) talks.Remove(key);
                });
        }
    }
    private static string ChatPrefix(string url) => "conversation-" + ReviewJson.Hash(url) + "-";
    internal static string ChatKey(string url, string topic) => ChatPrefix(url) + ReviewJson.Hash(topic);
    public List<Message> Conversation(string url, string topic) => Read<List<Message>>(ChatKey(url, topic), []);
    internal bool HasConversations(string url) => Directory.EnumerateFiles(DirectoryPath, ChatPrefix(url) + "*.json").Any();
    public void Converse(string url, string topic, Action<List<Message>> change) => Change<List<Message>>(ChatKey(url, topic), [], change);

    // Beside its conversation, so both go together.
    private static string MemoryKey(string url, string topic) => ChatKey(url, topic) + "-memory";
    internal string[] Memory(string url, string topic) => Read<string[]>(MemoryKey(url, topic), []);
    internal void Remember(string url, string topic, string[] points)
    {
        if (points.Length > 0) Write(MemoryKey(url, topic), points);
        else Remove(MemoryKey(url, topic));
    }
    /// <summary>What somebody typed and didn't send. It outlives the window.</summary>
    internal string? Unsent(string url, string topic) => Read<Dictionary<string, string>>("unsent", []).GetValueOrDefault(ChatKey(url, topic));
    internal void KeepUnsent(string url, string topic, string text)
    {
        lock (_gate)
        {
            if (string.IsNullOrWhiteSpace(text) && Unsent(url, topic) == null) return;
            Change<Dictionary<string, string>>("unsent", [], unsent =>
            {
                if (string.IsNullOrWhiteSpace(text)) unsent.Remove(ChatKey(url, topic));
                else unsent[ChatKey(url, topic)] = text.Length > 40000 ? text[..40000] : text;
            });
        }
    }
    internal void ForgetConversation(string url, string topic)
    {
        lock (_gate)
        {
            Remove(ChatKey(url, topic));
            Remove(MemoryKey(url, topic));
            KeepUnsent(url, topic, "");
            Change<Dictionary<string, Talk>>("conversations", [], talks => talks.Remove(ChatKey(url, topic)));
        }
    }
    /// <summary>The files of all conversations, for searching in them and for finding what they still use.</summary>
    internal IEnumerable<string> ConversationFiles() => Directory.EnumerateFiles(DirectoryPath, "conversation-*.json");
}

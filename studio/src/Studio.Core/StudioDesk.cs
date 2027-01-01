using System.Collections.Concurrent;
using System.Reflection;
using PowerReview.Core.Auth;
using PowerReview.Core.Models;
using PowerReview.Core.Providers.AzureDevOps;
using PowerReview.Harness.Articles;
using PowerReview.Harness.PullRequests;
using PowerReview.Harness.Sources;
using PowerReviewer.Strategies;

namespace PowerReviewer.Studio;

/// <summary>Local application service. Each call has an explicit subject; there is no
/// global current PR for a worker or an agent to accidentally change.</summary>
public sealed partial class StudioDesk : IAsyncDisposable
{
    public static string Version => typeof(StudioDesk).Assembly.GetName().Version!.ToString(3);
    public static string Build => typeof(StudioDesk).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? Version;
    private readonly StudioFiles _files;
    private readonly SessionStore _sessions;
    private readonly SessionService _drafts;
    private readonly PullRequestModule _pr;
    private readonly InboxService _inbox;
    private readonly ReviewerApi _api;
    private readonly ReviewQueue _queue;
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _opening = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string,(DateTimeOffset Threads,DateTimeOffset Metadata)> _activity = new(StringComparer.OrdinalIgnoreCase);
    private readonly Lock _documents = new();
    private readonly SemaphoreSlim _refresh = new(1);
    private readonly HashSet<string> _newSubscriptions = new(StringComparer.OrdinalIgnoreCase);
    private int _statusOffset;
    private DateTimeOffset _lastDiscovery;
    private InboxItem[] _lastInbox = [];
    private sealed record IterationCount(string? Commit, int Count);
    private ReviewService Reviews => _pr.Reviews;
    private PowerReviewConfig Platform => _files.Platform;
    private Preferences Settings => _files.Settings;
    public string Theme => Settings.Theme;
    private bool Reviewing => _queue.Items.Any(i => i.State == "running");
    public bool Busy => Reviewing || Answering;
    public StudioDesk(StudioFiles files)
    {
        _files = files;
        _dismissed = files.Read<Dictionary<string, Dismissal>>("dismissed", []);
        _sessions = new(Platform);
        _drafts = new(_sessions);
        _pr = new(Platform);
        _inbox = new(new AzureConnections(Platform, new AuthResolver(Platform.Auth)), _sessions, Platform);
        _api = new(Platform, files.Reviewer);
        _queue = new(files, ExecuteAsync);
    }

    private string[] Projects(List<SessionSummary>? sessions = null)
    {
        if (Settings.Projects.Length > 0) return Settings.Projects;
        // Adding a first subscription should keep the projects the workspace was
        // already checking, including those inferred from review sessions.
        var projects = Platform.Providers.AzDo.Profiles.SelectMany(p => p.Projects.Select(x => p.Organization + "/" + x)).ToList();
        if (projects.Count == 0)
            projects.AddRange((sessions ?? _sessions.List()).Where(s => s.ProviderType == ProviderType.AzDo && s.Project.Length > 0)
                .Select(s => s.Organization + "/" + s.Project));
        return projects.Concat(Platform.Discovery.Repositories.Select(r => r.Organization + "/" + r.Project))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private static string RepositoryKey(string organization, string project, string name) => $"{organization.TrimEnd('/')}/{project}/{name}";
    private static string RepositoryKey(InboxItem i) => RepositoryKey(i.Organization, i.Project, i.Repository);
    private static string RepositoryKey(SessionSummary s) => RepositoryKey(s.Organization, s.Project, s.Repository);
    private bool ShowInInbox(InboxItem i) => Settings.InboxRepositories?.Shows(RepositoryKey(i), i.Mentions.Length > 0 || i.Reasons.Contains("mentioned"),
        Direct(i), i.ReviewerOrigin) != false &&
        !_dismissed.ContainsKey(PrKey(i.Organization, i.Id));
    private bool ShowInInbox(SessionSummary s)
    {
        if (_dismissed.ContainsKey(PrKey(s.Organization,s.PrId))) return false;
        var rules = Settings.InboxRepositories;
        var key = RepositoryKey(s);
        if (rules == null || rules.Policy(key) == "all") return true;
        if (rules.Policy(key) == "hidden" || string.IsNullOrEmpty(s.MyId)) return false;
        var assigned = s.Reviewers.Any(r=>string.Equals(r.Id,s.MyId,StringComparison.OrdinalIgnoreCase));
        if (rules.Shows(key,false,assigned,null)) return true;
        return _sessions.Load(s.Id)?.Threads.Items.Any(t => !t.IsDeleted && t.Comments.Any(c => !c.IsDeleted &&
            !string.Equals(c.Author.Id,s.MyId,StringComparison.OrdinalIgnoreCase) && c.MentionedIds?.Contains(s.MyId,StringComparer.OrdinalIgnoreCase) == true)) == true;
    }

    // Preview uses the exact same host-supplied attributes as execution. Never
    // open a remote PR just to paint the review options, or return raw profiles.
    private ResolvedReview Preview(string? url, string? profile, string? previous = null)
    {
        if (url != null && previous != null) return _api.SettingsFor(RunFor(url,previous).Header.Request);
        if (url != null && IsDocument(url)) return _api.ProfileFor(null,profile);
        if (url != null && _files.Reviewer.Bindings is {Length:>0} && UrlParser.Parse(url) != null && Reviews.GetSession(url)?.Session is { } saved)
            return _api.ProfileFor(saved,profile);
        return _files.Reviewer.Layer(new(),profile);
    }

    private object DescribeProfile(ResolvedReview settings, bool article=false)
    {
        var p = ReviewPolicy.Compose(settings.Profile,Platform,_files.Reviewer.Services,article:article,allowLocal:Settings.LocalExperiments!=false);
        var agent = DefaultAgent(p);
        var budget = p.Budget ?? new();
        var experiments = p.Experiments;
        var roles = (experiments?.Roles ?? ["investigator", "verifier", "whole", "ask", "followup"])
            .Where(role => (p.Agents?.GetValueOrDefault(role) ?? agent).Tools is not { } tools || tools.Contains("experiment")).ToArray();
        var checks = roles.Length > 0 ? ChecksOf(p) : [];
        var connections = (p.OpenCodeServers ?? Settings.Connections).Intersect(Settings.Connections).ToArray();
        var talking = ConversationAgents.Invite(p, ownChecks: settings.Profile.Experiments?.Roles == null);
        return new { settings.Name, settings.Rules, agents = (p.Agents ?? []).Keys.ToArray(),
            // Who can test a claim in a conversation. More agents take part in those than in a review.
            talkingRoles = checks.Length == 0 ? [] : (talking.Experiments?.Roles ?? ["ask"]).Where(role => (talking.Agents!.GetValueOrDefault(role) ?? agent).Tools is not { } tools || tools.Contains("experiment")).ToArray(),
            planning = p.Strategy!.Planning, p.Strategy.Depth, p.Strategy.MinimumSeverity, p.Strategy.MinimumConfidence,
            experiments = experiments != null, checks,
            experimentRoles = roles,
            projectTests = !article && experiments?.Recipes?.Count>0, connections,
            agent.Model, agent.Effort, agent.Runtime, budget.Seconds, budget.AgentSeconds, budget.Parallelism,budget.MaxAgents,budget.MaxTools,budget.MaxExperiments,
            automatic = p.Strategy.PlannerSpecialists?.Select(s=>s.Role).ToArray() ?? [],
            required = p.Strategy.Specialists?.Select(s => s.Role).ToArray() ?? [] };
    }

    private async Task<object> InitAsync()
    {
        await using var personal = _files.Reviewer.Sources();
        var profiles = _files.BaseProfiles.Select(name => DescribeProfile(Preview(null,name))).ToArray();
        return new { _files.Workspace, settings = Settings, workspaces = ConfigLoader.Workspaces(Platform), _files.InboxView,
            tabs = _files.Read<OpenTab[]>("tabs", []),
            subscriptions = Platform.Discovery.Repositories.Select(RepositorySubscriptions.Describe).ToArray(),
            subscriptionFile = RepositorySubscriptions.Path,
            projects = Projects(), _files.ConfigPath, _files.OpenCodeFile, _files.Reviewer.DefaultProfile,
            agents = ConversationAgents.All.Select(a => new { a.Role, a.Name, a.Good }),
            spellingLanguages = Spelling.Languages, spellingActive = Spelling.Active(Settings.Writing?.Languages), defaults = _files.Defaults, profiles, hasBindings = _files.Reviewer.Bindings is {Length:>0}, sources = personal.Connections, connectionWarning = personal.Warning, Version, Build };
    }

    private async Task<object> InboxAsync(bool refresh, bool automatic, CancellationToken ct)
    {
        await _refresh.WaitAsync(ct);
        try
        {
            var items = new List<InboxItem>();
            var removed = new List<DiscoveryEvent>();
            var warnings = new List<string>();
            using var background = AzureTraffic.DiscoveryScope();
            if (automatic && (Reviewing || DateTimeOffset.UtcNow - _lastDiscovery < TimeSpan.FromMinutes(1))) refresh = false;
            if (refresh && AzureTraffic.Snapshot().PausedUntil is { } until)
            {
                warnings.Add($"Azure DevOps is limiting requests. Showing cached results; background reads paused until {until.LocalDateTime:T}.");
                refresh = false;
            }
            if (refresh) _lastDiscovery = DateTimeOffset.UtcNow;
            var sessions = _sessions.List();
            var scopes = Projects(sessions);
            async Task Load(string? org, string? project)
            {
                try
                {
                    var preferred = refresh && _newSubscriptions.Count > 0 ? Platform.Discovery.Repositories.FirstOrDefault(r =>
                        string.Equals(r.Organization, org, StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(r.Project, project, StringComparison.OrdinalIgnoreCase) && _newSubscriptions.Contains(r.Key)) : null;
                    var data = await _inbox.DiscoverAsync(new(org, project, Refresh: refresh ? "adaptive" : "cached",
                        HintPrs: refresh ? DismissalHints(org, project) : null, Paced: true) { PreferredRepository = preferred?.Repository }, ct);
                    if (preferred != null) _newSubscriptions.Remove(preferred.Key);
                    items.AddRange(data.Items);
                    removed.AddRange(data.Events.Where(e => e.Type == "no_longer_eligible"));
                    warnings.AddRange(data.Warnings);
                }
                catch (Exception ex) when (!ct.IsCancellationRequested) { warnings.Add(ex.Message); }
            }
            if (scopes.Length == 0 && (!refresh || Platform.Providers.AzDo.Profiles.Count != 0)) await Load(null, null);
            foreach (var scope in scopes)
            {
                int split = scope.LastIndexOf('/');
                if (split > 0) await Load(scope[..split], scope[(split + 1)..]);
            }
            // Cached results can outlive a subscription for several paced refreshes.
            // Keep assignments, mentions and the normal saved-session fallback.
            var subscribed = Platform.Discovery.Repositories.Where(r => r.Enabled && r.Scope == "all")
                .Select(r => r.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
            items.RemoveAll(i => i.Reasons is ["repository"] && !subscribed.Contains(RepositoryKey(i)));
            // A former assignment vanishing from the active feed is not evidence
            // of a merge. Check tracked PRs with the provider, keeping failed reads unknown.
            // Azure accepts both dev.azure.com and visualstudio.com links; use the
            // same session key for discussion, queue and unread state across both.
            var known = sessions.Where(s => s.ProviderType == ProviderType.AzDo)
                .GroupBy(s => (s.Organization.ToUpperInvariant(), s.PrId)).ToDictionary(g => g.Key, g => g.First());
            items = WithLatestStates(items.Select(i => known.TryGetValue((i.Organization.ToUpperInvariant(), i.Id), out var saved)
                ? i with { Url = saved.PrUrl } : i).DistinctBy(i => i.Url, StringComparer.OrdinalIgnoreCase).ToList());
            CheckDismissals(items, removed, sessions);
            var states = _files.Read<Dictionary<string, string>>("remote-status", []);
            if (refresh && AzureTraffic.Snapshot().PausedUntil == null)
            {
                var open = items.Select(i => i.Url).ToHashSet(StringComparer.OrdinalIgnoreCase);
                foreach (var url in open) states.Remove(url);
                // Discovery identifies candidate activity; PowerReview owns durable
                // reply classification. Update only sessions with new activity.
                var changes = items.Where(i => !i.Stale && ShowInInbox(i) && known.TryGetValue((i.Organization.ToUpperInvariant(), i.Id), out var saved) &&
                    (i.Commit != null && saved.Source != i.Commit || DateTimeOffset.TryParse(i.LatestActivity, out var latest) &&
                     (!DateTimeOffset.TryParse(saved.SyncedAt, out var updated) || latest > updated))).Take(2).ToList();
                await Parallel.ForEachAsync(changes, new ParallelOptions { MaxDegreeOfParallelism = 1, CancellationToken = ct }, async (item, token) =>
                {
                    var gate = _opening.GetOrAdd(item.Url, _ => new(1));
                    await gate.WaitAsync(token);
                    try
                    {
                        if (!ShowInInbox(item)) return;
                        using var reader = new PullRequestModule(Platform);
                        var sync = await reader.Reviews.SyncAsync(item.Url, token);
                        if (sync.Warning != null) lock (warnings) warnings.Add($"#{item.Id}: {sync.Warning}");
                    }
                    catch (Exception e) when (!token.IsCancellationRequested) { lock (warnings) warnings.Add($"#{item.Id}: {e.Message}"); }
                    finally { gate.Release(); }
                });
                if (changes.Count > 0) sessions = _sessions.List();
                var candidates = sessions.Where(s => s.ProviderType == ProviderType.AzDo && s.PrStatus == PullRequestStatus.Active &&
                    ShowInInbox(s) && !open.Contains(s.PrUrl) && states.GetValueOrDefault(s.PrUrl) is not ("completed" or "abandoned") &&
                    (scopes.Length == 0 || scopes.Contains($"{s.Organization}/{s.Project}", StringComparer.OrdinalIgnoreCase)))
                    .OrderByDescending(s => s.UpdatedAt).ToArray();
                if (_statusOffset >= candidates.Length) _statusOffset = 0;
                var missing = candidates.Skip(_statusOffset).Take(2).ToArray();
                _statusOffset += missing.Length;
                await Parallel.ForEachAsync(missing, new ParallelOptions { MaxDegreeOfParallelism = 3, CancellationToken = ct }, async (s, token) =>
                {
                    try
                    {
                        if (!ShowInInbox(s)) return;
                        var resolved = await _inbox.ResolveByIdAsync(s.Organization, s.PrId, token);
                        lock (states) states[s.PrUrl] = resolved.Status;
                    }
                    catch (Exception) when (!token.IsCancellationRequested) { /* Show the saved status until the next observation. */ }
                });
                _files.Write("remote-status", states);
            }
            // Keep the full choice of repositories even in include-only mode. Discovery's
            // cache is shared with other clients; the filter belongs to Studio alone.
            var availableRepositories = items.Select(RepositoryKey)
                .Concat(sessions.Where(s => s.ProviderType == ProviderType.AzDo).Select(RepositoryKey))
                .Concat(Platform.Discovery.Repositories.Select(r => RepositoryKey(r.Organization, r.Project, r.Repository)))
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            var visible = items.Where(ShowInInbox).ToArray();
            // Prefer discovery's assignment evidence over an older saved session.
            var discovered = items.Select(i=>PrKey(i.Organization,i.Id)).ToHashSet();
            var eligibleSessions = sessions.Where(s=>s.ProviderType==ProviderType.AzDo && !discovered.Contains(PrKey(s.Organization,s.PrId)) && ShowInInbox(s))
                .Select(s=>s.PrUrl).ToArray();
            _lastInbox = visible;
            var counts = _files.Read<Dictionary<string, IterationCount>>("iteration-counts", []);
            var iterations = visible.Where(i => counts.TryGetValue(i.Url, out var count) && count.Commit == i.Commit)
                .ToDictionary(i => i.Url, i => counts[i.Url].Count);
            // My pull requests still needs authored items. History and Saved need every session.
            items.RemoveAll(i => !ShowInInbox(i) && !i.Reasons.Any(r => r is "mine" or "author" or "authored"));
            return new { items, sessions, eligibleSessions, availableRepositories, dismissed = _dismissed.Values, changes = InboxChanges(sessions),
                visits = _files.Visits, documents = _files.Documents.Values, states, iterations,
                traffic = AzureTraffic.Snapshot(), refreshed = refresh, warnings = warnings.Distinct().ToArray() };
        }
        finally { _refresh.Release(); }
    }

    // Enrich an already visible inbox in the background. Never open a session or
    // force a full refresh for each card. Reuse counts while the PR tip matches.
    private async Task<object> InboxIterationsAsync(CancellationToken ct)
    {
        // A settings save may race an in-flight inbox or iteration refresh.
        using var background = AzureTraffic.DiscoveryScope();
        var inbox = _lastInbox.Where(ShowInInbox).ToArray();
        var counts = _files.Read<Dictionary<string, IterationCount>>("iteration-counts", []);
        var needed = inbox.Where(i => !i.Stale && i.Commit != null && (!counts.TryGetValue(i.Url, out var count) || count.Commit != i.Commit)).Take(4).ToList();
        var connections = new AzureConnections(Platform, new AuthResolver(Platform.Auth));
        foreach (var group in needed.GroupBy(i => i.Organization))
        {
            string auth;
            try { auth = await connections.AuthenticateAsync(group.Key, ct); }
            catch (Exception) when (!ct.IsCancellationRequested) { continue; }
            await Parallel.ForEachAsync(group, new ParallelOptions { MaxDegreeOfParallelism = 2, CancellationToken = ct }, async (pr, token) =>
            {
                try
                {
                    if (!ShowInInbox(pr)) return;
                    var azure = connections.Connect(pr.Organization, pr.Project, pr.Repository, auth);
                    var history = await azure.IterationsAsync(pr.Id, token);
                    if (history.Count > 0 && (pr.Commit == null || history[^1].SourceCommit == pr.Commit))
                        lock(counts) counts[pr.Url] = new(pr.Commit, history.Count);
                }
                catch (Exception) when (!token.IsCancellationRequested) { /* Leave the count unknown; retry next refresh. */ }
            });
        }
        if (needed.Count > 0) _files.Write("iteration-counts", counts);
        return inbox.Where(i => ShowInInbox(i) && counts.TryGetValue(i.Url, out var n) && n.Commit == i.Commit)
            .ToDictionary(i => i.Url, i => counts[i.Url].Count);
    }

    private async Task<string> ResolveAsync(string reference, string? organization, CancellationToken ct)
    {
        string value = reference.Trim().TrimStart('#');
        if (int.TryParse(value, out var id))
        {
            if (id < 1) throw new ArgumentException("Choose a positive PR number.");
            var candidates = _sessions.List().Where(s => s.ProviderType == ProviderType.AzDo && s.PrId == id &&
                (organization == null || string.Equals(s.Organization, organization, StringComparison.OrdinalIgnoreCase))).ToArray();
            if (candidates.Length == 1) return candidates[0].PrUrl;
            var orgs = Projects().Select(p => p[..p.LastIndexOf('/')]).Concat(Platform.Providers.AzDo.Profiles.Select(p => p.Organization)).Distinct().ToArray();
            var org = organization ?? (orgs.Length == 1 ? orgs[0] : throw new ArgumentException("Select an Azure organization for this ID."));
            return (await _inbox.ResolveByIdAsync(org, id, ct)).Url;
        }
        if (value.StartsWith("doc:", StringComparison.Ordinal)) return DocumentFor(value).Address;
        var parsed = UrlParser.Parse(value);
        if (parsed?.ProviderType == ProviderType.Local) return Reviews.Session(value).PullRequest.Url;
        if (parsed?.ProviderType != ProviderType.AzDo || parsed.PrId < 1) throw new ArgumentException("Enter an Azure Repos PR URL or PR number.");
        var saved = _sessions.List().FirstOrDefault(s => s.ProviderType == ProviderType.AzDo && s.PrId == parsed.PrId &&
            string.Equals(s.Organization, parsed.Organization, StringComparison.OrdinalIgnoreCase));
        if (saved != null) return saved.PrUrl;
        var profile = new AzureConnections(Platform, new AuthResolver(Platform.Auth)).Resolve(parsed.Organization);
        return $"{profile.Collection}/{Uri.EscapeDataString(parsed.Project)}/_git/{Uri.EscapeDataString(parsed.Repository)}/pullrequest/{parsed.PrId}";
    }

    private static bool SameSubject(string a, string b)
    {
        if (string.Equals(a, b, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)) return true;
        var x = UrlParser.Parse(a);
        var y = UrlParser.Parse(b);
        return x?.ProviderType == ProviderType.AzDo && y?.ProviderType == ProviderType.AzDo && x.PrId == y.PrId &&
            string.Equals(x.Organization, y.Organization, StringComparison.OrdinalIgnoreCase);
    }

    private async Task<string> EnsureAsync(string url, bool refresh, CancellationToken ct)
    {
        var gate = _opening.GetOrAdd(url, _ => new(1));
        await gate.WaitAsync(ct);
        try
        {
            if (url.StartsWith("doc:", StringComparison.Ordinal)) return DocumentFor(url).Address;
            if (Reviews.GetSession(url)?.Session is { } saved)
            {
                if (refresh) await Reviews.RefreshAsync(saved.PullRequest.Url, ct);
                return saved.PullRequest.Url;
            }
            string? repo = null;
            if (UrlParser.DetectProvider(url) == ProviderType.AzDo)
                repo = await Reviews.DiscoverRepositoryAsync(url, Environment.CurrentDirectory, ct);
            var opened = await Reviews.OpenAsync(url, repo, ct: ct);
            return opened.Session.PullRequest.Url;
        }
        finally { gate.Release(); }
    }

    private Document DocumentFor(string address) => _files.Documents.GetValueOrDefault(address) ?? throw new ArgumentException("Open this document first.");
    private static string NoteKey(string url) => "notes-" + ReviewJson.Hash(url);
    private static bool IsDocument(string url) => url.StartsWith("doc:", StringComparison.Ordinal);
    private static string DocumentAddress(string path) => "doc:" + ReviewJson.Hash(OperatingSystem.IsWindows() ? path.ToLowerInvariant() : path);
    private async Task<Document> RegisterDocumentAsync(string file, CancellationToken ct)
    {
        var path = Path.GetFullPath(file);
        var captured = await new ArticleModule().CaptureAsync(new("article", path), ct);
        var id = DocumentAddress(path);
        var doc = new Document(id, path, Path.GetFileName(path), captured.Version, DateTimeOffset.UtcNow.ToString("O"));
        _files.Change<Dictionary<string, Document>>("documents", [], docs => docs[id] = doc);
        return doc;
    }

    private ReviewSession Session(string url)
    {
        if (!IsDocument(url)) return Reviews.Session(url);
        var doc = DocumentFor(url);
        var session = _files.Read(NoteKey(url), new ReviewSession { Id = doc.Address, Workspace = _files.Workspace,
            Provider = new() { Type = ProviderType.Local, Repository = "Local documents" },
            PullRequest = new() { Url = url, Title = doc.Title, CreatedAt = doc.Updated },
            Files = [new() { Path = doc.Title, ChangeType = ChangeType.Add }] });
        session.Iteration.SourceCommit = doc.Version;
        foreach (var note in session.DraftOperations.Values) note.Outdated = note.ReviewedCommit != doc.Version;
        return session;
    }

    // Local attention is narrower than publication's exact comparison check.
    // A push touching another file must not wake a reviewed discussion. Never
    // persist bodies or names in layout preferences, only the opaque stamp.
    private static Dictionary<string,string>? AttentionVersions(ReviewSession session)
    {
        if (session.Provider.Type != ProviderType.AzDo) return null;
        var versions = new Dictionary<string,string>();
        var files = session.Files.DistinctBy(f=>f.Path).ToDictionary(f=>f.Path);
        string? Revision(string? path) => path != null && files.TryGetValue(path,out var file) &&
            !string.IsNullOrEmpty(file.ObjectId) ? file.ObjectId : session.Iteration.SourceCommit;
        foreach (var thread in session.Threads.Items.Where(t=>!t.IsDeleted))
            versions[$"thread:{thread.Id}"] = ReviewJson.Hash(new {
                owner = session.LocalIdentity?.Id, thread.Id, thread.Status, thread.FilePath, code = Revision(thread.FilePath),
                messages = thread.Comments.Where(m=>!m.IsDeleted).Select(m=>new {m.Id,m.ParentCommentId,author=m.Author.Id, m.Body,m.UpdatedAt})
            });
        foreach (var (id,d) in session.DraftOperations.Where(pair=>pair.Value.Status!=DraftStatus.Submitted))
            versions[id] = ReviewJson.Hash(new { id, d.Status, d.Outdated, d.UpdatedAt, d.Body, d.FilePath, d.LineStart, d.LineEnd,
                thread = d.ThreadId == null ? null : versions.GetValueOrDefault($"thread:{d.ThreadId}"),
                code = d.ThreadId == null ? Revision(d.FilePath) : null });
        return versions;
    }

    private object View(string url, bool visit, string? warning = null, bool layout = false)
    {
        var s = Session(url);
        // Observe before recording the visit: a first baseline dates back to the previous one.
        var changes = Summary(IsDocument(url) ? null : Observe(s), true);
        if (visit) _files.Change<Dictionary<string, Visit>>("visits", [], visits => visits[url] = new(s.Iteration.SourceCommit,
            s.Iteration.Id, DateTimeOffset.UtcNow.ToString("O"), visits.GetValueOrDefault(url)?.Saved ?? false));
        return new { session = s, document = IsDocument(url), capabilities = IsDocument(url) ? null : ReviewService.Capabilities(s), changes,
            threadVersions = s.Threads.Items.Where(t=>!t.IsDeleted).ToDictionary(t=>t.Id,t=>SessionService.DiscussionVersion(s,t)),
            attentionVersions = AttentionVersions(s),
            layout = visit || layout || warning != null ? _files.Layout(url) : null,
            warning, comparison = ReviewService.ComparisonId(s), saved = _files.Visits.GetValueOrDefault(url)?.Saved == true };
    }

    private async Task<object> ActivityAsync(string url, CancellationToken ct)
    {
        var gate = _opening.GetOrAdd(url, _ => new(1));
        if (!await gate.WaitAsync(0,ct)) return new { skipped = true };
        try
        {
            var now = DateTimeOffset.UtcNow;
            var last = _activity.GetValueOrDefault(url);
            DateTimeOffset Next() => new[] {
                Settings.DiscussionSeconds is > 0 and var d ? last.Threads.AddSeconds(d) : DateTimeOffset.MaxValue,
                Settings.MetadataSeconds is > 0 and var m ? last.Metadata.AddSeconds(m) : DateTimeOffset.MaxValue
            }.Min();
            var threads = Settings.DiscussionSeconds is > 0 && (now - last.Threads).TotalSeconds >= Settings.DiscussionSeconds;
            var metadata = Settings.MetadataSeconds is > 0 && (now - last.Metadata).TotalSeconds >= Settings.MetadataSeconds;
            if (!threads && !metadata) return new { skipped = true, nextCheck = Next() };
            if (AzureTraffic.Snapshot().PausedUntil is { } pause) return new { pausedUntil = pause };
            using var background = AzureTraffic.DiscoveryScope();
            _activity[url] = last = (threads ? now : last.Threads, metadata ? now : last.Metadata);
            try
            {
                var activity = await Reviews.CheckActivityAsync(url,threads,metadata,ct);
                return new { activity, threads, metadata, nextCheck = Next(), view = activity.Changed ? View(url,false) : null,
                    pausedUntil = AzureTraffic.Snapshot().PausedUntil };
            }
            catch (HttpRequestException) when (AzureTraffic.Snapshot().PausedUntil != null)
            { return new { pausedUntil = AzureTraffic.Snapshot().PausedUntil }; }
        }
        finally { gate.Release(); }
    }

    private async Task<object> OpenViewAsync(string url, bool refresh, CancellationToken ct)
    {
        if (IsDocument(url))
        {
            await RegisterDocumentAsync(DocumentFor(url).Path, ct);
            return View(url, true);
        }
        var existing = Reviews.GetSession(url)?.Session;
        var auto = existing is { LocalReview: null } && (Settings.DiscussionSeconds > 0 || Settings.MetadataSeconds > 0);
        try
        {
            var address = await EnsureAsync(url, refresh || auto, ct);
            string? warning = null;
            if (UrlParser.DetectProvider(address) == ProviderType.AzDo && (refresh || auto || existing == null))
            {
                var current = Session(address);
                if (current.Threads.SyncedAt == null || existing != null && current.Threads.SyncedAt == existing.Threads.SyncedAt)
                    warning = "Showing cached discussions. Refresh PR to retry the Azure update.";
                else _activity[address] = (DateTimeOffset.UtcNow,DateTimeOffset.UtcNow);
            }
            return View(address,true,warning);
        }
        catch (Exception ex) when (auto && !refresh && !ct.IsCancellationRequested && ex is not OutOfMemoryException)
        {
            return View(existing!.PullRequest.Url, false, "Showing saved version. Refresh failed: " + ex.Message);
        }
    }

    private async Task<object> DiffAsync(string url, string file, int? from, int? to, CancellationToken ct)
    {
        if (!IsDocument(url)) return await Reviews.GetDiffViewAsync(url, file, from: from, to: to, ct: ct);
        var doc = DocumentFor(url);
        if (new FileInfo(doc.Path).Length > 4_000_000) throw new InvalidDataException("Document is too large.");
        var text = await File.ReadAllTextAsync(doc.Path, ct);
        if (ReviewJson.Hash(text) != doc.Version) throw new InvalidOperationException("The file changed. Refresh before reviewing.");
        return new DiffView(new(doc.Title, "", "", true, false), new(doc.Title, doc.Version, text, false, false), doc.Title, null, null);
    }

    private async Task<object> DiscardAsync(string url, long? expected, CancellationToken ct)
    {
        var gate = _opening.GetOrAdd(url, _ => new(1));
        await gate.WaitAsync(ct);
        try
        {
            if (_queue.Items.Any(i => SameSubject(i.Assignment.Address, url) && i.State is "queued" or "running") ||
                StoredReviews().Any(r => SameSubject(r.Address, url) && r.Run.Running) || Discussing(url))
                throw new InvalidOperationException("Finish or cancel the active review or question before discarding it.");
            var s = Session(url);
            if (expected != null && expected != s.Revision) throw new InvalidOperationException("Session changed. Refresh before discarding it.");
            if (s.DraftOperations.Values.Any(op => op.SubmissionInProgress) || s.FixWorktree != null)
                throw new InvalidOperationException("Resolve the active submission or fix worktree before discarding this session.");
            if (IsDocument(url)) _files.Change<Dictionary<string, Document>>("documents", [], docs => docs.Remove(url));
            else
            {
                using var submit = _sessions.AcquireLock(s.Id + ".submit");
                await Reviews.CloseAsync(url, ct);
                using var guard = _sessions.AcquireLock(s.Id);
                var live = _sessions.Load(s.Id) ?? throw new InvalidOperationException("Session was already discarded.");
                if (ReviewJson.Write(live.DraftOperations) != ReviewJson.Write(s.DraftOperations) || live.FixWorktree != null)
                    throw new InvalidOperationException("Drafts changed during cleanup. Check the session before discarding it.");
                _sessions.Delete(s.Id);
            }
            _files.Forget(url);
            ForgetChanges(s);
            _files.Change<Dictionary<string, Visit>>("visits", [], visits => visits.Remove(url));
            return new { discarded = true };
        }
        finally { gate.Release(); }
    }

    public async ValueTask DisposeAsync()
    {
        await StopQuestionsAsync();
        await StopWritingAsync();
        await _queue.DisposeAsync();
        _pr.Dispose();
    }
}

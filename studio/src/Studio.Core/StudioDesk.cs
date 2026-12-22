using System.Collections.Concurrent;
using PowerReview.Core.Auth;
using PowerReview.Core.Models;
using PowerReview.Harness.Articles;
using PowerReview.Harness.PullRequests;
using PowerReview.Harness.Sources;
using PowerReviewer.Strategies;

namespace PowerReviewer.Studio;

/// <summary>Local application service. Each call has an explicit subject; there is no
/// global current PR for a worker or an agent to accidentally change.</summary>
public sealed partial class StudioDesk : IAsyncDisposable
{
    private readonly StudioFiles _files;
    private readonly SessionStore _sessions;
    private readonly SessionService _drafts;
    private readonly PullRequestModule _pr;
    private readonly InboxService _inbox;
    private readonly ReviewerApi _api;
    private readonly ReviewQueue _queue;
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _opening = [];
    private readonly ConcurrentDictionary<string, CancellationTokenSource> _turns = [];
    private readonly Lock _documents = new();
    private readonly SemaphoreSlim _refresh = new(1);
    private ReviewService Reviews => _pr.Reviews;
    private PowerReviewConfig Platform => _files.Platform;
    private Preferences Settings => _files.Settings;
    public bool Busy => _queue.Items.Any(i => i.State == "running") || !_turns.IsEmpty;
    public StudioDesk(StudioFiles files)
    {
        _files = files;
        _sessions = new(Platform);
        _drafts = new(_sessions);
        _pr = new(Platform);
        _inbox = new(new AzureConnections(Platform, new AuthResolver(Platform.Auth)), _sessions, Platform);
        _api = new(Platform, files.Reviewer);
        _queue = new(files, ExecuteAsync);
    }

    private string[] Projects()
    {
        if (Settings.Projects.Length > 0) return Settings.Projects;
        var explicitScopes = Platform.Providers.AzDo.Profiles.SelectMany(p => p.Projects.Select(x => p.Organization + "/" + x))
            .Concat(Platform.Discovery.Repositories.Select(r => r.Organization + "/" + r.Project)).Distinct().ToArray();
        if (explicitScopes.Length > 0) return explicitScopes;
        return _sessions.List().Where(s => s.ProviderType == ProviderType.AzDo && s.Project.Length > 0)
            .Select(s => s.Organization + "/" + s.Project).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private async Task<object> InitAsync()
    {
        await using var personal = _files.Reviewer.Sources();
        var profiles = (_files.Reviewer.Profiles ?? []).Keys.Append("default").Distinct().Select(name =>
        {
            var p = _files.Reviewer.Profiles?.GetValueOrDefault(name);
            return new { name, agents = (p?.Agents ?? []).Keys.ToArray(), planning = p?.Strategy?.Planning, experiments = p?.Experiments != null };
        });
        return new { _files.Workspace, settings = Settings, workspaces = ConfigLoader.Workspaces(Platform),
            projects = Projects(), _files.ConfigPath, _files.OpenCodeFile, _files.Reviewer.DefaultProfile,
            profiles, sources = personal.Connections, version = "0.1" };
    }

    private async Task<object> InboxAsync(bool refresh, CancellationToken ct)
    {
        await _refresh.WaitAsync(ct);
        try
        {
            var items = new List<InboxItem>();
            var warnings = new List<string>();
            var sessions = _sessions.List();
            var scopes = Projects();
            async Task Load(string? org, string? project)
            {
                try
                {
                    var data = await _inbox.DiscoverAsync(new(org, project, Refresh: refresh ? "adaptive" : "cached"), ct);
                    items.AddRange(data.Items);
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
            // A former assignment vanishing from the active feed is not evidence
            // of a merge. Check tracked PRs with the provider, keeping failed reads unknown.
            var states = _files.Read<Dictionary<string, string>>("remote-status", []);
            if (refresh)
            {
                var open = items.Select(i => i.Url).ToHashSet(StringComparer.OrdinalIgnoreCase);
                foreach (var url in open) states.Remove(url);
                // Discovery identifies candidate activity; PowerReview owns durable
                // reply classification. Update only sessions with new activity.
                var known = sessions.ToDictionary(s => s.PrUrl, StringComparer.OrdinalIgnoreCase);
                var changes = items.Where(i => !i.Stale && known.TryGetValue(i.Url, out var saved) &&
                    (saved.Source != i.Commit || DateTimeOffset.TryParse(i.LatestActivity, out var latest) &&
                     DateTimeOffset.TryParse(saved.UpdatedAt, out var updated) && latest > updated)).Take(24).ToList();
                await Parallel.ForEachAsync(changes, new ParallelOptions { MaxDegreeOfParallelism = 3, CancellationToken = ct }, async (item, token) =>
                {
                    try
                    {
                        using var reader = new PullRequestModule(Platform);
                        await reader.Reviews.SyncAsync(item.Url, token);
                    }
                    catch (Exception e) when (!token.IsCancellationRequested) { lock (warnings) warnings.Add($"#{item.Id}: {e.Message}"); }
                });
                if (changes.Count > 0) sessions = _sessions.List();
                var missing = sessions.Where(s => s.ProviderType == ProviderType.AzDo && s.PrStatus == PullRequestStatus.Active &&
                    !open.Contains(s.PrUrl) && states.GetValueOrDefault(s.PrUrl) != "completed" &&
                    (scopes.Length == 0 || scopes.Contains($"{s.Organization}/{s.Project}", StringComparer.OrdinalIgnoreCase)))
                    .OrderByDescending(s => s.UpdatedAt).Take(20).ToArray();
                await Parallel.ForEachAsync(missing, new ParallelOptions { MaxDegreeOfParallelism = 3, CancellationToken = ct }, async (s, token) =>
                {
                    try
                    {
                        var resolved = await _inbox.ResolveByIdAsync(s.Organization, s.PrId, token);
                        lock (states) states[s.PrUrl] = resolved.Status;
                    }
                    catch (Exception) when (!token.IsCancellationRequested) { /* Show the saved status until the next observation. */ }
                });
                _files.Write("remote-status", states);
            }
            return new { items, sessions, visits = _files.Visits, documents = _files.Documents.Values, states,
                refreshed = refresh, warnings = warnings.Distinct().ToArray() };
        }
        finally { _refresh.Release(); }
    }

    private async Task<string> ResolveAsync(string reference, string? organization, CancellationToken ct)
    {
        string value = reference.Trim().TrimStart('#');
        if (int.TryParse(value, out var id))
        {
            var candidates = _sessions.List().Where(s => s.PrId == id && (organization == null || s.Organization == organization)).ToArray();
            if (candidates.Length == 1) return candidates[0].PrUrl;
            var orgs = Projects().Select(p => p[..p.LastIndexOf('/')]).Concat(Platform.Providers.AzDo.Profiles.Select(p => p.Organization)).Distinct().ToArray();
            var org = organization ?? (orgs.Length == 1 ? orgs[0] : throw new ArgumentException("Select an Azure organization for this ID."));
            return (await _inbox.ResolveByIdAsync(org, id, ct)).Url;
        }
        if (value.StartsWith("doc:", StringComparison.Ordinal)) return DocumentFor(value).Address;
        if (UrlParser.Parse(value) == null) throw new ArgumentException("Enter an Azure Repos PR URL or PR number.");
        return value;
    }

    private async Task<string> EnsureAsync(string url, bool refresh, CancellationToken ct)
    {
        var gate = _opening.GetOrAdd(url, _ => new(1));
        await gate.WaitAsync(ct);
        try
        {
            if (url.StartsWith("doc:", StringComparison.Ordinal)) return DocumentFor(url).Address;
            if (!refresh && _sessions.List().Any(s => s.PrUrl == url)) return url;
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
    private async Task<Document> RegisterDocumentAsync(string file, CancellationToken ct)
    {
        var path = Path.GetFullPath(file);
        var captured = await new ArticleModule().CaptureAsync(new("article", path), ct);
        var id = "doc:" + ReviewJson.Hash(OperatingSystem.IsWindows() ? path.ToLowerInvariant() : path);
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

    private object View(string url, bool visit)
    {
        var s = Session(url);
        if (visit) _files.Change<Dictionary<string, Visit>>("visits", [], visits => visits[url] = new(s.Iteration.SourceCommit,
            s.Iteration.Id, DateTimeOffset.UtcNow.ToString("O"), visits.GetValueOrDefault(url)?.Saved ?? false));
        return new { session = s, document = IsDocument(url), capabilities = IsDocument(url) ? null : ReviewService.Capabilities(s),
            comparison = ReviewService.ComparisonId(s), saved = _files.Visits.GetValueOrDefault(url)?.Saved == true };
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

    private async Task<object> DiscardAsync(string url, CancellationToken ct)
    {
        if (_queue.Items.Any(i => i.Assignment.Address == url && i.State is "queued" or "running"))
            throw new InvalidOperationException("Cancel the queued review before discarding it.");
        if (IsDocument(url))
        {
            _files.Change<Dictionary<string, Document>>("documents", [], docs => docs.Remove(url));
            _files.ForgetNotes(url);
        }
        else
        {
            var s = Reviews.Session(url);
            await Reviews.CloseAsync(url, ct);
            using var guard = _sessions.AcquireLock(s.Id);
            _sessions.Delete(s.Id);
        }
        _files.Change<Dictionary<string, Visit>>("visits", [], visits => visits.Remove(url));
        return new { discarded = true };
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var entry in _turns.Values) await entry.CancelAsync();
        await _queue.DisposeAsync();
        _pr.Dispose();
    }
}

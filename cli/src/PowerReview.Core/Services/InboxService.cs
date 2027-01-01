using System.Collections.Concurrent;
using System.Net;
using PowerReview.Core.Configuration;
using PowerReview.Core.Models;
using PowerReview.Core.Providers.AzureDevOps;
using PowerReview.Core.Store;
using Pr = PowerReview.Core.Providers.AzureDevOps.AzDoApiModels.PullRequestResponse;

namespace PowerReview.Core.Services;

/// <summary>Read-only Azure discovery. Never opens a review session or creates a checkout.</summary>
public sealed partial class InboxService(AzureConnections connections, SessionStore store, PowerReviewConfig config, TimeProvider? clock = null)
{
    private readonly DiscoveryStore _cache = new(config);
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;

    /// <summary>Resolve a PR even if it is outside the current inbox or already completed.</summary>
    public async Task<(string Url, string Status)> ResolveByIdAsync(string organization, int id, CancellationToken ct = default)
    {
        if (id < 1) throw new ArgumentOutOfRangeException(nameof(id));
        var profile = connections.Resolve(organization);
        var client = connections.Connect(organization, "", "", await connections.AuthenticateAsync(organization, ct));
        var pr = await client.ByIdAsync(id, ct);
        var project = pr.Repository?.Project?.Name;
        var repo = pr.Repository?.Name;
        if (pr.PullRequestId != id || string.IsNullOrWhiteSpace(project) || string.IsNullOrWhiteSpace(repo))
            throw new ReviewServiceException("Azure did not return a unique project and repository for this PR.");
        return ($"{profile.Collection}/{Uri.EscapeDataString(project)}/_git/{Uri.EscapeDataString(repo)}/pullrequest/{id}", pr.Status ?? "unknown");
    }

    public async Task<InboxItem?> FindCachedAsync(string url, CancellationToken ct, string channel = "default")
    {
        var parsed = UrlParser.Parse(url) ?? throw new ArgumentException("Invalid PR URL.");
        if (parsed.ProviderType != ProviderType.AzDo) return null;
        var cached = await DiscoverAsync(new(parsed.Organization, parsed.Project, Refresh: "cached", Channel: channel), ct);
        return cached.Items.Find(i => i.Id == parsed.PrId && Names.Equals(i.Repository, parsed.Repository));
    }

    public async Task<InboxItem> ExplainAsync(string url, CancellationToken ct) => await FindCachedAsync(url, ct)
        ?? throw new ReviewServiceException("No cached match. Run 'powerreview discover' first.");

    public Task<InboxResult> ListAsync(string? organization = null, string? project = null,
        string scope = "all", string? search = null, string sort = "attention", CancellationToken ct = default) =>
        DiscoverAsync(new(organization, project, scope, search, sort, scope is "mentioned" or "subscribed" ? "deep" : "fast"), ct);

    public async Task<InboxResult> DiscoverAsync(DiscoveryQuery query, CancellationToken ct = default)
    {
        config.Discovery.Validate();
        if (query.Scope is not ("all" or "mine" or "assigned" or "required" or "team" or "rereview" or "replies" or "recent" or "mentioned" or "subscribed" or "personal"))
            throw new ArgumentException("Use all, mine, assigned, required, team, rereview, replies, recent, mentioned, personal or subscribed.");
        if (query.Refresh is not ("fast" or "deep" or "adaptive" or "cached") || query.Mode is not ("all" or "authored" or "reviewer" or "health"))
            throw new ArgumentException("Expected fast/deep/adaptive/cached and all/authored/reviewer/health.");
        if (query.HintPrs is { Length: > 0 } && (query.Organization == null || query.Project == null || query.HintPrs.Any(id => id <= 0)))
            throw new ArgumentException("Hints require --org, --project and positive PR numbers.");
        if (query.Since < 0) throw new ArgumentException("Invalid discovery cursor.");
        if (query.InitialSweep is { } seed && (seed.Skip < 0 || !DateTimeOffset.TryParse(seed.Before, out _) ||
            query.Organization == null || query.Project == null || query.Mode is "authored" or "health"))
            throw new ArgumentException("An initial sweep requires an organization, project, timestamp and nonnegative offset for reviewer discovery.");
        if (query.Sort is not ("attention" or "created" or "activity" or "reviewed" or "repository"))
            throw new ArgumentException("Use attention, created, activity, reviewed or repository.");
        if (query.HintPrs is { Length: > 0 } && query.Refresh is not ("deep" or "adaptive")) throw new ArgumentException("PR hints require a deep or adaptive refresh.");
        var channel = query.Mode == "all" ? query.Channel : $"{query.Channel}:{query.Mode}";
        var start = query.Since ?? _cache.Cursor(channel);
        var warnings = new List<string>();
        var snapshots = new List<ProjectSnapshot>();
        var saved = _cache.Load(channel, query.Organization, query.Project);
        if (query.Refresh == "cached")
        {
            foreach (var snapshot in saved)
            {
                VerifyIdentity(connections.Resolve(snapshot.Organization).ExpectedUser, snapshot.Owner, snapshot.Account);
                VerifyIdentity(query.ExpectedUser, snapshot.Owner, snapshot.Account);
                snapshots.Add(snapshot);
                warnings.AddRange(snapshot.Warnings);
            }
        }
        else
        {
            var sessions = store.List().Where(s => s.ProviderType == ProviderType.AzDo).ToArray();
            var sessionIds = sessions.Select(s => s.Id).ToHashSet();
            var orgs = config.Providers.AzDo.Profiles.Select(p => p.Organization)
                .Concat(config.Discovery.Repositories.Select(p => p.Organization)).ToList();
            if (query.Organization != null) orgs = [query.Organization];
            if (orgs.Count == 0) orgs.AddRange(sessions.Select(s => s.Organization).Concat(saved.Select(s => s.Organization)));
            if (orgs.Count == 0) throw new ReviewServiceException("Configure providers.azdo.profiles or specify --org for the inbox.");
            var inventory = await new RepositoryInventoryService(config).ScanAsync(ct);
            warnings.AddRange(inventory.Warnings);
            var repos = inventory.Items.ToDictionary(i => i.Key, Names);
            foreach (var org in orgs.Distinct(Names))
            {
                var profile = connections.Resolve(org);
                var previous = saved.Where(s => Names.Equals(s.Organization, org)).ToArray();
                string? resolvedIdentity = null;
                try
                {
                    var header = await connections.AuthenticateAsync(org, ct);
                    var client = connections.Connect(org, "", "", header);
                    var me = await client.GetCurrentUserIdentityAsync(ct);
                    resolvedIdentity = me.Id;
                    VerifyIdentity(profile.ExpectedUser, me.Id, me.UniqueName);
                    VerifyIdentity(query.ExpectedUser, me.Id, me.UniqueName);
                    var teams = new HashSet<string>(Names);
                    if (!query.DirectOnly && query.Mode is not ("authored" or "health"))
                    {
                        if (profile.Teams != null) teams.UnionWith(profile.Teams);
                        else
                        {
                            try { teams.UnionWith(await client.MyTeamsAsync(ct)); }
                            catch (Exception ex) when (Unavailable(ex, ct))
                            {
                                warnings.Add($"{org}: team lookup failed. Retaining known team assignments.");
                                teams.UnionWith(previous.Where(p => Names.Equals(p.Owner, me.Id)).SelectMany(p => p.Items.Values)
                                    .SelectMany(i => i.Evidence).Where(e => e.Kind == "team").Select(e => e.Rule).OfType<string>());
                            }
                        }
                    }
                    var projects = query.Project != null ? [query.Project] : profile.Projects.Count > 0 ? profile.Projects.ToArray() : await client.ProjectsAsync(ct);
                    foreach (var project in projects.Distinct(Names))
                    {
                        var old = previous.FirstOrDefault(s => Names.Equals(s.Project, project));
                        if (old == null || !Names.Equals(me.Id, old.Owner)) old = new ProjectSnapshot
                        {
                            Organization = org,
                            Project = project,
                            Owner = me.Id,
                            Account = me.UniqueName,
                            Version = old?.Version ?? 0,
                        };
                        try
                        {
                            var tracked = sessions.Where(s => Names.Equals(org, s.Organization) && Names.Equals(project, s.Project)).Select(s => s.PrId);
                            var next = await RefreshProjectAsync(old, profile, client, header, teams, query, tracked, sessionIds, repos, ct);
                            ct.ThrowIfCancellationRequested();
                            if (!query.Preview) _cache.Commit(channel, old, next);
                            snapshots.Add(next);
                            warnings.AddRange(next.Warnings);
                        }
                        catch (Exception ex) when (Unavailable(ex, ct) || ex is InvalidOperationException)
                        {
                            warnings.Add($"{org}/{project}: {Diagnostic(ex)}; retaining the previous project snapshot.");
                            snapshots.Add(Stale(old));
                        }
                    }
                }
                catch (Exception ex) when (Unavailable(ex, ct) || ex is Auth.AuthenticationException or InvalidOperationException)
                {
                    warnings.Add($"{org}: {Diagnostic(ex)}; showing cached results only.");
                    foreach (var snapshot in previous)
                    {
                        if (resolvedIdentity != null && !Names.Equals(resolvedIdentity, snapshot.Owner)) continue;
                        VerifyIdentity(profile.ExpectedUser, snapshot.Owner, snapshot.Account);
                        VerifyIdentity(query.ExpectedUser, snapshot.Owner, snapshot.Account);
                        snapshots.Add(Stale(snapshot));
                    }
                }
            }
        }
        var matches = snapshots.SelectMany(p => p.Items.Values).Where(i => Matches(i, query));
        var ordered = query.Sort switch
        {
            "created" => matches.OrderByDescending(i => i.Created),
            "reviewed" => matches.OrderByDescending(i => i.LastReviewed),
            "repository" => matches.OrderBy(i => i.Repository).ThenByDescending(i => i.Id),
            "activity" => matches.OrderByDescending(i => i.LastChangedAt),
            "attention" => matches.OrderByDescending(i => i.Unread + i.Mentions.Count(m => !m.Acknowledged)).ThenByDescending(i => i.Reasons.Contains("rereview"))
                .ThenByDescending(i => i.Reasons.Contains("required")).ThenByDescending(i => i.Created),
            _ => throw new InvalidOperationException("Unknown sort order."),
        };
        var (cursor, events) = _cache.Events(start, channel, query.Organization, query.Project);
        var single = query.Organization != null && query.Project != null ? snapshots.SingleOrDefault() : null;
        return new(ordered.ToList(), warnings)
        {
            Cursor = cursor,
            Events = events,
            Refresh = query.Refresh,
            Pending = snapshots.Sum(s => s.Pending.Length),
            ReusedActivity = snapshots.Sum(s => s.ReusedActivity),
            BudgetDeferred = snapshots.Sum(s => s.BudgetDeferred),
            PendingIds = single?.Pending,
            Sweep = single?.SweepBefore is string before ? new DiscoverySweep(before, single.SweepOffset) : null,
            LastRefresh = snapshots.MaxBy(p => p.ObservedAt)?.ObservedAt
        };
    }

    private static bool Matches(InboxItem item, DiscoveryQuery q)
    {
        var scope = q.Scope switch
        {
            "all" => true,
            "personal" => item.Reasons.Any(r => r is "assigned" or "mentioned"),
            "subscribed" => item.Evidence.Any(e => e.Source == "subscription"),
            _ => item.Reasons.Contains(q.Scope),
        };
        return scope && (!q.UnreadOnly || item.Mentions.Any(m => !m.Acknowledged))
            && (q.State == null || item.State == q.State)
            && (q.Search == null || $"{item.Repository} {item.Id} {item.Title} {item.Author}".Contains(q.Search, StringComparison.OrdinalIgnoreCase));
    }

    private static ProjectSnapshot Stale(ProjectSnapshot s)
    {
        s.Items = s.Items.ToDictionary(k => k.Key, k => k.Value with { Stale = true });
        return s;
    }

    private static void VerifyIdentity(string? expected, string id, string? account)
    {
        if (!string.IsNullOrWhiteSpace(expected) && !Names.Equals(expected, id) && !Names.Equals(expected, account))
            throw new ReviewServiceException("Discovery identity does not match the configured account.");
    }

    private static bool Unavailable(Exception ex, CancellationToken ct) => !ct.IsCancellationRequested &&
        ex is HttpRequestException or IOException or System.Text.Json.JsonException or InvalidDataException or TaskCanceledException or Git.GitException;

    private static string Diagnostic(Exception ex) => ex switch
    {
        HttpRequestException http => http.StatusCode is { } code ? $"HTTP {(int)code}" : "network unavailable",
        Auth.AuthenticationException => "authentication unavailable",
        InvalidDataException invalid => invalid.Message,
        _ => "discovery incomplete",
    };

    private async Task<ProjectSnapshot> RefreshProjectAsync(ProjectSnapshot old, AzureProfile profile, AzDoProvider client,
        string header, HashSet<string> teams, DiscoveryQuery query, IEnumerable<int> tracked, HashSet<string> sessionIds,
        Dictionary<string, RepositoryMatch> repos, CancellationToken ct)
    {
        var project = old.Project;
        var org = old.Organization;
        var options = config.Discovery;
        // Import an external watcher's position only when this channel has no
        // saved snapshot. A replayed watcher request must never rewind the scan.
        var seed = old.Version == 0 ? query.InitialSweep : null;
        var now = (clock ?? TimeProvider.System).GetUtcNow();
        var next = new ProjectSnapshot
        {
            Organization = org,
            Project = project,
            Owner = old.Owner,
            Account = old.Account,
            ObservedAt = now.ToString("O"),
            SweepBefore = seed?.Before ?? old.SweepBefore,
            SweepOffset = seed?.Skip ?? old.SweepOffset
        };
        var warnings = new ConcurrentBag<string>();
        var rules = options.Repositories.Where(r => Names.Equals(r.Organization, org) && Names.Equals(r.Project, project)).ToDictionary(r => r.Repository, Names);
        var activeRules = rules.Values.Where(r => r.Enabled && r.Scope != "disabled").ToArray();
        var authorOnly = query.Mode is "authored" or "health";
        var deep = query.Refresh is "deep" or "adaptive" && query.Mode != "health";
        var candidates = new Dictionary<int, Pr>();
        var inspect = new HashSet<int>();
        var retry = new ConcurrentDictionary<int, bool>();
        var hints = old.Pending.Concat(query.HintPrs ?? []).ToHashSet();
        if (!deep) foreach (var id in old.Pending) retry[id] = true;
        var trackedIds = (query.Mode == "reviewer" ? old.Items.Values.Where(i => i.Mentions.Length > 0).Select(i => i.Id)
            : old.Items.Keys.Concat(tracked)).Distinct().ToArray();
        void Add(IEnumerable<Pr> rows, bool examine)
        {
            foreach (var pr in rows)
            {
                if (pr.PullRequestId < 1 || pr.Repository?.Name == null) throw new InvalidDataException("Incomplete PR metadata.");
                candidates[pr.PullRequestId] = pr;
                if (examine) inspect.Add(pr.PullRequestId);
            }
        }
        // A handful of subscribed repos can be a tiny fraction of a project.
        // Only trade queries for a whole-project scan when a bounded probe fits
        // in one page. Large installations can force targeted reads exclusively.
        var full = !query.Paced && !authorOnly && options.QueryStrategy == "project";
        if (!query.Paced && !authorOnly && !query.DirectOnly && options.QueryStrategy == "auto" &&
            (teams.Count + activeRules.Length > 5 || trackedIds.Length > 12))
        {
            try
            {
                var sample = await client.SweepAsync(project, next.ObservedAt, 0, 100, ct);
                if (sample.Count < 100) full = (await client.SweepAsync(project, next.ObservedAt, sample.Count, 1, ct)).Count == 0;
            }
            catch (Exception ex) when (Unavailable(ex, ct))
            {
                // Older Server collections can reject the optional time-range filters.
                full = false;
            }
        }
        // Each worker owns an ordered pagination chain. Start the slow sweep
        // first, but fold results in the same deterministic order as serial
        // discovery, with the reconciliation page last.
        var lists = new List<Func<CancellationToken, Task<List<Pr>>>>();
        if (full) lists.Add(token => client.ActiveAsync(project, token));
        else
        {
            if (query.Mode != "reviewer") lists.Add(token => client.ActiveAsync(project, token, creatorId: old.Owner));
            if (!authorOnly)
            {
                // Each reviewer costs a full project-wide query. Always fetch the
                // user's direct work, then rotate through the other scopes.
                var teamWindow = query.Paced ? Window(teams.Order(Names), old.Version, 2) : teams.AsEnumerable();
                foreach (var reviewer in teamWindow.Prepend(old.Owner).Distinct(Names))
                    lists.Add(token => client.ActiveAsync(project, token, reviewerId: reviewer));
                var subscriptions = activeRules.Where(r => deep || r.Scope == "all");
                if (query.Paced)
                {
                    // A newly subscribed repository can take the next turn. Never
                    // broaden the configured set or the one-repository budget.
                    var preferred = subscriptions.FirstOrDefault(r => Names.Equals(r.Repository, query.PreferredRepository));
                    subscriptions = preferred == null ? Window(subscriptions, old.Version, 1) : [preferred];
                }
                foreach (var rule in subscriptions)
                    lists.Add(token => client.ActiveAsync(project, token, repository: rule.Repository));
            }
        }
        var parallel = new ParallelOptions { CancellationToken = ct, MaxDegreeOfParallelism = query.Paced ? Math.Min(2, options.Concurrency) : options.Concurrency };
        var pages = new List<Pr>[lists.Count];
        var sweep = deep && !authorOnly && options.MentionSweepPageSize > 0 && (!query.Paced || old.Version % 4 == 0);
        List<Pr>? page = null;
        await Parallel.ForEachAsync(Enumerable.Range(sweep ? -1 : 0, lists.Count + (sweep ? 1 : 0)), parallel, async (index, token) =>
        {
            if (index >= 0)
            {
                pages[index] = await lists[index](token);
                return;
            }
            try
            {
                next.SweepBefore ??= next.ObservedAt;
                page = await client.SweepAsync(project, next.SweepBefore, next.SweepOffset,
                    query.Paced ? Math.Min(4, options.MentionSweepPageSize) : options.MentionSweepPageSize, token);
            }
            catch (Exception ex) when (Unavailable(ex, token)) { warnings.Add($"{org}/{project}: mention sweep deferred at offset {next.SweepOffset}."); }
        });
        foreach (var rows in pages) Add(rows, !full);
        if (page != null)
        {
            Add(page, true);
            if (page.Count == 0) { next.SweepBefore = null; next.SweepOffset = 0; }
            else next.SweepOffset += page.Count;
        }
        if (!authorOnly)
        {
            var extra = (full ? hints : hints.Concat(trackedIds)).Distinct().ToArray();
            if (query.Paced)
            {
                var missing = trackedIds.Where(id => !candidates.ContainsKey(id) && !hints.Contains(id)).Order();
                extra = [.. Window(hints.Order(), old.Version, 3), .. Window(missing, old.Version, 4)];
                // An unvisited scope is not evidence of removal. Preserve its items
                // and probe times, without inventing activity or advancing clocks.
                foreach (var (id, item) in old.Items)
                {
                    if (candidates.ContainsKey(id) || extra.Contains(id)) continue;
                    next.Items[id] = item with { Stale = true };
                    if (old.Probes.TryGetValue(id, out var probe)) next.Probes[id] = probe;
                    if (old.Policies.TryGetValue(id, out var policy)) next.Policies[id] = policy;
                }
                foreach (var id in old.Pending.Except(extra).Where(id => !candidates.ContainsKey(id))) retry[id] = true;
            }
            inspect.UnionWith(extra);
            var resolved = new ConcurrentBag<Pr>();
            await Parallel.ForEachAsync(extra.Where(id => !candidates.ContainsKey(id)), parallel, async (id, token) =>
            {
                try
                {
                    var pr = await client.ByIdAsync(id, token);
                    if (pr.PullRequestId == id && Names.Equals(pr.Status, "active") && Names.Equals(project, pr.Repository?.Project?.Name)) resolved.Add(pr);
                }
                catch (Exception ex) when (Unavailable(ex, token))
                {
                    if (ex is HttpRequestException { StatusCode: HttpStatusCode.NotFound }) return;
                    retry[id] = true;
                    warnings.Add($"{org}/{project} #{id}: lookup deferred.");
                }
            });
            Add(resolved, true);
            foreach (var id in retry.Keys)
                if (!candidates.ContainsKey(id) && old.Items.TryGetValue(id, out var kept)) next.Items[id] = kept with { Stale = true };
        }
        bool Eligible(Pr pr)
        {
            var repo = pr.Repository!.Name!;
            var rule = rules.GetValueOrDefault(repo);
            var mine = Names.Equals(old.Owner, pr.CreatedBy?.Id);
            if (pr.Status != null && !Names.Equals(pr.Status, "active") || authorOnly && !mine || query.Mode == "reviewer" && mine ||
                rule is { Enabled: false } or { Scope: "disabled" } || pr.IsDraft && !(rule?.IncludeDrafts ?? options.IncludeDrafts)) return false;
            return rule?.TargetBranches.Length is not > 0 || rule.TargetBranches.Any(p => SubscriptionMatcher.MatchesPath(
                (pr.TargetRefName ?? "").Replace("refs/heads/", ""), p));
        }
        var eligible = candidates.Values.Where(Eligible).ToArray();
        var mandatory = hints.Concat(page?.Select(p => p.PullRequestId) ?? []).ToHashSet();
        bool NeedsActivity(Pr p) => deep && (Names.Equals(old.Owner, p.CreatedBy?.Id) || rules.ContainsKey(p.Repository!.Name!) ||
            inspect.Contains(p.PullRequestId) || old.Items.ContainsKey(p.PullRequestId) ||
            p.Reviewers?.Any(r => Names.Equals(r.Id, old.Owner) || r.Id != null && teams.Contains(r.Id)) == true);
        var probes = ScheduleActivity(eligible.Where(NeedsActivity), mandatory, old, next, now, query.Refresh == "adaptive", options);
        if (query.Paced)
        {
            // Bound even first observations, retries and changed commits. Leave
            // deferred probes due so they can be checked on a subsequent pass.
            foreach (var id in probes.OrderByDescending(mandatory.Contains)
                .ThenBy(id => old.Probes.GetValueOrDefault(id)?.CheckedAt).ThenBy(id => id)
                .Skip(Math.Min(8, options.ActivityBudget)).ToArray())
            {
                probes.Remove(id);
                if (old.Probes.TryGetValue(id, out var prior)) next.Probes[id] = prior;
                else next.Probes.Remove(id);
                next.BudgetDeferred++;
            }
        }
        var results = new ConcurrentBag<(int Id, InboxItem? Item, PolicyCache? Cache)>();
        await Parallel.ForEachAsync(eligible, parallel, async (pr, token) =>
        {
            int id = pr.PullRequestId;
            var repo = pr.Repository!.Name!;
            var rule = rules.GetValueOrDefault(repo);
            var url = $"{profile.Collection}/{Uri.EscapeDataString(project)}/_git/{Uri.EscapeDataString(repo)}/pullrequest/{id}";
            var sessionId = ReviewSession.ComputeId(ProviderType.AzDo, org, project, repo, id);
            var session = sessionIds.Contains(sessionId) ? store.Load(sessionId) : null;
            if (session?.LocalIdentity?.Id is string sessionUser && !Names.Equals(sessionUser, old.Owner)) session = null;
            var previous = old.Items.GetValueOrDefault(id);
            var azure = connections.Connect(org, project, pr.Repository.Id ?? repo, header);
            var context = new Candidate(pr, url, session, old.Owner, old.Account, teams, previous, rule, repos.GetValueOrDefault($"{org}/{project}/{repo}"));
            void Deferred(string reason) { warnings.Add($"{org}/{project} #{id}: {reason}"); retry[id] = true; }
            var (item, cache) = await EvaluateAsync(context, org, project, azure, old.Policies.GetValueOrDefault(id), probes.Contains(id), deep, query, now, Deferred, token);
            results.Add((id, item, cache));
        });
        foreach (var r in results)
        {
            if (r.Item != null) next.Items[r.Id] = r.Item;
            if (r.Cache != null) next.Policies[r.Id] = r.Cache;
            if (retry.ContainsKey(r.Id)) next.Probes.Remove(r.Id);
        }
        next.Pending = retry.Keys.Order().ToArray();
        next.Warnings = warnings.Order().ToArray();
        return next;
    }

    private static IEnumerable<T> Window<T>(IEnumerable<T> source, long version, int count)
    {
        var items = source.ToArray();
        if (items.Length <= count) return items;
        var start = (int)(version % items.Length * count % items.Length);
        return items.Skip(start).Concat(items.Take(start)).Take(count);
    }
}

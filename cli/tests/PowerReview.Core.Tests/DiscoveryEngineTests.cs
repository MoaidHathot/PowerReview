using System.Net;
using System.Text.Json;
using PowerReview.Core.Auth;
using PowerReview.Core.Configuration;
using PowerReview.Core.Git;
using PowerReview.Core.Models;
using PowerReview.Core.Services;
using PowerReview.Core.Store;

namespace PowerReview.Core.Tests;

public sealed class DiscoveryEngineTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("powerreview-discovery-").FullName;
    private readonly string _env = "POWERREVIEW_FIXTURE_" + Guid.NewGuid().ToString("N");
    private readonly PowerReviewConfig _config;
    private readonly DiscoveryStore _cache;
    private readonly InboxService _inbox;
    private readonly SessionStore _sessions;
    private readonly Dictionary<int, string> _repos = new() { [1] = "all", [2] = "all", [3] = "personal", [4] = "outside", [5] = "outside", [6] = "personal", [7] = "outside", [8] = "outside", [9] = "personal" };
    private readonly HashSet<int> _assigned = [2, 4, 6];
    private readonly HashSet<int> _teamOnly = [];
    private readonly HashSet<int> _authored = [2, 7];
    private readonly HashSet<int> _mentioned = [5, 9];
    private bool _offline, _threadsOffline;
    private int _threadCalls, _edit, _projectScans;
    private const string Url = "https://dev.azure.com/org/proj/_git/outside/pullrequest/5";

    public DiscoveryEngineTests()
    {
        _config = new() { DataDir = _dir };
        _config.Providers.AzDo.Profiles.Add(new()
        {
            Organization = "org",
            Projects = ["proj"],
            Teams = [],
            ExpectedUser = "me@example.test",
            Auth = new() { Method = "pat", PatEnvVar = _env }
        });
        _config.Discovery.MentionSweepPageSize = 0;
        _config.Discovery.Repositories = [Rule("all", "all"), Rule("personal", "personal")];
        _cache = new DiscoveryStore(_config);
        _sessions = new SessionStore(_config);
        _inbox = new InboxService(new AzureConnections(_config, new AuthResolver(_config.Auth), new FakeHttp(Respond)), _sessions, _config);
        Environment.SetEnvironmentVariable(_env, "test");
    }

    private static RepositoryPolicy Rule(string repo, string scope) => new() { Organization = "org", Project = "proj", Repository = repo, Scope = scope };

    private object Row(int id) => new
    {
        pullRequestId = id,
        status = _repos.ContainsKey(id) ? "active" : "completed",
        isDraft = true,
        title = "Update instructions",
        creationDate = "2026-01-01T00:00:00Z",
        mergeStatus = "succeeded",
        sourceRefName = "refs/heads/test",
        targetRefName = "refs/heads/main",
        repository = new { id = _repos.GetValueOrDefault(id), name = _repos.GetValueOrDefault(id), project = new { name = "proj" } },
        createdBy = new { id = _authored.Contains(id) ? "me" : "other", displayName = "Same Name" },
        lastMergeSourceCommit = new { commitId = "abc" },
        lastMergeTargetCommit = new { commitId = "xyz" },
        reviewers = _assigned.Contains(id) ? new[] { new { id = "me", displayName = "Same name", isRequired = id == 6 } } :
            _teamOnly.Contains(id) ? [new { id = "team", displayName = "Team", isRequired = false }] : [],
    };

    private string Respond(HttpRequestMessage request)
    {
        if (_offline) throw new HttpRequestException("Offline");
        var path = request.RequestUri!.AbsolutePath;
        var query = System.Web.HttpUtility.ParseQueryString(request.RequestUri.Query);
        if (path.EndsWith("connectionData"))
        {
            Assert.Equal("7.1-preview.1", query["api-version"]);
            return """{"authenticatedUser":{"id":"me","properties":{"Account":{"$value":"me@example.test"}}}}""";
        }
        if (path.EndsWith("/threads"))
        {
            Interlocked.Increment(ref _threadCalls);
            if (_threadsOffline) throw new HttpRequestException("Offline");
            int id = int.Parse(path.Split('/')[^2]);
            if (id is not (3 or 5 or 8 or 9)) return """{"value":[]}""";
            var text = _mentioned.Contains(id) ? "@<me>" : "@Same Name";
            return JsonSerializer.Serialize(new
            {
                value = new[] { new { id = 7, comments = new object[] {
                new { id = 2, content = text, author = new { id = "other" }, lastContentUpdatedDate = $"2026-06-01T00:00:0{_edit}Z" },
                new { id = 3, content = "@<me>", author = new { id = "me" } },
                new { id = 4, content = "@<me>", isDeleted = true }, new { id = 5, content = "@<me>", commentType = 3 } } } }
            });
        }
        if (int.TryParse(path.Split('/')[^1], out var number)) return JsonSerializer.Serialize(Row(number));
        var offset = int.Parse(query["$skip"] ?? "0");
        IEnumerable<int> ids = _repos.Keys;
        if (query["searchCriteria.creatorId"] != null) ids = ids.Where(_authored.Contains);
        else if (query["searchCriteria.reviewerId"] != null) ids = ids.Where(_assigned.Contains);
        else if (path.Contains("/repositories/")) ids = ids.Where(i => _repos[i] == path.Split('/')[^2]);
        else if (query["searchCriteria.maxTime"] != null) ids = [8, 5];
        else Interlocked.Increment(ref _projectScans);
        return JsonSerializer.Serialize(new { value = ids.Skip(offset).Take(int.Parse(query["$top"]!)).Select(Row) });
    }

    [Fact]
    public async Task NewIndividualAssignmentNeverInheritsATeamOriginBetweenActivityProbes()
    {
        _config.Providers.AzDo.Profiles[0].Teams = ["team"];
        _teamOnly.Add(1);
        var query = new DiscoveryQuery("org", "proj", Refresh: "fast");
        var prior = (await _inbox.DiscoverAsync(query)).Items.Single(i => i.Id == 1);
        Assert.Equal("team", prior.ReviewerOrigin);
        _assigned.Add(1);
        var direct = (await _inbox.DiscoverAsync(query)).Items.Single(i => i.Id == 1);
        Assert.Contains("assigned", direct.Reasons);
        Assert.Equal("unknown", direct.ReviewerOrigin);
        Assert.Equal(0, _threadCalls);
    }

    [Fact]
    public async Task AdaptiveActivityVerifiesHintsRetriesAndChangesAndRotatesEvenWithoutNewCommits()
    {
        var clock = new Clock();
        _config.Discovery.ActivityBudget = 1;
        var inbox = new InboxService(new AzureConnections(_config, new AuthResolver(_config.Auth), new FakeHttp(Respond)), _sessions, _config, clock);
        var q = new DiscoveryQuery("org", "proj", Mode: "reviewer", Refresh: "adaptive");
        var first = await inbox.DiscoverAsync(q);
        Assert.True(_threadCalls > 1);
        _threadCalls = 0;
        var second = await inbox.DiscoverAsync(q);
        Assert.Equal(0, _threadCalls);
        Assert.True(second.ReusedActivity > 0);
        Assert.Empty(second.Events);
        Assert.Equal(first.Items.Select(i => i.Id).Order(), second.Items.Select(i => i.Id).Order());
        // A mail hint for a previously negative PR with the SAME source commit.
        _mentioned.Add(3);
        _threadsOffline = true;
        var failed = await inbox.DiscoverAsync(q with { HintPrs = [3] });
        Assert.Contains(3, failed.PendingIds!);
        _threadsOffline = false;
        var retry = await inbox.DiscoverAsync(q);
        Assert.Contains(retry.Items, i => i.Id == 3 && i.Mentions.Length == 1);
        Assert.Empty(retry.PendingIds!);
        _assigned.Add(3);
        _threadCalls = 0;
        await inbox.DiscoverAsync(q);
        Assert.Equal(1, _threadCalls);
        _threadCalls = 0;
        clock.Now += TimeSpan.FromHours(2);
        var due = await inbox.DiscoverAsync(q);
        Assert.Equal(1, _threadCalls);
        Assert.True(due.BudgetDeferred > 0);
        Assert.Equal(due.BudgetDeferred - 1, (await inbox.DiscoverAsync(q)).BudgetDeferred);
        _threadCalls = 0;
        await inbox.DiscoverAsync(q with { Refresh = "deep" });
        Assert.True(_threadCalls > 1);
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Fact]
    public async Task PacedDiscoveryRotatesTeamQueriesWithoutRemovingUnvisitedResults()
    {
        _config.Discovery.QueryStrategy = "targeted";
        _config.Discovery.Repositories = [];
        _config.Providers.AzDo.Profiles[0].Teams = Enumerable.Range(1,23).Select(i => $"team{i:D2}").ToList();
        var queried = new System.Collections.Concurrent.ConcurrentBag<string>();
        var fake = new FakeHttp(req => {
            var q = System.Web.HttpUtility.ParseQueryString(req.RequestUri!.Query);
            if (q["searchCriteria.reviewerId"] is { } id && q["$skip"] == null) queried.Add(id);
            return Respond(req);
        });
        var inbox = new InboxService(new AzureConnections(_config,new AuthResolver(_config.Auth),fake), _sessions,_config);
        var all = await inbox.DiscoverAsync(new("org","proj",Refresh:"adaptive"));
        Assert.Equal(24,queried.Count);
        queried.Clear();
        var first = await inbox.DiscoverAsync(new("org","proj",Refresh:"adaptive",Paced:true));
        Assert.Equal(3, queried.Count);
        var seen = queried.ToArray();
        queried.Clear();
        var next = await inbox.DiscoverAsync(new("org","proj",Refresh:"adaptive",Paced:true));
        Assert.Equal(["me"],seen.Intersect(queried));
        Assert.Equal(all.Items.Select(i=>i.Id).Order(),next.Items.Select(i=>i.Id).Order());
        Assert.DoesNotContain(first.Events.Concat(next.Events),e=>e.Type=="no_longer_eligible");
    }

    [Fact]
    public async Task PacedRefreshCanPrioritizeANewSubscriptionWithoutAddingQueries()
    {
        var queried = new System.Collections.Concurrent.ConcurrentBag<string>();
        var fake = new FakeHttp(req => {
            var path = req.RequestUri!.AbsolutePath;
            if (path.Contains("/repositories/") && path.EndsWith("/pullrequests") && !req.RequestUri.Query.Contains("$skip"))
                queried.Add(path.Split('/')[^2]);
            return Respond(req);
        });
        var inbox = new InboxService(new AzureConnections(_config, new AuthResolver(_config.Auth), fake), _sessions, _config);
        _config.Discovery.Repositories = [Rule("personal", "personal"), Rule("all", "all")];
        var query = new DiscoveryQuery("org", "proj", Refresh: "adaptive", Paced: true) { PreferredRepository = "ALL" };
        var result = await inbox.DiscoverAsync(query);
        Assert.Equal(["all"], queried);
        Assert.Equal(["repository"], result.Items.Single(i => i.Id == 1).Reasons);
        queried.Clear();
        await inbox.DiscoverAsync(query with { PreferredRepository = "outside" });
        Assert.Equal(["all"], queried); // Normal rotation at version 1, no extra read of an unsubscribed repository.
    }

    [Fact]
    public async Task ConcurrentListingsShareTheCapWithSweepAndPreservePagination()
    {
        _config.Discovery.Concurrency = 2;
        _config.Discovery.MentionSweepPageSize = 1;
        using var http = new ConcurrentLists(new FakeHttp(Respond));
        var inbox = new InboxService(new AzureConnections(_config, new AuthResolver(_config.Auth), http), _sessions, _config);
        var result = await inbox.DiscoverAsync(new("org", "proj", Refresh: "adaptive"));
        Assert.Empty(result.Warnings);
        Assert.Equal(2, http.Peak);
        Assert.Equal(1, result.Sweep?.Skip);
        Assert.Contains(result.Items, i => i.Id == 7);
        Assert.Contains(result.Items, i => i.Id == 6);
    }

    private sealed class ConcurrentLists(HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        private int _active;
        public int Peak;
        private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (!request.RequestUri!.AbsolutePath.EndsWith("/pullrequests")) return await base.SendAsync(request, ct);
            var active = Interlocked.Increment(ref _active);
            try
            {
                if (active >= 2) _started.TrySetResult();
                if (active > Peak) Interlocked.Exchange(ref Peak, active);
                await _started.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
                return await base.SendAsync(request, ct);
            }
            finally { Interlocked.Decrement(ref _active); }
        }
    }

    [Fact]
    public async Task MatchesOrchestraScopeUnionRetainsHintsAndSeparatesAuthorHealth()
    {
        var query = new DiscoveryQuery("org", "proj", Mode: "reviewer", Refresh: "deep", HintPrs: [1, 5, 8]);
        var first = await _inbox.DiscoverAsync(query);
        Assert.Empty(first.Warnings);
        Assert.Equal([1, 4, 5, 6, 9], first.Items.Select(i => i.Id).Order());
        Assert.Empty(_sessions.List());
        Assert.Equal("optional_reviewer", first.Items.Single(i => i.Id == 4).Evidence.Single().Kind);
        Assert.Equal(2, first.Items.Single(i => i.Id == 5).Mentions.Single().CommentId);
        var again = await _inbox.DiscoverAsync(query with { HintPrs = null, Since = first.Cursor });
        Assert.Empty(again.Events);
        Assert.Equal(first.Items.Single(i => i.Id == 5).Tokens, again.Items.Single(i => i.Id == 5).Tokens);
        _assigned.Remove(4);
        var removed = await _inbox.DiscoverAsync(query);
        Assert.Contains(removed.Events, e => e.Type == "no_longer_eligible");
        _assigned.Add(4);
        var restored = await _inbox.DiscoverAsync(query);
        Assert.NotEqual(first.Items.Single(i => i.Id == 4).Tokens!.EventToken, restored.Items.Single(i => i.Id == 4).Tokens!.EventToken);
        _threadCalls = 0;
        var health = await _inbox.DiscoverAsync(new(Mode: "health", Refresh: "deep"));
        Assert.Equal([2, 7], health.Items.Select(i => i.Id).Order());
        Assert.Equal(0, _threadCalls);

        // Optionally feed the real serialized engine response to Orchestra's
        // independent offline fixtures. No production config or mail lookup.
        if (Environment.GetEnvironmentVariable("POWERREVIEW_ORCHESTRA_DISCOVERY_TEST") is { Length: > 0 } script)
        {
            var start = new System.Diagnostics.ProcessStartInfo("pwsh")
            {
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                ArgumentList = { "-NoProfile", "-NonInteractive", "-File", script, "-WithPowerReview" },
            };
            using var process = System.Diagnostics.Process.Start(start)!;
            var output = process.StandardOutput.ReadToEndAsync();
            var errors = process.StandardError.ReadToEndAsync();
            await process.StandardInput.WriteAsync(JsonSerializer.Serialize(new { reviewer = first, health },
                new JsonSerializerOptions
                {
                    PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
                    DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
                }));
            process.StandardInput.Close();
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(40));
            Assert.True(process.ExitCode == 0, await errors);
            Assert.Contains("PASS: PowerReview parity", await output);
        }
    }

    [Fact]
    public async Task WatcherSweepResumesOnCutoverAndReplayCannotRewindIt()
    {
        _config.Discovery.MentionSweepPageSize = 1;
        var seed = new DiscoverySweep("2026-06-01T01:00:00Z", 1);
        var request = new DiscoveryQuery("org", "proj", Mode: "reviewer", Refresh: "deep", Channel: "orchestra", InitialSweep: seed);
        var preview = await _inbox.DiscoverAsync(request with { Preview = true });
        Assert.Contains(preview.Items, i => i.Id == 5);
        Assert.Equal(0, preview.Cursor);
        var first = await _inbox.DiscoverAsync(request);
        Assert.Equal(seed with { Skip = 2 }, first.Sweep);
        var second = await _inbox.DiscoverAsync(request);
        Assert.Null(second.Sweep);
        Assert.Empty(second.Events);
        Assert.Equal(first.Cursor, second.Cursor);
        var third = await _inbox.DiscoverAsync(request);
        Assert.Equal(1, third.Sweep!.Skip);
        Assert.NotEqual(seed.Before, third.Sweep.Before);
    }

    [Fact]
    public async Task RotatingSweepAcknowledgementFailuresAndContentChanges()
    {
        _config.Discovery.MentionSweepPageSize = 1;
        var q = new DiscoveryQuery(Refresh: "deep", Scope: "mentioned");
        var first = await _inbox.DiscoverAsync(q);
        Assert.DoesNotContain(first.Items, i => i.Id == 5);
        var second = await _inbox.DiscoverAsync(q);
        var mention = second.Events.Single(e => e.Type == "mentioned" && e.Url == Url);
        Assert.True(_cache.Acknowledge(mention.Id));
        Assert.False(_cache.Acknowledge(mention.Id));
        var third = await _inbox.DiscoverAsync(q with { UnreadOnly = true });
        Assert.DoesNotContain(third.Items, i => i.Id == 5);
        Assert.DoesNotContain(_cache.Events(0, unacknowledged: true).Events, e => e.Id == mention.Id);
        _edit++;
        var edited = await _inbox.DiscoverAsync(q with { Since = third.Cursor });
        Assert.Contains(edited.Events, e => e.Type == "mentioned" && e.Url == Url);
        Assert.DoesNotContain(edited.Events, e => e.Type == "new_iteration");
        _threadsOffline = true;
        var partial = await _inbox.DiscoverAsync(q);
        Assert.True(partial.Pending > 0);
        Assert.True(partial.Items.Single(i => i.Id == 5).Stale);
        _offline = true;
        var outage = await _inbox.DiscoverAsync(q);
        Assert.NotEmpty(outage.Warnings);
        Assert.Contains(outage.Items, i => i.Id == 5 && i.Stale);
        Assert.Equal(edited.Cursor, outage.Cursor);
        _offline = _threadsOffline = false;
        _repos.Remove(5);
        Assert.DoesNotContain((await _inbox.DiscoverAsync(q)).Items, i => i.Id == 5);
        await Assert.ThrowsAsync<ReviewServiceException>(() => _inbox.DiscoverAsync(q with { ExpectedUser = "wrong" }));
    }

    [Fact]
    public async Task TopicsCheckOnlyChangedLogicalLinesWithBoundariesAndRenames()
    {
        var rule = Rule("docs", "paths_or_topics");
        rule.Paths = ["/Group/Area"];
        rule.Topics = [new() { Name = "hosting" }, new() { Name = "incident publisher" }];
        var matcher = new SubscriptionMatcher(rule);
        Assert.False(SubscriptionMatcher.MatchesPath("Group/Area51/a", "/Group/Area"));
        Assert.True(SubscriptionMatcher.MatchesPath("group/Area/b/c", "/Group/Area/**"));
        Assert.Null(await matcher.ChangedLinesAsync("unchanged hosting", "unchanged hosting\r\nghosting", "a.md", 4096, default));
        var result = await matcher.ChangedLinesAsync("unchanged hosting", "unchanged hosting\nIncidentPublisher", "a.md", 4096, default);
        Assert.Equal("incident publisher", result!.Topic);
        Assert.Equal(2, result.Line);
        Assert.Equal("removed_line", (await matcher.ChangedLinesAsync("hosting\n", "", "a.md", 4096, default))!.Location);
        var calls = 0;
        var provider = new PowerReview.Core.Providers.AzureDevOps.AzDoProvider("org", "proj", "docs", "Bearer fixture", handler: new FakeHttp(req =>
        {
            calls++;
            return req.RequestUri!.AbsolutePath.Split('/')[^1] switch
            {
                "iterations" => """{"value":[{"id":4}]}""",
                "changes" => """{"changeEntries":[{"originalPath":"/Group/Area/old.md","item":{"path":"/Group/Area51/new.md"}}]}""",
                _ => """{"title":"unrelated"}""",
            };
        }));
        var row = new PowerReview.Core.Providers.AzureDevOps.AzDoApiModels.PullRequestResponse { PullRequestId = 2, LastMergeSourceCommit = new() { CommitId = "abc" } };
        var cached = await matcher.EvaluateAsync(provider, row, null, 4096, default);
        Assert.Equal("original_path", cached.Evidence.Single().Location);
        calls = 0;
        await matcher.EvaluateAsync(provider, row, cached, 4096, default);
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task SevenSubscriptionsDoNotTriggerAWholeProjectScanForWatcher()
    {
        _config.Discovery.Repositories = [.. _config.Discovery.Repositories,
            .. Enumerable.Range(1, 5).Select(i => Rule($"another{i}", "personal"))];
        _config.Discovery.MentionSweepPageSize = 40;
        var result = await _inbox.DiscoverAsync(new(Refresh: "deep", Mode: "reviewer", DirectOnly: true));
        Assert.Empty(result.Warnings);
        Assert.Equal([1, 4, 5, 6, 9], result.Items.Select(i => i.Id).Order());
        Assert.Equal(0, _projectScans);
    }

    [Fact]
    public async Task ReadOnlyScanNeverAdvancesTheCursorAndAvailabilityDoesNotRedispatchCode()
    {
        var query = new DiscoveryQuery("org", "proj", Refresh: "deep", HintPrs: [5]);
        var initial = await _inbox.DiscoverAsync(query);
        var first = initial.Items.Single(i => i.Id == 5);
        Assert.True(first.Mentions[0].EventId > 0);
        _edit++;
        await _inbox.DiscoverAsync(query with { Preview = true });
        Assert.Equal(initial.Cursor, (await _inbox.DiscoverAsync(query with { Refresh = "cached", HintPrs = null })).Cursor);
        _edit--;
        var clone = Directory.CreateDirectory(Path.Combine(_dir, "outside-worktrees")).FullName;
        await GitOperations.RunAsync(["init", "-q"], clone);
        await GitOperations.RunAsync(["remote", "add", "origin", "https://org.visualstudio.com/DefaultCollection/proj/_git/outside"], clone);
        _config.Git.SearchRoots = [_dir];
        var available = await _inbox.DiscoverAsync(query);
        var ready = available.Items.Single(i => i.Id == 5);
        Assert.Equal("ready", ready.Availability);
        Assert.Equal(first.Tokens!.EventToken, ready.Tokens!.EventToken);
        Assert.NotEqual(first.Tokens.ChangeToken, ready.Tokens.ChangeToken);
        Assert.All(available.Events, evt => Assert.Equal("availability_changed", evt.Type));
        Assert.NotEmpty(available.Events);
        Assert.Equal(ready.Tokens, (await _inbox.ExplainAsync(Url, default)).Tokens);
    }

    [Fact]
    public void CapacityCountsExistingClaimsAndExpiredOffersDoNotStarveNewOnes()
    {
        var now = DateTimeOffset.UtcNow;
        var candidates = Enumerable.Range(1, 6).Select(i => new InboxItem(Url[..^1] + i, "org", "proj", "outside", i,
            "title", "author", false, "", null, i > 3 ? ["repository"] : ["assigned"], 0, 0, "abc", null)
        { Evidence = [new("required_reviewer")], Availability = "ready" }).ToArray();
        var first = _cache.ClaimBatch(candidates, "default", "run 1", clock: now);
        Assert.Equal([6, 5, 4], first.Select(x => int.Parse(x.Url[^1..])));
        Assert.Empty(_cache.ClaimBatch(candidates, "default", "run 2", clock: now));
        var retry = _cache.ClaimBatch(candidates, "default", "run 2", clock: now.AddMinutes(61));
        Assert.Equal([3, 2, 1], retry.Select(x => int.Parse(x.Url[^1..])));
        var next = retry[0];
        _cache.UpdateClaim("release", next.Url, "abc", "default", next.Owner, next.LeaseId, retryMinutes: 10, clock: now.AddMinutes(62));
        Assert.Throws<ReviewServiceException>(() => _cache.Claim(next.Url, "abc", "default", "run 3", clock: now.AddMinutes(63)));
    }

    [Fact]
    public void HealthRequiresSpecificApprovalsAndSeparatesBuildAndPolicyFailures()
    {
        var now = DateTimeOffset.UtcNow;
        var required = new DiscoveryReviewer("1", "A", null, 0, true, false, false);
        var optional = new DiscoveryReviewer("2", "B", null, 10, false, false, false);
        var sample = new InboxItem(Url, "org", "proj", "outside", 5, "title", "me", false, "", null, ["mine"], 0, null, "abc", null)
        {
            LastChangedAt = now.AddHours(-48).ToString("O"),
            MergeStatus = "succeeded",
            Reviewers = [required, optional],
        };
        string State(InboxItem item) => InboxService.Classify(item, now, _config.Discovery).State;
        Assert.Equal("blocked", State(sample));
        Assert.Equal("waiting-reviewers", State(sample with { LastChangedAt = now.ToString("O") }));
        Assert.Equal("policy-blocked", State(sample with { MergeStatus = "rejectedByPolicy" }));
        Assert.Equal("failing-build", State(sample with { Build = "failed" }));
        Assert.Equal("needs-response", State(sample with { Reviewers = [required with { Vote = -5 }] }));
        var approved = sample with { Reviewers = [required with { Vote = 10, IsContainer = true }] };
        Assert.Equal("approvals-complete", State(approved));
        Assert.Equal("ready", State(approved with { PoliciesPassed = true }));
    }

    [Fact]
    public void LeasesAreExclusiveExpireAndRequireCompleteProfileEvidence()
    {
        _config.Discovery.ReviewProfiles["full"] = ["architecture", "tests"];
        var now = DateTimeOffset.UtcNow;
        var first = _cache.Claim(Url, "abc", "full", "run1", 1, clock: now);
        Assert.Throws<ReviewServiceException>(() => _cache.Claim(Url, "abc", "full", "run2", clock: now));
        var active = _cache.Claim(Url, "abc", "full", "run2", clock: now.AddMinutes(2));
        Assert.Throws<ReviewServiceException>(() => _cache.UpdateClaim("release", Url, "abc", "full", "run1", first.LeaseId));
        var one = new ReviewAssessment("architecture", "completed", "OK");
        Assert.Throws<ArgumentException>(() => _cache.UpdateClaim("complete", Url, "abc", "full", "run2", active.LeaseId, outputs: [one]));
        _cache.UpdateClaim("complete", Url, "abc", "full", "run2", active.LeaseId, outputs: [one, one with { Name = "tests" }]);
        Assert.Equal(2, _cache.Evidence(Url, "abc", "full")!.Outputs.Length);
        Assert.Throws<ReviewServiceException>(() => _cache.Claim(Url, "abc", "full", "run3"));
        Assert.NotNull(_cache.Claim(Url, "different", "full", "run3"));
    }

    [Fact]
    public async Task CloneInventoryRejectsWrongMappedOriginsAndConflictingClones()
    {
        async Task<string> Create(string name)
        {
            var path = Directory.CreateDirectory(Path.Combine(_dir, name)).FullName;
            await GitOperations.RunAsync(["init", "-q"], path);
            await GitOperations.RunAsync(["remote", "add", "origin", "git@ssh.dev.azure.com:v3/org/proj/outside"], path);
            return path;
        }
        var working = await Create("outside");
        _config.Git.SearchRoots = [_dir];
        _config.Git.Repositories["org/proj/other"] = working;
        var inventory = new RepositoryInventoryService(_config);
        var rows = (await inventory.ScanAsync()).Items;
        Assert.Contains(rows, i => i.Key.EndsWith("/other") && i.Availability == "wrong_origin");
        Assert.Contains(rows, i => i.Key.EndsWith("/outside") && i.Availability == "can_prepare");
        var ready = await Create("outside-worktrees");
        Assert.Equal(ready, await inventory.PrepareAsync(Url));
        await Create("second-worktrees");
        await Assert.ThrowsAsync<ReviewServiceException>(() => inventory.PrepareAsync(Url));
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable(_env, null);
        foreach (var path in Directory.EnumerateFiles(_dir, "*", SearchOption.AllDirectories)) File.SetAttributes(path, FileAttributes.Normal);
        Directory.Delete(_dir, true);
    }
}

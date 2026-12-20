using System.CommandLine;
using System.Text.Json;
using PowerReview.Core.Configuration;
using PowerReview.Core.Models;
using PowerReview.Core.Services;
using PowerReview.Core.Store;

namespace PowerReview.Cli.Commands;

internal static partial class CommandBuilder
{
    private sealed record WatchInput(long? Cursor, int[]? Hints, DiscoveryConfig? Discovery, DiscoverySweep? Sweep);
    private static readonly JsonSerializerOptions LineOptions = new(CliOutput.JsonOptions) { WriteIndented = false };

    private static void AddInboxCommands(RootCommand root, ServiceFactory sv)
    {
        foreach (var name in new[] { "inbox", "mentions", "discover", "watch" })
        {
            var org = new Option<string?>("--org");
            var project = new Option<string?>("--project");
            var scope = new Option<string?>("--scope") { Description = "all, assigned, team, required, personal, mine, rereview, replies, recent, mentioned or subscribed" };
            var sort = new Option<string?>("--sort") { Description = "attention, created, activity, reviewed or repository" };
            var search = new Option<string?>("--search");
            var state = new Option<string?>("--state");
            var refresh = new Option<string?>("--refresh") { Description = "fast, deep, adaptive or cached" };
            var mode = new Option<string?>("--mode") { Description = "all, authored, reviewer or health" };
            var hints = new Option<string?>("--hint-pr") { Description = "Comma-separated PR IDs; verification requires --org and --project" };
            var since = new Option<long?>("--since");
            var channel = new Option<string?>("--channel");
            var cached = new Option<bool>("--cached");
            var unread = new Option<bool>("--unread");
            var checks = new Option<bool>("--checks");
            var direct = new Option<bool>("--no-teams");
            var preview = new Option<bool>("--preview") { Description = "Evaluate discovery without committing a snapshot or new events" };
            var expected = new Option<string?>("--expected-user");
            var cursorInput = new Option<bool>("--cursor-stdin") { Description = "Read {cursor,hints,discovery,sweep} JSON on stdin" };
            var interval = new Option<int?>("--interval") { Description = "Seconds between scans (default 900, minimum 15)" };
            var once = new Option<bool>("--once");
            var cmd = new Command(name, name == "watch" ? "Emit newline-delimited discovery updates until cancelled." : "Find relevant Azure DevOps PRs and discovery events.")
                { org, project, scope, sort, search, state, refresh, mode, hints, since, channel, cached, unread, checks, direct, expected, cursorInput, preview };
            if (name == "watch") { cmd.Add(interval); cmd.Add(once); }
            if (name == "inbox")
            {
                var url = PrUrlOption();
                var explain = new Command("explain", "Show discovery evidence for one PR from the most recent snapshot.") { url };
                explain.SetAction(async (p, ct) => CliOutput.WriteJson(await sv.Inbox.ExplainAsync(p.GetValue(url)!, ct)));
                cmd.Add(explain);
            }
            cmd.SetAction(async (p, ct) =>
            {
                var input = p.GetValue(cursorInput) ? JsonSerializer.Deserialize<WatchInput>(await CliOutput.Input.ReadToEndAsync(ct), LineOptions) : null;
                var hintIds = (p.GetValue(hints)?.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(int.Parse) ?? []).Concat(input?.Hints ?? []).Distinct().ToArray();
                var selected = name == "mentions" ? "mentioned" : p.GetValue(scope) ?? "all";
                var automatic = name is "discover" or "watch" && (input?.Discovery ?? sv.Config.Discovery).AdaptiveRefresh;
                var depth = p.GetValue(cached) ? "cached" : p.GetValue(refresh) ??
                    (automatic ? "adaptive" : name is "discover" or "watch" || selected is "mentioned" or "subscribed" || hintIds.Length > 0 ? "deep" : "fast");
                var query = new DiscoveryQuery(p.GetValue(org), p.GetValue(project), selected, p.GetValue(search), p.GetValue(sort) ?? "attention",
                    depth, p.GetValue(mode) ?? "all", p.GetValue(state), p.GetValue(since) ?? input?.Cursor, hintIds,
                    p.GetValue(checks), p.GetValue(unread), p.GetValue(expected), p.GetValue(channel) ?? "default", p.GetValue(direct), p.GetValue(preview), input?.Sweep);
                var service = sv.Inbox;
                if (input?.Discovery is { } custom)
                {
                    // Watcher policy is request-scoped. Never replace the user's authentication,
                    // data directory or Git settings, especially in the persistent client host.
                    if (query.Channel == "default" || query.Organization == null || query.Project == null)
                        throw new ArgumentException("An external policy requires --channel, --org and --project.");
                    var cfg = new PowerReviewConfig
                    {
                        Discovery = custom,
                        Providers = sv.Config.Providers,
                        Git = sv.Config.Git,
                        DataDir = sv.Config.DataDir,
                        Workspace = sv.Config.Workspace,
                        MaxDiffChars = sv.Config.MaxDiffChars
                    };
                    service = new InboxService(sv.Connections, sv.Store, cfg);
                }
                if (name != "watch") { CliOutput.WriteJson(await service.DiscoverAsync(query, ct)); return; }
                var seconds = p.GetValue(interval) ?? 900;
                if (seconds is < 15 or > 86400) throw new ArgumentException("Set --interval between 15 and 86400 seconds.");
                while (!ct.IsCancellationRequested)
                {
                    var result = await service.DiscoverAsync(query, ct);
                    CliOutput.Output.WriteLine(JsonSerializer.Serialize(result, LineOptions));
                    if (p.GetValue(once)) return;
                    query = query with { Since = result.Cursor, HintPrs = [] };
                    await Task.Delay(TimeSpan.FromSeconds(seconds), ct);
                }
            });
            root.Add(cmd);
        }

        var from = new Option<long?>("--since");
        var stream = new Option<string?>("--channel");
        var limit = new Option<int?>("--limit");
        var unacknowledged = new Option<bool>("--unacknowledged");
        var acknowledge = new Option<long?>("--ack");
        var events = new Command("events", "Read cached discovery changes or acknowledge one event ID.") { from, stream, limit, unacknowledged, acknowledge };
        events.SetAction(p =>
        {
            var cache = new DiscoveryStore(sv.Config);
            var channel = p.GetValue(stream) ?? "default";
            if (p.GetValue(acknowledge) is long id) CliOutput.WriteJson(new { acknowledged = cache.Acknowledge(id, channel) });
            else
            {
                var result = cache.Events(p.GetValue(from) ?? 0, channel, unacknowledged: p.GetValue(unacknowledged), limit: p.GetValue(limit) ?? 500);
                CliOutput.WriteJson(new { result.Cursor, result.Events });
            }
        });
        root.Add(events);

        var repos = new Command("repos", "Discover and validate local Azure Repos clones.");
        foreach (var action in new[] { "discover", "list", "validate", "doctor", "prepare" })
        {
            var url = PrUrlOption();
            var cmd = new Command(action);
            if (action == "prepare") cmd.Add(url);
            cmd.SetAction(async (p, ct) =>
            {
                var inventory = new RepositoryInventoryService(sv.Config);
                if (action == "prepare") { CliOutput.WriteJson(new { path = await inventory.PrepareAsync(p.GetValue(url)!, ct) }); return 0; }
                var result = await inventory.ScanAsync(ct);
                CliOutput.WriteJson(result);
                return action == "validate" && result.Items.Any(i => i.Availability is "ambiguous" or "missing" or "wrong_origin") ? 1 : 0;
            });
            repos.Add(cmd);
        }
        root.Add(repos);
    }

    private sealed record Completion(ReviewAssessment[] Outputs, int FilesReviewed, int FilesTotal);
    private static void AddReviewCommands(RootCommand root, ServiceFactory sv)
    {
        var review = new Command("review", "Coordinate revision-specific review leases and completion evidence.");
        var batchOwner = new Option<string>("--owner") { Required = true };
        var batchProfile = new Option<string?>("--profile");
        var batchLimit = new Option<int?>("--limit");
        var channel = new Option<string?>("--channel");
        var minutes = new Option<int?>("--minutes");
        var batch = new Command("next", "Reserve a bounded batch of reviewable PRs in the current discovery snapshot.")
            { batchOwner, batchProfile, batchLimit, minutes, channel };
        batch.SetAction(async (p, ct) =>
        {
            var result = await sv.Inbox.DiscoverAsync(new(Refresh: "cached", Channel: p.GetValue(channel) ?? "default"), ct);
            var claims = new DiscoveryStore(sv.Config).ClaimBatch(result.Items, p.GetValue(batchProfile) ?? "default",
                p.GetValue(batchOwner)!, p.GetValue(batchLimit) ?? 3, p.GetValue(minutes) ?? 60);
            CliOutput.WriteJson(new { claims, result.Warnings });
        });
        review.Add(batch);
        foreach (var action in new[] { "claim", "heartbeat", "complete", "release", "evidence" })
        {
            var url = PrUrlOption();
            var commit = new Option<string>("--commit") { Required = true };
            var profile = new Option<string?>("--profile");
            var owner = new Option<string>("--owner") { Required = action != "evidence" };
            var lease = new Option<string>("--lease-id") { Required = action is "release" or "heartbeat" or "complete" };
            var ttl = new Option<int?>("--minutes");
            var retry = new Option<int?>("--retry-minutes");
            var stream = new Option<string?>("--channel");
            var command = new Command(action, action == "complete" ? "Read {outputs,files_reviewed,files_total} JSON on stdin." : action)
                { url, commit, profile, owner, lease, ttl, retry, stream };
            command.SetAction(async (p, ct) =>
            {
                var cache = new DiscoveryStore(sv.Config);
                var pr = p.GetValue(url)!;
                var sha = p.GetValue(commit)!;
                var group = p.GetValue(profile) ?? "default";
                var run = p.GetValue(owner)!;
                if (action == "evidence") { CliOutput.WriteJson(new { receipt = cache.Evidence(pr, sha, group) }); return; }
                var session = sv.ReviewService.GetSession(pr)?.Session;
                var current = action is "claim" or "complete" ? await sv.Inbox.FindCachedAsync(pr, ct, p.GetValue(stream) ?? "default") : null;
                if (action is "claim" or "complete" && (session?.Iteration.SourceCommit is string local && local != sha
                    || current?.Commit is string remote && remote != sha || session == null && current == null))
                    throw new ArgumentException("Open or discover this exact revision before claiming or completing it.");
                if (action == "claim")
                {
                    CliOutput.WriteJson(cache.Claim(pr, sha, group, run, p.GetValue(ttl) ?? 60, current?.Tokens?.RevisionToken));
                    return;
                }
                var data = action == "complete" ? JsonSerializer.Deserialize<Completion>(await CliOutput.Input.ReadToEndAsync(ct), LineOptions) : null;
                if (action == "complete" && session != null && data?.FilesTotal != session.Files.Count)
                    throw new ArgumentException("The reported file count does not match the session.");
                CliOutput.WriteJson(cache.UpdateClaim(action, pr, sha, group, run, p.GetValue(lease)!, p.GetValue(ttl) ?? 60,
                    p.GetValue(retry) ?? 0, data?.Outputs, data?.FilesReviewed ?? 0, data?.FilesTotal ?? 0, revisionToken: current?.Tokens?.RevisionToken));
            });
            review.Add(command);
        }
        root.Add(review);
    }
}

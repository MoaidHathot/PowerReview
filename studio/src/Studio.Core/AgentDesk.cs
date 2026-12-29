using PowerReview.Core.Models;
using PowerReview.Harness.PullRequests;
using PowerReviewer.Strategies;
using ReviewEvent = PowerReview.Harness.ReviewEvent;

namespace PowerReviewer.Studio;

public sealed partial class StudioDesk
{
    private static IReadOnlyDictionary<string,string> Specialists => ReviewPolicy.Specialists;

    private async Task<ReviewRequest> PrepareAsync(Assignment item, CancellationToken ct)
    {
        var mode = item.Mode switch
        {
            "drafts" => DeliveryMode.Drafts, "assessment" => DeliveryMode.Assessment,
            "independent" or "report" => DeliveryMode.Report,
            _ => throw new ArgumentException("Unknown delivery mode.")
        };
        if (item.SinceRun != null)
        {
            var original = RunFor(item.Address, item.SinceRun);
            if (original.Header.Request.Independent || item.Mode == "independent") throw new InvalidOperationException("Choose a collaborative baseline.");
            return await _api.ReviewNextAsync(item.SinceRun, false, mode, ct);
        }
        if (IsDocument(item.Address))
        {
            var doc = DocumentFor(item.Address);
            return await _api.PrepareAsync(null, doc.Path, null, null, doc.Version, null, item.Profile, DeliveryMode.Report, ct);
        }
        var url = await EnsureAsync(item.Address, true, ct);
        var snap = await Reviews.PrepareReviewSnapshotAsync(url, ct: ct);
        var request = await _api.PrepareAsync(url, null, null, null, snap.Id, null, item.Profile, mode, ct);
        return request with { Independent = item.Mode == "independent" };
    }

    private ReviewerProfile ComposeProfile(ReviewRequest request, Assignment item, bool legacyPlanning = false, bool legacyDefaults = false)
    {
        var cfg = _files.Reviewer;
        var legacy = legacyPlanning || legacyDefaults;
        var profile = legacy ? cfg.Resolve(request.Profile) : _api.SettingsFor(request).Profile;
        if (!legacy) profile = ReviewPolicy.Compose(profile with { Budget=Limits(profile,item) },Platform,cfg.Services,
            item.Depth ?? request.Depth, item.AllowCsharp!=false, request.Target.Module!="pr", Settings.LocalExperiments!=false);
        if (legacy && Settings.LocalExperiments==false && profile.Experiments is { } recipes &&
            (recipes.Runner is "local" or "trusted-local" || recipes.Runner==null && recipes.Image==null)) profile = profile with { Experiments=null };
        var agents = new Dictionary<string, AgentSettings>(profile.Agents ?? []);
        var inherited = agents.GetValueOrDefault("default") ?? new();
        foreach (var (key, focus) in Specialists) agents.TryAdd(key, inherited with { Instructions = inherited.Instructions + "\n" + focus });
        var strategy = profile.Strategy ?? new();
        if (!string.IsNullOrWhiteSpace(item.Strategy))
            strategy = strategy with { Planning = ReviewJson.Read<PlanningMode>(ReviewJson.Write(item.Strategy)) };
        var requested = SelectedRoles(item);
        if (legacyPlanning && item.Agent is { Length: > 0 } agent)
        {
            if (!agents.TryGetValue(agent, out var original)) throw new ArgumentException("Unknown configured agent.");
            strategy = strategy with { Specialists = [new(agent, original.Instructions ?? "Investigate the entire change from your specialty.")] };
        }
        else if (request.Question == null && !legacyPlanning)
        {
            Specialist Offer(string role) => new(role, Specialists.GetValueOrDefault(role) ?? $"Investigate the change as the {role} specialist.");
            if (requested.Any(role => !agents.ContainsKey(role))) throw new ArgumentException("Unknown configured agent.");
            strategy = strategy with
            {
                Specialists = requested.Length == 0 ? strategy.Specialists :
                    (legacy ? [] : strategy.Specialists ?? []).Concat(requested.Select(Offer)).DistinctBy(s=>s.Role).ToArray(),
                PlannerSpecialists = legacy && requested.Length > 0 ? [] : strategy.PlannerSpecialists ??
                    Specialists.Keys.Where(k => k != "editor").Select(Offer).ToArray()
            };
        }
        if (item.Model != null || item.Effort != null)
        {
            agents.TryAdd("default", new());
            foreach (var name in agents.Keys.ToArray())
                agents[name] = agents[name] with { Model = item.Model ?? agents[name].Model,
                    Effort = item.Model != null ? item.Effort : item.Effort ?? agents[name].Effort };
        }
        var allowed = (profile.OpenCodeServers ?? Settings.Connections).Intersect(Settings.Connections).ToArray();
        if (request.Agent != null && !agents.ContainsKey(request.Agent) && request.Agent is not ("whole" or "investigator" or "integrator" or "article" or "verifier"))
            throw new ArgumentException("Unknown agent. Select PowerReviewer or a configured role.");
        return profile with { Agents = agents, Strategy = strategy, OpenCodeServers = allowed,
            Budget = legacyPlanning ? profile.Budget : Limits(profile, item) };
    }

    private ReviewerHost Host(ReviewRequest request, ReviewerProfile profile, Action<string>? progress = null, bool legacyPlanning = false,
        Action<ReviewEvent>? watch = null, Reference[]? attached = null, AgentImage[]? images = null)
    {
        return new(Platform, _api.Store, profile, request, hooks: [e =>
        {
            watch?.Invoke(e);
            if (e.Kind == "connection_issue") progress?.Invoke("warning:" + e.Step);
            if (e.Kind is "agent" or "planned" or "experiment" or "recovering" or "retry_without_tools") progress?.Invoke(e.Step);
        }], openCodeConfig: _files.Reviewer.OpenCodeConfig, legacyPlanning: legacyPlanning, timeouts: _files.Reviewer.Services, attached: attached, images: images);
    }

    private async Task<ReviewReport> ExecuteAsync(QueueItem job, Action<string> started, Action<string> progress, CancellationToken ct)
    {
        var item = job.Assignment;
        var recovery = job.Run == null ? null : ResolveRecovery(job);
        var request = recovery?.Request ?? (await PrepareAsync(item, ct)) with { Depth=item.Depth };
        var profile = recovery?.Profile ?? ComposeProfile(request, item);
        if (recovery == null) request = request with { Depth = profile.Strategy?.Depth?.ToString().ToLowerInvariant() };
        if (recovery?.DeliveryOnly != true)
        {
            if (recovery != null && !IsDocument(item.Address))
            {
                progress(UrlParser.DetectProvider(item.Address) == ProviderType.AzDo ? "Refreshing Azure PR" : "Checking Git snapshot");
                await Reviews.RefreshAsync(item.Address, ct);
                ValidateSnapshot(item.Address, recovery.Run);
            }
            progress("Checking review model");
            await ValidateModelAsync(profile, item, ct);
            progress("Checking research connections");
            var sources = await ConnectionsAsync(profile, ct);
            foreach (var message in sources) progress("warning:" + message);
        }
        await using var host = Host(request, profile, progress, recovery?.LegacyPlanning == true);
        if (recovery != null)
            return await host.Harness.ResumeAsync(recovery.Run.Header.Id, recovery.Seconds, recovery.AgentSeconds, ct, recovery.Parallelism);
        var handle = host.Harness.Start(request, ct);
        started(handle.Id);
        return await handle.Completion;
    }

    private string Address(string url) => IsDocument(url) ? DocumentFor(url).Path : url;
    private ReviewRun RunFor(string url, string id)
    {
        var run = _api.Store.Open(id);
        if (!SameSubject(run.Header.Request.Target.Address, Address(url)) || run.Header.Request.Target.Workspace != _files.Workspace)
            throw new ArgumentException("Run belongs to another subject.");
        return run;
    }

    private object Runs(string url)
    {
        var session = IsDocument(url) ? null : Reviews.GetSession(url)?.Session;
        var current = session == null ? null : ReviewService.ComparisonId(session);
        var assessed = new HashSet<int>();
        var reviews = StoredReviews().Where(r => SameSubject(r.Address, url)).Select(r => (Review: r, Report: ReadReport(r.Run))).ToArray();
        var waiting = UnpublishedDrafts(session, reviews.Select(r => r.Report).OfType<ReviewReport>());
        return reviews.Select(row =>
        {
            var (review, report) = row;
            var run = review.Run;
            var h = review.Header;
            var followUps = report == null ? null : FollowUps(report, waiting);
            // Discuss follows the newest assessment per thread, regardless of
            // which older or independent report is being inspected in Agent.
            ThreadJudgment[]? judgments = null;
            if (current != null && report?.Version == current && report.ThreadReviews is {Length:>0} checks && checks.Any(c=>!assessed.Contains(c.ThreadId)))
            {
                report = _api.DisplayReport(run, report);
                judgments = report.ThreadReviews?.Where(t=>assessed.Add(t.ThreadId)).ToArray();
            }
            var origins = new Dictionary<string, object>();
            if (report != null)
            {
                foreach (var issue in report.Findings)
                {
                    var roles = report.Observations.Where(o => issue.Observations.Contains(o.Id))
                        .Select(o => RoleFor(report, o.Assignment)).OfType<string>().Distinct().ToArray();
                    origins[issue.Id] = new { roles, draft = DraftOf(report, issue.Id) };
                }
            }
            return new { h.Id, h.Reviewer, h.Started, h.Request.Independent, h.Request.Profile, h.Request.Parent,
                iteration = run.HasSubject ? run.Subject.Metadata.GetValueOrDefault("iteration") : null,
                completed = report != null, running = report == null && run.Running, origins, report?.Summary, report?.Version, judgments, followUps };
        }).ToArray();
    }

    // What the page shows of one review. Its events and evidence are hundreds of
    // files; they are read when somebody opens them.
    private object ReportFor(string url, string id)
    {
        var run = RunFor(url, id);
        return new { status = new { run = run.Header }, version = run.HasSubject ? run.Subject.Version : null,
            report = run.Completed ? _api.DisplayReport(run) : null };
    }

    // One damaged or incompatible report must not hide every other review of this PR.
    private static ReviewReport? ReadReport(ReviewRun run)
    {
        try { return run.Completed ? run.Report : null; }
        catch (Exception e) when (e is IOException or JsonException) { return null; }
    }

    private static string? DraftOf(ReviewReport report, string finding)
    {
        var index = Array.FindIndex(report.Drafts, d => d.Finding == finding);
        return index < 0 ? null : report.Receipt?.DraftIds.ElementAtOrDefault(index);
    }

    // A problem keeps one key through every later review, whatever number it gets
    // there. Find the drafts that still wait on this computer under each key.
    private static ILookup<string, string> UnpublishedDrafts(ReviewSession? session, IEnumerable<ReviewReport> reports) =>
        (from report in reports
         from finding in report.Findings
         let draft = DraftOf(report, finding.Id)
         where draft != null && session?.DraftOperations.GetValueOrDefault(draft) is { Status: not DraftStatus.Submitted }
         select (Key: report.FollowUps?.FirstOrDefault(f => f.CurrentFinding == finding.Id)?.Previous ?? $"{report.RunId}:{finding.Id}", draft))
        .ToLookup(row => row.Key, row => row.draft);

    /// <summary>What this review concluded about drafts written before it, and where each point can be read now.</summary>
    private static object[] FollowUps(ReviewReport report, ILookup<string, string> waiting) =>
        (report.FollowUps ?? []).Select(check => (check, drafts: waiting[check.Previous].Except(report.Receipt?.DraftIds ?? []).ToArray()))
        .Where(row => row.drafts.Length > 0).Select(object (row) =>
        {
            var finding = report.Findings.FirstOrDefault(f => f.Id == row.check.CurrentFinding);
            var (draft, thread) = CarrierOf(report, finding);
            return new
            {
                row.drafts, row.check.Outcome, row.check.Reason, row.check.Private, draft, thread,
                finding = finding == null ? null : new { finding.Id, finding.State, finding.Confidence, finding.Private, finding.Concern }
            };
        }).ToArray();

    // The comment that states a finding for the author: its own draft, the one that
    // covers it, or a discussion somebody already started about it.
    private static (string? Draft, int? Thread) CarrierOf(ReviewReport report, PowerReview.Harness.Finding? finding)
    {
        var seen = new HashSet<string>();
        while (finding != null && seen.Add(finding.Id))
        {
            if (DraftOf(report, finding.Id) is { } own) return (own, null);
            var peer = finding.Relations.FirstOrDefault(r => r.Kind is "already_discussed" or "additional_evidence")?.Target ?? "";
            if (peer.StartsWith("thread:", StringComparison.Ordinal) && int.TryParse(peer[7..], out var thread)) return (null, thread);
            if (peer.StartsWith("draft:", StringComparison.Ordinal)) return (peer[(peer.LastIndexOf(':') + 1)..], null);
            var cover = finding.Relations.FirstOrDefault(r => r.Kind == "covered_by")?.Target;
            finding = report.Findings.FirstOrDefault(f => f.Id == cover);
        }
        return default;
    }

    private static string? RoleFor(ReviewReport report, string assignment)
    {
        if (assignment.StartsWith("slice-", StringComparison.Ordinal) && int.TryParse(assignment[6..], out var i) && i > 0)
            return report.Plan.Slices.ElementAtOrDefault(i - 1)?.Role;
        return assignment switch { "whole" => "whole", "integration" => "integrator", _ => null };
    }

    private object EvidenceFor(string url, string id, string? finding, string? evidence)
    {
        var run = RunFor(url, id);
        if (evidence != null)
        {
            var part = run.Subject.Parts.FirstOrDefault(p => p.Id == evidence);
            if (part != null) return new { parts = new[] { part } };
            return new { evidence = new[] { run.GetEvidence(evidence) } };
        }
        if (finding != null) return _api.Explain(id, finding);
        return new { evidence = run.Evidence().ToArray() };
    }

    // Compact by message, never by cutting serialized JSON halfway through a
    // discussion. Keep the opening concern, focused reply and newest response.
    private static string DiscussionContext(CommentThread thread, int? focusId, int? sourceIteration,
        int? position, bool mapped, string? syncedAt, DraftOperation? draft, int budget)
    {
        var messages = thread.Comments.Where(c => !c.IsDeleted).OrderBy(c => c.Id).ToArray();
        if (messages.Length == 0) throw new InvalidOperationException("This discussion has no visible messages.");
        var priority = new[] { messages[0], messages.FirstOrDefault(c=>c.Id == focusId), messages[^1] }
            .OfType<Comment>().Concat(messages.Reverse()).DistinctBy(m=>m.Id).Take(100).ToArray();
        static string Abbreviate(string s, int cap) => s.Length <= cap ? s : s[..cap] + "…";
        var take = priority.Length;
        var cap = budget;
        while (true)
        {
            var text = ReviewJson.Write(new {
                threadId = thread.Id, thread.Status, sourceIteration, discussionSyncedAt = syncedAt,
                file = thread.FilePath, originalIteration = thread.Tracking?.OriginalIteration,
                positionIteration = position, mappedToSource = mapped,
                start = thread.LineStart ?? thread.LeftLineStart, end = thread.LineEnd ?? thread.LeftLineEnd,
                selectedCommentId = focusId, omittedMessages = messages.Length - take,
                localDraft = draft?.Body == null ? null : Abbreviate(draft.Body,cap),
                messages = priority.Take(take).OrderBy(c=>c.Id).Select(c => new {
                    c.Id, c.ParentCommentId, author = c.Author.Name, c.CreatedAt,
                    body = Abbreviate(c.Body,cap), abbreviated = c.Body.Length > cap
                })
            });
            if (text.Length <= budget) return text;
            if (take > 12) take = Math.Max(12, take / 2);
            else if (cap > 500) cap /= 2;
            else if (take > 3) take--;
            else if (cap > 64) cap /= 2;
            else return text;
        }
    }
}

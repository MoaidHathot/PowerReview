using PowerReview.Core.Configuration;
using PowerReview.Core.Models;
using ReviewEvent = PowerReview.Harness.ReviewEvent;
using PowerReview.Core.Services;
using PowerReview.Harness.Articles;
using PowerReview.Harness.PullRequests;
using PowerReviewer.Strategies;

namespace PowerReviewer;

public sealed class ReviewerApi(PowerReviewConfig platform, ReviewerConfig config)
{
    public RunStore Store { get; } = new(Path.Combine(ConfigLoader.GetWorkspaceDir(platform), "powerreviewer", "runs"));

    public QualityBaseline Baseline(string? profile = null, string? address = null) => QualityBaseline.Summarize(
        Store.List().Where(r => r.Request.Independent && !r.Request.PlanOnly && r.Request.Parent == null &&
            r.Request.Question == null && (profile == null || r.Request.Profile == profile) &&
            (address == null || r.Request.Target.Address == address)).Select(r => Store.Open(r.Id)));

    public ReviewReport DisplayReport(ReviewRun run, ReviewReport? report = null)
    {
        var stored = report ?? run.Report;
        if (stored.ThreadReviews is not {Length:>0}) return stored;
        var profile = config.Profiles?.GetValueOrDefault(run.Header.Request.Profile);
        return VerifiedReview.RecheckSaved(run, stored, profile?.Strategy, (profile?.Budget ?? new()).MaxInputChars);
    }

    public object Workbench(string id)
    {
        var run = Store.Open(id);
        if (!run.HasSubject) return new { status = run.Status, title = "Preparing review",
            metadata = new { url = run.Header.Request.Target.Address, workspace = platform.Workspace } };
        var subject = run.Subject;
        return new
        {
            status = run.Status, subject.Title, subject.Metadata, subject.Version, subject.Snapshot,
            report = run.Completed ? DisplayReport(run) : null, run.Ratings,
            locations = subject.Parts.ToDictionary(p => p.Id, p => p.Location),
            activity = run.Events().Where(e => e.Kind is "role" or "interrupted" or "retry" or "retry_without_tools" or "recovered_without_tools" or "tool_limit").ToArray(),
            history = run.History?.Reviews,
            experiments = run.Evidence().Where(e => e.Tool == "experiment").Select(e => new
            {
                e.Id, e.Assignment, e.ObservedAt, e.Result.Source, e.Result.Private,
                hypothesis = e.Input.Optional("hypothesis"), files = e.Input.TryGetProperty("edits", out var edits) && edits.ValueKind == System.Text.Json.JsonValueKind.Array
                    ? edits.EnumerateArray().Select(edit => edit.Required("path")).ToArray() : []
            }).ToArray()
        };
    }

    public async Task<ReviewRequest> PrepareAsync(string? url, string? article, LocalReview? local, string? repo,
        string? snapshot, string? since, string? profile, DeliveryMode delivery, CancellationToken ct)
    {
        if (article != null)
        {
            if (url != null || local != null || since != null || delivery == DeliveryMode.Drafts)
                throw new ArgumentException("Articles are reviewed independently, without PR options.");
            if (!Uri.TryCreate(article, UriKind.Absolute, out var uri) || uri.IsFile) article = Path.GetFullPath(article);
            return new(new("article", article, platform.Workspace, snapshot), profile ?? config.DefaultProfile);
        }

        using var module = new PullRequestModule(platform);
        var reviews = module.Reviews;
        if (local != null)
        {
            if (url != null) throw new ArgumentException("Choose a PR URL or a local comparison.");
            url = (await reviews.OpenLocalAsync(repo ?? Environment.CurrentDirectory, local, ct)).Session.PullRequest.Url;
        }
        url ??= reviews.SelectSession(null, Environment.CurrentDirectory);
        if (snapshot == null && UrlParser.DetectProvider(url) != ProviderType.Local)
            url = (await reviews.OpenAsync(url, repo, ct: ct)).Session.PullRequest.Url;
        var session = reviews.Session(url);
        profile ??= config.DefaultProfile;
        // Pin both endpoints now. A concurrently refreshed session must not silently replace this selection.
        snapshot ??= (await reviews.PrepareReviewSnapshotAsync(url, expectedSource: session.Iteration.SourceCommit,
            expectedTarget: session.Iteration.TargetCommit, ct: ct)).Id;
        return new(new("pr", session.PullRequest.Url, platform.Workspace, snapshot, since), profile, delivery);
    }

    public ResolvedReview ProfileFor(ReviewSession? session, string? requested = null, string? article = null)
    {
        var identity = new Dictionary<string,string> { ["workspace"] = platform.Workspace, ["module"] = session == null ? "article" : "pr" };
        if (session == null)
        {
            if (Uri.TryCreate(article, UriKind.Absolute, out var uri) && !uri.IsFile) identity["host"] = uri.IdnHost;
            return config.Layer(identity,requested);
        }
        identity["organization"] = session.Provider.Organization;
        identity["project"] = session.Provider.Project;
        identity["repository"] = session.Provider.Repository;
        identity["provider"] = session.Provider.Type.ToString();
        identity["target_branch"] = session.PullRequest.TargetBranch;
        if (session.Git.RepoPath != null) identity["path"] = Path.GetFullPath(session.Git.RepoPath);
        return config.Layer(identity,requested);
    }

    public ResolvedReview SettingsFor(ReviewRequest request)
    {
        if (request.Target.Module == "article") return ProfileFor(null,request.Profile,request.Target.Address);
        if (config.Bindings is not { Length: > 0 }) return config.Layer(new(),request.Profile);
        using var module = new PullRequestModule(platform);
        // A conversation that doesn't look at the review still belongs to its repository, and follows the rules made for it.
        if (request.Target.Module == "chat")
            return UrlParser.Parse(request.Target.Address) != null && module.Reviews.GetSession(request.Target.Address)?.Session is { } about ? ProfileFor(about,request.Profile) :
                config.Layer(new() { ["workspace"] = platform.Workspace, ["module"] = "chat" },request.Profile);
        return ProfileFor(module.Reviews.Session(request.Target.Address),request.Profile);
    }

    public async Task<ReviewRequest> ReviewNextAsync(string runId, bool full, DeliveryMode delivery, CancellationToken ct)
    {
        var run = Store.Open(runId);
        var original = run.Header.Request;
        if (!run.Completed || original.Target.Module != "pr" || original.Parent != null || original.PlanOnly || original.Independent)
            throw new ArgumentException("Choose a completed non-independent PR review as baseline.");
        using var module = new PullRequestModule(platform);
        string url = original.Target.Address;
        if (UrlParser.DetectProvider(url) == ProviderType.Local) await module.Reviews.RefreshAsync(url, ct);
        return await PrepareAsync(url, null, null, null, null, full ? null : run.Report.Snapshot, original.Profile, delivery, ct);
    }

    public async Task<ReviewReport> ExecuteAsync(ReviewRequest request, CancellationToken ct, string? resume = null,
        Action<string>? started = null, bool interactiveAgent = false, Action<ReviewEvent>? progress = null)
    {
        if (request.Target.Workspace != platform.Workspace) throw new InvalidOperationException("Select the original workspace.");
        var profile = ReviewPolicy.Compose(SettingsFor(request).Profile,platform,config.Services,request.Depth,article:request.Target.Module=="article");
        var budget = profile.Budget ?? new();
        if (resume == null) request = request with { Depth = profile.Strategy?.Depth?.ToString().ToLowerInvariant() };
        if (resume != null)
            profile = ReviewerHost.MatchForResume(profile, Store.Open(resume).Header, interactiveAgent)
                ?? (config.Bindings is not {Length:>0} ? ReviewerHost.MatchForResume(config.Resolve(request.Profile),Store.Open(resume).Header,interactiveAgent) : null)
                ?? throw new InvalidOperationException("Reviewer configuration changed. Start a new run or replay the original.");
        await using var host = new ReviewerHost(platform, Store, profile, request, interactiveAgent,
            progress == null ? null : [progress], config.OpenCodeConfig, timeouts: config.Services);
        if (resume != null)
        {
            started?.Invoke(resume);
            return await host.Harness.ResumeAsync(resume, budget.Seconds, budget.AgentSeconds, ct, budget.Parallelism);
        }
        var handle = host.Harness.Start(request, ct);
        started?.Invoke(handle.Id);
        return await handle.Completion;
    }

    public ReviewRequest FollowUp(string runId, string question, Location? location = null, string? overlay = null,
        string? finding = null, string? profile = null)
    {
        if (string.IsNullOrWhiteSpace(question)) throw new ArgumentException("Provide a question.");
        var run = Store.Open(runId);
        if (finding != null)
        {
            var issue = run.Report.Findings.Single(f => f.Id == finding);
            location = issue.Concern.Location;
            question = $"{question}\nFocus on this finding: {ReviewJson.Write(issue)}";
        }
        return new(run.Header.Request.Target, profile ?? run.Header.Request.Profile, Question: question, Selection: location,
            Overlay: overlay, Parent: runId);
    }

    public object Explain(string runId, string finding)
    {
        var run = Store.Open(runId);
        var report = run.Report;
        var issue = report.Findings.SingleOrDefault(f => f.Id == finding) ?? throw new ArgumentException("Finding not found.");
        var evidence = issue.Concern.Evidence.ToHashSet();
        return new
        {
            report.RunId, report.Snapshot, issue,
            observations = report.Observations.Where(o => issue.Observations.Contains(o.Id)),
            follow_ups = report.FollowUps?.Where(f => f.CurrentFinding == issue.Id),
            parts = run.Subject.Parts.Where(p => evidence.Contains(p.Id)),
            evidence = run.Evidence().Where(e => evidence.Contains(e.Id)),
            draft = report.Drafts.FirstOrDefault(d => d.Finding == finding)
        };
    }

    public async Task<object> ExperimentAsync(string runId, string? experimentId, bool reproduce, string? variant,
        string? file, CancellationToken ct)
    {
        var run = Store.Open(runId);
        var subject = run.Subject;
        var profile = ReviewPolicy.Compose(SettingsFor(run.Header.Request).Profile,platform,config.Services,article:run.Header.Request.Target.Module=="article");
        using var module = run.Header.Request.Target.Module == "pr" ? new PullRequestModule(platform) : null;
        ExperimentDefinition? plan = null;
        bool scratch = false;
        if (experimentId != null)
        {
            var evidence = run.GetEvidence(experimentId);
            if (evidence.Tool != "experiment") throw new ArgumentException("Expected experiment evidence.");
            plan = ReviewJson.Read<ExperimentDefinition>(evidence.Input.GetRawText());
            scratch = evidence.Result.Source.StartsWith("scratch:", StringComparison.Ordinal);
        }
        if (reproduce)
        {
            if (plan == null || profile.Experiments == null) throw new ArgumentException("Supply --experiment and the originating profile.");
            if (scratch != (profile.Experiments.ScratchRecipes?.ContainsKey(plan.Recipe) == true))
                throw new InvalidOperationException("The recipe's workspace type has changed.");
            var runner = new ExperimentRunner(module, platform, profile.Experiments, profile.TempDirectory, config.Services);
            return await runner.RunTrackedAsync(subject, plan, runId, "reproduce", ct, fresh: true);
        }
        variant ??= scratch ? "scratch" : plan?.Edits is { Length: > 0 } ? "variant" : "source";
        if (variant is not ("source" or "base" or "variant" or "scratch") || variant == "variant" && (plan == null || scratch) ||
            variant == "scratch" && !scratch)
            throw new ArgumentException("Choose source, base, or supply the matching experiment for variant or scratch.");
        if (file != null) Playground.LocalPath(".", file);
        using var artifact = module == null ? null : new PowerReviewArtifactStore(platform, profile.TempDirectory)
            .Create(subject, runId, "playground", editable: true);
        string directory, revision;
        if (variant == "scratch")
        {
            revision = ReviewJson.Hash(plan!.Edits);
            directory = await Playground.CreateScratchAsync(plan.Edits, ct, profile.TempDirectory, artifact);
        }
        else
        {
            var root = module?.Repository(subject) ?? throw new InvalidOperationException("Repository playground needs a local repository.");
            revision = subject.Metadata[variant == "base" ? "base" : "source"];
            directory = await Playground.CreateAsync(root, revision, variant == "variant" ? plan?.Edits : null, ct, profile.TempDirectory, artifact);
        }
        artifact?.Retain();
        return new { directory, revision, variant, artifact_id = artifact?.Id, path = file == null ? null : Playground.LocalPath(directory, file) };
    }

    public object Compare(string left, string right)
    {
        var a = Store.Open(left).Report;
        var b = Store.Open(right).Report;
        if (a.Version != b.Version) throw new ArgumentException("Select two runs of the same version.");
        static object Summary(ReviewReport report) => new
        {
            report.RunId, report.Reviewer, report.Snapshot, report.Usage, report.Conclusion,
            covered = report.Coverage.Count(c => c.State == CoverageState.Reviewed), total = report.Coverage.Length,
            observations = report.Observations.Length, verified = report.Findings.Count(f => f.State == FindingState.Confirmed),
            drafts = report.Drafts.Length, issues = report.Findings.Select(f => new { f.Id, f.State, f.Concern.Title, f.Concern.Location })
        };
        return new { left = Summary(a), right = Summary(b) };
    }
}

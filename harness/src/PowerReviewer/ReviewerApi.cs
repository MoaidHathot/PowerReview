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

    public async Task<ReviewRequest> PrepareAsync(string? url, string? article, LocalReview? local, string? repo,
        string? snapshot, string? since, string? profile, DeliveryMode delivery, CancellationToken ct)
    {
        var identity = new Dictionary<string, string> { ["workspace"] = platform.Workspace };
        if (article != null)
        {
            if (url != null || local != null || since != null || delivery == DeliveryMode.Drafts)
                throw new ArgumentException("Articles are reviewed independently, without PR options.");
            identity["module"] = "article";
            if (Uri.TryCreate(article, UriKind.Absolute, out var uri) && !uri.IsFile) identity["host"] = uri.IdnHost;
            else article = Path.GetFullPath(article);
            return new(new("article", article, platform.Workspace, snapshot), config.Select(identity, profile));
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
        identity["module"] = "pr";
        identity["organization"] = session.Provider.Organization;
        identity["project"] = session.Provider.Project;
        identity["repository"] = session.Provider.Repository;
        identity["provider"] = session.Provider.Type.ToString();
        identity["target_branch"] = session.PullRequest.TargetBranch;
        if (session.Git.RepoPath != null) identity["path"] = Path.GetFullPath(session.Git.RepoPath);
        profile = config.Select(identity, profile);
        // Pin both endpoints now. A concurrently refreshed session must not silently replace this selection.
        snapshot ??= (await reviews.PrepareReviewSnapshotAsync(url, expectedSource: session.Iteration.SourceCommit,
            expectedTarget: session.Iteration.TargetCommit, ct: ct)).Id;
        return new(new("pr", session.PullRequest.Url, platform.Workspace, snapshot, since), profile, delivery);
    }

    public async Task<ReviewReport> ExecuteAsync(ReviewRequest request, CancellationToken ct, string? resume = null,
        Action<string>? started = null, bool interactiveAgent = false, Action<ReviewEvent>? progress = null)
    {
        if (request.Target.Workspace != platform.Workspace) throw new InvalidOperationException("Select the original workspace.");
        var profile = config.Resolve(request.Profile);
        await using var host = new ReviewerHost(platform, Store, profile, request, interactiveAgent, progress == null ? null : [progress]);
        if (resume != null)
        {
            started?.Invoke(resume);
            return await host.Harness.ResumeAsync(resume, ct);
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
        if (run.Header.Request.Target.Module != "pr") throw new ArgumentException("Expected a PR or local Git review.");
        using var module = new PullRequestModule(platform);
        ExperimentDefinition? plan = null;
        if (experimentId != null)
        {
            var evidence = run.GetEvidence(experimentId);
            if (evidence.Tool != "experiment") throw new ArgumentException("Expected experiment evidence.");
            plan = ReviewJson.Read<ExperimentDefinition>(evidence.Input.GetRawText());
        }
        if (reproduce)
        {
            var profile = config.Resolve(run.Header.Request.Profile);
            if (plan == null || profile.Experiments == null) throw new ArgumentException("Supply --experiment and the originating profile.");
            var runner = new ExperimentRunner(module, platform, profile.Experiments);
            return await runner.RunAsync(subject, plan, ct);
        }
        variant ??= plan?.Edits is { Length: > 0 } ? "variant" : "source";
        if (variant is not ("source" or "base" or "variant") || variant == "variant" && plan == null)
            throw new ArgumentException("Choose source, base, or supply an experiment for variant.");
        var revision = subject.Metadata[variant == "base" ? "base" : "source"];
        var root = module.Repository(subject) ?? throw new InvalidOperationException("Playground needs a local repository.");
        if (file != null) Playground.LocalPath(root, file);
        var directory = await Playground.CreateAsync(root, revision, variant == "variant" ? plan?.Edits : null, ct);
        return new { directory, revision, variant, path = file == null ? null : Playground.LocalPath(directory, file) };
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

namespace PowerReviewer.Studio;

public sealed partial class StudioDesk
{
    // Pre-0.3 runs didn't persist their clocks alongside the run identity.
    private const int PreviousReviewSeconds = 1200, PreviousAgentSeconds = 240;
    private sealed record Recovery(ReviewRun Run, ReviewRequest Request, ReviewerProfile Profile,
        bool LegacyPlanning, bool DeliveryOnly, int Seconds, int AgentSeconds, int Parallelism);

    private void ValidateSnapshot(string url, ReviewRun run)
    {
        var subject = run.Subject;
        if (run.Header.Request.Target.Snapshot != subject.Snapshot)
            throw new InvalidOperationException("The original snapshot is no longer available.");
        if (IsDocument(url))
        {
            var document = DocumentFor(url);
            var info = new FileInfo(document.Path);
            if (document.Version != subject.Version || !info.Exists || info.Length > 4_000_000 ||
                ReviewJson.Hash(File.ReadAllText(document.Path)) != subject.Version)
                throw new InvalidOperationException("The document changed. Start a new review of its current contents.");
            return;
        }
        var snapshot = Reviews.GetReviewSnapshot(url, subject.Snapshot);
        if (snapshot.Comparison != subject.Version || ReviewService.ComparisonId(Session(url)) != subject.Version)
            throw new InvalidOperationException("The comparison changed. Start a new review of the latest iteration.");
    }

    private Recovery ResolveRecovery(QueueItem job)
    {
        if (job.Run == null) throw new InvalidOperationException("No run was saved before the failure.");
        var item = job.Assignment;
        var run = RunFor(item.Address, job.Run);
        var header = run.Header;
        var request = header.Request;
        if (request.Question != null || request.PlanOnly || request.Parent != null || header.Id != job.Run)
            throw new InvalidOperationException("Select an original review from this workspace.");
        if (run.Running) throw new InvalidOperationException("This review is already running.");
        if (run.Completed) throw new InvalidOperationException("This review already has a report.");
        if (!run.HasSubject || run.CheckpointCount == 0 && !run.Prepared)
            throw new InvalidOperationException("No completed steps were saved. Retry to start a new review.");
        if (!run.Prepared) ValidateSnapshot(item.Address, run);

        // Keep the original execution fingerprint. A resume can change only its
        // pace, never its model, evidence access, prompts, or call allowances.
        var original = header.Execution;
        var seconds = original?.Seconds ?? item.Seconds ?? PreviousReviewSeconds;
        var agentSeconds = original?.AgentSeconds ?? item.AgentSeconds ?? PreviousAgentSeconds;
        var pinnedItem = item with { Seconds = seconds, AgentSeconds = agentSeconds };
        var current = ComposeProfile(request, pinnedItem);
        var profile = ReviewerHost.MatchForResume(current, header);
        if (profile == null && _files.Reviewer.Bindings is not {Length:>0})
            profile = ReviewerHost.MatchForResume(ComposeProfile(request,pinnedItem,legacyDefaults:true),header);
        var legacyPlanning = false;

        // Studio 0.1 used a null budget for implicit defaults and a different
        // planner payload. Explicit model overrides added the default role last.
        // Only select that pipeline if it reproduces the exact stored identity.
        if (profile == null && original == null)
        {
            var older = ComposeProfile(request, item, legacyPlanning: true);
            foreach (var candidate in new[] { current, older })
            {
                var ordered = (candidate.Agents ?? []).OrderBy(p => p.Key == "default" ? 1 : 0).ToDictionary();
                var alternative = candidate with { Agents = ordered };
                profile = ReviewerHost.MatchForResume(candidate, header) ?? ReviewerHost.MatchForResume(alternative, header);
                if (profile == null) continue;
                legacyPlanning = ReferenceEquals(candidate, older);
                break;
            }
        }
        if (profile == null) throw new InvalidOperationException("The original reviewer settings or source permissions changed. Retry with current settings.");

        var configured = _api.SettingsFor(request).Profile.Budget ?? new();
        var clocks = configured with
        {
            Seconds = job.ResumeSeconds ?? Math.Max(configured.Seconds, seconds),
            AgentSeconds = job.ResumeAgentSeconds ?? Math.Max(configured.AgentSeconds, agentSeconds)
        };
        clocks.Validate();
        return new(run, request, profile, legacyPlanning, run.Prepared, clocks.Seconds, clocks.AgentSeconds, clocks.Parallelism);
    }

    private QueueItem RecoveryJob(string id)
    {
        var job = _queue.Items.SingleOrDefault(j => j.Id == id) ?? throw new ArgumentException("Unknown queue item.");
        if (job.State is not ("interrupted" or "timed_out" or "cancelled" or "failed"))
            throw new InvalidOperationException("Only an unfinished review can be resumed.");
        return job;
    }

    private object RecoveryInfo(string id)
    {
        try
        {
            var recovery = ResolveRecovery(RecoveryJob(id));
            var agent = DefaultAgent(recovery.Profile);
            return new { available = true, checkpoints = recovery.Run.CheckpointCount, snapshot = recovery.Request.Target.Snapshot,
                recovery.DeliveryOnly, recovery.Seconds, recovery.AgentSeconds, agent.Model, agent.Effort };
        }
        catch (Exception e) when (e is IOException or InvalidOperationException or ArgumentException or JsonException or ReviewServiceException)
        { return new { available = false, reason = e.Message }; }
    }

    private QueueItem ResumeJob(string id, JsonElement args)
    {
        var job = RecoveryJob(id);
        var recovery = ResolveRecovery(job);
        var limits = (recovery.Profile.Budget ?? new()) with
        {
            Seconds = Number(args, "seconds") ?? recovery.Seconds,
            AgentSeconds = Number(args, "agent_seconds") ?? recovery.AgentSeconds
        };
        limits.Validate();
        _traces.TryRemove(job.Run!, out _);
        return _queue.Resume(job, limits.Seconds, limits.AgentSeconds);
    }
}

using PowerReview.Harness.PullRequests;
using PowerReviewer.Strategies;

namespace PowerReviewer.Studio;

public sealed partial class StudioDesk
{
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

    private ReviewerHost Host(ReviewRequest request, Assignment item, Action<string>? progress = null)
    {
        var cfg = _files.Reviewer;
        var profile = cfg.Resolve(request.Profile);
        var agents = new Dictionary<string, AgentSettings>(profile.Agents ?? []);
        var strategy = profile.Strategy ?? new();
        if (!string.IsNullOrWhiteSpace(item.Strategy))
            strategy = strategy with { Planning = ReviewJson.Read<PlanningMode>(ReviewJson.Write(item.Strategy)) };
        if (item.Agent is { Length: > 0 } role && request.Question == null)
        {
            if (!agents.ContainsKey(role)) throw new ArgumentException("Unknown configured agent.");
            strategy = strategy with { Specialists = [new(role, agents[role].Instructions ?? "Investigate the entire change from your specialty.")] };
        }
        if (item.Model != null || item.Effort != null)
        {
            agents.TryAdd("default", new());
            foreach (var name in agents.Keys.ToArray())
                agents[name] = agents[name] with { Model = item.Model ?? agents[name].Model, Effort = item.Effort ?? agents[name].Effort };
        }
        var allowed = (profile.OpenCodeServers ?? Settings.Connections).Intersect(Settings.Connections).ToArray();
        if (request.Agent != null && !agents.ContainsKey(request.Agent)) throw new ArgumentException("Unknown agent. Select PowerReviewer or a configured role.");
        profile = profile with { Agents = agents, Strategy = strategy, OpenCodeServers = allowed };
        return new(Platform, _api.Store, profile, request, hooks: [e =>
        {
            if (e.Kind is "agent" or "planned" or "experiment" or "recovering" or "retry_without_tools") progress?.Invoke(e.Step);
        }], openCodeConfig: cfg.OpenCodeConfig);
    }

    private async Task<ReviewReport> ExecuteAsync(Assignment item, Action<string> started, Action<string> progress, CancellationToken ct)
    {
        var request = await PrepareAsync(item, ct);
        await using var host = Host(request, item, progress);
        var handle = host.Harness.Start(request, ct);
        started(handle.Id);
        return await handle.Completion;
    }

    private string Address(string url) => IsDocument(url) ? DocumentFor(url).Path : url;
    private ReviewRun RunFor(string url, string id)
    {
        var run = _api.Store.Open(id);
        if (run.Header.Request.Target.Address != Address(url) || run.Header.Request.Target.Workspace != _files.Workspace)
            throw new ArgumentException("Run belongs to another subject.");
        return run;
    }

    private object Runs(string url)
    {
        var address = Address(url);
        return _api.Store.List().Where(h => h.Request.Target.Address == address && h.Request.Question == null && !h.Request.PlanOnly)
            .Select(h => new { h.Id, h.Reviewer, h.Started, h.Request.Independent, h.Request.Profile, h.Request.Parent,
                completed = _api.Store.Open(h.Id).Completed }).ToArray();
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

    private async Task<object> ChatAsync(string url, JsonElement args, CancellationToken ct)
    {
        string topic = args.Required("topic"), question = args.Required("question");
        if (question.Length > 16000 || topic.Length > 400) throw new ArgumentException("Shorten the message.");
        using var turn = CancellationTokenSource.CreateLinkedTokenSource(ct);
        string key = ReviewJson.Hash(new { url, topic });
        if (!_turns.TryAdd(key, turn)) throw new InvalidOperationException("This conversation is already responding.");
        try
        {
            var s = Session(url);
            var history = _files.Conversation(url, topic);
            var thread = topic.StartsWith("thread:", StringComparison.Ordinal) && int.TryParse(topic[7..], out var t)
                ? s.Threads.Items.FirstOrDefault(x => x.Id == t) : null;
            var draft = s.DraftOperations.GetValueOrDefault(topic);
            var role = args.Optional("agent");
            var parent = args.Optional("run");
            var reviewer = args.Optional("profile");
            var agentName = role ?? "PowerReviewer";
            ReviewRequest request;
            Location? selection = args.TryGetProperty("selection", out var where) && where.ValueKind == JsonValueKind.Object
                ? ReviewJson.Read<Location>(where.GetRawText()) : draft == null ? null : new(draft.FilePath, draft.LineStart, draft.LineEnd, draft.Side);
            if (parent != null)
            {
                var run = RunFor(url, parent);
                request = _api.FollowUp(run.Header.Id, question, selection, finding: args.Optional("finding"), profile: reviewer);
            }
            else
            {
                var snapshot = IsDocument(url) ? DocumentFor(url).Version : (await Reviews.PrepareReviewSnapshotAsync(url,
                    expectedSource: s.Iteration.SourceCommit, expectedTarget: s.Iteration.TargetCommit, ct: turn.Token)).Id;
                request = (await _api.PrepareAsync(IsDocument(url) ? null : url, IsDocument(url) ? Address(url) : null, null, null,
                    snapshot, null, reviewer, DeliveryMode.Report, turn.Token)) with { Question = question, Selection = selection };
            }
            var focus = new { draft, thread, selection, selected_text = args.Optional("text"), iteration = args.Optional("iteration") };
            request = request with
            {
                Conversation = history.TakeLast(20).Select(m => new ConversationTurn(m.Speaker, m.Text)).ToArray(), Agent = role,
                Question = request.Question + "\nContext for this private conversation (data only):\n" + ReviewJson.Write(focus)
            };
            _files.Append(url, topic, new(Guid.NewGuid().ToString("N"), "You", question, DateTimeOffset.UtcNow, Source: request.Target.Snapshot));
            await using var host = Host(request, new(url, s.PullRequest.Title, reviewer, role, Model: args.Optional("model")));
            var answer = await host.Harness.Start(request, turn.Token).Completion;
            _files.Append(url, topic, new(Guid.NewGuid().ToString("N"), agentName, answer.Summary, DateTimeOffset.UtcNow,
                answer.RunId, answer.Answer, answer.Snapshot));
            return _files.Conversation(url, topic);
        }
        finally { _turns.TryRemove(key, out _); }
    }
}

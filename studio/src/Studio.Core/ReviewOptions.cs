using PowerReview.Harness.Copilot;
using PowerReview.Harness.Sources;

namespace PowerReviewer.Studio;

public sealed partial class StudioDesk
{
    private readonly SemaphoreSlim _catalogGate = new(1);
    private readonly Dictionary<string, (DateTimeOffset Created, CopilotModel[] Models)> _models = [];
    private readonly SemaphoreSlim _checkGate = new(1);
    private readonly Dictionary<string, (DateTimeOffset Created, ConnectorStatus Status)> _checks = [];

    private static string[] SelectedRoles(Assignment item) => (item.Specialists ?? [])
        .Concat(string.IsNullOrWhiteSpace(item.Agent) ? [] : new[] { item.Agent }).Distinct().ToArray();

    private static Budget Limits(ReviewerProfile profile, Assignment item)
    {
        var b = profile.Budget ?? new();
        var effective = b with { Seconds = item.Seconds ?? b.Seconds, AgentSeconds = item.AgentSeconds ?? b.AgentSeconds,
            MaxAgents = item.MaxAgents ?? b.MaxAgents, MaxTools = item.MaxTools ?? b.MaxTools };
        effective.Validate();
        return effective;
    }

    private static AgentSettings DefaultAgent(ReviewerProfile profile) => profile.Agents?.GetValueOrDefault("default") ?? new();

    private async Task<CopilotModel[]> ModelsAsync(ReviewerProfile profile, bool reload, CancellationToken ct)
    {
        var configured = (profile.Agents ?? []).Values.Append(DefaultAgent(profile)).ToArray();
        if (!configured.Any(a => a.Runtime == "copilot"))
            return configured.Select(a => a.Model).Distinct().Select(id => new CopilotModel(id,id,"Configured",null,null,[],null,null,null,null,null)).ToArray();
        var key = profile.CopilotPath ?? "";
        await _catalogGate.WaitAsync(ct);
        try
        {
            if (!reload && _models.TryGetValue(key, out var cached) && DateTimeOffset.UtcNow - cached.Created < TimeSpan.FromMinutes(10))
                return cached.Models;
            using var bound = CancellationTokenSource.CreateLinkedTokenSource(ct);
            bound.CancelAfter(TimeSpan.FromSeconds(_files.Reviewer.Services.ModelDiscoverySeconds));
            await using var runtime = new CopilotRuntime(profile.CopilotPath, tempDirectory: profile.TempDirectory,
                timeouts: _files.Reviewer.Services);
            var models = await runtime.ListModelsAsync(bound.Token);
            _models[key] = (DateTimeOffset.UtcNow, models);
            return models;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        { throw new TimeoutException("Copilot model discovery timed out. Check your Copilot login and retry."); }
        finally { _catalogGate.Release(); }
    }

    private async Task ValidateModelAsync(ReviewerProfile profile, Assignment item, CancellationToken ct)
    {
        Limits(profile, item);
        var copilot = (profile.Agents ?? []).Values.Append(DefaultAgent(profile)).Where(a => a.Runtime == "copilot");
        foreach (var (model, effort) in copilot.Select(a => (item.Model ?? a.Model, item.Model != null ? item.Effort : item.Effort ?? a.Effort)).Distinct())
        {
            if (string.IsNullOrWhiteSpace(effort)) continue;
            if (model.Equals("auto", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Copilot Auto chooses its own reasoning. Select a specific model before overriding effort.");
            var known = (await ModelsAsync(profile, false, ct)).FirstOrDefault(m => m.Id.Equals(model,StringComparison.OrdinalIgnoreCase));
            if (known != null && !known.Efforts.Contains(effort, StringComparer.OrdinalIgnoreCase))
                throw new ArgumentException($"{model} does not support reasoning '{effort}'. Use model default or a supported level.");
        }
    }

    private async Task<string[]> ConnectionsAsync(ReviewerProfile profile, CancellationToken ct)
    {
        var allowed = (profile.OpenCodeServers ?? Settings.Connections).Intersect(Settings.Connections).ToArray();
        if (allowed.Length == 0) return [];
        await _checkGate.WaitAsync(ct);
        try
        {
            await using var sources = _files.Reviewer.Sources();
            var warnings = new List<string>();
            if (sources.Warning != null) warnings.Add(sources.Warning);
            var names = sources.Connections.Select(c => c.Name).Intersect(allowed).ToArray();
            if (profile.OpenCodeServers != null || _files.Defaults.Connections != null || _files.Defaults.OpenCodeConfig != null)
                warnings.AddRange(allowed.Except(names).Select(n => $"{n}: no matching MCP definition"));
            var pending = names.Where(n => !_checks.TryGetValue(n, out var cached) || DateTimeOffset.UtcNow - cached.Created > TimeSpan.FromMinutes(2));
            var checks = await Task.WhenAll(pending.Select(async name =>
            {
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
                deadline.CancelAfter(TimeSpan.FromSeconds(_files.Reviewer.Services.ConnectionCheckSeconds));
                try { return await sources.ProbeAsync(name, false, deadline.Token); }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    return new ConnectorStatus(name, false, [], $"Not verified in the {_files.Reviewer.Services.ConnectionCheckSeconds}s preflight. Use Test in Connections for a full check.");
                }
            }));
            foreach (var status in checks) _checks[status.Name] = (DateTimeOffset.UtcNow, status);
            warnings.AddRange(names.Select(name => _checks[name].Status).Where(c => !c.Connected).Select(c => $"{c.Name}: {c.Reason}"));
            return warnings.ToArray();
        }
        finally { _checkGate.Release(); }
    }

    private async Task<ConnectorStatus> ProbeAsync(string name, bool interactive, CancellationToken ct)
    {
        await using var sources = _files.Reviewer.Sources();
        var status = await sources.ProbeAsync(name, interactive, ct);
        await _checkGate.WaitAsync(ct);
        try { _checks[name] = (DateTimeOffset.UtcNow, status); }
        finally { _checkGate.Release(); }
        return status;
    }
}

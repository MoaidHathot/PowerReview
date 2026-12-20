using System.Text.Json;
using PowerReview.Core.Models;
using PowerReview.Core.Providers.AzureDevOps;

namespace PowerReview.Core.Services;

public sealed partial class ReviewService
{
    private async Task<(ReviewSession Session, AzDoProvider Azure)> RemoteAsync(string url, CancellationToken ct, ReviewSession? loaded = null)
    {
        var (session, provider) = await ResolveSessionAndProviderAsync(url, ct, loaded);
        return (session, provider as AzDoProvider ?? throw new ReviewServiceException("Requires Azure DevOps."));
    }

    public async Task<CheckReport> GetChecksAsync(string url, bool details = false, CancellationToken ct = default)
    {
        var (s, azure) = await RemoteAsync(url, ct);
        var checks = await azure.ChecksAsync(s.PullRequest, s.Iteration.SourceCommit, details, ct);
        using var lck = _store.AcquireLock(s.Id);
        var current = ResolveSession(url);
        if (current.Iteration.SourceCommit != checks.Commit) throw new ReviewServiceException("New iteration during checks; retry.");
        current.Checks = checks;
        _store.Save(current);
        return checks;
    }

    public async Task<List<JsonElement>> CommitsAsync(string url, CancellationToken ct = default)
    {
        var (s, azure) = await RemoteAsync(url, ct);
        return await azure.CommitsAsync(s.PullRequest.Id, ct);
    }

    public async Task<List<IterationMeta>> IterationsAsync(string url, CancellationToken ct = default)
    {
        var s = ResolveSession(url);
        if (s.LocalReview != null) return s.Review.Iterations;
        var (_, azure) = await RemoteAsync(url, ct);
        var iterations = await azure.IterationsAsync(s.PullRequest.Id, ct);
        using var lck = _store.AcquireLock(s.Id);
        s = ResolveSession(url);
        s.Review.Iterations = iterations;
        _store.Save(s);
        return iterations;
    }

    public async Task ManageAsync(string url, string action, string? value = null, string strategy = "noFastForward", CancellationToken ct = default)
    {
        var (s, azure) = await RemoteAsync(url, ct);
        await azure.ManageAsync(s.PullRequest, action, value, s.Iteration.SourceCommit, strategy, ct);
        using var lck = _store.AcquireLock(s.Id);
        s = ResolveSession(url);
        s.Checks = null;
        s.History.Add(new(Timestamp(), action));
        _store.Save(s);
    }
}

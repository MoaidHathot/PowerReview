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

    public async Task<byte[]> DownloadReviewImageAsync(string url, string file, string commit, CancellationToken ct = default)
    {
        var session = ResolveSession(url);
        if (!IsObjectId(commit) || !session.Review.Iterations.Append(session.Iteration).Any(it => it.SourceCommit == commit) ||
            Path.GetExtension(file).ToLowerInvariant() is not (".png" or ".jpg" or ".jpeg" or ".gif" or ".webp") ||
            file.Contains('\\') || file.Contains(':') || file.Split('/').Any(s => s is ".." or "." or ""))
            throw new ArgumentException("Choose a repository image from a known iteration.");
        var (_, azure) = await RemoteAsync(url, ct, session);
        return await azure.DownloadAtCommitAsync(file, commit, 8_000_000, ct);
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

    /// <summary>Read positions for an alternate comparison without replacing the
    /// latest threads, acknowledgements or classification snapshot.</summary>
    public async Task<List<CommentThread>> ComparisonThreadsAsync(string url, int? from, int? to, CancellationToken ct = default)
    {
        var session = ResolveSession(url);
        if (session.LocalReview != null || from == null && (to == null || to == session.Iteration.Id)) return session.Threads.Items;
        int end = to ?? session.Iteration.Id ?? throw new ReviewServiceException("Select an iteration.");
        if (end <= 0 || from <= 0 || from >= end || end > session.Iteration.Id) throw new ArgumentException("Invalid iteration range.");
        var (_, azure) = await RemoteAsync(url, ct, session);
        return await azure.GetTrackedThreadsAsync(session.PullRequest.Id, end, from, ct);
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

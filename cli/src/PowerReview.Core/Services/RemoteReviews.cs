using System.Text.Json;
using PowerReview.Core.Models;
using PowerReview.Core.Providers;
using PowerReview.Core.Providers.AzureDevOps;

namespace PowerReview.Core.Services;

public sealed record PullRequestState(string Url, PullRequestStatus Status, bool IsDraft, string? ClosedAt, string ObservedAt);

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

    /// <summary>What is attached to the pull request, with its comments or without one.</summary>
    public async Task<List<PullRequestAttachment>> AttachmentsAsync(string url, CancellationToken ct = default)
    {
        var (s, azure) = await RemoteAsync(url, ct);
        return await azure.GetAttachmentsAsync(s.PullRequest.Id, ct);
    }

    /// <summary>Reads a file that a comment shows or links to. Only attachments in the same organization are read.</summary>
    public async Task<(string Name, byte[] Data)> DownloadAttachmentAsync(string url, string address, int limit, CancellationToken ct = default)
    {
        var (_, azure) = await RemoteAsync(url, ct);
        var (pr, name) = azure.FindAttachment(address) ?? throw new ArgumentException("This isn't a file attached to a pull request here.");
        return (name, await azure.DownloadAttachmentAsync(pr, name, limit, ct));
    }

    private static async Task<string?> PublishFilesAsync(IProvider provider, int pr, string? body, Func<string, byte[]>? read, CancellationToken ct)
    {
        var files = DraftFiles.In(body);
        if (files.Count == 0) return body;
        if (read == null) throw new ReviewServiceException("This draft has files that only PowerReviewer Studio can send. Submit it there.");
        if (provider is not AzDoProvider azure) throw new ReviewServiceException("Files in comments require Azure DevOps.");
        var addresses = new Dictionary<(string, string), string>();
        foreach (var file in files)
            addresses[file] = await azure.UploadAttachmentAsync(pr, DraftFiles.RemoteName(file.Id, file.Name), read(file.Id), ct);
        return DraftFiles.Resolve(body!, addresses);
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

    /// <summary>Publish, return to draft, abandon or reactivate the signed-in author's PR.
    /// Works from a list without opening a review. The live PR decides what is
    /// possible, never a saved session, and repeating a finished change is a no-op.</summary>
    public async Task<PullRequestState> ChangeStateAsync(string url, string action, CancellationToken ct = default)
    {
        if (action is not ("publish" or "draft" or "abandon" or "reactivate")) throw new ArgumentException("Use publish, draft, abandon or reactivate.");
        var parsed = UrlParser.Parse(url) is { ProviderType: ProviderType.AzDo } target ? target : throw new ArgumentException("Choose an Azure pull request.");
        var azure = _providerFactory(parsed, await AuthenticateAsync(parsed, ct)) as AzDoProvider ?? throw new ReviewServiceException("Requires Azure DevOps.");
        var pr = await azure.SummaryAsync(parsed.PrId, ct);
        var me = await azure.GetCurrentUserIdentityAsync(ct);
        if (!string.Equals(pr.Author.Id, me.Id, StringComparison.OrdinalIgnoreCase))
            throw new ReviewServiceException("You can only change the status of your own pull requests.");
        if (pr.Status == PullRequestStatus.Completed) throw new ReviewServiceException("This pull request is already completed.");
        if (pr.Status == PullRequestStatus.Abandoned && action is "publish" or "draft")
            throw new ReviewServiceException("Reactivate this pull request first.");
        var done = action switch
        {
            "publish" => !pr.IsDraft,
            "draft" => pr.IsDraft,
            "abandon" => pr.Status == PullRequestStatus.Abandoned,
            _ => pr.Status == PullRequestStatus.Active,
        };
        if (!done)
        {
            await azure.ManageAsync(new() { Id = parsed.PrId }, action, null, null, "noFastForward", ct);
            // Azure clears votes when a PR returns to draft. Read back what it did.
            pr = await azure.SummaryAsync(parsed.PrId, ct);
        }
        var at = Timestamp();
        var id = SessionIdFor(url);
        if (_store.VersionOf(id) != null)
        {
            using var guard = _store.AcquireLock(id);
            if (_store.Load(id) is { } session)
            {
                session.PullRequest.Status = pr.Status;
                session.PullRequest.IsDraft = pr.IsDraft;
                session.PullRequest.ClosedAt = pr.ClosedAt;
                session.PullRequest.MergeStatus = pr.MergeStatus;
                session.PullRequest.Reviewers = pr.Reviewers;
                var mine = pr.Reviewers.FirstOrDefault(r => string.Equals(r.Id, me.Id, StringComparison.OrdinalIgnoreCase));
                session.Vote = mine?.Vote is int vote && Enum.IsDefined((VoteValue)vote) ? (VoteValue)vote : null;
                session.LocalIdentity ??= me;
                if (!done) session.History.Add(new(at, action));
                _store.Save(session);
            }
        }
        return new(url, pr.Status, pr.IsDraft, pr.ClosedAt, at);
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

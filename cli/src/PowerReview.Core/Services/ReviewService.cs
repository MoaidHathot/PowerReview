using PowerReview.Core.Auth;
using PowerReview.Core.Configuration;
using PowerReview.Core.Git;
using PowerReview.Core.Models;
using PowerReview.Core.Providers;
using PowerReview.Core.Providers.AzureDevOps;
using PowerReview.Core.Store;

namespace PowerReview.Core.Services;

/// <summary>
/// Orchestrates the review lifecycle: open, submit, sync, vote, close, refresh.
/// This is the top-level service that coordinates providers, git, auth, and session persistence.
/// </summary>
public sealed partial class ReviewService
{
    private readonly SessionStore _store;
    private readonly SessionService _sessionService;
    private readonly PowerReviewConfig _config;
    private readonly AuthResolver _authResolver;
    private readonly AzureConnections _connections;
    private readonly FixWorktreeService? _fixWorktreeService;
    private readonly Func<ParsedUrl, string, IProvider> _providerFactory;
    private readonly GitObjectReader? _objects;
    private readonly ReviewReadCache _reads;
    private bool CacheGit => _config.Cache.Enabled && _config.Cache.CacheGitBlobs;

    public ReviewService(
        SessionStore store,
        SessionService sessionService,
        PowerReviewConfig config,
        AuthResolver authResolver,
        FixWorktreeService? fixWorktreeService = null,
        Func<ParsedUrl, string, IProvider>? providerFactory = null,
        GitObjectReader? objects = null)
    {
        _store = store;
        _sessionService = sessionService;
        _config = config;
        _authResolver = authResolver;
        _connections = new AzureConnections(config, authResolver);
        _fixWorktreeService = fixWorktreeService;
        _providerFactory = providerFactory ?? CreateProvider;
        _objects = objects;
        _reads = new(config);
    }

    /// <summary>
    /// Open a review for a pull request. Fetches PR metadata, files, threads,
    /// sets up git worktree/checkout, and creates or resumes a session.
    /// </summary>
    /// <param name="prUrl">The pull request URL.</param>
    /// <param name="repoPath">Optional path to an existing local repo (required for "cwd" strategy).</param>
    /// <param name="autoClone">If true, clone the repo automatically when the repo path doesn't exist.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The opened or refreshed review session.</returns>
    public async Task<OpenReviewResult> OpenAsync(string prUrl, string? repoPath = null, bool autoClone = false, CancellationToken ct = default,
        string? expectedSource = null, string? expectedTarget = null)
    {
        // Step 1: Parse the URL
        var parsed = UrlParser.Parse(prUrl)
            ?? throw new ReviewServiceException($"Could not parse PR URL: {prUrl}");

        // Step 2: Compute session ID and check for existing session before any git setup.
        var sessionId = ReviewSession.ComputeId(
            parsed.ProviderType,
            parsed.Organization,
            parsed.Project,
            parsed.Repository,
            parsed.PrId);

        var existing = _store.Load(sessionId);

        if (parsed.ProviderType == ProviderType.Local)
            return await RefreshLocalAsync(existing ?? throw new ReviewServiceException("Local session not found."), ct);
        var authHeader = await AuthenticateAsync(parsed, ct);

        // Step 4: Create provider
        var provider = _providerFactory(parsed, authHeader);
        if (repoPath == null && _config.Git.AutoPrepareReviewClone)
            repoPath = await DiscoverRepositoryAsync(prUrl, Environment.CurrentDirectory, ct);
        var configured = ResolveRepository(parsed, null);
        if (configured != null && Directory.Exists(configured) && (repoPath == null || Path.GetFullPath(repoPath) == Path.GetFullPath(configured)))
            await VerifyOriginAsync(parsed, configured, ct);

        if (existing != null)
        {
            var refreshed = await RefreshExistingSessionAsync(existing, provider, ct, repoPath, resume: true, expectedSource, expectedTarget);
            return new OpenReviewResult
            {
                Action = "refreshed",
                Session = refreshed,
            };
        }

        // Step 5: Fetch PR metadata
        var pr = await provider.GetPullRequestAsync(parsed.PrId, ct);

        // Step 6: Fetch changed files
        var (files, iteration) = await provider.GetChangedFilesAsync(parsed.PrId, ct);
        VerifyExpected(iteration, expectedSource, expectedTarget);

        // Step 7: Fetch threads (non-critical)
        List<CommentThread>? threads;
        try
        {
            threads = await PositionedThreadsAsync(provider, parsed.PrId, iteration.Id, ct);
        }
        catch when (!ct.IsCancellationRequested)
        {
            threads = null;
        }

        // Step 7b: Resolve local identity (non-critical). One extra HTTP call;
        // failure here only means new-reply classification will be a bit less
        // accurate until the next successful sync / `pr identity --refresh`.
        LocalIdentity? localIdentity = null;
        try
        {
            localIdentity = await provider.GetCurrentUserIdentityAsync(ct);
        }
        catch when (!ct.IsCancellationRequested)
        {
            // Non-fatal — leave LocalIdentity null and let SyncAsync retry later.
        }

        // Step 8: Git setup
        string? resolvedRepoPath = ResolveRepository(parsed, repoPath);
        if (resolvedRepoPath != null) resolvedRepoPath = Path.GetFullPath(resolvedRepoPath);
        string? worktreePath = null;
        var strategy = _config.Git.Strategy;
        if (_store.Workspace != "default" && strategy == GitStrategy.Clone) strategy = GitStrategy.Worktree;
        bool shouldAutoClone = autoClone || _config.Git.AutoClone;

        if (resolvedRepoPath != null)
        {
            bool isGitRepo = Directory.Exists(resolvedRepoPath)
                && await GitOperations.IsGitRepoAsync(resolvedRepoPath, ct);

            if (!isGitRepo)
            {
                if (shouldAutoClone)
                {
                    // Auto-clone the repo to the configured path
                    var cloneUrl = new Uri(UrlParser.BuildCloneUrl(parsed)).AbsoluteUri;
                    resolvedRepoPath = await GitOperations.CloneAsync(cloneUrl, resolvedRepoPath, ct: ct);
                }
                else
                {
                    // Path is not a git repo — fall back to API-only review
                    resolvedRepoPath = null;
                }
            }
            else
            {
                resolvedRepoPath = await GitOperations.GetRepoRootAsync(resolvedRepoPath, ct);
            }
        }

        if (resolvedRepoPath != null)
        {
            var gitResult = await SetupGitAsync(pr, parsed, resolvedRepoPath, strategy, ct, iteration);
            resolvedRepoPath = gitResult.RepoPath;
            worktreePath = gitResult.WorktreePath;
        }

        // Step 9: Build the session
        var now = Timestamp();
        var session = new ReviewSession
        {
            Id = sessionId,
            Version = ReviewSession.CurrentVersion,
            Provider = new ProviderInfo
            {
                Type = parsed.ProviderType,
                Organization = parsed.Organization,
                Project = parsed.Project,
                Repository = parsed.Repository,
            },
            LocalIdentity = localIdentity,
            PullRequest = new PullRequestInfo
            {
                Id = pr.Id,
                ProjectId = pr.ProjectId,
                RepositoryId = pr.RepositoryId,
                ForkUrl = pr.ForkUrl,
                Url = prUrl,
                Title = pr.Title,
                Description = pr.Description,
                Author = pr.Author,
                SourceBranch = pr.SourceBranch,
                TargetBranch = pr.TargetBranch,
                Status = pr.Status,
                IsDraft = pr.IsDraft,
                MergeStatus = pr.MergeStatus,
                CreatedAt = pr.CreatedAt,
                ClosedAt = pr.ClosedAt,
                Reviewers = pr.Reviewers,
                Labels = pr.Labels,
                WorkItems = pr.WorkItems,
            },
            Iteration = iteration,
            Git = new GitInfo
            {
                RepoPath = resolvedRepoPath,
                WorktreePath = worktreePath,
                WorktreeCommit = worktreePath == null ? null : iteration.SourceCommit,
                Strategy = strategy,
            },
            Files = files,
            Threads = new ThreadsInfo
            {
                SyncedAt = threads == null ? null : now,
                Items = threads ?? [],
                SnapshotInitialized = threads != null,
                PreviousSyncSnapshot = ReplyClassifier.BuildSnapshot(threads ?? []),
            },
            CreatedAt = now,
            UpdatedAt = now,
        };

        // Step 11: Save session
        session.Review.Iterations.Add(iteration);
        using var openLock = _store.AcquireLock(sessionId);
        if (_store.Load(sessionId) is { } concurrent)
            return new OpenReviewResult { Action = "refreshed", Session = concurrent };
        _store.Save(session);

        return new OpenReviewResult
        {
            Action = "opened",
            Session = session,
        };
    }

    /// <summary>
    /// Submit all pending draft operations to the remote provider.
    /// </summary>
    public async Task<SubmitResult> SubmitAsync(string prUrl, CancellationToken ct = default,
        IReadOnlySet<string>? ids = null, long? expectedRevision = null, Func<string, byte[]>? draftFile = null)
    {
        var (session, provider) = await ResolveSessionAndProviderAsync(prUrl, ct);

        using var submitLock = _store.AcquireLock(session.Id + ".submit");
        session = ResolveSession(prUrl);
        if (expectedRevision != null && expectedRevision != session.Revision)
            throw new ReviewServiceException("Review changed since preview. Preview again before submitting.");
        var pendingOperations = session.DraftOperations
            .Where(kvp => kvp.Value.Status == DraftStatus.Pending && (ids == null || ids.Contains(kvp.Key)))
            .ToList();
        if (ids != null && ids.Count != pendingOperations.Count)
            throw new ReviewServiceException("One or more requested operations are missing or no longer pending.");

        var result = new SubmitResult
        {
            Total = pendingOperations.Count,
            CommentsTotal = pendingOperations.Count(kvp => kvp.Value.OperationType == DraftOperationType.Comment),
            RepliesTotal = pendingOperations.Count(kvp => kvp.Value.OperationType == DraftOperationType.Reply),
            ThreadStatusChangesTotal = pendingOperations.Count(kvp => kvp.Value.OperationType == DraftOperationType.ThreadStatusChange),
            CommentReactionsTotal = pendingOperations.Count(kvp => kvp.Value.OperationType == DraftOperationType.CommentReaction),
        };

        if (result.Total == 0)
            return result;

        // A recommended reaction or state change belongs to the exact exchange
        // that was reviewed. Validate all selected decisions once before writing.
        var decisions = pendingOperations.Select(p=>p.Value).Where(d=>d.DiscussionVersion!=null).ToArray();
        if (decisions.Length != 0)
        {
            if (provider is AzDoProvider azure)
            {
                var latest = await azure.DetailsAsync(session.PullRequest.Id, ct);
                if (latest.LastMergeSourceCommit?.CommitId != session.Iteration.SourceCommit ||
                    latest.LastMergeTargetCommit?.CommitId != session.Iteration.TargetCommit || latest.Status != "active")
                    throw new ReviewServiceException("The PR changed. Refresh and reassess the discussion before submitting.");
            }
            var threads = await PositionedThreadsAsync(provider,session.PullRequest.Id,session.Iteration.Id,ct);
            foreach (var op in decisions)
                if (threads.FirstOrDefault(t=>t.Id==op.ThreadId && !t.IsDeleted) is not { } thread ||
                    SessionService.DiscussionVersion(session,thread) != op.DiscussionVersion)
                    throw new ReviewServiceException($"Thread #{op.ThreadId} changed. Refresh and reassess before submitting.");
        }

        foreach (var (operationId, operation) in pendingOperations)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                ReviewSession current;
                DraftOperation live;
                // Its files go first. If one can't, nothing of this comment is out, and trying again is safe.
                var body = operation.Outdated ? operation.Body : await PublishFilesAsync(provider, session.PullRequest.Id, operation.Body, draftFile, ct);
                using (_store.AcquireLock(session.Id))
                {
                    current = ResolveSession(prUrl);
                    if (!current.DraftOperations.TryGetValue(operationId, out live!) || live.Status != DraftStatus.Pending
                        || live.UpdatedAt != operation.UpdatedAt || live.Outdated)
                        throw new ReviewServiceException("Draft changed or is outdated. Review it again before submitting.");
                    if (current.Proposals.Values.Any(p => p.ReplyDraftId == operationId && p.Status != ProposalStatus.Applied))
                        throw new ReviewServiceException("Apply the linked fix before submitting this reply.");
                    if (live.OperationType == DraftOperationType.ThreadStatusChange && live.FromThreadStatus is { } prior &&
                        !current.Threads.Items.Any(t => t.Id == live.ThreadId && !t.IsDeleted && t.Status == prior))
                        throw new ReviewServiceException("Discussion status changed. Review the proposed transition again.");
                    if (live.SubmissionInProgress)
                        throw new ReviewServiceException("Previous submission outcome unknown. Verify remotely before retrying.");
                    live.SubmissionInProgress = true;
                    current.History.Add(new(Timestamp(), "submission_started", live.FilePath, current.Iteration.SourceCommit, Id: operationId));
                    _store.Save(current);
                }
                live.Body = body;
                // The session remains available for new drafts while the provider responds.
                Action<ReviewSession> merge;
                try
                {
                    merge = await SubmitDraftOperationAsync(current, provider, operationId, live, ct);
                }
                catch (Exception ex)
                {
                    bool rejected = ex is ReviewServiceException or NotSupportedException ||
                        ex is HttpRequestException { StatusCode: { } status } && (int)status is >= 400 and < 500 and not 408;
                    using var failureLock = _store.AcquireLock(session.Id);
                    current = ResolveSession(prUrl);
                    if (rejected) current.DraftOperations[operationId].SubmissionInProgress = false;
                    current.History.Add(new(Timestamp(), rejected ? "submission_failed" : "submission_uncertain",
                        live.FilePath, live.ReviewedCommit ?? current.Iteration.SourceCommit, Id: operationId));
                    _store.Save(current);
                    throw;
                }
                using (_store.AcquireLock(session.Id))
                {
                    current = ResolveSession(prUrl);
                    var published = current.DraftOperations[operationId];
                    published.Body = live.Body;
                    published.PublishedCommentId = live.PublishedCommentId;
                    published.PublishedThreadId = live.PublishedThreadId;
                    published.SubmissionInProgress = published.Outdated = false;
                    published.Status = DraftStatus.Submitted;
                    published.UpdatedAt = Timestamp();
                    merge(current);
                    current.History.Add(new(published.UpdatedAt, "submitted", published.FilePath, live.ReviewedCommit ?? current.Iteration.SourceCommit, Id: operationId));
                    _store.Save(current);
                }
                result.Submitted++;

                switch (operation.OperationType)
                {
                    case DraftOperationType.Comment:
                        result.CommentsSubmitted++;
                        break;
                    case DraftOperationType.Reply:
                        result.RepliesSubmitted++;
                        break;
                    case DraftOperationType.ThreadStatusChange:
                        result.ThreadStatusChangesSubmitted++;
                        break;
                    case DraftOperationType.CommentReaction:
                        result.CommentReactionsSubmitted++;
                        break;
                }
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                result.Failed++;
                result.Errors.Add(new SubmitError
                {
                    OperationId = operationId,
                    OperationType = operation.OperationType.ToString(),
                    FilePath = operation.FilePath,
                    Error = ex.Message,
                });
            }
        }

        return result;
    }

    private static async Task<Action<ReviewSession>> SubmitDraftOperationAsync(ReviewSession session, IProvider provider, string operationId, DraftOperation operation, CancellationToken ct)
    {
        switch (operation.OperationType)
        {
            case DraftOperationType.Comment:
                var createdThread = await provider.CreateThreadAsync(
                    session.PullRequest.Id,
                    new CreateThreadRequest
                    {
                        FilePath = operation.FilePath,
                        Side = operation.Side,
                        ChangeTrackingId = FindChangedFile(session, operation.FilePath)?.ChangeTrackingId,
                        IterationId = session.Iteration.Id,
                        BaseIteration = operation.BaseIteration,
                        LineStart = operation.LineStart,
                        LineEnd = operation.LineEnd,
                        ColStart = operation.ColStart,
                        ColEnd = operation.ColEnd,
                        Body = operation.Body ?? "",
                        Status = ThreadStatus.Active,
                    },
                    ct);
                // Capture the server-assigned ids so reply-classification can
                // identify this server comment as ours and so the AI/UI can link
                // back to the published thread.
                var firstComment = createdThread.Comments.FirstOrDefault();
                operation.PublishedThreadId = createdThread.Id;
                operation.PublishedCommentId = firstComment?.Id;
                return s =>
                {
                    if (!s.Threads.Items.Any(t => t.Id == createdThread.Id)) s.Threads.Items.Add(createdThread);
                };

            case DraftOperationType.Reply:
                if (!operation.ThreadId.HasValue)
                    throw new ReviewServiceException($"Draft operation {operationId} is missing thread ID.");
                var publishedReply = operation.ParentCommentId is > 0
                    ? await provider.ReplyToCommentAsync(session.PullRequest.Id, operation.ThreadId.Value, operation.ParentCommentId.Value, operation.Body ?? "", ct)
                    : await provider.ReplyToThreadAsync(session.PullRequest.Id, operation.ThreadId.Value, operation.Body ?? "", ct);
                // Same as above: capture so we can suppress this comment from
                // "new replies" on the next sync.
                operation.PublishedThreadId = operation.ThreadId.Value;
                operation.PublishedCommentId = publishedReply.Id;
                return s =>
                {
                    var comments = s.Threads.Items.Find(t => t.Id == operation.ThreadId)?.Comments;
                    if (comments != null && !comments.Any(c => c.Id == publishedReply.Id)) comments.Add(publishedReply);
                };

            case DraftOperationType.ThreadStatusChange:
                if (!operation.ThreadId.HasValue)
                    throw new ReviewServiceException($"Draft operation {operationId} is missing thread ID.");
                if (!operation.ToThreadStatus.HasValue)
                    throw new ReviewServiceException($"Draft operation {operationId} is missing target thread status.");
                await provider.UpdateThreadStatusAsync(session.PullRequest.Id, operation.ThreadId.Value, operation.ToThreadStatus.Value, ct);
                return s =>
                {
                    var thread = s.Threads.Items.Find(t => t.Id == operation.ThreadId);
                    if (thread != null) thread.Status = operation.ToThreadStatus.Value;
                };

            case DraftOperationType.CommentReaction:
                if (!operation.ThreadId.HasValue)
                    throw new ReviewServiceException($"Draft operation {operationId} is missing thread ID.");
                if (!operation.CommentId.HasValue)
                    throw new ReviewServiceException($"Draft operation {operationId} is missing comment ID.");
                if (!operation.Reaction.HasValue)
                    throw new ReviewServiceException($"Draft operation {operationId} is missing reaction.");
                await provider.SetCommentReactionAsync(session.PullRequest.Id, operation.ThreadId.Value, operation.CommentId.Value, operation.Reaction.Value, ct);
                return s =>
                {
                    if (s.LocalIdentity is not { Id.Length: > 0 } me) return;
                    var likes = s.Threads.Items.FirstOrDefault(t => t.Id == operation.ThreadId)?.Comments.FirstOrDefault(c => c.Id == operation.CommentId)?.Likes;
                    likes?.RemoveAll(p => p.Id == me.Id);
                    if (operation.Reaction == CommentReaction.Like) likes?.Add(new() { Id = me.Id, Name = me.DisplayName ?? "Me" });
                };
            default: throw new ReviewServiceException("Unknown operation type.");
        }
    }

    /// <summary>
    /// Sync threads from the remote provider, updating the session.
    /// Also checks for new iterations and applies smart reset if detected.
    /// </summary>
    public async Task<SyncResult> SyncAsync(string prUrl, CancellationToken ct = default, ReadOptions? options = null)
    {
        options ??= new();
        if (options.MaxAgeSeconds < 0) throw new ArgumentException("Maximum age must be nonnegative.");
        var shared = _config.Cache.Enabled && _config.Cache.CacheRemoteContent;
        if (options.Freshness == ReadFreshness.CachedOnly || options.Freshness == ReadFreshness.PreferCached && !shared)
        {
            var saved = ResolveSession(prUrl);
            if (options.Freshness == ReadFreshness.CachedOnly || (DateTimeOffset.TryParse(saved.Threads.SyncedAt, out var stamp) &&
                stamp <= DateTimeOffset.UtcNow && DateTimeOffset.UtcNow - stamp <= TimeSpan.FromSeconds(options.MaxAgeSeconds)))
                return CachedSync(saved);
        }
        if (UrlParser.Parse(prUrl)?.ProviderType == ProviderType.Local)
            return new SyncResult { IterationCheck = await CheckIterationAsync(prUrl, ct) };
        var (session, provider) = await ResolveSessionAndProviderAsync(prUrl, ct);

        // Lazy-populate the local identity so reply-classification has a
        // chance of working on the very first sync after upgrading from a
        // pre-v8 session.
        if (session.LocalIdentity == null && !shared)
        {
            try
            {
                session.LocalIdentity = await provider.GetCurrentUserIdentityAsync(ct);
            }
            catch when (!ct.IsCancellationRequested)
            {
                // Non-fatal.
            }
        }

        if (shared)
        {
            session.LocalIdentity = await VerifyCacheIdentityAsync(session, provider, ct);
            if (options.Freshness == ReadFreshness.PreferCached && DateTimeOffset.TryParse(session.Threads.SyncedAt, out var prior) &&
                prior <= DateTimeOffset.UtcNow && DateTimeOffset.UtcNow - prior <= TimeSpan.FromSeconds(options.MaxAgeSeconds)) return CachedSync(session);
        }
        var identity = session.LocalIdentity;
        var fetched = false;
        async Task<ThreadObservation> Observe(CancellationToken token)
        {
            fetched = true;
            var observedAt = Timestamp();
            List<ChangedFile> changes;
            IterationMeta iteration;
            try
            {
                (changes, iteration) = await provider.GetChangedFilesAsync(session.PullRequest.Id, token);
            }
            catch (Exception ex) when (!token.IsCancellationRequested)
            {
                return new(observedAt, await provider.GetThreadsAsync(session.PullRequest.Id, token), null, null, $"Iteration check failed: {ex.Message}");
            }
            return new(observedAt, await PositionedThreadsAsync(provider, session.PullRequest.Id, iteration.Id, token), changes, iteration, null);
        }
        var observation = shared ? await _reads.ReadAsync(new { kind = "azure-tracked-threads-v2", session.Provider,
            session.PullRequest.Url, account = identity!.Id, collection = _connections.Resolve(session.Provider.Organization).Collection },
            Observe, ct, options, o => o.Warning == null) : await Observe(ct);
        var threads = observation.Items;
        IterationCheckResult? iterationCheck = null;
        var warning = observation.Warning;
        try
        {
            if (observation.Iteration != null)
                iterationCheck = await UpdateIterationAsync(session, observation.Files!, observation.Iteration, provider, ct, observedAt: observation.At);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            warning = $"Iteration check failed: {ex.Message}";
        }

        // No new iteration — just update threads
        using var _ = _store.AcquireLock(session.Id);
        // Reload to avoid stale data
        session = _store.Load(session.Id)
            ?? throw new ReviewServiceException($"Session disappeared during sync: {session.Id}");

        if (string.CompareOrdinal(session.Threads.SyncedAt, observation.At) >= 0 || observation.Iteration?.Id < session.Iteration.Id)
            return CachedSync(session);
        session.LocalIdentity ??= identity;
        ApplyClassifiedSync(session, threads, observation.At);
        _store.Save(session);

        return new SyncResult
        {
            ThreadCount = threads.Count,
            Cached = !fetched,
            ObservedAt = observation.At,
            Warning = warning,
            IterationCheck = iterationCheck,
            Deltas = session.Threads.LastDeltas,
        };
    }

    private async Task<LocalIdentity> VerifyCacheIdentityAsync(ReviewSession session, IProvider provider, CancellationToken ct)
    {
        var me = await provider.GetCurrentUserIdentityAsync(ct);
        var expected = _connections.Resolve(session.Provider.Organization).ExpectedUser;
        if (string.IsNullOrWhiteSpace(me.Id) || session.LocalIdentity?.Id is string owner && !string.Equals(owner, me.Id, StringComparison.OrdinalIgnoreCase) ||
            !string.IsNullOrWhiteSpace(expected) && !string.Equals(expected, me.Id, StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(expected, me.UniqueName, StringComparison.OrdinalIgnoreCase))
            throw new ReviewServiceException("Authenticated identity does not match the workspace or profile.");
        return me;
    }

    private static async Task<List<CommentThread>> PositionedThreadsAsync(IProvider provider, int pr, int? iteration, CancellationToken ct)
    {
        if (iteration > 0 && provider is AzDoProvider azure)
        {
            try { return await azure.GetTrackedThreadsAsync(pr, iteration, null, ct); }
            catch (HttpRequestException ex) when (ex.StatusCode is System.Net.HttpStatusCode.BadRequest or System.Net.HttpStatusCode.NotImplemented)
            { /* Older Server versions may reject optional iteration parameters. */ }
        }
        return await provider.GetThreadsAsync(pr, ct);
    }

    private sealed record ThreadObservation(string At, List<CommentThread> Items, List<ChangedFile>? Files, IterationMeta? Iteration, string? Warning);

    private static SyncResult CachedSync(ReviewSession s) => new()
    {
        Cached = true, ObservedAt = s.Threads.SyncedAt, ThreadCount = s.Threads.Items.Count,
        Warning = s.Threads.SyncedAt == null && s.LocalReview == null ? "Discussions have not been synced." : null,
    };

    /// <summary>
    /// Replace <c>session.Threads.Items</c> with the freshly-fetched threads,
    /// stamp <c>synced_at</c>, and run reply-classification: snapshot the new
    /// state, diff against the prior snapshot, and write
    /// <c>session.Threads.LastDeltas</c>.
    ///
    /// Preserves the existing <c>thread_acks</c> map across the sync so explicit
    /// acks are sticky.
    /// </summary>
    private static void ApplyClassifiedSync(ReviewSession session, List<CommentThread> freshThreads, string? observedAt = null)
    {
        foreach (var op in session.DraftOperations.Values.Where(d => d.DiscussionVersion!=null && d.Status!=DraftStatus.Submitted))
            op.Outdated = freshThreads.FirstOrDefault(t=>t.Id==op.ThreadId && !t.IsDeleted) is not { } thread ||
                SessionService.DiscussionVersion(session,thread) != op.DiscussionVersion;
        var prevSnapshot = session.Threads?.PreviousSyncSnapshot ?? [];
        var existingAcks = session.Threads?.ThreadAcks ?? new Dictionary<string, ThreadAckEntry>();

        var (deltas, nextSnapshot) = ReplyClassifier.Classify(
            freshThreads,
            prevSnapshot,
            existingAcks,
            session.LocalIdentity,
            session.DraftOperations.Values, session.Threads?.SnapshotInitialized == true);

        session.Threads = new ThreadsInfo
        {
            SyncedAt = observedAt ?? Timestamp(),
            Items = freshThreads,
            PreviousSyncSnapshot = nextSnapshot,
            SnapshotInitialized = true,
            Unread = ReplyClassifier.MergeUnread(session.Threads?.Unread, deltas, nextSnapshot, existingAcks),
            ThreadAcks = existingAcks,
            LastDeltas = deltas,
        };
    }

    /// <summary>
    /// Set the review vote for the current user.
    /// </summary>
    public async Task VoteAsync(string prUrl, VoteValue vote, CancellationToken ct = default)
    {
        var (session, provider) = await ResolveSessionAndProviderAsync(prUrl, ct);

        // Get reviewer ID
        var reviewerId = await provider.GetCurrentReviewerIdAsync(ct);

        // Set vote
        await provider.SetVoteAsync(session.PullRequest.Id, reviewerId, (int)vote, ct);

        // Persist vote in session
        using var _ = _store.AcquireLock(session.Id);
        session = _store.Load(session.Id)
            ?? throw new ReviewServiceException($"Session disappeared during vote: {session.Id}");

        session.Vote = vote;
        var me = session.PullRequest.Reviewers.FirstOrDefault(r => r.Id == reviewerId);
        if (me != null) me.Vote = (int)vote;
        _store.Save(session);
    }

    /// <summary>
    /// Update the status of a comment thread on the remote provider.
    /// Also updates the local session cache.
    /// </summary>
    public async Task<CommentThread> UpdateThreadStatusAsync(string prUrl, int threadId, ThreadStatus status, CancellationToken ct = default)
    {
        var (session, provider) = await ResolveSessionAndProviderAsync(prUrl, ct);

        var updatedThread = await provider.UpdateThreadStatusAsync(session.PullRequest.Id, threadId, status, ct);

        // Update local session cache
        using var _ = _store.AcquireLock(session.Id);
        session = _store.Load(session.Id)
            ?? throw new ReviewServiceException($"Session disappeared during thread status update: {session.Id}");

        var existing = session.Threads.Items.FirstOrDefault(t => t.Id == threadId);
        if (existing != null)
        {
            existing.Status = status;
        }
        session.UpdatedAt = Timestamp();
        _store.Save(session);

        return updatedThread;
    }

    /// <summary>
    /// Update a published comment on the remote provider.
    /// </summary>
    public async Task<Comment> UpdateRemoteCommentAsync(string prUrl, int threadId, int commentId, string newBody, CancellationToken ct = default)
    {
        var (session, provider) = await ResolveSessionAndProviderAsync(prUrl, ct);
        var result = await provider.UpdateCommentAsync(session.PullRequest.Id, threadId, commentId, newBody, ct);

        // Sync the updated thread back to session cache
        using var _ = _store.AcquireLock(session.Id);
        session = _store.Load(session.Id)
            ?? throw new ReviewServiceException($"Session disappeared during remote comment update: {session.Id}");

        var existingThread = session.Threads.Items.FirstOrDefault(t => t.Id == threadId);
        if (existingThread != null)
        {
            var existingComment = existingThread.Comments.FirstOrDefault(c => c.Id == commentId);
            if (existingComment != null)
            {
                existingComment.Body = newBody;
            }
        }
        session.UpdatedAt = Timestamp();
        _store.Save(session);

        return result;
    }

    /// <summary>
    /// Delete a published comment from the remote provider.
    /// </summary>
    public async Task DeleteRemoteCommentAsync(string prUrl, int threadId, int commentId, CancellationToken ct = default)
    {
        var (session, provider) = await ResolveSessionAndProviderAsync(prUrl, ct);
        await provider.DeleteCommentAsync(session.PullRequest.Id, threadId, commentId, ct);

        // Mark the comment as deleted in session cache
        using var _ = _store.AcquireLock(session.Id);
        session = _store.Load(session.Id)
            ?? throw new ReviewServiceException($"Session disappeared during remote comment deletion: {session.Id}");

        var existingThread = session.Threads.Items.FirstOrDefault(t => t.Id == threadId);
        if (existingThread != null)
        {
            var existingComment = existingThread.Comments.FirstOrDefault(c => c.Id == commentId);
            if (existingComment != null)
            {
                existingComment.IsDeleted = true;
            }
        }
        session.UpdatedAt = Timestamp();
        _store.Save(session);
    }

    /// <summary>
    /// Get the content of a file at a specific branch from the remote provider.
    /// </summary>
    public async Task<string> GetFileContentAsync(string prUrl, string filePath, string branch, CancellationToken ct = default)
    {
        var (session, provider) = await ResolveSessionAndProviderAsync(prUrl, ct);
        return await provider.GetFileContentAsync(filePath, branch, ct);
    }

    /// <summary>
    /// Update the PR description on the remote provider.
    /// </summary>
    public async Task UpdateDescriptionAsync(string prUrl, string newDescription, CancellationToken ct = default)
    {
        var (session, provider) = await ResolveSessionAndProviderAsync(prUrl, ct);
        await provider.UpdatePullRequestDescriptionAsync(session.PullRequest.Id, newDescription, ct);

        // Update local session cache
        using var _ = _store.AcquireLock(session.Id);
        session = _store.Load(session.Id)
            ?? throw new ReviewServiceException($"Session disappeared during description update: {session.Id}");
        session.PullRequest.Description = newDescription;
        session.UpdatedAt = Timestamp();
        _store.Save(session);
    }

    /// <summary>
    /// Close a review session. Optionally cleans up git worktree.
    /// The session file is preserved on disk for future resume.
    /// </summary>
    public async Task CloseAsync(string prUrl, CancellationToken ct = default) => await CloseWithArtifactsAsync(prUrl, ct);

    public async Task<ArtifactAction[]> CloseWithArtifactsAsync(string prUrl, CancellationToken ct = default)
    {
        var parsed = UrlParser.Parse(prUrl)
            ?? throw new ReviewServiceException($"Could not parse PR URL: {prUrl}");

        var sessionId = ReviewSession.ComputeId(
            parsed.ProviderType,
            parsed.Organization,
            parsed.Project,
            parsed.Repository,
            parsed.PrId);

        var session = _store.Load(sessionId);
        if (session == null)
            return []; // Nothing to close

        // Git cleanup (conditional)
        if (_config.Git.CleanupOnClose && session.Git.WorktreePath != null && session.Git.Strategy == GitStrategy.Worktree)
        {
            var repoRoot = session.Git.RepoPath ?? ".";
            var worktreeManager = new WorktreeManager(
                repoRoot,
                _config.ManagedWorktreeDir,
                _config.Git.AlwaysSeparateWorktree);
            using var _ = _store.AcquireLock(sessionId);
            session = _store.Load(sessionId);
            if (session?.Git.WorktreePath is { } path)
            {
                if (Directory.Exists(path) && session.Git.WorktreeCommit != null &&
                    await GitOperations.RunAsync(["rev-parse", "HEAD"], path, ct: ct) != session.Git.WorktreeCommit)
                    throw new ReviewServiceException($"Preserved worktree with a different HEAD: {path}");
                await worktreeManager.RemoveAsync(path, ct);
                session.Git.WorktreePath = null;
                session.Git.WorktreeCommit = null;
                _store.Save(session);
            }
        }

        if (_config.Git.CleanupOnClose && session?.FixWorktree is { IntegrationCommit: null } && _fixWorktreeService != null &&
            !session.Proposals.Values.Any(p => p.Status is ProposalStatus.Approved or ProposalStatus.Draft))
        {
            await _fixWorktreeService.CleanupAsync(sessionId, ct);
        }
        // Keep the review and its history for the next iteration.
        return _config.Artifacts.CleanupOnClose ? new ReviewArtifacts(_config).Inspect(sessionId, clean: true) : [];
    }

    /// <summary>
    /// Refresh a session by re-fetching PR metadata, files, and threads from the remote.
    /// </summary>
    public async Task<ReviewSession> RefreshAsync(string prUrl, CancellationToken ct = default)
    {
        if (UrlParser.Parse(prUrl)?.ProviderType == ProviderType.Local)
            return (await RefreshLocalAsync(ResolveSession(prUrl), ct)).Session;
        var (session, provider) = await ResolveSessionAndProviderAsync(prUrl, ct);
        return await RefreshExistingSessionAsync(session, provider, ct);
    }

    /// <summary>
    /// Re-resolve the local user identity from the provider and persist it.
    /// Useful when the PAT has been rotated to a different user and the cached
    /// identity is now wrong.
    /// </summary>
    public async Task<LocalIdentity> RefreshIdentityAsync(string prUrl, CancellationToken ct = default)
    {
        var (session, provider) = await ResolveSessionAndProviderAsync(prUrl, ct);
        var identity = await provider.GetCurrentUserIdentityAsync(ct);
        _sessionService.SetLocalIdentity(session.Id, identity);
        return identity;
    }

    /// <summary>
    /// Read the deltas from the most recent sync. Returns an empty (non-null)
    /// <see cref="ReplyDeltas"/> if no sync has been performed yet.
    /// </summary>
    public ReplyDeltas GetLastDeltas(string prUrl)
    {
        var session = ResolveSession(prUrl);
        return session.Threads?.LastDeltas ?? new ReplyDeltas
        {
            ComputedAt = "",
        };
    }

    /// <summary>
    /// Get unacked deltas filtered by scope.
    /// </summary>
    /// <param name="scope">"to_ai" (default for AI), "to_me" (AI + human),
    /// "to_others", "all", or "self_echo" (debug).</param>
    /// <param name="threadId">Optional: limit to a single thread.</param>
    public NewRepliesResult GetNewReplies(string prUrl, string scope = "to_me", int? threadId = null)
        => Replies(ResolveSession(prUrl), scope, threadId);

    private static NewRepliesResult Replies(ReviewSession session, string scope, int? threadId = null)
    {
        var normalized = (scope ?? "to_me").Trim().ToLowerInvariant();
        var threads = session.Threads;
        var deltas = (normalized == "self_echo" ? threads.LastDeltas : threads.Unread ?? threads.LastDeltas) ?? new ReplyDeltas();

        var picked = new List<DeltaComment>();
        switch (normalized)
        {
            case "to_ai":
                picked.AddRange(deltas.ReplyToAi);
                break;
            case "to_me":
                picked.AddRange(deltas.ReplyToAi);
                picked.AddRange(deltas.ReplyToHuman);
                break;
            case "to_others":
                picked.AddRange(deltas.ReplyInOthersThread);
                picked.AddRange(deltas.NewThreadOthers);
                break;
            case "all":
                picked.AddRange(deltas.ReplyToAi);
                picked.AddRange(deltas.ReplyToHuman);
                picked.AddRange(deltas.ReplyInOthersThread);
                picked.AddRange(deltas.NewThreadOthers);
                break;
            case "self_echo":
                picked.AddRange(deltas.SelfEcho);
                break;
            default:
                throw new ReviewServiceException(
                    $"Unknown scope '{scope}'. Use one of: to_ai, to_me, to_others, all, self_echo.");
        }

        if (threadId.HasValue)
        {
            picked = picked.Where(d => d.ThreadId == threadId.Value).ToList();
        }

        // Group by thread for easier consumption.
        var grouped = picked
            .GroupBy(d => d.ThreadId)
            .Select(g => new NewRepliesThreadGroup
            {
                ThreadId = g.Key,
                FilePath = g.First().FilePath,
                Comments = g.OrderBy(c => c.CommentId).ToList(),
            })
            .OrderBy(g => g.ThreadId)
            .ToList();

        return new NewRepliesResult
        {
            Scope = normalized,
            ComputedAt = deltas.ComputedAt,
            TotalComments = picked.Count,
            Threads = grouped,
        };
    }

    private async Task<ReviewSession> RefreshExistingSessionAsync(ReviewSession session, IProvider provider,
        CancellationToken ct = default, string? repoPath = null, bool resume = false, string? expectedSource = null, string? expectedTarget = null)
    {
        // Lazy-populate the local identity for legacy sessions or when it's
        // missing for any other reason. Best-effort — failure leaves it null.
        if (session.LocalIdentity == null)
        {
            try
            {
                session.LocalIdentity = await provider.GetCurrentUserIdentityAsync(ct);
            }
            catch when (!ct.IsCancellationRequested)
            {
                // Non-fatal; we'll try again next refresh.
            }
        }

        PullRequest? pr = null;
        try
        {
            pr = await provider.GetPullRequestAsync(session.PullRequest.Id, ct);
        }
        catch when (!ct.IsCancellationRequested) { }

        var (files, iteration) = await provider.GetChangedFilesAsync(session.PullRequest.Id, ct);
        VerifyExpected(iteration, expectedSource, expectedTarget);
        List<CommentThread>? fresh = null;
        try { fresh = await PositionedThreadsAsync(provider, session.PullRequest.Id, iteration.Id, ct); }
        catch when (!ct.IsCancellationRequested) { }

        var identity = session.LocalIdentity;
        if (pr != null)
        {
            session.PullRequest.SourceBranch = pr.SourceBranch;
            session.PullRequest.TargetBranch = pr.TargetBranch;
            session.PullRequest.ForkUrl = pr.ForkUrl;
        }
        await UpdateIterationAsync(session, files, iteration, provider, ct, resume ? repoPath ?? session.Git.RepoPath : null, resume);
        // Only merge provider-owned fields after remote I/O. Preserve concurrent CLI/MCP edits.
        using var lck = _store.AcquireLock(session.Id);
        session = _store.Load(session.Id) ?? throw new ReviewServiceException("Session removed during refresh.");
        session.LocalIdentity ??= identity;
        if (pr != null)
        {
            session.PullRequest.ProjectId = pr.ProjectId;
            session.PullRequest.RepositoryId = pr.RepositoryId;
            session.PullRequest.ForkUrl = pr.ForkUrl;
            session.PullRequest.Author = pr.Author;
            session.PullRequest.SourceBranch = pr.SourceBranch;
            session.PullRequest.TargetBranch = pr.TargetBranch;
            session.PullRequest.Title = pr.Title;
            session.PullRequest.Description = pr.Description;
            session.PullRequest.Status = pr.Status;
            session.PullRequest.IsDraft = pr.IsDraft;
            session.PullRequest.MergeStatus = pr.MergeStatus;
            session.PullRequest.ClosedAt = pr.ClosedAt;
            session.PullRequest.Reviewers = pr.Reviewers;
            if (session.LocalIdentity?.Id is { Length: > 0 } id && pr.Reviewers.FirstOrDefault(r => r.Id == id) is { } mine)
                session.Vote = mine.Vote is int vote && Enum.IsDefined((VoteValue)vote) ? (VoteValue)vote : null;
            session.PullRequest.Labels = pr.Labels;
            session.PullRequest.WorkItems = pr.WorkItems;
        }
        if (fresh != null) ApplyClassifiedSync(session, fresh);

        _store.Save(session);
        return session;
    }

    /// <summary>
    /// Get session info for a PR URL. Returns the session if it exists, null otherwise.
    /// Supports --if-modified-since and --path-only semantics via return value.
    /// </summary>
    public SessionQueryResult? GetSession(string prUrl, string? ifModifiedSince = null)
    {
        var sessionId = SessionIdFor(prUrl);
        if (ifModifiedSince != null && string.CompareOrdinal(_store.VersionOf(sessionId)?.UpdatedAt, ifModifiedSince) <= 0)
            return null;
        var path = _store.GetSessionPath(sessionId);
        var session = _store.Load(sessionId);

        if (session == null)
            return null;

        // Check if-modified-since
        if (ifModifiedSince != null)
        {
            if (string.Compare(session.UpdatedAt, ifModifiedSince, StringComparison.Ordinal) <= 0)
                return null; // Not modified
        }

        return new SessionQueryResult
        {
            Session = session,
            Path = path,
        };
    }

    public string? SessionPath(string url, string? ifModifiedSince = null)
    {
        var id = SessionIdFor(url);
        return _store.VersionOf(id) is { } h && (ifModifiedSince == null || string.CompareOrdinal(h.UpdatedAt, ifModifiedSince) > 0)
            ? _store.GetSessionPath(id) : null;
    }

    public SessionUpdate? SessionSince(string url, long revision, string? updatedAt = null)
    {
        if (revision < 0) throw new ArgumentException("Expected a non-negative session revision.");
        var id = SessionIdFor(url);
        var header = _store.VersionOf(id);
        if (header == null) return null;
        if (revision == header.Revision && (updatedAt == null || updatedAt == header.UpdatedAt))
            return new(id, revision, revision, header.UpdatedAt, Unchanged: true, Workspace: _store.Workspace);
        if (header.Revision == revision + 1 && _store.ReadPatch(id, revision, updatedAt) is { } patch) return patch;
        var s = _store.Load(id);
        if (s == null) return null;
        return new(id, revision, s.Revision, s.UpdatedAt, Session: s, Workspace: _store.Workspace);
    }

    /// <summary>
    /// Get session files list for a PR URL.
    /// </summary>
    public List<ChangedFile>? GetFiles(string prUrl)
    {
        var result = GetSession(prUrl);
        return result?.Session.Files;
    }

    /// <summary>
    /// Get diff info for a specific file in a PR session.
    /// Returns the file's changed file entry. Actual diff content generation
    /// depends on having a local git checkout.
    /// </summary>
    public ChangedFile? GetFileDiff(string prUrl, string filePath)
    {
        var result = GetSession(prUrl);
        if (result == null) return null;

        return FindChangedFile(result.Session, filePath);
    }

    /// <summary>
    /// Get unified diff content for a specific file in a PR session.
    /// Uses provider iteration commits when available, with branch-based fallbacks.
    /// </summary>
    public async Task<FileDiffResult> GetFileDiffWithPatchAsync(string prUrl, string filePath, CancellationToken ct = default)
        => await PatchForAsync(ResolveSession(prUrl), filePath, ct);

    private async Task<FileDiffResult> PatchForAsync(ReviewSession session, string filePath, CancellationToken ct)
    {
        var changedFile = FindChangedFile(session, filePath)
            ?? throw new ReviewServiceException($"File '{filePath}' not found in the changed files list.");

        var repoPath = session.Git.WorktreePath ?? session.Git.RepoPath;
        if (string.IsNullOrEmpty(repoPath))
        {
            throw new ReviewServiceException(
                "No local git repository available for this session. " +
                "Open the review with --repo-path, set git.repo_base_path, or use --format metadata.");
        }

        var normalizedPath = changedFile.Path.Replace('\\', '/');
        if (session.Iteration.SourceCommit != null && session.Iteration.TargetCommit != null)
        {
            var spec = session.Iteration.CommonCommit == null
                ? $"{session.Iteration.TargetCommit}...{session.Iteration.SourceCommit}"
                : $"{session.Iteration.CommonCommit}..{session.Iteration.SourceCommit}";
            var paths = new List<string> { "--literal-pathspecs", "diff", "--no-ext-diff", "--no-textconv", "--no-color", "--diff-algorithm=myers", "--inter-hunk-context=0", "-U3", "-M", spec, "--", normalizedPath };
            if (changedFile.OriginalPath != null) paths.Add(changedFile.OriginalPath);
            Task<string> Read(CancellationToken token) => GitOperations.RunAsync(paths, repoPath, ct: token, raw: true, maxChars: _config.MaxDiffChars);
            var pinned = IsObjectId(session.Iteration.CommonCommit ?? session.Iteration.TargetCommit) && IsObjectId(session.Iteration.SourceCommit);
            return new FileDiffResult
            {
                File = changedFile,
                Diff = _config.Cache.CacheDiffs && pinned ? await _reads.ReadAsync(new { kind = "patch", repo = Path.GetFullPath(repoPath), paths, _config.MaxDiffChars }, Read, ct) : await Read(ct)
            };
        }
        var targetBranch = NormalizeBranch(session.PullRequest.TargetBranch);
        var diffSpecs = new List<string>();

        if (!string.IsNullOrWhiteSpace(targetBranch))
        {
            diffSpecs.Add($"{targetBranch}...HEAD");
            diffSpecs.Add($"origin/{targetBranch}...HEAD");
            diffSpecs.Add($"{targetBranch}..HEAD");
            diffSpecs.Add($"origin/{targetBranch}..HEAD");
        }

        string? emptyDiff = null;
        var errors = new List<string>();

        foreach (var spec in diffSpecs.Distinct())
        {
            var args = spec.Contains("..", StringComparison.Ordinal)
                ? new[] { "diff", spec, "--", normalizedPath }
                : new[] { "diff", spec, "HEAD", "--", normalizedPath };

            var (success, stdout, stderr) = await GitOperations.TryRunAsync(
                args,
                repoPath,
                ct: ct);

            if (!success)
            {
                errors.Add(stderr);
                continue;
            }

            if (!string.IsNullOrWhiteSpace(stdout))
            {
                return new FileDiffResult
                {
                    File = changedFile,
                    Diff = stdout,
                };
            }

            emptyDiff ??= stdout;
        }

        if (emptyDiff != null)
        {
            return new FileDiffResult
            {
                File = changedFile,
                Diff = emptyDiff,
            };
        }

        var message = errors.Count > 0 ? errors[^1] : "No diff refs were available.";
        throw new ReviewServiceException($"Failed to generate diff: {message}");
    }

    /// <summary>
    /// Get threads for a PR session, optionally filtered by file.
    /// </summary>
    public List<CommentThread>? GetThreads(string prUrl, string? filePath = null)
    {
        var result = GetSession(prUrl);
        return result == null ? null : ThreadsFor(result.Session, filePath);
    }

    public static List<CommentThread> ThreadsFor(ReviewSession session, string? filePath = null)
    {
        var threads = session.Threads.Items;

        if (filePath != null)
        {
            var normalized = filePath.Replace('\\', '/');
            threads = threads
                .Where(t => t.FilePath != null &&
                    t.FilePath.Replace('\\', '/').Equals(normalized, StringComparison.OrdinalIgnoreCase))
                .ToList();
        }

        return threads;
    }

    // =========================================================================
    // Iteration tracking
    // =========================================================================

    /// <summary>
    /// Record the current revision as the human review checkpoint for this file.
    /// </summary>
    public ReviewState MarkFileReviewed(string prUrl, string filePath) => MarkFileReviewed(prUrl, filePath, null);

    public ReviewState MarkFileReviewed(string prUrl, string filePath, string? expectedComparison)
    {
        using var _ = _store.AcquireLock(SessionIdFor(prUrl));
        var session = ResolveSession(prUrl);
        if (expectedComparison != null && expectedComparison != ComparisonId(session))
            throw new ReviewServiceException("The comparison changed. Review the latest version before marking this file.");

        var file = RequireFile(session, filePath);
        filePath = file.Path;
        Stamp(session, file, null);
        var normalized = filePath.Replace('\\', '/');

        if (!session.Review.ReviewedFiles.Any(f => f.Replace('\\', '/').Equals(normalized, StringComparison.Ordinal)))
        {
            session.Review.ReviewedFiles.Add(filePath);
        }

        // Remove from changed_since_review if present (file has been re-reviewed)
        session.Review.ChangedSinceReview.RemoveAll(f => f.Replace('\\', '/') == normalized);

        _store.SaveProgress(session, session.History.Count - 1);
        return session.Review;
    }

    /// <summary>
    /// Unmark a file as reviewed.
    /// </summary>
    public ReviewState UnmarkFileReviewed(string prUrl, string filePath) => UnmarkFileReviewed(prUrl, filePath, null);

    public ReviewState UnmarkFileReviewed(string prUrl, string filePath, string? expectedComparison)
    {
        using var _ = _store.AcquireLock(SessionIdFor(prUrl));
        var session = ResolveSession(prUrl);
        if (expectedComparison != null && expectedComparison != ComparisonId(session))
            throw new ReviewServiceException("The comparison changed. Refresh before changing your progress.");

        var normalized = FindChangedFile(session, filePath)?.Path ?? filePath.Replace('\\', '/');
        session.Review.ReviewedFiles.RemoveAll(f => f.Replace('\\', '/') == normalized);
        session.Review.Checkpoints.Remove(normalized);
        session.History.Add(new(Timestamp(), "unreviewed", normalized, session.Iteration.SourceCommit));

        _store.SaveProgress(session, session.History.Count - 1);
        return session.Review;
    }

    /// <summary>
    /// Mark all current files as reviewed.
    /// </summary>
    public ReviewState MarkAllFilesReviewed(string prUrl)
    {
        using var _ = _store.AcquireLock(SessionIdFor(prUrl));
        var session = ResolveSession(prUrl);

        foreach (var file in session.Files) Stamp(session, file, null);

        session.Review.ReviewedFiles = session.Files.Select(f => f.Path).ToList();
        session.Review.ChangedSinceReview.Clear();

        _store.SaveProgress(session, session.History.Count - session.Files.Count);
        return session.Review;
    }

    /// <summary>
    /// Check whether a new iteration is available from the remote.
    /// If a new iteration is detected, performs a smart reset:
    /// - Computes which files changed via git diff
    /// - Removes changed files from reviewed_files
    /// - Updates changed_since_review
    /// - Preserves the last human and agent checkpoints for incremental diffs
    /// </summary>
    public async Task<IterationCheckResult> CheckIterationAsync(string prUrl, CancellationToken ct = default)
    {
        if (UrlParser.Parse(prUrl)?.ProviderType == ProviderType.Local)
        {
            var local = ResolveSession(prUrl);
            var updated = (await RefreshLocalAsync(local, ct)).Session;
            return IterationResult(local.Iteration, updated);
        }
        var (session, provider) = await ResolveSessionAndProviderAsync(prUrl, ct);

        // Fetch the latest iteration from the remote
        var (files, latestIteration) = await provider.GetChangedFilesAsync(session.PullRequest.Id, ct);

        return await UpdateIterationAsync(session, files, latestIteration, provider, ct);
    }

    /// <summary>
    /// Get the diff content between two iteration commits for a specific file.
    /// Uses git diff with commit SHAs.
    /// </summary>
    public async Task<string> GetIterationDiffAsync(string prUrl, string filePath, CancellationToken ct = default)
    {
        var session = ResolveSession(prUrl);

        var oldCommit = Checkpoint(session, filePath, null)?.Commit ?? session.Review.ReviewedSourceCommit;
        var newCommit = session.Iteration.SourceCommit;

        if (string.IsNullOrEmpty(oldCommit))
            throw new ReviewServiceException("No previous iteration to compare against. Mark files as reviewed first.");

        if (string.IsNullOrEmpty(newCommit))
            throw new ReviewServiceException("No current iteration commit available.");

        if (oldCommit == newCommit)
            throw new ReviewServiceException("No changes between iterations — same commit.");

        var repoPath = session.Git.WorktreePath ?? session.Git.RepoPath
            ?? throw new ReviewServiceException("No git repository available for diff.");

        return await GitOperations.RunAsync(["--literal-pathspecs", "diff", "--no-ext-diff", oldCommit, newCommit, "--", filePath.Replace('\\', '/')],
            repoPath, ct: ct, raw: true, maxChars: _config.MaxDiffChars);
    }

    // --- Private helpers ---

    /// <summary>
    /// Resolve a PR URL to its session and an authenticated provider.
    /// Used by operations that need both.
    /// </summary>
    private async Task<(ReviewSession Session, IProvider Provider)> ResolveSessionAndProviderAsync(
        string prUrl, CancellationToken ct, ReviewSession? loaded = null)
    {
        var parsed = UrlParser.Parse(prUrl)
            ?? throw new ReviewServiceException($"Could not parse PR URL: {prUrl}");

        var sessionId = ReviewSession.ComputeId(
            parsed.ProviderType,
            parsed.Organization,
            parsed.Project,
            parsed.Repository,
            parsed.PrId);

        var session = loaded ?? _store.Load(sessionId)
            ?? throw new ReviewServiceException(
                $"No session found for PR {prUrl}. Run 'powerreview open --pr-url {prUrl}' first.");

        // Authenticate
        var authHeader = await AuthenticateAsync(parsed, ct);

        var provider = _providerFactory(parsed, authHeader);

        return (session, provider);
    }

    private Task<string> AuthenticateAsync(ParsedUrl parsed, CancellationToken ct) => parsed.ProviderType switch
    {
        ProviderType.Local => throw new ReviewServiceException("Local reviews do not have a remote. Export drafts or transfer them to a PR."),
        ProviderType.AzDo => _connections.AuthenticateAsync(parsed.Organization, ct),
        _ => _authResolver.GetAuthHeaderAsync(parsed.ProviderType, ct),
    };

    private IProvider CreateProvider(ParsedUrl parsed, string authHeader)
    {
        if (parsed.ProviderType == ProviderType.AzDo)
            return _connections.Connect(parsed.Organization, parsed.Project, parsed.Repository, authHeader);
        return ProviderFactory.Create(
            parsed.ProviderType,
            parsed.Organization,
            parsed.Project,
            parsed.Repository,
            authHeader,
            _config.Providers.AzDo.ApiVersion);
    }

    /// <summary>
    /// Resolve a PR URL to its session ID (no auth or session read needed).
    /// </summary>
    private static string SessionIdFor(string prUrl)
    {
        var parsed = UrlParser.Parse(prUrl)
            ?? throw new ReviewServiceException($"Could not parse PR URL: {prUrl}");

        return ReviewSession.ComputeId(
            parsed.ProviderType,
            parsed.Organization,
            parsed.Project,
            parsed.Repository,
            parsed.PrId);
    }

    private ReviewSession ResolveSession(string prUrl)
    {
        return _store.Load(SessionIdFor(prUrl))
            ?? throw new ReviewServiceException(
                $"No session found for PR {prUrl}. Run 'powerreview open --pr-url {prUrl}' first.");
    }

    private static ChangedFile? FindChangedFile(ReviewSession session, string filePath)
    {
        var normalized = filePath.Replace('\\', '/');
        return session.Files.Find(f => f.Path == normalized) ?? session.Files
            .FirstOrDefault(f => f.Path.Replace('\\', '/').Equals(normalized, StringComparison.OrdinalIgnoreCase));
    }

    internal static bool IsObjectId(string? value) => value?.Length is 40 or 64 && value.All(char.IsAsciiHexDigit);

    private static string NormalizeBranch(string branch)
    {
        return branch.StartsWith("refs/heads/", StringComparison.OrdinalIgnoreCase)
            ? branch["refs/heads/".Length..]
            : branch;
    }

    /// <summary>
    /// Set up the git working directory for the review.
    /// </summary>
    private async Task<GitSetupResult> SetupGitAsync(
        PullRequest pr,
        ParsedUrl parsed,
        string? repoPath,
        GitStrategy strategy,
        CancellationToken ct, IterationMeta iteration)
    {
        string? resolvedRepoPath = repoPath;
        string? worktreePath = null;

        if (strategy == GitStrategy.Cwd)
        {
            if (resolvedRepoPath == null)
                throw new ReviewServiceException(
                    "Git strategy is 'Cwd' but no valid repository was found. " +
                    "Either provide --repo-path pointing to a local clone, " +
                    "set git.repo_base_path in config, or change git.strategy.");
            // For cwd strategy, just verify the repo exists — no worktree or checkout
            return new GitSetupResult { RepoPath = resolvedRepoPath, WorktreePath = null };
        }

        // We need a repo to work with
        if (resolvedRepoPath == null)
            throw new ReviewServiceException(
                "No valid repository path available for git setup. " +
                "Provide --repo-path pointing to an existing local clone, " +
                "set git.repo_base_path in config to a cloned repo path, " +
                "or use --auto-clone / git.auto_clone to clone automatically.");

        await EnsureCommitsAsync(resolvedRepoPath, pr.SourceBranch, pr.TargetBranch, pr.ForkUrl, iteration, ct);

        if (strategy == GitStrategy.Worktree)
        {
            var worktreeManager = new WorktreeManager(
                resolvedRepoPath,
                _config.ManagedWorktreeDir,
                _store.Workspace != "default" || _config.Git.AlwaysSeparateWorktree);
            var result = await worktreeManager.CreateAsync(pr.SourceBranch, parsed.PrId, ct, iteration.SourceCommit);
            worktreePath = result.ReusedMain ? null : result.WorktreePath;

            if (result.ReusedMain)
            {
                // Already on the right branch in the main repo
                resolvedRepoPath = result.WorktreePath;
            }
        }
        else if (strategy == GitStrategy.Clone)
        {
            if (await WorktreeManager.IsDirtyAsync(resolvedRepoPath, ct))
                throw new ReviewServiceException("Checkout requires a clean repository. Use worktree mode to preserve in-progress edits.");
            await new BranchManager(resolvedRepoPath).CheckoutAsync(pr.SourceBranch, ct);
        }

        return new GitSetupResult { RepoPath = resolvedRepoPath, WorktreePath = worktreePath };
    }

    private sealed class GitSetupResult
    {
        public string? RepoPath { get; set; }
        public string? WorktreePath { get; set; }
    }

    private static string Timestamp() => DateTime.UtcNow.ToString("o");
}

/// <summary>
/// Result of querying for a session.
/// </summary>
public sealed class SessionQueryResult
{
    /// <summary>The review session.</summary>
    public ReviewSession Session { get; set; } = null!;

    /// <summary>Full filesystem path to the session JSON file.</summary>
    public string Path { get; set; } = "";
}

/// <summary>
/// Result of opening or refreshing a review session through the open command.
/// </summary>
public sealed class OpenReviewResult
{
    /// <summary>`opened` for a new session, `refreshed` for an existing session.</summary>
    public string Action { get; set; } = "opened";

    /// <summary>The current review session.</summary>
    public ReviewSession Session { get; set; } = null!;
}

/// <summary>
/// Result of querying a file diff with unified patch content.
/// </summary>
public sealed class FileDiffResult
{
    /// <summary>The changed-file metadata from the review session.</summary>
    public ChangedFile File { get; set; } = null!;

    /// <summary>Unified diff text for the changed file.</summary>
    public string Diff { get; set; } = "";
}

/// <summary>
/// Exception thrown by ReviewService for business logic errors.
/// </summary>
public sealed class ReviewServiceException : Exception
{
    public ReviewServiceException(string message) : base(message) { }
    public ReviewServiceException(string message, Exception inner) : base(message, inner) { }
}

/// <summary>
/// Result of checking for new iterations.
/// </summary>
public sealed class IterationCheckResult
{
    /// <summary>The iteration ID the reviewer was previously reviewing.</summary>
    public int? OldIterationId { get; set; }

    /// <summary>The latest iteration ID from the remote.</summary>
    public int? NewIterationId { get; set; }

    /// <summary>Whether a new iteration was detected.</summary>
    public bool HasNewIteration { get; set; }

    /// <summary>Files that changed between the old and new iterations.</summary>
    public List<string> ChangedFiles { get; set; } = [];

    /// <summary>The updated review state after applying the smart reset.</summary>
    public ReviewState? Review { get; set; }
}

/// <summary>
/// Result of a sync operation, including optional iteration check.
/// </summary>
public sealed class SyncResult
{
    public bool Cached { get; init; }
    public string? ObservedAt { get; init; }
    public string? Warning { get; set; }
    /// <summary>Number of threads synced from the remote.</summary>
    public int ThreadCount { get; set; }

    /// <summary>Iteration check result, if a new iteration was detected during sync.</summary>
    public IterationCheckResult? IterationCheck { get; set; }

    /// <summary>
    /// Reply-classification deltas computed during the sync. Null when this is
    /// the first sync after upgrade ("silent priming") so the caller knows not
    /// to flood the user with notifications.
    /// </summary>
    public ReplyDeltas? Deltas { get; set; }
}

/// <summary>
/// Filtered result of <see cref="ReviewService.GetNewReplies"/>.
/// </summary>
public sealed class NewRepliesResult
{
    public string Scope { get; set; } = "";
    public string ComputedAt { get; set; } = "";
    public int TotalComments { get; set; }
    public List<NewRepliesThreadGroup> Threads { get; set; } = [];
}

public sealed class NewRepliesThreadGroup
{
    public int ThreadId { get; set; }
    public string? FilePath { get; set; }
    public List<DeltaComment> Comments { get; set; } = [];
}

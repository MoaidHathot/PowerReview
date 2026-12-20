using PowerReview.Core.Configuration;
using PowerReview.Core.Git;
using PowerReview.Core.Models;
using PowerReview.Core.Store;

namespace PowerReview.Core.Services;

/// <summary>
/// Manages the fix worktree used by AI agents to create code changes
/// in response to PR comments, without affecting the user's working directory.
/// One worktree per PR, reused across all fixes for that PR.
/// </summary>
public sealed class FixWorktreeService
{
    private readonly SessionStore _store;
    private readonly PowerReviewConfig _config;

    /// <summary>
    /// Default subdirectory name for fix worktrees (relative to the repo
    /// root). Used when <see cref="GitConfig.WorktreeDir"/> is a relative path.
    /// </summary>
    private const string DefaultFixWorktreeDir = ".power-review-fixes";

    public FixWorktreeService(SessionStore store, PowerReviewConfig config)
    {
        _store = store;
        _config = config;
    }

    /// <summary>
    /// Resolve the fix worktree directory honoring an absolute
    /// <c>git.worktree_dir</c>. When configured externally, fix worktrees go
    /// to <c>{abs}/.fixes</c>; otherwise the in-repo default is used.
    /// </summary>
    private string ResolveFixWorktreeDir()
    {
        var configured = _config.ManagedWorktreeDir;
        if (!string.IsNullOrEmpty(configured) && Path.IsPathRooted(configured))
        {
            return Path.Combine(configured, ".fixes");
        }
        return _store.Workspace == "default" ? DefaultFixWorktreeDir : Path.Combine(DefaultFixWorktreeDir, "ws-" + _store.Workspace);
    }

    /// <summary>
    /// Prepare a fix worktree for the given session.
    /// Idempotent: if a worktree already exists, returns its path.
    /// Creates a worktree from the PR's source branch.
    /// </summary>
    /// <returns>The worktree path and whether it was newly created.</returns>
    public async Task<FixWorktreePrepareResult> PrepareAsync(string sessionId, CancellationToken ct = default)
    {
        using var lck = _store.AcquireLock(sessionId);

        var session = LoadOrThrow(sessionId);

        if (session.LocalReview != null || session.PullRequest.ForkUrl != null)
            throw new FixWorktreeServiceException("Fix branches require a same-repository hosted PR.");

        // If fix worktree already exists, validate and return it
        if (session.FixWorktree != null && Directory.Exists(session.FixWorktree.Path))
        {
            return new FixWorktreePrepareResult
            {
                WorktreePath = session.FixWorktree.Path,
                BaseBranch = session.FixWorktree.BaseBranch,
                Created = false,
            };
        }

        // We need a repo path to create worktrees from
        var repoPath = session.Git.RepoPath
            ?? throw new FixWorktreeServiceException(
                "No git repository path available. The session must have been opened with a local repo.");

        var sourceBranch = session.PullRequest.SourceBranch;
        if (string.IsNullOrEmpty(sourceBranch))
            throw new FixWorktreeServiceException("PR source branch is not set.");

        // Resolve the fix worktree path (honors absolute worktree_dir for external isolation)
        var fixDir = ResolveFixWorktreeDir();
        var worktreeManager = new WorktreeManager(repoPath, fixDir, alwaysSeparate: true);
        var result = await worktreeManager.CreateAsync(sourceBranch, session.PullRequest.Id, ct, session.Iteration.SourceCommit);
        var actualWorktreePath = result.WorktreePath;

        // Keep branch ownership across recreation after an external removal.
        session.FixWorktree = new FixWorktreeInfo
        {
            OwnedBranches = session.FixWorktree?.OwnedBranches ?? [],
            IntegrationCommit = session.FixWorktree?.IntegrationCommit,
            Path = actualWorktreePath,
            BaseBranch = sourceBranch,
            CreatedAt = Timestamp(),
        };
        _store.Save(session);

        return new FixWorktreePrepareResult
        {
            WorktreePath = actualWorktreePath,
            BaseBranch = sourceBranch,
            Created = true,
        };
    }

    /// <summary>
    /// Get the fix worktree path for a session, or null if not created.
    /// </summary>
    public string? GetWorktreePath(string sessionId)
    {
        var session = _store.Load(sessionId);
        return session?.FixWorktree?.Path;
    }

    /// <summary>
    /// Create a new fix branch in the worktree for a specific thread.
    /// The branch is created from the PR's source branch (or origin/source_branch).
    /// </summary>
    /// <returns>The branch name created.</returns>
    public async Task<string> CreateFixBranchAsync(string sessionId, int threadId, CancellationToken ct = default)
    {
        using var lck = _store.AcquireLock(sessionId);
        var session = LoadOrThrow(sessionId);

        if (session.FixWorktree == null)
            throw new FixWorktreeServiceException(
                "No fix worktree exists. Call PrepareAsync first.");

        var worktreePath = session.FixWorktree.Path;
        if (!Directory.Exists(worktreePath))
            throw new FixWorktreeServiceException(
                $"Fix worktree directory does not exist: {worktreePath}. Call PrepareAsync to recreate.");

        if (session.Proposals.Values.Any(p => p.Conflict) || await WorktreeManager.IsDirtyAsync(worktreePath, ct))
            throw new FixWorktreeServiceException("Commit or stash outstanding edits before switching fix branches.");
        var branchName = $"{session.BranchPrefix}/fix/{session.PullRequest.Id}/thread-{threadId}";

        // Check if branch already exists
        var (exists, _, _) = await GitOperations.TryRunAsync(
            ["rev-parse", "--verify", $"refs/heads/{branchName}"],
            worktreePath, ct: ct);

        if (exists)
        {
            if (!session.FixWorktree.OwnedBranches.Contains(branchName))
                throw new FixWorktreeServiceException($"Fix branch already exists outside this session: {branchName}");
            await GitOperations.RunAsync(
                ["checkout", branchName],
                worktreePath, ct: ct);

            return branchName;
        }

        await GitOperations.RunAsync(["checkout", "-b", branchName, session.Iteration.SourceCommit ?? "HEAD"], worktreePath, ct: ct);
        session.FixWorktree.OwnedBranches.Add(branchName);
        _store.Save(session);
        return branchName;
    }

    /// <summary>
    /// Remove the fix worktree and clean up all fix branches.
    /// </summary>
    public async Task CleanupAsync(string sessionId, CancellationToken ct = default)
    {
        using var lck = _store.AcquireLock(sessionId);

        var session = LoadOrThrow(sessionId);

        if (session.FixWorktree == null)
            return; // Nothing to clean up

        var worktreePath = session.FixWorktree.Path;
        var repoPath = session.Git.RepoPath ?? ".";

        if (session.Proposals.Values.Any(p => p.Status is ProposalStatus.Draft or ProposalStatus.Approved))
            throw new FixWorktreeServiceException("Preserved fix worktree: proposals still need review or application.");
        if (session.FixWorktree.IntegrationCommit is string applied && !(
            await GitOperations.TryRunAsync(["merge-base", "--is-ancestor", applied, $"refs/remotes/origin/{session.PullRequest.SourceBranch}"], repoPath, ct: ct)).Success)
            throw new FixWorktreeServiceException("Preserved local integration commits. Push and sync before cleanup.");
        await new WorktreeManager(repoPath, ResolveFixWorktreeDir()).RemoveAsync(worktreePath, ct);
        foreach (var branch in session.FixWorktree.OwnedBranches)
            if (branch.StartsWith($"{session.BranchPrefix}/fix/{session.PullRequest.Id}/", StringComparison.Ordinal))
                await GitOperations.TryRunAsync(["branch", "-d", "--", branch], repoPath, ct: ct);
        if (session.FixWorktree.IntegrationCommit is { } integrated)
            await GitOperations.TryRunAsync(["update-ref", "-d", $"refs/heads/{session.BranchPrefix}/applied/{session.PullRequest.Id}", integrated], repoPath, ct: ct);

        // Clear fix worktree from session
        session.FixWorktree = null;
        _store.Save(session);
    }

    /// <summary>
    /// Get the diff between a fix branch and the PR source branch.
    /// </summary>
    public async Task<string> GetFixBranchDiffAsync(string sessionId, string branchName, CancellationToken ct = default)
    {
        var session = LoadOrThrow(sessionId);

        if (session.FixWorktree == null)
            throw new FixWorktreeServiceException("No fix worktree exists.");

        var repoPath = session.Git.RepoPath
            ?? throw new FixWorktreeServiceException("No git repository path available.");

        var sourceBranch = session.FixWorktree.BaseBranch;

        // Try origin/source first for the base comparison
        var (success, diff, stderr) = await GitOperations.TryRunAsync(
            ["diff", $"origin/{sourceBranch}...{branchName}"],
            repoPath, ct: ct);

        if (!success)
        {
            // Fall back to local branch
            (success, diff, stderr) = await GitOperations.TryRunAsync(
                ["diff", $"{sourceBranch}...{branchName}"],
                repoPath, ct: ct);

            if (!success)
                throw new FixWorktreeServiceException($"Failed to get diff: {stderr}");
        }

        return diff;
    }

    private ReviewSession LoadOrThrow(string sessionId)
    {
        return _store.Load(sessionId)
            ?? throw new FixWorktreeServiceException($"Session not found: {sessionId}");
    }

    private static string Timestamp() => DateTime.UtcNow.ToString("o");
}

/// <summary>
/// Result of preparing a fix worktree.
/// </summary>
public sealed class FixWorktreePrepareResult
{
    /// <summary>Filesystem path to the fix worktree.</summary>
    public string WorktreePath { get; set; } = "";

    /// <summary>The base branch the worktree was created from.</summary>
    public string BaseBranch { get; set; } = "";

    /// <summary>True if the worktree was newly created, false if it already existed.</summary>
    public bool Created { get; set; }
}

/// <summary>
/// Exception thrown by FixWorktreeService for business logic errors.
/// </summary>
public sealed class FixWorktreeServiceException : Exception
{
    public FixWorktreeServiceException(string message) : base(message) { }
    public FixWorktreeServiceException(string message, Exception inner) : base(message, inner) { }
}

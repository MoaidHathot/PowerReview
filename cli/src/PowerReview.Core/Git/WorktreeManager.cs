namespace PowerReview.Core.Git;

/// <summary>
/// Manages git worktrees for PR review checkouts.
/// </summary>
public sealed class WorktreeManager
{
    /// <summary>Default subdirectory name for review worktrees (relative to repo root).</summary>
    public const string DefaultWorktreeDir = ".power-review-worktrees";

    private readonly string _repoRoot;
    private readonly string _worktreeDir;
    private readonly bool _alwaysSeparate;

    /// <summary>
    /// Create a WorktreeManager.
    /// </summary>
    /// <param name="repoRoot">Path to the main git repository.</param>
    /// <param name="worktreeDir">
    /// Either a relative path (joined with <paramref name="repoRoot"/>) or an
    /// absolute path used as the external base directory.
    /// </param>
    /// <param name="alwaysSeparate">
    /// If true, always create a separate linked worktree even when the main
    /// repo is already on the target branch. Only the linked tree is detached.
    /// </param>
    public WorktreeManager(string repoRoot, string worktreeDir = DefaultWorktreeDir, bool alwaysSeparate = false)
    {
        _repoRoot = repoRoot;
        _worktreeDir = string.IsNullOrEmpty(worktreeDir) ? DefaultWorktreeDir : worktreeDir;
        _alwaysSeparate = alwaysSeparate;
    }

    /// <summary>
    /// Result of creating a worktree.
    /// </summary>
    public sealed class CreateResult
    {
        /// <summary>Path to the worktree (or main repo if reused).</summary>
        public string WorktreePath { get; set; } = "";

        /// <summary>
        /// True if the main repo was reused as the worktree (only possible
        /// when <c>alwaysSeparate</c> is false).
        /// </summary>
        public bool ReusedMain { get; set; }
    }

    /// <summary>
    /// Create a worktree for reviewing a PR branch.
    /// If <c>alwaysSeparate</c> is false and the main repo is already on the
    /// target branch, returns the main repo path. Otherwise always creates a
    /// linked worktree at the requested commit.
    /// If a worktree already exists at the expected path, returns it.
    /// </summary>
    public async Task<CreateResult> CreateAsync(string branch, int prId, CancellationToken ct = default, string? commit = null)
    {
        // Check if the main worktree is already on the target branch
        string? currentBranch = null;
        try
        {
            currentBranch = await GitOperations.GetCurrentBranchAsync(_repoRoot, ct);
        }
        catch
        {
            // Detached HEAD or unreadable; treat as "not on branch"
        }

        var alreadyOnBranch = currentBranch == branch;

        if (alreadyOnBranch && !_alwaysSeparate && (commit == null ||
            await GitOperations.RunAsync(["rev-parse", "HEAD"], _repoRoot, ct: ct) == commit))
        {
            return new CreateResult { WorktreePath = _repoRoot, ReusedMain = true };
        }

        var worktreePath = ResolveWorktreePath(prId);

        // Ensure parent directory exists
        var parentDir = Path.GetDirectoryName(worktreePath);
        if (parentDir != null)
            Directory.CreateDirectory(parentDir);

        // Check if worktree already exists at this path
        var existing = await ListAsync(ct);
        if (existing.Any(w => NormalizePath(w.Path) == NormalizePath(worktreePath)))
        {
            if (Directory.Exists(worktreePath)) return new CreateResult { WorktreePath = worktreePath };
            // Remove just this stale registration, never unrelated worktrees.
            await GitOperations.RunAsync(["worktree", "remove", worktreePath], _repoRoot, ct: ct);
        }

        if (commit == null)
        {
            var remote = await GitOperations.TryRunAsync(["rev-parse", "--verify", $"refs/remotes/origin/{branch}"], _repoRoot, ct: ct);
            commit = remote.Success ? remote.Stdout : await GitOperations.RunAsync(["rev-parse", "--verify", $"refs/heads/{branch}"], _repoRoot, ct: ct);
        }
        await GitOperations.RunAsync(["worktree", "add", "--detach", worktreePath, commit], _repoRoot, ct: ct);
        return new CreateResult { WorktreePath = worktreePath };
    }

    /// <summary>
    /// Remove a worktree.
    /// </summary>
    public async Task RemoveAsync(string worktreePath, CancellationToken ct = default)
    {
        if (!Directory.Exists(worktreePath)) return;
        if (await IsDirtyAsync(worktreePath, ct))
            throw new GitException($"Preserved worktree with local changes: {worktreePath}");
        await GitOperations.RunAsync(["worktree", "remove", worktreePath], _repoRoot, 15_000, ct);
    }

    public static async Task<bool> IsDirtyAsync(string path, CancellationToken ct = default) =>
        !string.IsNullOrEmpty(await GitOperations.RunAsync(["status", "--porcelain", "--untracked-files=normal"], path, ct: ct));

    /// <summary>
    /// List all worktrees for the repository.
    /// </summary>
    public async Task<List<WorktreeInfo>> ListAsync(CancellationToken ct = default)
    {
        var output = await GitOperations.RunAsync(
            ["worktree", "list", "--porcelain"], _repoRoot, 10_000, ct);

        var worktrees = new List<WorktreeInfo>();
        WorktreeInfo? current = null;

        foreach (var line in output.Split('\n', StringSplitOptions.None))
        {
            var trimmed = line.Trim();
            if (string.IsNullOrEmpty(trimmed))
            {
                if (current != null)
                {
                    worktrees.Add(current);
                    current = null;
                }
                continue;
            }

            if (trimmed.StartsWith("worktree "))
            {
                current = new WorktreeInfo { Path = trimmed["worktree ".Length..] };
            }
            else if (trimmed.StartsWith("HEAD ") && current != null)
            {
                current.Head = trimmed["HEAD ".Length..];
            }
            else if (trimmed.StartsWith("branch ") && current != null)
            {
                current.Branch = trimmed["branch ".Length..];
            }
            else if (trimmed == "bare" && current != null)
            {
                current.IsBare = true;
            }
        }

        // Don't forget the last entry
        if (current != null)
            worktrees.Add(current);

        return worktrees;
    }

    /// <summary>
    /// Resolve the on-disk path where the worktree for <paramref name="prId"/> will live.
    /// Public for diagnostics and tests.
    /// </summary>
    public string ResolveWorktreePath(int prId)
    {
        var (path, _) = ResolveWorktreePath(_repoRoot, _worktreeDir, prId);
        return path;
    }

    /// <summary>
    /// Compute the worktree path for a given repo + worktree-dir setting + PR id.
    /// </summary>
    /// <returns>
    /// A tuple of (path, isExternal). <c>isExternal</c> is true when
    /// <paramref name="worktreeDir"/> is an absolute path (worktrees live
    /// outside the repo, namespaced by repo identity).
    /// </returns>
    public static (string Path, bool IsExternal) ResolveWorktreePath(string repoRoot, string worktreeDir, int prId)
    {
        if (string.IsNullOrEmpty(worktreeDir))
            worktreeDir = DefaultWorktreeDir;

        if (Path.IsPathRooted(worktreeDir))
        {
            // External base directory: namespace by repo identity to avoid
            // collisions when multiple repos share the same base.
            var repoId = ComputeRepoId(repoRoot);
            var external = Path.Combine(worktreeDir, repoId, prId.ToString());
            return (external.Replace('\\', '/'), true);
        }

        var local = Path.Combine(repoRoot, worktreeDir, prId.ToString());
        return (local.Replace('\\', '/'), false);
    }

    /// <summary>
    /// Derive a stable, filesystem-safe identifier for a repo root path so
    /// that an external worktree base directory can host worktrees from
    /// multiple repos without collisions.
    /// </summary>
    /// <remarks>
    /// The hash MUST be stable across processes. An earlier implementation used
    /// <c>string.GetHashCode()</c>, which .NET Core randomises per process: every
    /// CLI invocation produced a different id, so each <c>open</c> minted a brand
    /// new <c>&lt;name&gt;-&lt;hash&gt;</c> directory and the "worktree already
    /// exists" check in <see cref="CreateAsync"/> could never hit across
    /// processes. A single repo accumulated 37 such directories (20 of them
    /// empty) before this was caught. SHA-256 is content-addressed and therefore
    /// stable across processes, machines and runtime versions.
    ///
    /// On Windows the path is lower-cased before hashing so that
    /// <c>P:\Work\Repo</c> and <c>p:\work\repo</c> -- which address the same
    /// directory on a case-insensitive filesystem -- map to the same id.
    /// </remarks>
    public static string ComputeRepoId(string repoRoot)
    {
        if (string.IsNullOrEmpty(repoRoot))
            return "_";

        var full = Path.GetFullPath(repoRoot).Replace('\\', '/').TrimEnd('/');

        // On Windows the filesystem is case-insensitive, so `P:/Work/Repo` and
        // `p:/work/repo` are the same directory and must yield the same id --
        // for the name prefix as well as the hash, otherwise one repo still
        // ends up with two worktree namespaces.
        if (OperatingSystem.IsWindows())
            full = full.ToLowerInvariant();

        var name = Path.GetFileName(full);
        if (string.IsNullOrEmpty(name))
            name = "repo";

        // Short, stable hash of the full path for uniqueness; keeps the
        // human-readable repo name as a prefix so the directory layout is
        // still browseable.
        var digest = System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(full));
        var hash = Convert.ToHexString(digest, 0, 4).ToLowerInvariant();

        return $"{Sanitize(name)}-{hash}";
    }

    private static string Sanitize(string s)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var chars = s.Select(c => invalid.Contains(c) || c == ' ' ? '_' : c).ToArray();
        return new string(chars);
    }

    private static string NormalizePath(string path)
    {
        var canonical = Path.GetFullPath(path).Replace('\\', '/').TrimEnd('/');
        return OperatingSystem.IsWindows() ? canonical.ToLowerInvariant() : canonical;
    }
}

/// <summary>
/// Information about a git worktree.
/// </summary>
public sealed class WorktreeInfo
{
    public string Path { get; set; } = "";
    public string? Head { get; set; }
    public string? Branch { get; set; }
    public bool IsBare { get; set; }
}

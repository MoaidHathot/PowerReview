using System.Text.Json.Serialization;
using PowerReview.Core.Models;

namespace PowerReview.Core.Configuration;

/// <summary>
/// Root configuration for the PowerReview CLI tool.
/// Loaded from $XDG_CONFIG_HOME/PowerReview/powerreview.json.
/// </summary>
public sealed class PowerReviewConfig
{
    private string _workspace = "default";
    [JsonPropertyName("workspace")]
    public string Workspace { get => _workspace; set => _workspace = NormalizeWorkspace(value); }

    [JsonIgnore] public ReviewOrigin Origin { get; set; } = new();
    [JsonIgnore] internal string ManagedWorktreeDir => Workspace == "default" ? Git.WorktreeDir
        : Path.Combine(Git.WorktreeDir, ".workspaces", "ws-" + Workspace);

    public static string NormalizeWorkspace(string value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 64 || value.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_')))
            throw new ArgumentException("Use a workspace name of 1..64 ASCII letters, digits, hyphens or underscores.");
        return value.ToLowerInvariant();
    }

    public PowerReviewConfig ForWorkspace(string name)
    {
        var copy = (PowerReviewConfig)MemberwiseClone();
        copy.Workspace = name;
        return copy;
    }

    [JsonPropertyName("cache")]
    public ReviewCacheConfig Cache { get; set; } = new();

    [JsonPropertyName("artifacts")]
    public ReviewArtifactConfig Artifacts { get; set; } = new();

    [JsonPropertyName("discovery")]
    public DiscoveryConfig Discovery { get; set; } = new();

    [JsonPropertyName("max_diff_chars")]
    public int MaxDiffChars { get; set; } = 2_000_000;

    [JsonPropertyName("test_command")]
    public List<string> TestCommand { get; set; } = [];

    [JsonPropertyName("git")]
    public GitConfig Git { get; set; } = new();

    [JsonPropertyName("auth")]
    public AuthConfig Auth { get; set; } = new();

    /// <summary>
    /// Override the default data directory ($XDG_DATA_HOME/PowerReview).
    /// </summary>
    [JsonPropertyName("data_dir")]
    public string? DataDir { get; set; }

    [JsonPropertyName("providers")]
    public ProvidersConfig Providers { get; set; } = new();
}

public sealed class ReviewArtifactConfig
{
    [JsonPropertyName("directory")] public string? Directory { get; set; }
    [JsonPropertyName("cleanup_on_close")] public bool CleanupOnClose { get; set; } = true;
    [JsonPropertyName("cleanup_on_delete")] public bool CleanupOnDelete { get; set; } = true;
    [JsonPropertyName("preserve_experiment_sources")] public bool PreserveExperimentSources { get; set; } = true;
    [JsonPropertyName("preserve_modified_playgrounds")] public bool PreserveModifiedPlaygrounds { get; set; } = true;
}

public sealed class ReviewCacheConfig
{
    [JsonPropertyName("enabled")] public bool Enabled { get; set; } = true;
    [JsonPropertyName("memory_limit_mb")] public int MemoryLimitMb { get; set; } = 32;
    [JsonPropertyName("disk_limit_mb")] public int DiskLimitMb { get; set; } = 256;
    [JsonPropertyName("retention_days")] public int RetentionDays { get; set; } = 14;
    [JsonPropertyName("shared_across_processes")] public bool SharedAcrossProcesses { get; set; } = true;
    [JsonPropertyName("cache_git_blobs")] public bool CacheGitBlobs { get; set; } = true;
    [JsonPropertyName("cache_diffs")] public bool CacheDiffs { get; set; } = true;
    [JsonPropertyName("cache_remote_content")] public bool CacheRemoteContent { get; set; }
    [JsonPropertyName("scope")] public string Scope { get; set; } = "default";
}

public sealed class GitConfig
{
    [JsonPropertyName("search_roots")]
    public string[] SearchRoots { get; set; } = [];

    [JsonPropertyName("review_clone_root")]
    public string? ReviewCloneRoot { get; set; }

    [JsonPropertyName("prefer_dedicated_clones")]
    public bool PreferDedicatedClones { get; set; } = true;

    [JsonPropertyName("auto_prepare_review_clone")]
    public bool AutoPrepareReviewClone { get; set; }

    [JsonPropertyName("repositories")]
    public Dictionary<string, string> Repositories { get; set; } = new();

    [JsonPropertyName("strategy")]
    public GitStrategy Strategy { get; set; } = GitStrategy.Worktree;

    /// <summary>
    /// Directory used to host review worktrees. Accepts either:
    ///   - a relative path (joined with the repo root, default behavior), or
    ///   - an absolute path (used as the external base; per-PR worktrees go
    ///     under <c>{abs}/{repoId}/{prId}</c> so multiple repos can share it).
    /// </summary>
    [JsonPropertyName("worktree_dir")]
    public string WorktreeDir { get; set; } = ".power-review-worktrees";

    /// <summary>
    /// Base path for clones or worktrees. If null, uses the repo root.
    /// </summary>
    [JsonPropertyName("repo_base_path")]
    public string? RepoBasePath { get; set; }

    /// <summary>
    /// If true, automatically clone the repository when the repo path doesn't exist.
    /// Can also be enabled per-invocation with the --auto-clone CLI flag.
    /// </summary>
    [JsonPropertyName("auto_clone")]
    public bool AutoClone { get; set; }

    /// <summary>
    /// If true, PowerReview always creates a separate linked worktree for a
    /// review even when the main repo is already on the PR's source branch.
    /// This keeps the main repo's branch state untouched by reviews.
    /// Default: <c>false</c> (preserves legacy "reuse main repo" optimisation).
    /// </summary>
    [JsonPropertyName("always_separate_worktree")]
    public bool AlwaysSeparateWorktree { get; set; }

    [JsonPropertyName("cleanup_on_close")]
    public bool CleanupOnClose { get; set; } = true;
}

public sealed class AuthConfig
{
    [JsonPropertyName("azdo")]
    public AzDoAuthConfig AzDo { get; set; } = new();

    [JsonPropertyName("github")]
    public GitHubAuthConfig GitHub { get; set; } = new();
}

public sealed class AzDoAuthConfig
{
    /// <summary>
    /// Authentication method: "auto" tries az_cli first, then PAT.
    /// </summary>
    [JsonPropertyName("method")]
    public string Method { get; set; } = "auto";

    /// <summary>
    /// Environment variable name to read the PAT from.
    /// </summary>
    [JsonPropertyName("pat_env_var")]
    public string PatEnvVar { get; set; } = "AZDO_PAT";

    /// <summary>
    /// Azure CLI access-token acquisition tuning (timeout and retry).
    /// Shared by all Azure DevOps auth strategies.
    /// </summary>
    [JsonPropertyName("token")]
    public TokenAuthConfig Token { get; set; } = new();
}

/// <summary>
/// Tuning for Azure CLI access-token acquisition: how long to wait on the CLI
/// and how many times to retry a transient failure. These exist because the
/// historical hard-coded 15s budget was too low under a cold Azure CLI token
/// cache or heavy concurrency.
/// </summary>
public sealed class TokenAuthConfig
{
    /// <summary>
    /// Maximum time (seconds) to wait for a single Azure CLI token call before
    /// treating it as a timeout. Default: 45.
    /// </summary>
    [JsonPropertyName("az_cli_timeout_seconds")]
    public int AzCliTimeoutSeconds { get; set; } = 45;

    /// <summary>
    /// Number of additional attempts after the first failure when the Azure CLI
    /// token call fails transiently (timeout / non-login error). Total attempts
    /// = AzCliMaxRetries + 1. Set to 0 to disable retries. Default: 2.
    /// </summary>
    [JsonPropertyName("az_cli_max_retries")]
    public int AzCliMaxRetries { get; set; } = 2;

    /// <summary>
    /// Base delay (milliseconds) for exponential backoff between Azure CLI
    /// retries. Attempt N waits roughly BaseDelay * 2^(N-1) plus jitter.
    /// Default: 500.
    /// </summary>
    [JsonPropertyName("az_cli_retry_base_delay_ms")]
    public int AzCliRetryBaseDelayMs { get; set; } = 500;
}

public sealed class GitHubAuthConfig
{
    [JsonPropertyName("pat_env_var")]
    public string PatEnvVar { get; set; } = "GITHUB_TOKEN";
}

public sealed class ProvidersConfig
{
    [JsonPropertyName("azdo")]
    public AzDoProviderConfig AzDo { get; set; } = new();
}

public sealed class AzDoProviderConfig
{
    [JsonPropertyName("profiles")]
    public List<AzureProfile> Profiles { get; set; } = [];

    [JsonPropertyName("api_version")]
    public string ApiVersion { get; set; } = "7.1";
}

public sealed class AzureProfile
{
    [JsonPropertyName("expected_user")]
    public string? ExpectedUser { get; set; }

    [JsonPropertyName("organization")]
    public string Organization { get; set; } = "";

    [JsonPropertyName("projects")]
    public List<string> Projects { get; set; } = [];

    [JsonPropertyName("api_version")]
    public string? ApiVersion { get; set; }

    [JsonPropertyName("auth")]
    public AzDoAuthConfig? Auth { get; set; }

    [JsonPropertyName("teams")]
    public List<string>? Teams { get; set; }

    [JsonIgnore]
    public string Collection => Organization.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
        ? new Uri(Organization).AbsoluteUri.TrimEnd('/') : $"https://dev.azure.com/{Uri.EscapeDataString(Organization)}";
}

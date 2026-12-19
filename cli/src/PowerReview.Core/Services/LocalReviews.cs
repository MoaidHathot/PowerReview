using System.Security.Cryptography;
using System.Text;
using PowerReview.Core.Git;
using PowerReview.Core.Models;

namespace PowerReview.Core.Services;

public sealed partial class ReviewService
{
    public async Task<OpenReviewResult> OpenLocalAsync(string path, LocalReview comparison, CancellationToken ct = default)
    {
        var root = await GitOperations.GetRepoRootAsync(path, ct);
        var key = string.Join('\0', OperatingSystem.IsWindows() ? root.ToLowerInvariant() : root,
            comparison.Mode, comparison.Base, comparison.Head, comparison.IncludeUntracked.ToString());
        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key)).AsSpan(0, 16));
        var url = "local://" + hash;
        var id = ReviewSession.ComputeId(ProviderType.Local, "local", "git", hash, 0);
        var previous = _store.Load(id);
        var session = previous ?? new ReviewSession
        {
            LocalReview = comparison,
            Id = id,
            CreatedAt = Timestamp(),
            Provider = new() { Type = ProviderType.Local, Organization = "local", Project = "git", Repository = Path.GetFileName(root) },
            PullRequest = new()
            {
                Url = url,
                SourceBranch = comparison.Head ?? comparison.Mode,
                TargetBranch = comparison.Base ?? "HEAD",
                Title = $"{Path.GetFileName(root)}: {comparison.Mode} {comparison.Base} {comparison.Head}".Trim(),
                CreatedAt = Timestamp(),
                Author = new() { Name = Environment.UserName },
            },
            Git = new() { RepoPath = root, Strategy = GitStrategy.Cwd },
        };
        return await RefreshLocalAsync(session, ct);
    }

    private async Task<OpenReviewResult> RefreshLocalAsync(ReviewSession session, CancellationToken ct)
    {
        var comparison = session.LocalReview ?? throw new ReviewServiceException("Missing local comparison.");
        var root = session.Git.RepoPath ?? throw new ReviewServiceException("Local repository missing.");
        using var refresh = _store.AcquireLock(session.Id + ".local");
        Task<string> Git(params string[] args) => GitOperations.RunAsync(args, root, ct: ct);
        Task<string> Resolve(string name) => Git("rev-parse", "--verify", "--end-of-options", name + "^{commit}");
        string from, to;
        switch (comparison.Mode)
        {
            case "range":
                to = await Resolve(comparison.Head ?? "HEAD");
                from = await Git("merge-base", await Resolve(comparison.Base ?? throw new ReviewServiceException("--base is required.")), to);
                break;
            case "commit":
                to = await Resolve(comparison.Head ?? "HEAD");
                var parents = (await Git("rev-list", "--parents", "-n", "1", to)).Split(' ');
                from = parents.Length > 1 ? parents[1] : await GitOperations.RunAsync(["mktree"], root, ct: ct, input: "");
                break;
            case "staged":
            case "working-tree":
                var head = await GitOperations.TryRunAsync(["rev-parse", "--verify", "HEAD"], root, ct: ct);
                from = head.Success ? head.Stdout : await GitOperations.RunAsync(["mktree"], root, ct: ct, input: "");
                to = await Git("write-tree");
                if (comparison.Mode == "working-tree")
                {
                    // Never stage changes in the user's index. Retain an immutable tree ID so
                    // previews, agent context and future comparisons see the same contents.
                    var index = Path.Combine(Path.GetTempPath(), $"powerreview-{Guid.NewGuid():N}.index");
                    try
                    {
                        Task<string> Index(params string[] args) => GitOperations.RunAsync(args, root, ct: ct, indexFile: index);
                        await Index("read-tree", to);
                        await Index("add", comparison.IncludeUntracked ? "-A" : "-u", "--", ".");
                        to = await Index("write-tree");
                    }
                    finally { File.Delete(index); File.Delete(index + ".lock"); }
                }
                break;
            default: throw new ReviewServiceException("Choose range, commit, staged or working-tree.");
        }

        var files = await GitChangesAsync(root, from, to, ct);
        using var lck = _store.AcquireLock(session.Id);
        var existing = _store.Load(session.Id);
        session = existing ?? session;
        if (session.Iteration.SourceCommit != to || session.Iteration.TargetCommit != from)
        {
            var next = new IterationMeta { Id = (session.Iteration.Id ?? 0) + 1, SourceCommit = to, TargetCommit = from, CommonCommit = from };
            Advance(session, files, next, null);
            _store.Save(session);
        }
        return new OpenReviewResult { Session = session, Action = existing == null ? "opened" : "refreshed" };
    }

    private static async Task<List<ChangedFile>> GitChangesAsync(string root, string from, string to, CancellationToken ct)
    {
        var raw = await GitOperations.RunAsync(["diff", "--raw", "-z", "--no-abbrev", "-M", from, to, "--"], root, ct: ct, raw: true);
        var entries = raw.Split('\0', StringSplitOptions.RemoveEmptyEntries);
        var files = new List<ChangedFile>();
        for (var i = 0; i < entries.Length;)
        {
            var fields = entries[i++].Split(' ');
            var kind = fields[4][0];
            var original = entries[i++];
            var path = kind is 'R' or 'C' ? entries[i++] : original;
            files.Add(new ChangedFile
            {
                Path = path,
                OriginalPath = path == original ? null : original,
                ChangeType = kind switch { 'A' => ChangeType.Add, 'D' => ChangeType.Delete, 'R' => ChangeType.Rename, _ => ChangeType.Edit },
                ObjectId = fields[0] + ":" + fields[1] + ":" + fields[2] + ":" + fields[3],
            });
        }
        return files;
    }
}

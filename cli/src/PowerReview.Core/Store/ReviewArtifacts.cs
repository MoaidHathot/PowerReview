using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using PowerReview.Core.Configuration;

namespace PowerReview.Core.Store;

public sealed record ArtifactOwner(string Resource, string Comparison, int? Iteration, string Execution, string Kind,
    string? Assignment = null, bool Editable = false);
public sealed record ReviewArtifact(string Id, string Workspace, ArtifactOwner Owner, string Root, DateTimeOffset Created,
    string? Baseline = null)
{
    public string Directory => ReviewArtifacts.Location(this);
}
public sealed record ArtifactAction(ReviewArtifact Artifact, string State, string? Reason = null);

/// <summary>Workspace-local catalog of owned temporary data. Session files and
/// reviewer evidence live separately. Never infer ownership by scanning a user's directory.</summary>
public sealed class ReviewArtifacts(PowerReviewConfig config)
{
    private readonly string _catalog = Path.Combine(ConfigLoader.GetWorkspaceDir(config), "artifact-index");
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };
    private string Entry(string id) => Path.Combine(_catalog, id + ".json");
    private string LockPath(string id) => Path.Combine(_catalog, id + ".active");
    private SessionFileLock Gate() => SessionFileLock.Acquire(Path.Combine(_catalog, "catalog.lock"), TimeSpan.FromSeconds(10));

    internal static string Segment(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        string slug = new(value.Where(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_').Take(30).ToArray());
        return slug + "-" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)).AsSpan(0, 6));
    }

    internal static string Location(ReviewArtifact item) => Path.Combine(item.Root, "ws-" + PowerReviewConfig.NormalizeWorkspace(item.Workspace),
        Segment(item.Owner.Resource), $"iteration-{item.Owner.Iteration ?? 0}-{Segment(item.Owner.Comparison)[^12..]}",
        Segment(item.Owner.Execution), Segment(item.Owner.Kind) + "-" + item.Id);

    private void Save(ReviewArtifact item)
    {
        var file = Entry(item.Id);
        var temp = file + ".tmp";
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(item, Json));
            File.Move(temp, file, true);
        }
        finally { File.Delete(temp); }
    }

    public ArtifactLease Create(ArtifactOwner owner, string? root = null)
    {
        root ??= config.Artifacts.Directory ?? Path.Combine(ConfigLoader.GetWorkspaceDir(config), "artifacts");
        if (!Path.IsPathFullyQualified(root)) throw new ArgumentException("Use an absolute artifact directory.");
        var item = new ReviewArtifact(Guid.NewGuid().ToString("N"), config.Workspace, owner, Path.GetFullPath(root), DateTimeOffset.UtcNow);
        using var gate = Gate();
        VerifyPath(item);
        var active = SessionFileLock.Acquire(LockPath(item.Id), TimeSpan.Zero);
        try
        {
            Directory.CreateDirectory(item.Directory);
            File.WriteAllText(Path.Combine(item.Directory, ".powerreview-owner"), item.Id);
            Save(item);
            return new(this, item, active);
        }
        catch { active.Dispose(); throw; }
    }

    public sealed class ArtifactLease : IDisposable
    {
        private readonly ReviewArtifacts _store;
        private SessionFileLock? _active;
        private bool _keep;
        public ReviewArtifact Artifact { get; }
        internal ArtifactLease(ReviewArtifacts store, ReviewArtifact artifact, SessionFileLock active) =>
            (_store, Artifact, _active) = (store, artifact, active);

        public void Retain() => _keep = true;
        public void Dispose()
        {
            var active = Interlocked.Exchange(ref _active, null);
            if (active == null) return;
            using (active)
            using (var gate = _store.Gate())
            {
                var item = Artifact;
                if (_keep && item.Owner.Editable)
                {
                    item = item with { Baseline = Fingerprint(item.Directory) };
                    _store.Save(item);
                }
                active.Dispose();
                if (!_keep || File.Exists(_store.Entry(item.Id) + ".pending"))
                    _store.Handle(item, clean: true, dryRun: false, discardModified: !_keep);
            }
        }
    }

    // Reject redirected ancestors and descendants, even on an explicit discard.
    private static void VerifyPath(ReviewArtifact item)
    {
        if (!Guid.TryParseExact(item.Id, "N", out _) || !Path.IsPathFullyQualified(item.Root))
            throw new InvalidDataException("Invalid artifact ownership record.");
        for (var dir = new DirectoryInfo(item.Directory); dir != null; dir = dir.Parent)
            if (dir.LinkTarget != null || dir.Exists && dir.Attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new IOException("Artifact path contains a link.");
    }

    private static string Fingerprint(string root, bool contents = true)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        void Visit(string path)
        {
            foreach (var item in new DirectoryInfo(path).EnumerateFileSystemInfos().OrderBy(i => i.Name, StringComparer.Ordinal))
            {
                if (item.LinkTarget != null || item.Attributes.HasFlag(FileAttributes.ReparsePoint))
                    throw new IOException("Artifact contains a link.");
                if (contents) hash.AppendData(Encoding.UTF8.GetBytes(Path.GetRelativePath(root, item.FullName) + "\0"));
                if (item is DirectoryInfo) Visit(item.FullName);
                else if (contents)
                {
                    using var stream = File.OpenRead(item.FullName);
                    hash.AppendData(SHA256.HashData(stream));
                }
            }
        }
        Visit(root);
        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    public ArtifactAction[] Inspect(string? resource = null, bool clean = false, bool dryRun = false,
        string? id = null, bool discardModified = false)
    {
        if (discardModified && (!clean || id == null)) throw new ArgumentException("Discard requires a specific artifact ID.");
        if (!Directory.Exists(_catalog)) return [];
        using var gate = Gate();
        var results = new List<ArtifactAction>();
        foreach (var file in Directory.GetFiles(_catalog, "*.json"))
        {
            var item = JsonSerializer.Deserialize<ReviewArtifact>(File.ReadAllText(file), Json);
            if (item == null || item.Workspace != config.Workspace || item.Id != Path.GetFileNameWithoutExtension(file) ||
                resource != null && item.Owner.Resource != resource || id != null && item.Id != id) continue;
            results.Add(Handle(item, clean, dryRun, discardModified));
        }
        return results.ToArray();
    }

    private ArtifactAction Handle(ReviewArtifact item, bool clean, bool dryRun, bool discardModified)
    {
        var pending = Entry(item.Id) + ".pending";
        try
        {
            SessionFileLock lease;
            try { lease = SessionFileLock.Acquire(LockPath(item.Id), TimeSpan.Zero); }
            catch (IOException)
            {
                if (clean && !dryRun) File.WriteAllText(pending, "cleanup");
                return new(item, File.Exists(pending) ? "deferred" : "active");
            }
            using (lease)
            {
                VerifyPath(item);
                if (Directory.Exists(item.Directory))
                {
                    string marker = Path.Combine(item.Directory, ".powerreview-owner");
                    if (!File.Exists(marker) || new FileInfo(marker).LinkTarget != null || File.ReadAllText(marker) != item.Id)
                        return new(item, "preserved", "Missing or mismatched ownership marker.");
                    var verify = item.Owner.Editable && config.Artifacts.PreserveModifiedPlaygrounds && !discardModified;
                    if (clean || verify)
                    {
                        var stamp = Fingerprint(item.Directory, verify);
                        if (verify && stamp != item.Baseline) return new(item, "modified", "Playground changed since export.");
                    }
                    if (!clean) return new(item, "retained");
                    if (dryRun) return new(item, "would_remove");
                    Directory.Delete(item.Directory, true);
                    // Only remove empty generated parents, never the configured root.
                    var parent = Directory.GetParent(item.Directory);
                    for (int i = 0; i < 4 && parent != null; i++, parent = parent.Parent)
                    {
                        try { parent.Delete(false); }
                        catch (IOException) { break; }
                    }
                }
                else if (!clean || dryRun) return new(item, "missing");
                File.Delete(Entry(item.Id));
                File.Delete(pending);
                return new(item, "removed");
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        { return new(item, "preserved", e.Message); }
    }
}

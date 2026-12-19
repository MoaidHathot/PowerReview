using PowerReview.Core.Configuration;
using PowerReview.Core.Git;
using PowerReview.Core.Models;
using PowerReview.Core.Store;

namespace PowerReview.Core.Services;

public sealed class RepositoryInventoryService(PowerReviewConfig config)
{
    private readonly GitConfig _git = config.Git;
    private static readonly StringComparer Paths = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    private static readonly HashSet<string> Skip = new(StringComparer.OrdinalIgnoreCase) { "node_modules", "bin", "obj", "runs", "target" };
    internal static string Key(ParsedUrl parsed) => $"{parsed.Organization}/{parsed.Project}/{parsed.Repository}";

    internal static string? OriginKey(string address)
    {
        address = address.Trim().TrimEnd('/');
        if (address.EndsWith(".git", StringComparison.OrdinalIgnoreCase)) address = address[..^4];
        foreach (var prefix in new[] { "git@ssh.dev.azure.com:v3/", "ssh://git@ssh.dev.azure.com/v3/" })
        {
            if (!address.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
            var parts = address[prefix.Length..].Split('/');
            return parts.Length == 3 ? string.Join('/', parts.Select(Uri.UnescapeDataString)) : null;
        }
        if (!Uri.TryCreate(address, UriKind.Absolute, out var remote) || remote.Scheme != "https") return null;
        var clean = new UriBuilder(remote) { UserName = "", Password = "", Query = "", Fragment = "" }.Uri.AbsoluteUri.TrimEnd('/');
        var parsed = UrlParser.Parse(clean + "/pullrequest/1");
        return parsed?.ProviderType == ProviderType.AzDo ? Key(parsed) : null;
    }

    internal static async Task<string?> OriginAsync(string path, CancellationToken ct)
    {
        if (!Directory.Exists(path)) return null;
        var result = await GitOperations.TryRunAsync(["remote", "get-url", "origin"], path, ct: ct);
        return result.Success ? OriginKey(result.Stdout) : null;
    }

    private IEnumerable<string> Clones(string root, List<string> warnings, CancellationToken ct)
    {
        if (!Directory.Exists(root)) { warnings.Add($"Unavailable search root: {root}"); yield break; }
        var pending = new Stack<string>();
        pending.Push(Path.GetFullPath(root));
        while (pending.TryPop(out var path))
        {
            ct.ThrowIfCancellationRequested();
            bool clone;
            try
            {
                if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) continue;
                var dotgit = Path.Combine(path, ".git");
                if (File.Exists(dotgit)) continue; // linked worktree or submodule
                clone = Directory.Exists(dotgit);
                if (!clone)
                    foreach (var child in Directory.EnumerateDirectories(path))
                    {
                        var name = Path.GetFileName(child);
                        if (!name.StartsWith('.') && !Skip.Contains(name)) pending.Push(child);
                    }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                warnings.Add($"Cannot inspect directory: {path}");
                continue;
            }
            if (clone) yield return path;
        }
    }

    public async Task<RepositoryInventory> ScanAsync(CancellationToken ct = default)
    {
        var warnings = new List<string>();
        var mapped = new Dictionary<string, string>(_git.Repositories, StringComparer.OrdinalIgnoreCase);
        var roots = _git.SearchRoots.ToList();
        if (_git.ReviewCloneRoot is { } cache && Directory.Exists(cache)) roots.Add(cache);
        var candidates = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        var seen = new HashSet<string>(Paths);
        foreach (var path in mapped.Values.Select(Path.GetFullPath).Concat(roots.SelectMany(r => Clones(r, warnings, ct))))
        {
            if (!seen.Add(path) || !Directory.Exists(Path.Combine(path, ".git"))) continue;
            var key = await OriginAsync(path, ct);
            if (key == null) continue;
            if (!candidates.TryGetValue(key, out var paths)) candidates[key] = paths = [];
            paths.Add(path);
        }
        var matches = new List<RepositoryMatch>();
        var keys = mapped.Keys.Concat(candidates.Keys).Concat(config.Discovery.Repositories.Where(r => r.Enabled && r.Scope != "disabled").Select(r => r.Key));
        foreach (var key in keys.Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase))
        {
            var paths = candidates.GetValueOrDefault(key)?.Order(Paths).ToArray() ?? [];
            if (mapped.TryGetValue(key, out var configured))
            {
                var path = Path.GetFullPath(configured);
                var valid = paths.Contains(path, Paths);
                var status = valid ? "ready" : Directory.Exists(path) ? "wrong_origin" : "missing";
                if (!valid) warnings.Add($"{key}: {status} at configured clone.");
                matches.Add(new(key, status, valid ? path : null, null, path, paths));
                continue;
            }
            bool Dedicated(string path) => path.EndsWith("-worktrees", StringComparison.OrdinalIgnoreCase) ||
                (_git.ReviewCloneRoot != null && Paths.Equals(Path.GetDirectoryName(path), Path.TrimEndingDirectorySeparator(Path.GetFullPath(_git.ReviewCloneRoot))));
            var dedicated = paths.Where(Dedicated).ToArray();
            var working = paths.Where(p => !Dedicated(p)).ToArray();
            var preferred = _git.PreferDedicatedClones && dedicated.Length > 0 ? dedicated : working.Length > 0 ? working : dedicated;
            if (preferred.Length != 1)
            {
                matches.Add(new(key, preferred.Length > 1 ? "ambiguous" : "remote_only", null, null, null, paths));
                continue;
            }
            var selected = preferred[0];
            if (Dedicated(selected) || !_git.PreferDedicatedClones)
                matches.Add(new(key, "ready", selected, null, null, paths));
            else
            {
                var dest = _git.ReviewCloneRoot == null ? selected + "-worktrees" : Path.Combine(Path.GetFullPath(_git.ReviewCloneRoot),
                    Path.GetFileName(selected) + "-" + DiscoveryState.Hash(key.ToLowerInvariant())[..12]);
                matches.Add(new(key, Directory.Exists(dest) ? "wrong_origin" : "can_prepare", null, selected, dest, paths));
            }
        }
        return new(matches, warnings);
    }

    public async Task<string> PrepareAsync(string url, CancellationToken ct = default)
    {
        var parsed = UrlParser.Parse(url) ?? throw new ArgumentException("An Azure PR URL is required.");
        if (parsed.ProviderType != ProviderType.AzDo) throw new ArgumentException("An Azure PR URL is required.");
        var key = Key(parsed);
        var gate = Path.Combine(ConfigLoader.GetDataDir(config), "discovery", DiscoveryState.Hash(key.ToLowerInvariant()) + ".prepare");
        using var lease = SessionFileLock.Acquire(gate, TimeSpan.FromMinutes(3));
        var match = (await ScanAsync(ct)).Items.Find(i => i.Key.Equals(key, StringComparison.OrdinalIgnoreCase));
        if (match?.Path != null) return match.Path;
        if (match?.Availability != "can_prepare" || match.Destination == null || match.WorkingPath == null)
            throw new ReviewServiceException($"No unique verified working clone for {key}: {match?.Availability ?? "missing"}.");
        var parent = Path.GetDirectoryName(match.Destination)!;
        Directory.CreateDirectory(parent);
        var stage = Path.Combine(parent, ".powerreview-stage-" + Guid.NewGuid().ToString("N"));
        try
        {
            var remote = await GitOperations.RunAsync(["remote", "get-url", "origin"], match.WorkingPath, ct: ct);
            if (!key.Equals(OriginKey(remote), StringComparison.OrdinalIgnoreCase)) throw new ReviewServiceException("Origin changed during preparation.");
            await GitOperations.RunAsync(["-c", "core.longpaths=true", "clone", "--quiet", "--reference-if-able", match.WorkingPath,
                "--dissociate", "--", remote, stage], parent, 180_000, ct, nonInteractive: true);
            if (!key.Equals(await OriginAsync(stage, ct), StringComparison.OrdinalIgnoreCase)) throw new ReviewServiceException("Prepared clone does not match the PR.");
            Directory.Move(stage, match.Destination);
            return match.Destination;
        }
        catch (GitException) { throw new ReviewServiceException($"Could not prepare a dedicated clone for {key}. Check Git access."); }
        finally
        {
            if (Directory.Exists(stage))
            {
                foreach (var file in Directory.EnumerateFiles(stage, "*", SearchOption.AllDirectories)) File.SetAttributes(file, FileAttributes.Normal);
                Directory.Delete(stage, true);
            }
        }
    }
}

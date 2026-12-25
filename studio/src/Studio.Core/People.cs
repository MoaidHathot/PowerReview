using PowerReview.Core.Auth;
using PowerReview.Core.Models;
using PowerReview.Core.Providers.AzureDevOps;

namespace PowerReviewer.Studio;

public sealed partial class StudioDesk
{
    private static readonly TimeSpan PhotoAge = TimeSpan.FromDays(30), NoPhotoAge = TimeSpan.FromDays(7);
    private readonly SemaphoreSlim _faces = new(1);

    // Photos are cached on disk, so a face costs one small request a month. A
    // person missing from the result is unknown, for example while offline; null
    // means Azure has no photo and the interface draws initials instead.
    private async Task<Dictionary<string, string?>> FacesAsync(string organization, string[] ids, CancellationToken ct)
    {
        var people = ids.Where(id => Guid.TryParse(id, out _)).Distinct(StringComparer.OrdinalIgnoreCase).Take(60).ToArray();
        var folder = Path.Combine(_files.DirectoryPath, "faces");
        var result = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        string FileFor(string id) => Path.Combine(folder, ReviewJson.Hash(organization.TrimEnd('/').ToLowerInvariant() + "/" + id.ToLowerInvariant())[..32]);
        static string? Encode(byte[] image) => image.Length == 0 ? null : $"data:{AzDoProvider.ImageType(image)};base64,{Convert.ToBase64String(image)}";
        await _faces.WaitAsync(ct);
        try
        {
            Directory.CreateDirectory(folder);
            var needed = new List<string>();
            foreach (var id in people)
            {
                var file = new FileInfo(FileFor(id));
                if (file.Exists) result[id] = Encode(await File.ReadAllBytesAsync(file.FullName, ct));
                if (!file.Exists || DateTime.UtcNow - file.LastWriteTimeUtc > (file.Length == 0 ? NoPhotoAge : PhotoAge)) needed.Add(id);
            }
            if (needed.Count == 0 || AzureTraffic.Snapshot().PausedUntil != null) return result;
            using var background = AzureTraffic.DiscoveryScope();
            AzDoProvider azure;
            try
            {
                var connections = new AzureConnections(Platform, new AuthResolver(Platform.Auth));
                azure = connections.Connect(organization, "", "", await connections.AuthenticateAsync(organization, ct));
            }
            catch (Exception e) when (!ct.IsCancellationRequested && e is not OutOfMemoryException) { return result; }
            await Parallel.ForEachAsync(needed.Take(24), new ParallelOptions { MaxDegreeOfParallelism = 3, CancellationToken = ct }, async (id, token) =>
            {
                try
                {
                    var image = await azure.PhotoAsync(id, token) ?? [];
                    await File.WriteAllBytesAsync(FileFor(id), image, token);
                    lock (result) result[id] = Encode(image);
                }
                catch (Exception e) when (!token.IsCancellationRequested && e is HttpRequestException or InvalidDataException or IOException or TaskCanceledException)
                { /* Keep an older photo, or ask again later. */ }
            });
            return result;
        }
        finally { _faces.Release(); }
    }

    private sealed record StateChange(string Status, bool Draft, DateTimeOffset At);

    private async Task<object> ChangeStateAsync(string url, string action, CancellationToken ct)
    {
        var gate = _opening.GetOrAdd(url, _ => new(1));
        await gate.WaitAsync(ct);
        try
        {
            var state = await Reviews.ChangeStateAsync(url, action, ct);
            var status = state.Status.ToString().ToLowerInvariant();
            var change = new StateChange(status, state.IsDraft, DateTimeOffset.UtcNow);
            var open = Reviews.GetSession(url)?.Session;
            try
            {
                // Discovery can take minutes to notice. Until it does, the inbox
                // shows what Azure just confirmed.
                _files.Change<Dictionary<string, StateChange>>("pr-states", [], states =>
                {
                    foreach (var (key, old) in states.ToArray()) if (change.At - old.At > TimeSpan.FromDays(14)) states.Remove(key);
                    states[url] = change;
                });
                _files.Change<Dictionary<string, string>>("remote-status", [], states =>
                {
                    if (status == "active") states.Remove(url);
                    else states[url] = status;
                });
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
            { System.Diagnostics.Trace.TraceWarning("Saving pull request status: {0}", e.Message); }
            if (open != null) RecordOwn(url);
            return new { url, status, draft = state.IsDraft, at = change.At, view = open == null ? null : View(url, false) };
        }
        finally { gate.Release(); }
    }

    private List<InboxItem> WithLatestStates(List<InboxItem> items)
    {
        var states = _files.Read<Dictionary<string, StateChange>>("pr-states", []);
        if (states.Count == 0) return items;
        var latest = new List<InboxItem>();
        foreach (var item in items)
        {
            if (!states.TryGetValue(item.Url, out var change) || DateTimeOffset.TryParse(item.ObservedAt, out var observed) && observed > change.At) latest.Add(item);
            else if (change.Status == "active") latest.Add(item with { Draft = change.Draft });
        }
        return latest;
    }

    private object[] DescribeWorkspaces() => ConfigLoader.Workspaces(Platform).Append("default").Append(_files.Workspace)
        .Distinct(StringComparer.OrdinalIgnoreCase).Select(name =>
        {
            var root = ConfigLoader.GetWorkspaceDir(Platform.ForWorkspace(name));
            FileSystemInfo[] Entries(string folder, bool files)
            {
                var directory = new DirectoryInfo(Path.Combine(root, folder));
                return !directory.Exists ? [] : files ? directory.GetFiles("*.json") : directory.GetDirectories();
            }
            var sessions = Entries("sessions", true);
            var runs = Entries(Path.Combine("powerreviewer", "runs"), false);
            var used = sessions.Concat(runs).Select(f => (DateTime?)f.LastWriteTimeUtc).Max();
            return new { name, reviews = sessions.Length, runs = runs.Length, used, current = string.Equals(name, _files.Workspace, StringComparison.OrdinalIgnoreCase) };
        }).OrderByDescending(w => w.current).ThenByDescending(w => w.used).ToArray<object>();
}

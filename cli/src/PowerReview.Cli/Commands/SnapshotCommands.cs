using System.CommandLine;
using PowerReview.Core.Models;
using PowerReview.Core.Services;
using PowerReview.Core.Store;

namespace PowerReview.Cli.Commands;

internal static partial class CommandBuilder
{
    private static void AddSnapshots(RootCommand root, ServiceFactory sv)
    {
        var snapshots = new Command("snapshot", "Pin review facts independently of drafts, progress and discussion acknowledgements.");
        root.Add(snapshots);
        foreach (var verb in new[] { "prepare", "get", "files", "hunks", "context", "discussions", "changes", "track" })
        {
            var url = PrUrlOption();
            var id = new Option<string?>("--snapshot") { Required = verb is not ("prepare" or "track") };
            var from = new Option<string>("--from") { Required = true };
            var file = new Option<string?>("--file") { Required = verb is "context" or "hunks" };
            var offset = new Option<int?>("--offset");
            var limit = new Option<int?>("--limit");
            var line = new Option<int?>("--line");
            var end = new Option<int?>("--end");
            var side = new Option<string?>("--side");
            var draft = new Option<string?>("--draft-id");
            var mode = new Option<string?>("--freshness") { Description = "cached (default), prefer-cached, refresh, force-refresh" };
            var age = new Option<int?>("--max-age");
            var source = new Option<string?>("--expected-source");
            var target = new Option<string?>("--expected-target");
            var cmd = new Command(verb, $"Snapshot {verb}.") { url };
            if (verb == "prepare") { cmd.Add(mode); cmd.Add(age); cmd.Add(source); cmd.Add(target); }
            else cmd.Add(id);
            if (verb is "files" or "discussions" or "context" or "hunks") { cmd.Add(offset); cmd.Add(limit); }
            if (verb is "context" or "hunks" or "track") cmd.Add(file);
            if (verb == "changes") cmd.Add(from);
            if (verb == "track") { cmd.Add(draft); cmd.Add(line); cmd.Add(end); cmd.Add(side); }
            cmd.SetAction(async (p, ct) =>
            {
                var service = sv.ReviewService;
                var pr = p.GetValue(url)!;
                var snap = verb == "prepare" ? null : p.GetValue(id);
                var start = verb is "files" or "discussions" or "context" or "hunks" ? p.GetValue(offset) : null;
                var take = verb is "files" or "discussions" or "context" or "hunks" ? p.GetValue(limit) ?? 100 : 100;
                object result = verb switch
                {
                    "prepare" => await service.PrepareReviewSnapshotAsync(pr, ReadOptions.Parse(p.GetValue(mode) ?? "cached", p.GetValue(age)),
                        p.GetValue(source), p.GetValue(target), ct),
                    "get" => service.GetReviewSnapshot(pr, snap!),
                    "files" => ResultPage<ChangedFile>.From(service.GetReviewSnapshot(pr, snap!).Files, start ?? 0, take),
                    "discussions" => ResultPage<CommentThread>.From(service.GetReviewSnapshot(pr, snap!).Discussions, start ?? 0, take),
                    "context" => await service.GetSnapshotContextAsync(pr, snap!, p.GetValue(file)!, start ?? 1, take, ct),
                    "hunks" => ResultPage<DiffHunk>.From(await service.GetSnapshotHunksAsync(pr, snap!, p.GetValue(file)!, ct), start ?? 0, take),
                    "changes" => service.GetSnapshotChanges(pr, p.GetValue(from)!, snap!),
                    "track" when p.GetValue(draft) is { } op && snap == null => await service.TrackDraftAsync(pr, op, ct),
                    "track" when snap != null && p.GetValue(file) is { } path && p.GetValue(line) is int n && p.GetValue(draft) == null
                        => await service.TrackLocationAsync(pr, snap, path, n, p.GetValue(end), p.GetValue(side) ?? "right", ct),
                    _ => throw new ArgumentException("Choose --draft-id or --snapshot with --file and --line."),
                };
                CliOutput.WriteJson(result);
            });
            snapshots.Add(cmd);
        }
    }
}

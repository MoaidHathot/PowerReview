using System.CommandLine;
using PowerReview.Core.Models;

namespace PowerReview.Cli.Commands;

internal static partial class CommandBuilder
{
    private static void AddLocations(RootCommand root, ServiceFactory sv)
    {
        var comments = new Command("comments", "Inspect discussions and draft locations across review workspaces.");
        var url = PrUrlOption();
        var group = new Option<string?>("--group-by") { Description = "hunk (default), exact, overlap, nearby, file, thread or none" };
        var distance = new Option<int?>("--distance");
        var file = new Option<string?>("--file");
        var selected = new Option<string?>("--workspaces") { Description = "Comma-separated read-only selection" };
        var id = new Option<string?>("--location-id");
        var drafts = new Option<bool>("--drafts-only");
        var threads = new Option<bool>("--published-only");
        var unresolved = new Option<bool>("--unresolved");
        var details = new Option<bool>("--details");
        var context = new Option<int?>("--context") { Description = "Surrounding code lines per location" };
        var offset = new Option<int?>("--offset");
        var limit = new Option<int?>("--limit");
        var locations = new Command("locations", "Group anchors deterministically, retaining individual identities and actions.")
            { url, group, distance, file, selected, id, drafts, threads, unresolved, details, context, offset, limit };
        locations.SetAction(async (p, ct) =>
        {
            if (p.GetValue(threads) && p.GetValue(drafts)) throw new ArgumentException("Select one filter.");
            var query = new LocationQuery(p.GetValue(group) ?? "hunk", p.GetValue(distance) ?? 3, p.GetValue(file),
                !p.GetValue(threads), !p.GetValue(drafts), !p.GetValue(unresolved), p.GetValue(details),
                p.GetValue(selected)?.Split(',', StringSplitOptions.TrimEntries), p.GetValue(id),
                p.GetValue(offset) ?? 0, p.GetValue(limit) ?? 100, p.GetValue(context));
            CliOutput.WriteJson(await sv.ReviewService.GetCommentLocationsAsync(p.GetValue(url)!, query, ct));
        });
        comments.Add(locations);
        root.Add(comments);
    }
}

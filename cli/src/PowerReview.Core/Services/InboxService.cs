using PowerReview.Core.Configuration;
using PowerReview.Core.Models;
using PowerReview.Core.Store;

namespace PowerReview.Core.Services;

public record InboxItem(string Url, string Organization, string Project, string Repository, int Id,
    string Title, string Author, bool Draft, string Created, string? LastReviewed, string[] Reasons,
    int Unread, int? Vote, string? Commit, string? Build);
public record InboxResult(List<InboxItem> Items, List<string> Warnings);

/// <summary>One paged query per project, independent of the number of teams and repositories.</summary>
public sealed class InboxService(AzureConnections connections, SessionStore store, PowerReviewConfig config)
{
    public async Task<InboxResult> ListAsync(string? organization = null, string? project = null,
        string scope = "all", string? search = null, string sort = "attention", CancellationToken ct = default)
    {
        if (scope is not ("all" or "mine" or "assigned" or "required" or "team" or "rereview" or "replies" or "recent"))
            throw new ArgumentException("Use all, mine, assigned, required, team, rereview, replies or recent.");
        var warnings = new List<string>();
        var items = new Dictionary<string, InboxItem>(StringComparer.OrdinalIgnoreCase);
        var cached = store.List().Where(x => x.ProviderType == ProviderType.AzDo).ToList();
        var orgs = config.Providers.AzDo.Profiles.Select(p => p.Organization).ToList();
        if (organization != null) orgs = [organization];
        if (orgs.Count == 0) orgs.AddRange(cached.Select(s => s.Organization));
        if (orgs.Count == 0) throw new ReviewServiceException("Configure providers.azdo.profiles or specify --org for the inbox.");

        foreach (var org in orgs.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                var profile = connections.Resolve(org);
                var header = await connections.AuthenticateAsync(org, ct);
                var client = connections.Connect(org, "", "", header);
                var me = await client.GetCurrentReviewerIdAsync(ct);
                var teams = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                if (profile.Teams != null) teams.UnionWith(profile.Teams);
                else
                {
                    try { teams.UnionWith(await client.MyTeamsAsync(ct)); }
                    catch (HttpRequestException ex) { warnings.Add($"{org}: team membership unavailable ({ex.StatusCode}); showing direct matches."); }
                }
                string[] projects = project != null ? [project] : profile.Projects.Count > 0
                    ? profile.Projects.ToArray() : await client.ProjectsAsync(ct);
                foreach (var name in projects.Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    try
                    {
                        // Matching locally includes pre-existing session discussions even when
                        // a reviewer was removed since the previous review.
                        foreach (var pr in await client.ActiveAsync(name, ct))
                        {
                            if (pr.Repository?.Name is not { } repo) continue;
                            var url = $"{profile.Collection}/{Uri.EscapeDataString(name)}/_git/{Uri.EscapeDataString(repo)}/pullrequest/{pr.PullRequestId}";
                            var parsed = UrlParser.Parse(url) ?? throw new InvalidDataException("Invalid PR URL from server.");
                            var sessionId = ReviewSession.ComputeId(parsed.ProviderType, parsed.Organization, parsed.Project, repo, pr.PullRequestId);
                            var s = store.Load(sessionId);
                            var reviewers = pr.Reviewers ?? [];
                            var direct = reviewers.Find(r => string.Equals(r.Id, me, StringComparison.OrdinalIgnoreCase));
                            var groups = reviewers.Where(r => r.Id != null && teams.Contains(r.Id)).ToArray();
                            var reasons = new List<string>();
                            if (string.Equals(pr.CreatedBy?.Id, me, StringComparison.OrdinalIgnoreCase)) reasons.Add("mine");
                            if (direct != null) reasons.Add("assigned");
                            if (groups.Length > 0) reasons.Add("team");
                            if (direct?.IsRequired == true || groups.Any(r => r.IsRequired)) reasons.Add("required");
                            var head = pr.LastMergeSourceCommit?.CommitId;
                            var reviewed = s?.Review.Checkpoints.Values.MaxBy(p => p.At)?.At;
                            if (reviewed != null) reasons.Add("recent");
                            if (s?.Review.ReviewedSourceCommit is string baseline && ((head != null && baseline != head) || s.Review.ChangedSinceReview.Count > 0)) reasons.Add("rereview");
                            var unread = s?.Threads.Unread ?? s?.Threads.LastDeltas;
                            var count = (unread?.ReplyToHuman.Count ?? 0) + (unread?.ReplyToAi.Count ?? 0);
                            if (count > 0) reasons.Add("replies");
                            if (reasons.Count == 0 || scope != "all" && !reasons.Contains(scope)) continue;
                            var build = head != null && head == s?.Checks?.Commit ? s.Checks.Items.FirstOrDefault(i => i.Kind == "build")?.State : null;
                            items[url] = new(url, org, name, repo, pr.PullRequestId, pr.Title ?? "", pr.CreatedBy?.DisplayName ?? "",
                                pr.IsDraft, pr.CreationDate ?? "", reviewed, reasons.ToArray(), count, direct?.Vote, head, build);
                        }
                    }
                    catch (Exception ex) when (!ct.IsCancellationRequested) { warnings.Add($"{org}/{name}: {ex.Message}"); }
                }
            }
            catch (Exception ex) when (!ct.IsCancellationRequested) { warnings.Add($"{org}: {ex.Message}"); }
        }
        var matches = items.Values.Where(i => search == null || $"{i.Repository} {i.Id} {i.Title} {i.Author}".Contains(search, StringComparison.OrdinalIgnoreCase));
        var ordered = sort switch
        {
            "created" => matches.OrderByDescending(i => i.Created),
            "reviewed" => matches.OrderByDescending(i => i.LastReviewed),
            "repository" => matches.OrderBy(i => i.Repository).ThenByDescending(i => i.Id),
            "attention" => matches.OrderByDescending(i => i.Unread).ThenByDescending(i => i.Reasons.Contains("rereview"))
                .ThenByDescending(i => i.Reasons.Contains("required")).ThenByDescending(i => i.Created),
            _ => throw new ArgumentException("Use attention, created, reviewed or repository."),
        };
        return new(ordered.ToList(), warnings);
    }
}

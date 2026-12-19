using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using PowerReview.Core.Models;

namespace PowerReview.Core.Providers.AzureDevOps;

public sealed partial class AzDoProvider
{
    private static string BranchRef(string name) => "refs/heads/" + StripRefsHeads(name);

    public async Task<string> CreateAsync(string title, string source, string target, string description, bool draft, CancellationToken ct)
    {
        var pr = await PostAsync<AzDoApiModels.PullRequestResponse>("/pullrequests", new
        {
            title,
            sourceRefName = BranchRef(source),
            targetRefName = BranchRef(target),
            description,
            isDraft = draft,
        }, ct);
        return $"{_projectUrl}/_git/{Escape(_repo)}/pullrequest/{pr.PullRequestId}";
    }

    public async Task ManageAsync(PullRequestInfo pr, string action, string? value, string? commit, string strategy, CancellationToken ct)
    {
        var path = $"/pullrequests/{pr.Id}";
        string Required() => string.IsNullOrWhiteSpace(value) ? throw new ArgumentException($"{action} needs --value.") : value;
        object Options() => strategy is "noFastForward" or "squash" or "rebase" or "rebaseMerge"
            ? new { mergeStrategy = strategy } : throw new ArgumentException("Unknown merge strategy.");
        switch (action)
        {
            case "add-reviewer":
            case "require-reviewer":
            case "remove-reviewer":
                var id = Guid.Parse(Required()).ToString();
                var reviewer = path + "/reviewers/" + id;
                if (action == "remove-reviewer") await DeleteRequestAsync(reviewer, ct);
                else await PutAsync<object>(reviewer, new { id, isRequired = action == "require-reviewer" }, ct);
                return;
            case "add-label": await PostAsync<object>(path + "/labels", new { name = Required() }, ct); return;
            case "remove-label": await DeleteRequestAsync(path + "/labels/" + Escape(Required()), ct); return;
            case "link":
            case "unlink":
                await LinkAsync(pr, int.Parse(Required()), action == "link", ct);
                return;
        }
        object update = action switch
        {
            "title" => new { title = Required() },
            "retarget" => new { targetRefName = BranchRef(Required()) },
            "draft" => new { isDraft = true },
            "publish" => new { isDraft = false },
            "abandon" => new { status = "abandoned" },
            "reactivate" => new { status = "active" },
            "auto-complete" => new { autoCompleteSetBy = new { id = await GetCurrentReviewerIdAsync(ct) }, completionOptions = Options() },
            "cancel-auto-complete" => new { autoCompleteSetBy = new { id = Guid.Empty } },
            "complete" when commit != null => new { status = "completed", lastMergeSourceCommit = new { commitId = commit }, completionOptions = Options() },
            _ => throw new ArgumentException("Unknown action or missing source commit."),
        };
        await PatchAsync<object>(path, update, ct);
    }

    private async Task LinkAsync(PullRequestInfo pr, int itemId, bool add, CancellationToken ct)
    {
        if (pr.ProjectId == null || pr.RepositoryId == null) throw new InvalidOperationException("Refresh PR metadata first.");
        var uri = $"{_collection}/_apis/wit/workitems/{itemId}?api-version={_apiVersion}";
        var wi = await _http.GetFromJsonAsync<JsonElement>(uri + "&$expand=relations", ct);
        var link = "vstfs:///Git/PullRequestId/" + Escape($"{pr.ProjectId}/{pr.RepositoryId}/{pr.Id}");
        var index = Array.FindIndex(Children(wi, "relations").ToArray(), r =>
            Uri.UnescapeDataString(Text(r, "url")).Equals(Uri.UnescapeDataString(link), StringComparison.OrdinalIgnoreCase));
        if (add == (index >= 0)) return;
        var patch = new List<object> { new { op = "test", path = "/rev", value = Field(wi, "rev").GetInt32() } };
        if (add) patch.Add(new { op = "add", path = "/relations/-", value = new { rel = "ArtifactLink", url = link, attributes = new { name = "Pull Request" } } });
        else patch.Add(new { op = "remove", path = $"/relations/{index}" });
        using var content = new StringContent(JsonSerializer.Serialize(patch), Encoding.UTF8, "application/json-patch+json");
        using var response = await _http.PatchAsync(uri, content, ct);
        response.EnsureSuccessStatusCode();
    }
}

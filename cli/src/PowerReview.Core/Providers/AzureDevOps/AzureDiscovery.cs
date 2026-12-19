using System.Net.Http.Json;
using System.Text.Json;
using PowerReview.Core.Models;

namespace PowerReview.Core.Providers.AzureDevOps;

public sealed partial class AzDoProvider
{
    private static string Escape(string value) => Uri.EscapeDataString(value);
    private string Preview(string version) => _apiVersion.Split('-')[0] + "-preview." + version;

    internal async Task<List<T>> PageAsync<T>(string endpoint, CancellationToken ct, bool continuationOnly = false,
        Func<T, int>? offsetKey = null)
    {
        const int size = 100;
        var results = new List<T>();
        var tokens = new HashSet<string>();
        var seen = new HashSet<int>();
        var skip = 0;
        string? token = null;
        while (true)
        {
            var url = endpoint + $"&$top={size}";
            if (token != null) url += "&continuationToken=" + Escape(token);
            else if (skip > 0) url += $"&$skip={skip}";
            using var response = await _http.GetAsync(url, ct);
            response.EnsureSuccessStatusCode();
            var payload = await response.Content.ReadFromJsonAsync<AzDoApiModels.ListResponse<T>>(JsonOptions, ct);
            var page = payload?.Value ?? throw new InvalidDataException("Azure DevOps returned an invalid page.");
            var before = results.Count;
            if (offsetKey == null) results.AddRange(page);
            else results.AddRange(page.Where(item => seen.Add(offsetKey(item))));
            skip += page.Count;
            if (response.Headers.TryGetValues("x-ms-continuationtoken", out var next) && next.FirstOrDefault() is { Length: > 0 } value)
            {
                if (!tokens.Add(value)) throw new InvalidDataException("Repeated Azure DevOps continuation.");
                token = value;
            }
            else if (token != null || continuationOnly || page.Count == 0 || (offsetKey == null && page.Count < size)) return results;
            else if (before == results.Count) throw new InvalidDataException("Repeated Azure DevOps offset page; no new PRs.");
        }
    }

    internal async Task<string[]> ProjectsAsync(CancellationToken ct) =>
        (await PageAsync<AzDoApiModels.RepositoryRef>($"{_collection}/_apis/projects?api-version={_apiVersion}", ct))
            .Select(p => p.Name).OfType<string>().ToArray();

    internal async Task<string[]> MyTeamsAsync(CancellationToken ct) =>
        (await PageAsync<AzDoApiModels.RepositoryRef>($"{_collection}/_apis/teams?$mine=true&api-version={Preview("3")}", ct))
            .Select(t => t.Id).OfType<string>().ToArray();

    internal Task<List<AzDoApiModels.PullRequestResponse>> ActiveAsync(string project, CancellationToken ct,
        string? creatorId = null, string? reviewerId = null, string? repository = null)
    {
        var prefix = repository == null ? "" : $"repositories/{Escape(repository)}/";
        var endpoint = $"{_collection}/{Escape(project)}/_apis/git/{prefix}pullrequests?searchCriteria.status=active&api-version={_apiVersion}";
        if (creatorId != null) endpoint += "&searchCriteria.creatorId=" + Escape(creatorId);
        if (reviewerId != null) endpoint += "&searchCriteria.reviewerId=" + Escape(reviewerId);
        return PageAsync<AzDoApiModels.PullRequestResponse>(endpoint, ct, offsetKey: pr => pr.PullRequestId);
    }

    public Task<List<JsonElement>> CommitsAsync(int id, CancellationToken ct) =>
        PageAsync<JsonElement>(BuildUrl($"/pullrequests/{id}/commits"), ct, true);

    internal async Task<List<AzDoApiModels.PullRequestResponse>> SweepAsync(string project, string before, int skip, int take, CancellationToken ct)
    {
        var endpoint = $"/{Escape(project)}/_apis/git/pullrequests?api-version={_apiVersion}&searchCriteria.status=active" +
            $"&searchCriteria.maxTime={Escape(before)}&searchCriteria.queryTimeRangeType=created&$top={take}&$skip={skip}";
        var result = await GetOrgLevelAsync<AzDoApiModels.ListResponse<AzDoApiModels.PullRequestResponse>>(endpoint, ct);
        return result.Value ?? throw new InvalidDataException("Missing PR reconciliation page.");
    }

    internal Task<AzDoApiModels.PullRequestResponse> ByIdAsync(int id, CancellationToken ct) =>
        GetOrgLevelAsync<AzDoApiModels.PullRequestResponse>($"/_apis/git/pullrequests/{id}?api-version={_apiVersion}", ct);

    internal Task<AzDoApiModels.PullRequestResponse> DetailsAsync(int id, CancellationToken ct) =>
        GetAsync<AzDoApiModels.PullRequestResponse>($"/pullrequests/{id}", ct: ct);

    internal async Task<string> ReadBlobAsync(string? id, int limit, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(id) || id.All(c => c == '0')) return "";
        var url = BuildUrl($"/blobs/{Escape(id)}", new() { ["$format"] = "octetstream" });
        using var response = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();
        await response.Content.LoadIntoBufferAsync(4L * limit, ct);
        var text = await response.Content.ReadAsStringAsync(ct);
        if (text.Length > limit) throw new InvalidDataException("Topic blob exceeds max_diff_chars.");
        return text.TrimStart('\uFEFF');
    }

    public async Task<List<IterationMeta>> IterationsAsync(int id, CancellationToken ct)
    {
        var iterations = await GetAsync<AzDoApiModels.ListResponse<AzDoApiModels.IterationResponse>>($"/pullrequests/{id}/iterations", ct: ct);
        return (iterations.Value ?? []).Select(i => new IterationMeta
        {
            Id = i.Id,
            CommonCommit = i.CommonRefCommit?.CommitId,
            SourceCommit = i.SourceRefCommit?.CommitId,
            TargetCommit = i.TargetRefCommit?.CommitId,
        }).OrderBy(i => i.Id).ToList();
    }
}

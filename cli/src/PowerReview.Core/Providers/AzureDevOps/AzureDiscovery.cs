using System.Net.Http.Json;
using System.Text.Json;
using PowerReview.Core.Models;

namespace PowerReview.Core.Providers.AzureDevOps;

public sealed partial class AzDoProvider
{
    private static string Escape(string value) => Uri.EscapeDataString(value);
    private string Preview(string version) => _apiVersion.Split('-')[0] + "-preview." + version;

    internal async Task<List<T>> PageAsync<T>(string endpoint, CancellationToken ct, bool continuationOnly = false)
    {
        const int size = 100;
        var results = new List<T>();
        var tokens = new HashSet<string>();
        string? token = null;
        while (true)
        {
            var url = endpoint + $"&$top={size}";
            if (token != null) url += "&continuationToken=" + Escape(token);
            else if (results.Count > 0) url += $"&$skip={results.Count}";
            using var response = await _http.GetAsync(url, ct);
            response.EnsureSuccessStatusCode();
            var payload = await response.Content.ReadFromJsonAsync<AzDoApiModels.ListResponse<T>>(JsonOptions, ct);
            var page = payload?.Value ?? throw new InvalidDataException("Azure DevOps returned an invalid page.");
            results.AddRange(page);
            if (response.Headers.TryGetValues("x-ms-continuationtoken", out var next) && next.FirstOrDefault() is { Length: > 0 } value)
            {
                if (!tokens.Add(value)) throw new InvalidDataException("Repeated Azure DevOps continuation.");
                token = value;
            }
            else if (token != null || continuationOnly || page.Count < size) return results;
        }
    }

    internal async Task<string[]> ProjectsAsync(CancellationToken ct) =>
        (await PageAsync<AzDoApiModels.RepositoryRef>($"{_collection}/_apis/projects?api-version={_apiVersion}", ct))
            .Select(p => p.Name).OfType<string>().ToArray();

    internal async Task<string[]> MyTeamsAsync(CancellationToken ct) =>
        (await PageAsync<AzDoApiModels.RepositoryRef>($"{_collection}/_apis/teams?$mine=true&api-version={Preview("3")}", ct))
            .Select(t => t.Id).OfType<string>().ToArray();

    internal Task<List<AzDoApiModels.PullRequestResponse>> ActiveAsync(string project, CancellationToken ct) =>
        PageAsync<AzDoApiModels.PullRequestResponse>($"{_collection}/{Escape(project)}/_apis/git/pullrequests?searchCriteria.status=active&api-version={_apiVersion}", ct);

    public Task<List<JsonElement>> CommitsAsync(int id, CancellationToken ct) =>
        PageAsync<JsonElement>(BuildUrl($"/pullrequests/{id}/commits"), ct, true);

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

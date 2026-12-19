using System.Net.Http.Json;
using System.Text.Json;
using PowerReview.Core.Models;

namespace PowerReview.Core.Providers.AzureDevOps;

public sealed partial class AzDoProvider
{
    private static JsonElement Field(JsonElement obj, string name) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var value) ? value : default;
    private static string Text(JsonElement obj, string name) => Field(obj, name).ToString();
    private static IEnumerable<JsonElement> Children(JsonElement obj, string name) =>
        Field(obj, name) is { ValueKind: JsonValueKind.Array } items ? items.EnumerateArray() : [];
    private string ProjectApi(string path) => $"{_projectUrl}/_apis/{path}?api-version={_apiVersion}";

    public async Task<CheckReport> ChecksAsync(PullRequestInfo pr, string? commit, bool details, CancellationToken ct)
    {
        var report = new CheckReport(DateTime.UtcNow.ToString("o"), commit, [], []);
        async Task Try(string area, Func<Task> fetch)
        {
            try { await fetch(); }
            catch (Exception ex) when (!ct.IsCancellationRequested && ex is HttpRequestException or JsonException or InvalidDataException)
            {
                report.Warnings.Add($"{area} unavailable: {ex.Message}");
            }
        }
        await Try("PR statuses", async () =>
        {
            var statuses = await GetAsync<AzDoApiModels.ListResponse<JsonElement>>($"/pullrequests/{pr.Id}/statuses", ct: ct);
            foreach (var s in (statuses.Value ?? []).OrderByDescending(s => Text(s, "updatedDate"))
                         .DistinctBy(s => (Text(Field(s, "context"), "name"), Text(Field(s, "context"), "genre"))))
                report.Items.Add(new("status", Text(Field(s, "context"), "name"), Text(s, "state"), false, Text(s, "targetUrl"), Text(s, "description")));
        });
        await Try("Policies", async () =>
        {
            var projectId = pr.ProjectId;
            if (string.IsNullOrEmpty(projectId))
                projectId = Text(await _http.GetFromJsonAsync<JsonElement>($"{_collection}/_apis/projects/{Escape(_project)}?api-version={_apiVersion}", ct), "id");
            var artifact = Escape($"vstfs:///CodeReview/CodeReviewId/{projectId}/{pr.Id}");
            var url = $"{_projectUrl}/_apis/policy/evaluations?artifactId={artifact}&api-version={Preview("1")}";
            foreach (var policy in await PageAsync<JsonElement>(url, ct))
            {
                var cfg = Field(policy, "configuration");
                var name = Text(Field(cfg, "settings"), "displayName");
                if (string.IsNullOrEmpty(name)) name = Text(Field(cfg, "type"), "displayName");
                report.Items.Add(new("policy", name, Text(policy, "status"), Field(cfg, "isBlocking").ValueKind == JsonValueKind.True));
            }
        });
        await Try("Builds", async () =>
        {
            var branch = Escape($"refs/pull/{pr.Id}/merge");
            var url = ProjectApi("build/builds") + $"&branchName={branch}&reasonFilter=pullRequest&queryOrder=queueTimeDescending&$top=50";
            if (pr.RepositoryId != null) url += $"&repositoryId={Escape(pr.RepositoryId)}&repositoryType=TfsGit";
            var runs = await _http.GetFromJsonAsync<JsonElement>(url, ct);
            foreach (var run in Children(runs, "value").DistinctBy(b => Text(Field(b, "definition"), "id")))
            {
                var id = Field(run, "id").GetInt32();
                var state = Text(run, "result");
                if (state == "") state = Text(run, "status");
                var source = Text(Field(run, "triggerInfo"), "pr.sourceSha");
                if (commit != null && source.Length > 0 && commit != source) state = "outdated";
                report.Items.Add(new("build", Text(Field(run, "definition"), "name"), state, false,
                    $"{_projectUrl}/_build/results?buildId={id}", Build: id));
                if (!details || state == "outdated") continue;
                await Try($"Build {id} timeline", async () =>
                {
                    var timeline = await _http.GetFromJsonAsync<JsonElement>(ProjectApi($"build/builds/{id}/timeline"), ct);
                    foreach (var step in Children(timeline, "records").Where(r => Text(r, "result") == "failed"))
                    {
                        report.Items.Add(new("step", Text(step, "name"), "failed", false, Build: id));
                        foreach (var issue in Children(step, "issues").Where(i => Text(i, "type") == "error"))
                        {
                            var data = Field(issue, "data");
                            int.TryParse(Text(data, "linenumber"), out var line);
                            report.Items.Add(new("diagnostic", Text(issue, "message"), "failed", false,
                                File: Text(data, "sourcepath"), Line: Math.Max(1, line), Build: id));
                        }
                    }
                });
                await Try($"Build {id} tests", async () =>
                {
                    var uri = Escape($"vstfs:///Build/Build/{id}");
                    var tests = await PageAsync<JsonElement>(ProjectApi("test/runs") + $"&buildUri={uri}", ct);
                    foreach (var test in tests)
                    {
                        var results = ProjectApi($"test/Runs/{Field(test, "id").GetInt32()}/results") + "&outcomes=Failed";
                        foreach (var fail in await PageAsync<JsonElement>(results, ct))
                            report.Items.Add(new("test", Text(fail, "testCaseTitle"), "failed", false, Text(fail, "url"),
                                Text(fail, "errorMessage"), Build: id));
                    }
                });
                await Try($"Build {id} coverage", async () =>
                {
                    var coverage = await _http.GetFromJsonAsync<JsonElement>(ProjectApi("test/codecoverage") + $"&buildId={id}&flags=7", ct);
                    foreach (var module in Children(coverage, "value").SelectMany(c => Children(c, "modules")))
                    {
                        var stats = Field(module, "statistics");
                        int.TryParse(Text(stats, "linesCovered"), out var covered);
                        int.TryParse(Text(stats, "linesNotCovered"), out var missed);
                        report.Items.Add(new("coverage", Text(module, "name"), "succeeded", false,
                            Detail: $"{covered}/{covered + missed} lines", Build: id));
                    }
                    foreach (var stat in Children(coverage, "coverageData").SelectMany(c => Children(c, "coverageStats")))
                        report.Items.Add(new("coverage", Text(stat, "label"), "succeeded", false,
                            Detail: $"{Text(stat, "covered")}/{Text(stat, "total")}", Build: id));
                });
            }
        });
        return report;
    }
}

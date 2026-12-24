using System.Text.Json;
using ModelContextProtocol.Server;

namespace PowerReviewer;

internal static class Protocol
{
    internal static async Task McpAsync(ReviewerApi api, CancellationToken ct)
    {
        static McpServerTool Tool(string name, string description, Delegate fn) =>
            McpServerTool.Create(fn, new() { Name = name, Description = description });
        var options = new McpServerOptions
        {
            ServerInfo = new() { Name = "PowerReviewer", Version = "0.1.0" },
            ToolCollection =
            [
                Tool("list_reviews", "List run IDs for one exact PowerReview URL or article address in this workspace.",
                    (string address) => ReviewJson.Write(api.Store.List().Where(h => h.Request.Target.Address == address)
                        .Select(h => new { h.Id, h.Started, h.Reviewer, h.Request.Target.Snapshot }).Take(50))),
                Tool("review_status", "Get run status and recent events after a sequence number.", (string runId, int after = 0) =>
                {
                    var run = api.Store.Open(runId);
                    return ReviewJson.Write(new { run.Running, events = run.Events(after).Take(100) });
                }),
                Tool("review_report", "Read a completed review, including coverage and verification decisions.",
                    (string runId) => ReviewJson.Write(api.Store.Open(runId).Report)),
                Tool("review_history", "Read captured previous assessments, draft lifecycle, discussions and outcomes for a review.",
                    (string runId) => ReviewJson.Write(api.Store.Open(runId).History ?? new ReviewHistory([], []))),
                Tool("explain_finding", "Show observed evidence and the source behind a specific finding.",
                    (string runId, string finding) => ReviewJson.Write(api.Explain(runId, finding))),
                Tool("get_evidence", "Read a recorded tool observation by ID.", (string runId, string evidenceId) =>
                    ReviewJson.Write(api.Store.Open(runId).GetEvidence(evidenceId))),
                Tool("investigate", "Ask a focused follow-up on an existing run, with optional finding ID. No publication or experiment execution.",
                    async (string runId, string question, CancellationToken cancellationToken, string? finding = null) =>
                        ReviewJson.Write(await api.ExecuteAsync(api.FollowUp(runId, question, finding: finding), cancellationToken, interactiveAgent: true)))
            ]
        };
        await using var server = McpServer.Create(new StdioServerTransport(options), options);
        await server.RunAsync(ct);
    }

    // Trusted desktop protocol. Long operations acknowledge a run ID immediately;
    // clients can reconnect using persisted sequence numbers and the same workspace.
    public static async Task ServeAsync(ReviewerApi api, CancellationToken ct)
    {
        var jobs = new List<Task>();
        while (await Console.In.ReadLineAsync(ct) is { } line)
        {
            JsonElement? id = null;
            try
            {
                using var document = JsonDocument.Parse(line);
                var root = document.RootElement;
                id = root.GetProperty("id").Clone();
                var method = root.Required("method");
                var args = root.TryGetProperty("params", out var p) ? p : JsonSerializer.SerializeToElement(new { });
                string Run() => args.Required("run");
                object result;
                switch (method)
                {
                    case "list": result = api.Store.List().Select(h => new { h.Id, h.Started, h.Reviewer, h.Request.Target }); break;
                    case "status": result = api.Store.Open(Run()).Status; break;
                    case "events": result = api.Store.Open(Run()).Events(args.TryGetProperty("after", out var after) ? after.GetInt32() : 0).Take(250).ToArray(); break;
                    case "report": result = api.DisplayReport(api.Store.Open(Run())); break;
                    case "workbench": result = api.Workbench(Run()); break;
                    case "baseline": result = api.Baseline(args.Optional("profile"), args.Optional("url")); break;
                    case "ratings": result = api.Store.Open(Run()).Ratings; break;
                    case "rate": result = api.Store.Open(Run()).Rate(args.Required("finding"),
                        ReviewJson.Read<RatingKind>(args.GetProperty("rating").GetRawText()), args.Optional("issue"), args.Optional("note")); break;
                    case "history": result = api.Store.Open(Run()).History ?? new ReviewHistory([], []); break;
                    case "explain": result = api.Explain(Run(), args.Required("finding")); break;
                    case "cancel": api.Store.Open(Run()).Cancel(); result = new { cancellation_requested = true }; break;
                    case "start": case "ask": case "resume": case "rereview":
                        string? resume = method == "resume" ? Run() : null;
                        var request = method switch
                        {
                            "ask" => api.FollowUp(Run(), args.Required("question"), finding: args.Optional("finding")),
                            "rereview" => await api.ReviewNextAsync(Run(), args.TryGetProperty("full", out var full) && full.GetBoolean(),
                                args.TryGetProperty("delivery", out var mode) ? ReviewJson.Read<DeliveryMode>(mode.GetRawText()) : DeliveryMode.Report, ct),
                            "resume" => api.Store.Open(Run()).Header.Request,
                            _ => await api.PrepareAsync(args.Optional("url"), args.Optional("article"), null, null, args.Optional("snapshot"),
                                args.Optional("since"), args.Optional("profile"), args.TryGetProperty("delivery", out var delivery)
                                    ? ReviewJson.Read<DeliveryMode>(delivery.GetRawText()) : DeliveryMode.Report, ct)
                        };
                        if (method is "start" or "rereview" && args.Optional("depth") is { } depth) request = request with { Depth=depth };
                        string? key = null;
                        var job = api.ExecuteAsync(request, ct, resume, run => key = run);
                        if (key == null || job.IsFaulted) await job;
                        jobs.RemoveAll(j => j.IsCompleted);
                        jobs.Add(ObserveAsync(job));
                        result = new { run_id = key };
                        break;
                    default: throw new ArgumentException("Unknown method.");
                }
                Console.WriteLine(ReviewJson.Write(new { jsonrpc = "2.0", id, result }));
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                Console.WriteLine(ReviewJson.Write(new { jsonrpc = "2.0", id, error = new { code = -32602, message = e.Message } }));
            }
        }
        await Task.WhenAll(jobs);
    }

    private static async Task ObserveAsync(Task job)
    {
        try { await job; }
        catch (Exception e) { Console.Error.WriteLine(ReviewJson.Write(new { error = e.Message })); }
    }
}

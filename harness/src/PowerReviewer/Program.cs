using System.Text;
using PowerReview.Core.Configuration;
using LocalReview = PowerReview.Core.Models.LocalReview;
using PowerReviewer.Strategies;

namespace PowerReviewer;

internal static class Program
{
    private const string Help = """
        PowerReviewer • evidence-based reviews with PowerReview.Harness

        powerreviewer review|plan [URL | --staged | --working-tree | --commit SHA | --base REF --head REF | --article FILE]
                             [--repo-path DIR] [--snapshot ID] [--since ID] [--drafts | --report-only | --independent]
        powerreviewer list [--url URL]
        powerreviewer status|show|history|cancel|resume RUN
        powerreviewer rereview RUN [--drafts | --report-only] [--full]
        powerreviewer watch RUN [--after SEQUENCE]
        powerreviewer replay RUN [--from investigate|verify|render] [--profile NAME]
        powerreviewer compare RUN RUN
        powerreviewer workbench|ratings RUN
        powerreviewer rate RUN --finding ID --rating useful [--issue KEY] [--note TEXT]
        powerreviewer grade RUN [--labels FILE]
        powerreviewer baseline [--workspace NAME] [--profile NAME] [--url URL]
        powerreviewer explain RUN --finding ID
        powerreviewer ask|investigate RUN --question TEXT [--file FILE --line N --end N --side SIDE] [--overlay-stdin]
        powerreviewer challenge RUN --finding ID [--question TEXT]
        powerreviewer evidence RUN [--id ID]
        powerreviewer reproduce RUN --experiment ID
        powerreviewer playground RUN [--experiment ID] [--variant source|base|variant|scratch] [--file FILE]
        powerreviewer mcp|serve
        powerreviewer connections [--server NAME] [--connect]

        Common: --workspace NAME --profile NAME --config FILE --temp-dir DIR --format json|markdown|html
        Review depth: --depth focused|automatic|deep (defaults to automatic)
        Progress: --progress (stderr; automatic in terminals) | --events (JSON Lines on stdout) | --quiet
        PR reviews record an advisory assessment by default. --drafts also creates local AI drafts.
        --report-only skips delivery. --independent also skips all comparison to existing feedback.
        """;

    public static async Task<int> Main(string[] args)
    {
        Console.InputEncoding = Console.OutputEncoding = new UTF8Encoding(false);
        SearchPath.Prepare();
        if (args.Length == 0 || args[0] is "help" or "--help" or "-h") { Console.WriteLine(Help); return 0; }
        if (args[0] == "--version") { Console.WriteLine(typeof(Program).Assembly.GetName().Version); return 0; }
        using var stop = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };
        try
        {
            var cli = new Arguments(args);
            var platform = ConfigLoader.Load();
            platform = platform.ForWorkspace(cli["workspace"] ?? Environment.GetEnvironmentVariable("POWERREVIEW_WORKSPACE") ?? platform.Workspace);
            var api = new ReviewerApi(platform, ReviewerConfig.Load(cli["config"], cli["temp-dir"]));
            var result = await ExecuteAsync(api, cli, stop.Token);
            if (result == null) return 0;
            if (result is ReviewReport report && cli["format"] is "markdown" or "html")
                Console.WriteLine(cli["format"] == "html" ? ReportRenderer.Html(report) : ReportRenderer.Markdown(report));
            else if (result is QualityBaseline baseline && cli["format"] == "markdown") Console.WriteLine(baseline.Markdown());
            else Console.WriteLine(ReviewJson.Write(result));
            return 0;
        }
        catch (Exception e)
        {
            Console.Error.WriteLine(ReviewJson.Write(new { error = e.Message, category = e.GetType().Name }));
            return e is ArgumentException ? 2 : e is OperationCanceledException ? 130 : 1;
        }
    }

    private static async Task<object?> ExecuteAsync(ReviewerApi api, Arguments cli, CancellationToken ct)
    {
        string Run() => cli.Values.FirstOrDefault() ?? throw new ArgumentException("Expected a run ID.");
        var store = api.Store;
        ReviewRequest request;
        switch (cli.Verb)
        {
            case "mcp": await Protocol.McpAsync(api, ct); return null;
            case "connections":
                await using (var sources = ReviewerConfig.Load(cli["config"]).Sources())
                {
                    if (cli["server"] is not { } server) return sources.Connections;
                    return await sources.ProbeAsync(server, cli["connect"] != null, ct);
                }
            case "serve": await Protocol.ServeAsync(api, ct); return null;
            case "list": return store.List().Where(h => cli["url"] == null || h.Request.Target.Address == cli["url"])
                .Select(h => new { h.Id, h.Request.Target, h.Started, h.Reviewer, h.Request.Profile, follow_up = h.Request.Question != null }).ToArray();
            case "show": return api.DisplayReport(store.Open(Run()));
            case "workbench": return api.Workbench(Run());
            case "baseline": return api.Baseline(cli["profile"], cli["url"]);
            case "rate": return store.Open(Run()).Rate(cli.Require("finding"),
                ReviewJson.Read<RatingKind>(ReviewJson.Write(cli.Require("rating"))), cli["issue"], cli["note"]);
            case "ratings": return store.Open(Run()).Ratings;
            case "history": return store.Open(Run()).History ?? new ReviewHistory([], []);
            case "status": return store.Open(Run()).Status;
            case "cancel": store.Open(Run()).Cancel(); return new { cancel_requested = Run() };
            case "evidence":
                var run = store.Open(Run());
                return cli["id"] is { } key ? run.GetEvidence(key) : run.Evidence().ToArray();
            case "explain": return api.Explain(Run(), cli.Require("finding"));
            case "compare": return api.Compare(Run(), cli.Values.ElementAtOrDefault(1) ?? throw new ArgumentException("Expected another run ID."));
            case "grade": return cli["labels"] is { } labels ? ReviewEvaluation.Score(store.Open(Run()).Report,
                ReviewJson.Read<ReviewLabels>(await File.ReadAllTextAsync(labels, ct))) : QualityBaseline.Summarize([store.Open(Run())]);
            case "watch":
                await foreach (var e in store.Open(Run()).WatchAsync(cli.Number("after") ?? 0, ct)) Console.WriteLine(ReviewJson.Write(e));
                return null;
            case "playground": case "reproduce":
                return await api.ExperimentAsync(Run(), cli["experiment"], cli.Verb == "reproduce", cli["variant"], cli["file"], ct);
            case "rereview":
                request = await api.ReviewNextAsync(Run(), cli["full"] != null, cli["drafts"] != null ? DeliveryMode.Drafts :
                    cli["report-only"] != null ? DeliveryMode.Report : DeliveryMode.Assessment, ct);
                break;
            case "plan": case "review":
                if (cli["drafts"] != null && (cli["report-only"] != null || cli["independent"] != null)) throw new ArgumentException("Choose one delivery mode.");
                request = await api.PrepareAsync(cli.Values.SingleOrDefault() ?? cli["url"], cli["article"], cli.Local(), cli["repo-path"],
                    cli["snapshot"], cli["since"], cli["profile"], cli["drafts"] != null ? DeliveryMode.Drafts :
                    cli["report-only"] != null ? DeliveryMode.Report : DeliveryMode.Assessment, ct);
                if (cli.Verb == "plan") request = request with { PlanOnly = true, Delivery = DeliveryMode.Report };
                if (cli["independent"] != null) request = request with { Independent = true, Delivery = DeliveryMode.Report };
                break;
            case "resume": request = store.Open(Run()).Header.Request; break;
            case "replay":
                var original = store.Open(Run()).Header.Request;
                var stage = cli["from"] == null ? ReplayStage.Investigate : ReviewJson.Read<ReplayStage>(ReviewJson.Write(cli["from"]));
                request = new(original.Target, cli["profile"] ?? original.Profile, Parent: Run(), From: stage, Independent: original.Independent);
                break;
            case "challenge": case "investigate": case "ask":
                var question = cli["question"] ?? (cli.Verb == "challenge" ? "Attempt to disprove the finding. Explain what would change the conclusion." : cli.Require("question"));
                if (cli.Verb == "investigate") question = "Investigate this question thoroughly and establish the facts: " + question;
                var selection = cli["file"] is { } file ? new Location(file, cli.Number("line"), cli.Number("end"), cli["side"]) : null;
                var overlay = cli["overlay-stdin"] == null ? null : await Console.In.ReadToEndAsync(ct);
                request = api.FollowUp(Run(), question, selection, overlay, cli.Verb == "challenge" ? cli.Require("finding") : cli["finding"], cli["profile"]);
                break;
            default: throw new ArgumentException("Unknown command. See powerreviewer --help.");
        }
        if (cli["depth"] is { } depth)
        {
            if (cli.Verb is not ("review" or "rereview" or "plan" or "replay"))
                throw new ArgumentException("Set --depth when planning or starting a review.");
            request = request with { Depth = depth };
        }
        Task? stream = null;
        bool human = cli["events"] == null && cli["quiet"] == null && (cli["progress"] != null || !Console.IsErrorRedirected);
        var elapsed = System.Diagnostics.Stopwatch.StartNew();
        void Progress(ReviewEvent item)
        {
            var description = item.Kind switch
            {
                "agent" => $"Running {item.Step}",
                "planned" => $"Planned {item.Step} and an independent whole-subject pass",
                "recovering" => $"Recovering {item.Step}",
                "end" => $"Completed {item.Step}",
                "restored" => $"Restored {item.Step} from checkpoint",
                "retry" => $"Retrying {item.Step}",
                "retry_without_tools" => $"Timed out: retrying {item.Step} on pinned input only",
                "interrupted" => $"Interrupted {item.Step}",
                "tool_limit" => $"Tool allowance reached for {item.Step}",
                "experiment" => $"Running experiment: {item.Step}",
                _ => null
            };
            if (description != null) Console.Error.WriteLine($"[{elapsed.Elapsed:hh\\:mm\\:ss}] {description}");
        }
        void Started(string id)
        {
            Console.Error.WriteLine(ReviewJson.Write(new { run_id = id }));
            if (human) Console.Error.WriteLine("Preparing pinned review context. Follow with: powerreviewer status " + id + " --workspace " + request.Target.Workspace);
            if (cli["events"] != null) stream = WriteEventsAsync(store.Open(id), ct);
        }
        try { return await api.ExecuteAsync(request, ct, cli.Verb == "resume" ? Run() : null, Started, progress: human ? Progress : null); }
        finally { if (stream != null) await stream; }
    }

    private static async Task WriteEventsAsync(ReviewRun run, CancellationToken ct)
    {
        await foreach (var e in run.WatchAsync(ct: ct)) Console.WriteLine(ReviewJson.Write(e));
    }

    private sealed class Arguments
    {
        private readonly Dictionary<string, string> _options = [];
        public string Verb { get; }
        public List<string> Values { get; } = [];
        public string? this[string key] => _options.GetValueOrDefault(key);
        public string Require(string key) => this[key] ?? throw new ArgumentException($"Expected --{key}.");
        public int? Number(string key) => this[key] == null ? null : int.TryParse(this[key], out int n) && n >= 0 ? n : throw new ArgumentException("Invalid --" + key);
        public LocalReview? Local()
        {
            if (new[] { "staged", "working-tree", "base", "commit" }.Count(k => this[k] != null) > 1 ||
                this["head"] != null && this["base"] == null) throw new ArgumentException("Choose one local comparison.");
            if (this["staged"] != null) return new("staged", null, null);
            if (this["working-tree"] != null) return new("working-tree", null, null, this["include-untracked"] != null);
            if (this["commit"] != null) return new("commit", null, this["commit"]);
            if (this["base"] != null) return new("range", this["base"], this["head"] ?? "HEAD");
            return null;
        }

        public Arguments(string[] args)
        {
            Verb = args[0];
            for (int i = 1; i < args.Length; i++)
            {
                var arg = args[i];
                if (!arg.StartsWith("--", StringComparison.Ordinal)) { Values.Add(arg); continue; }
                var key = arg[2..];
                var value = key switch
                {
                    "events" or "progress" or "quiet" or "staged" or "working-tree" or "drafts" or "report-only" or "independent" or "include-untracked" or "overlay-stdin" or "full" or "connect" => "true",
                    "url" or "article" or "commit" or "base" or "head" or "snapshot" or "since" or "profile" or "workspace" or
                    "config" or "temp-dir" or "format" or "question" or "file" or "line" or "end" or "side" or "after" or "id" or "experiment" or "labels" or
                    "rating" or "issue" or "note" or "server" or "depth" or
                    "variant" or "repo-path" or "from" or "finding" => ++i < args.Length && !args[i].StartsWith("--", StringComparison.Ordinal)
                        ? args[i] : throw new ArgumentException("Expected a value for " + arg),
                    _ => throw new ArgumentException("Unknown option " + arg)
                };
                if (!_options.TryAdd(key, value)) throw new ArgumentException("Repeated option " + arg);
            }
            if (this["format"] is not (null or "json" or "markdown" or "html") || this["events"] != null && this["format"] is "markdown" or "html")
                throw new ArgumentException("Use json (required for events), markdown or html.");
            if (new[] { "quiet", "progress", "events" }.Count(k => this[k] != null) > 1)
                throw new ArgumentException("Choose one of --quiet, --progress or --events.");
            if (Verb == "rereview" && (this["independent"] != null || this["drafts"] != null && this["report-only"] != null))
                throw new ArgumentException("A re-review requires history. Choose --report-only or --drafts.");
        }
    }
}

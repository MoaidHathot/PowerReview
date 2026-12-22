using System.CommandLine;
using System.Text.Json;
using System.Text.Json.Schema;
using PowerReview.Core.Configuration;
using PowerReview.Core.Git;
using PowerReview.Core.Models;
using PowerReview.Core.Services;

namespace PowerReview.Cli.Commands;

internal static partial class CommandBuilder
{
    private static void AddWorkspace(RootCommand root, ServiceFactory sv)
    {
        var workspaces = new Command("workspaces", "List review workspaces and show the active workspace.");
        workspaces.SetAction(_ => CliOutput.WriteJson(new { active = sv.Config.Workspace,
            workspaces = Core.Configuration.ConfigLoader.Workspaces(sv.Config), sv.Config.Origin }));
        root.Add(workspaces);
        var artifacts = new Command("artifacts", "Manage workspace-owned review files without deleting history.");
        foreach (var action in new[] { "list", "clean" })
        {
            var pr = PrUrlOption(false);
            var session = new Option<string?>("--session-id");
            var all = new Option<bool>("--all");
            var id = new Option<string?>("--id");
            var dry = new Option<bool>("--dry-run");
            var discard = new Option<bool>("--discard-modified");
            var command = new Command(action, "Select a PR, session ID, or --all for this workspace.") { pr, session, all, id };
            if (action == "clean") { command.Add(dry); command.Add(discard); }
            command.SetAction(p =>
            {
                var url = p.GetValue(pr);
                var resource = p.GetValue(session);
                if ((url != null ? 1 : 0) + (resource != null ? 1 : 0) + (p.GetValue(all) ? 1 : 0) != 1)
                    throw new ArgumentException("Select --pr-url, --session-id or --all.");
                if (url != null) resource = sv.ReviewService.Session(url).Id;
                var clean = action == "clean";
                CliOutput.WriteJson(new Core.Store.ReviewArtifacts(sv.Config).Inspect(resource, clean, clean && p.GetValue(dry),
                    p.GetValue(id), clean && p.GetValue(discard)));
            });
            artifacts.Add(command);
        }
        root.Add(artifacts);
        var contract = new Command("contract", "Discover client protocol, sessions, command names and options.");
        contract.SetAction(_ => CliOutput.WriteJson(Describe(root)));
        root.Add(contract);
        root.Add(new Command("serve", "Persistent JSON-RPC 2.0 client transport over stdin/stdout."));
        root.Add(new Command("mcp", "Start the agent MCP server over stdin/stdout."));
        var doctor = new Command("doctor", "Report client compatibility, Git, configuration and missing checkouts.");
        doctor.SetAction(async (_, ct) =>
        {
            var git = await GitOperations.TryRunAsync(["--version"], Environment.CurrentDirectory, ct: ct);
            CliOutput.WriteJson(new
            {
                protocol_version = 1,
                session_version = ReviewSession.CurrentVersion,
                git = git.Success ? git.Stdout : git.Stderr,
                config = ConfigLoader.GetConfigFilePath(),
                data = ConfigLoader.GetDataDir(sv.Config),
                profiles = sv.Config.Providers.AzDo.Profiles.Count,
                sessions = sv.Store.List().Count,
                worktrees = await sv.ReviewService.WorktreesAsync(false, true, ct)
            });
        });
        root.Add(doctor);

        void Read(string name, string help, Func<ReviewService, string, object> query)
        {
            var pr = PrUrlOption();
            var command = new Command(name, help) { pr };
            command.SetAction(p => CliOutput.WriteJson(query(sv.ReviewService, p.GetValue(pr)!)));
            root.Add(command);
        }
        Read("status", "Compact overview, capabilities, readiness and progress.", (service, url) => service.GetBrief(url));
        Read("capabilities", "Effective features supported by this review.", (service, url) => ReviewService.Capabilities(service.Session(url)));
        Read("readiness", "Cached blockers and warnings.", (service, url) => ReviewService.Readiness(service.Session(url)));
        Read("history", "Review events in chronological order.", (service, url) => service.Session(url).History);
        Read("rules", "Read project review guidance, filters and templates.", (service, url) => service.GetInstructions(url));
        Read("assessments", "Read attributed reviewer conclusions, coverage and draft IDs.", (service, url) => service.Session(url).Assessments ?? []);
        Read("drafts", "List draft operations with IDs.", (service, url) => service.Session(url).DraftOperations);
        Read("export", "Export a review. Use --format markdown for a readable report.", (service, url) => service.Session(url));

        foreach (var name in new[] { "catchup", "unreviewed", "checks", "iterations", "commits", "findings", "hunks", "context", "mark-agent-reviewed" })
        {
            var pr = PrUrlOption();
            var agent = new Option<string?>("--agent") { Required = name == "mark-agent-reviewed" };
            var commit = new Option<string>("--commit") { Required = true };
            var file = new Option<string>("--file") { Required = name is "hunks" or "context" or "mark-agent-reviewed" };
            var line = new Option<int>("--line") { Required = true };
            var side = new Option<string?>("--side");
            var severity = new Option<string?>("--severity");
            var blocking = new Option<bool>("--blocking");
            var details = new Option<bool>("--details");
            var command = new Command(name, name switch
            {
                "checks" => "Fetch current checks. --details includes tests, failed steps and coverage.",
                "catchup" => "Show outstanding work since your latest review. Use sync first.",
                "mark-agent-reviewed" => "Record progress for a named agent, separate from human progress.",
                _ => $"Review {name}.",
            }) { pr };
            if (name is "catchup" or "unreviewed" or "mark-agent-reviewed") command.Add(agent);
            if (name is "context" or "hunks" or "mark-agent-reviewed") command.Add(file);
            if (name == "context") { command.Add(line); command.Add(side); }
            if (name == "mark-agent-reviewed") command.Add(commit);
            if (name == "checks") command.Add(details);
            if (name == "findings") { command.Add(severity); command.Add(blocking); }
            command.SetAction(async (p, ct) =>
            {
                var url = p.GetValue(pr)!;
                var service = sv.ReviewService;
                object result = name switch
                {
                    "checks" => await service.GetChecksAsync(url, p.GetValue(details), ct),
                    "catchup" => await service.CatchUpAsync(url, p.GetValue(agent), ct),
                    "iterations" => await service.IterationsAsync(url, ct),
                    "commits" => await service.CommitsAsync(url, ct),
                    "unreviewed" => service.Unreviewed(url, p.GetValue(agent)),
                    "mark-agent-reviewed" => service.MarkAgentReviewed(url, p.GetValue(agent)!, [p.GetValue(file)!], p.GetValue(commit)!),
                    "hunks" => await service.GetHunksAsync(url, p.GetValue(file)!, ct: ct),
                    "context" => await service.CodeContextAsync(url, p.GetValue(file)!, p.GetValue(line), side: p.GetValue(side) ?? "right", ct: ct),
                    _ => service.Session(url).DraftOperations.Where(kv => kv.Value.Finding is { } f &&
                        (p.GetValue(severity) == null || p.GetValue(severity) == f.Severity) && (!p.GetValue(blocking) || f.Blocking))
                        .Select(kv => new { id = kv.Key, operation = kv.Value }),
                };
                CliOutput.WriteJson(result);
            });
            root.Add(command);
        }
        AddDiscovery(root, sv);
        var reviewUrl = PrUrlOption();
        var linkFile = new Option<string?>("--file");
        var linkLine = new Option<int?>("--line");
        var end = new Option<int?>("--end");
        var sideOption = new Option<string?>("--side");
        var thread = new Option<int?>("--thread-id");
        var link = new Command("permalink", "Create a link to a PR, discussion or line range.") { reviewUrl, linkFile, linkLine, end, thread, sideOption };
        link.SetAction(p => CliOutput.WriteJson(new
        {
            url = sv.ReviewService.Permalink(p.GetValue(reviewUrl)!, p.GetValue(linkFile),
            p.GetValue(linkLine), p.GetValue(end), p.GetValue(thread), p.GetValue(sideOption) ?? "right")
        }));
        root.Add(link);
        AddDraftActions(root, sv);
        AddWorktrees(root, sv);
    }

    internal static object Describe(Command root)
    {
        object DescribeCommand(Command c) => new
        {
            name = c.Name,
            description = c.Description,
            options = c.Options.Select(o => new { o.Name, o.Required, type = o.ValueType.Name, o.Description }),
            commands = c.Subcommands.Select(DescribeCommand)
        };
        var options = new JsonSerializerOptions(CliOutput.JsonOptions);
        options.MakeReadOnly(populateMissingResolver: true);
        return new
        {
            protocol_version = 1,
            session_version = ReviewSession.CurrentVersion,
            rpc_methods = new[] { "contract", "execute", "execute_json" },
            client_options = new[] { "--workspace", "--client-id", "--reviewer-id", "--execution-id" },
            version = typeof(CommandBuilder).Assembly.GetName().Version?.ToString(3),
            commands = root.Subcommands.Select(DescribeCommand),
            schemas = new
            {
                session = options.GetJsonSchemaAsNode(typeof(ReviewSession)),
                session_update = options.GetJsonSchemaAsNode(typeof(SessionUpdate)),
                locations = options.GetJsonSchemaAsNode(typeof(LocationPage)),
                snapshot = options.GetJsonSchemaAsNode(typeof(ReviewSnapshot)),
                anchor_mapping = options.GetJsonSchemaAsNode(typeof(AnchorMapping)),
                work = options.GetJsonSchemaAsNode(typeof(WorkStatus)),
                brief = options.GetJsonSchemaAsNode(typeof(ReviewBrief)),
                inbox = options.GetJsonSchemaAsNode(typeof(InboxResult)),
                discovery_event = options.GetJsonSchemaAsNode(typeof(DiscoveryEvent)),
                discovery_config = options.GetJsonSchemaAsNode(typeof(DiscoveryConfig)),
                review_claim = options.GetJsonSchemaAsNode(typeof(ReviewClaim)),
                review_evidence = options.GetJsonSchemaAsNode(typeof(ReviewReceipt)),
                repositories = options.GetJsonSchemaAsNode(typeof(RepositoryInventory)),
                delta = options.GetJsonSchemaAsNode(typeof(ReviewDelta)),
                diff = options.GetJsonSchemaAsNode(typeof(DiffView)),
                checks = options.GetJsonSchemaAsNode(typeof(CheckReport)),
                submission = options.GetJsonSchemaAsNode(typeof(SubmitResult))
            }
        };
    }

    private static void AddDiscovery(RootCommand root, ServiceFactory sv)
    {
        AddInboxCommands(root, sv);
        AddReviewCommands(root, sv);
        var org = new Option<string?>("--org");
        var project = new Option<string?>("--project");

        var pr = new Command("pr", "Manage Azure DevOps pull requests.");
        var repo = new Option<string>("--repo") { Required = true };
        var title = new Option<string>("--title") { Required = true };
        var source = new Option<string>("--source") { Required = true };
        var target = new Option<string>("--target") { Required = true };
        var draft = new Option<bool>("--draft");
        var description = new Option<string?>("--description");
        var create = new Command("create", "Create a PR from a pushed branch.") { org, project, repo, title, source, target, draft, description };
        create.SetAction(async (p, ct) =>
        {
            var organization = p.GetValue(org) ?? throw new ArgumentException("--org required");
            var name = p.GetValue(project) ?? throw new ArgumentException("--project required");
            var azure = sv.Connections.Connect(organization, name, p.GetValue(repo)!, await sv.Connections.AuthenticateAsync(organization, ct));
            var url = await azure.CreateAsync(p.GetValue(title)!, p.GetValue(source)!, p.GetValue(target)!, p.GetValue(description) ?? "", p.GetValue(draft), ct);
            CliOutput.WriteJson(new { url });
        });
        pr.Add(create);
        foreach (var action in new[] { "title", "draft", "publish", "abandon", "reactivate", "complete", "retarget", "auto-complete", "cancel-auto-complete",
            "add-reviewer", "remove-reviewer", "require-reviewer", "add-label", "remove-label", "link", "unlink" })
        {
            var url = PrUrlOption();
            var value = new Option<string?>("--value");
            var strategy = new Option<string?>("--strategy") { Description = "noFastForward, rebase, rebaseMerge, squash" };
            var command = new Command(action, $"Apply {action} to the PR.") { url, value, strategy };
            command.SetAction(async (p, ct) =>
            {
                await sv.ReviewService.ManageAsync(p.GetValue(url)!, action, p.GetValue(value), p.GetValue(strategy) ?? "noFastForward", ct);
                CliOutput.WriteJson(new { action, updated = true, refresh_required = true });
            });
            pr.Add(command);
        }
        root.Add(pr);
    }

    private static void AddDraftActions(RootCommand root, ServiceFactory sv)
    {
        foreach (var name in new[] { "undo", "reanchor", "reconcile", "follow-up", "transfer", "draft-batch" })
        {
            var url = PrUrlOption();
            var id = new Option<string>("--draft-id") { Required = name != "undo" };
            var value = new Option<string>("--value") { Required = true };
            var file = new Option<string>("--file") { Required = true };
            var start = new Option<int?>("--line-start");
            var end = new Option<int?>("--line-end");
            var side = new Option<string?>("--side");
            var operationId = new Option<string?>("--client-operation-id");
            var expected = new Option<string?>("--expected-commit");
            var cmd = new Command(name, name == "draft-batch" ? "Read an array of draft requests from stdin." : $"Review draft operation: {name}.") { url };
            if (name == "draft-batch") { cmd.Add(operationId); cmd.Add(expected); }
            if (name is not ("transfer" or "draft-batch")) cmd.Add(id);
            if (name is "reconcile" or "follow-up" or "transfer") cmd.Add(value);
            if (name == "reanchor") { cmd.Add(file); cmd.Add(start); cmd.Add(end); cmd.Add(side); }
            cmd.SetAction(async (p, ct) =>
            {
                var pr = p.GetValue(url)!;
                var sid = ResolveSessionId(sv, pr);
                object result = name switch
                {
                    "undo" => sv.SessionService.RestoreDraft(sid, p.GetValue(id)),
                    "reanchor" => sv.SessionService.Reanchor(sid, p.GetValue(id)!, p.GetValue(file)!, p.GetValue(start), p.GetValue(end), p.GetValue(side) ?? "right"),
                    "reconcile" => sv.ReviewService.Reconcile(pr, p.GetValue(id)!, p.GetValue(value) switch
                    { "published" => true, "not-published" => false, _ => throw new ArgumentException("Verify remotely then use published or not-published.") }),
                    "follow-up" => sv.ReviewService.FollowUp(pr, p.GetValue(id)!, p.GetValue(value)!),
                    "transfer" => await sv.ReviewService.TransferAsync(pr, p.GetValue(value)!, ct),
                    _ => sv.SessionService.CreateDraftBatch(sid, JsonSerializer.Deserialize<CreateDraftOperationRequest[]>(await CliOutput.Input.ReadToEndAsync(ct), CliOutput.JsonOptions)
                        ?? throw new ArgumentException("Provide a draft array."), DraftAuthor.User, p.GetValue(expected), p.GetValue(operationId)),
                };
                CliOutput.WriteJson(result);
            });
            root.Add(cmd);
        }
    }

    private static void AddPrune(Command sessions, ServiceFactory sv)
    {
        var days = new Option<int>("--older-than") { Required = true, Description = "Minimum age in days" };
        var dry = new Option<bool>("--dry-run");
        var cmd = new Command("prune", "Expire old sessions without pending work or worktrees.") { days, dry };
        cmd.SetAction(p => CliOutput.WriteJson(new { sessions = sv.ReviewService.PruneSessions(p.GetValue(days), p.GetValue(dry)) }));
        sessions.Add(cmd);
    }

    private static void AddWorktrees(RootCommand root, ServiceFactory sv)
    {
        var worktrees = new Command("worktrees", "Inspect managed worktrees and prune missing entries.");
        foreach (var name in new[] { "list", "doctor", "prune" })
        {
            var dry = new Option<bool>("--dry-run");
            var action = new Command(name) { dry };
            action.SetAction(async (p, ct) => CliOutput.WriteJson(await sv.ReviewService.WorktreesAsync(name == "prune", p.GetValue(dry), ct)));
            worktrees.Add(action);
        }
        root.Add(worktrees);
    }

    private static void AddProposalActions(Command proposals, ServiceFactory sv)
    {
        foreach (var name in new[] { "revise", "request", "checkout", "select", "continue", "abort", "push", "test" })
        {
            var url = PrUrlOption();
            var id = new Option<string>("--proposal-id") { Required = name != "push" };
            var file = new Option<string?>("--file") { Required = name == "select" };
            var hunks = new Option<string?>("--hunks") { Description = "Comma-separated zero-based hunk indexes" };
            var note = new Option<string?>("--note") { Required = name == "request" };
            var action = new Command(name, $"Proposal {name}") { url, id, file, hunks, note };
            action.SetAction(async (p, ct) =>
            {
                var sid = ResolveSessionId(sv, p.GetValue(url)!);
                var pid = p.GetValue(id)!;
                var service = sv.ProposalService;
                if (name == "push") { await service.PushAppliedAsync(sid, ct); CliOutput.WriteJson(new { pushed = true }); return; }
                object result = name switch
                {
                    "continue" or "abort" => await service.RecoverAsync(sid, pid, name == "abort", ct),
                    "checkout" => new { path = await service.CheckoutAsync(sid, pid, ct) },
                    "test" => await service.ValidateAsync(sid, pid, sv.Config.TestCommand, ct),
                    "select" => await service.ReviseAsync(sid, pid, file: p.GetValue(file), hunks: p.GetValue(hunks)?.Split(',').Select(int.Parse).ToArray(), ct: ct),
                    _ => await service.ReviseAsync(sid, pid, p.GetValue(note), ct: ct),
                };
                CliOutput.WriteJson(result);
            });
            proposals.Add(action);
        }
    }
}

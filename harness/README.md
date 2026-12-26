# PowerReviewer

PowerReview manages the shared review. **PowerReview.Harness** is the independent .NET 10 SDK. **PowerReviewer** is the first-party reviewer built on it. A run has one reviewer identity and may use many agents. Its output is a structured assessment with evidence, coverage, leads, relationships and optional proposed messages.

## Try it

From the repository root, with the .NET 10 SDK and Git:

```sh
dotnet build harness/PowerReviewer.slnx -c Release
dotnet run --project harness/src/PowerReviewer -c Release -- plan --staged
dotnet pack harness/PowerReviewer.slnx -c Release --no-build -o harness/artifacts
dotnet tool install --global PowerReviewer --add-source ./harness/artifacts --version 0.1.0
```

Use the PowerReview CLI from this checkout for the new `assessments` operation and for editing sessions with assessments. The reviewer calls the same Core services in-process. `plan` captures and groups changes without an AI call. For the default runtime, install and sign into Copilot CLI (`copilot login`). The tested combination is Microsoft.Copilot.SDK 2.0.12 and Copilot CLI 1.0.125. The build skips the platform-specific CLI download. Use `copilot_path` or `COPILOT_CLI_PATH` for a compatible runtime outside PATH.

```sh
powerreviewer review --base main --head HEAD --workspace trial --report-only
powerreviewer review https://dev.azure.com/contoso/Commerce/_git/Orders/pullrequest/42 --independent --progress
powerreviewer review --working-tree --include-untracked --drafts
powerreviewer review --commit HEAD --events
powerreviewer review https://dev.azure.com/contoso/Commerce/_git/Orders/pullrequest/42 --drafts
powerreviewer review --article ./README.md --format markdown
powerreviewer review --article https://example.org/guide
```

An opened PowerReview URL, including `local://…`, is accepted. Without a selector, use a directory with one unambiguous session. A hosted URL without `--snapshot` opens/refreshes the review. Use `--repo-path` for a backing checkout. Without one, hosted reviews use available pinned full file versions and lack Git search and experiments. `--snapshot ID` selects an existing observation in the selected workspace. `--since ID` scopes re-review to added, modified and unverified changed files; unchanged files stay visible as excluded. Articles support text, Markdown and static HTTPS page source up to 4 MB.

PR delivery modes:

* Default: store an advisory assessment in the selected PowerReview session. `powerreview assessments --pr-url <URL> --workspace <name>` shows conclusions, coverage, origin and delivered IDs, including zero-finding reviews.
* `--report-only`: save the local run without recording an assessment or creating drafts. This still reconciles against existing discussions.
* `--independent`: report-only, with discussion and peer-draft reconciliation disabled. PowerReview can still cache threads during open, but the review strategy does not receive them. Use the same comparison for each reviewer when evaluating them independently.
* `--drafts`: also create eligible **local AI drafts** in the same atomic operation. `drafts` in the report are proposed messages; only IDs in `receipt.draft_ids` indicate actual creation. PowerReview handles approval and submission. The reviewer has no voting, approval or remote publication tools.

Output defaults to snake_case JSON. `--format markdown|html` renders a private report. The run ID is announced on stderr at startup, followed in interactive terminals by elapsed time and assignment updates. `--progress` forces these updates even when redirected; `--quiet` suppresses them. `--events` writes progress as JSON Lines before the final JSON report. From a second terminal, `powerreviewer status RUN` shows active work, completed and planned slices, calls, tokens and elapsed time. `powerreviewer watch RUN` streams recorded and live events. Nonzero exit codes indicate errors; finding an issue is a successful review. Check the conclusion, limitations and coverage before interpreting a result.

## How a review proceeds

1. The PR module pins the comparison and retrieves numbered hunks with old/new coordinates. The article module identifies sections with line ranges. Both produce ordinary SDK parts. The planner sees the overall intent, a map of changes and related parts ranked by shared identifiers. Large inputs use bounded previews and on-demand tools.
2. The adaptive planner chooses overlapping slices by behavior across files, functions, tests and documentation. The host validates roles and IDs, splits large slices and fills omissions. One **independent whole-subject** investigation runs alongside the slice assignments. Named specialists can add passes. Markdown changes can include article sections from the pinned source. Agents can request bounded child work for configured roles. An integration pass checks interactions across multiple investigations.
3. Coverage is per part. A slice must acknowledge an ID it actually received or read. Unavailable, excluded and outstanding parts are explicit. An outstanding or unavailable part cannot produce a clean conclusion.
4. Exact duplicates are grouped; optional semantic reconciliation compares the trigger, underlying cause and correction. Independent observations survive consolidation. A fresh verifier challenges each candidate with the pinned input and relevant evidence. Unverified locations, weak confidence or unknown verifier citations yield leads. Contradictions and supporting observations remain inspectable.
5. The PR integration checks current feedback **after** discovery, including selected peer workspaces. Existing issues can be linked, suppressed or, if configured, supplemented with new evidence in a draft reply. Rendering is separate from the finding; an optional editorial agent rewrites prose, protected facts are checked and a second agent checks meaning. Eligible Azure Repos right-side replacements become suggestion blocks. Drafts are bounded to 100 per delivery.
6. PowerReview checks both the comparison and the reconciled session revision inside the save lock. A concurrent feedback edit requires reconciliation on resume. Uncertain delivery retries use the frozen payload and execution identity. A moved comparison requires a new run.

## Continuous review across iterations

```sh
powerreviewer review <url> --workspace team --drafts
powerreviewer rereview RUN --workspace team --report-only
powerreviewer history NEW_RUN --workspace team
powerreviewer workbench NEW_RUN --workspace team
powerreviewer rereview NEW_RUN --workspace team --full --drafts
```

`rereview` refreshes the original local comparison or hosted PR and uses the earlier snapshot as an incremental baseline. `--full` reruns discovery across the entire current comparison. A normal `review` can also follow up automatically. Use the same workspace, reviewer and config. Choose an original non-independent run, not a replay, question or plan. The provider exposes previous reports for the same resource, workspace and reviewer. An independent evaluation omits that history, peer drafts and discussions. `--report-only` still permits follow-up analysis without delivery.

After independent discovery and verification, the review rechecks what an earlier report stood behind: its confirmed findings and anything that became feedback. It skips unconfirmed leads, comments you discarded, findings you rated incorrect, duplicate or unnecessary, and unpublished ones that an earlier recheck found addressed or obsolete. Findings from the same earlier review and file share one agent, up to six at a time, and agents run in parallel. The `followup` role receives each previous claim, prior assessment and rating, current anchor mapping, source-to-source delta when available, edited draft and published IDs, observed thread status, conversation and relevant experiments. It can consult `review_history` and `prior_finding` by key. `history` shows the captured state used by the run. The original report is immutable. A resolved, declined or deleted discussion and the physical movement of a line are facts distinct from the judgment that an issue was addressed.

Judgments: `addressed`, `partially_addressed`, `still_applies`, `regressed`, `obsolete`, `needs_human`. Without sufficient **current** evidence a follow-up becomes `needs_human`. For an unresolved problem, recommendations can include a new comment tied to a verified current finding, an additional reply on an active discussion, or a proposed transition back to Active on a resolved discussion belonging to the same reviewer. A reopen is an approval-gated `ThreadStatusChange` with a reason. Existing pending actions prevent duplicate proposals. An unpublished AI draft for an earlier version never reached the author, so it doesn't settle anything: a problem that is confirmed again gets a draft on the current lines. With `--drafts`, proposals and the assessment are saved together; a person must still approve and submit. Private, low-confidence and dismissed issues cannot create a follow-up operation.

Published feedback by your signed-in identity is also checked, including replies and comments authored in Azure DevOps without an earlier PowerReviewer run. After blind discovery and verification, the `followup` role compares those requests and the subsequent conversation against the pinned changes in batches of up to four discussions. `thread_reviews` records the observed thread state, original iteration, judgment, current evidence and recommended action. Reopen and reply can be approved separately. A verified fix can prompt a suggested resolution or like; an obsolete request can prompt a suggested close. `--drafts` saves eligible actions for approval. The publication path checks the reviewed revision and current discussion again before sending them.

Discussion checks accept exact evidence IDs and structured citations such as `{"id":"p6","file":"src/App.cs","lines":"105,139-147","side":"right"}`. Legacy `p6: src/App.cs:105,139-147` references are normalized only when the path and every range match the pinned part. A list of files, another file's contents or an unrelated experiment cannot establish a fix. A malformed batch can receive one bounded citation-only repair when retries are enabled. `evidence_issue` records a failed validation or incomplete check independently of the model's explanation. `show` and `workbench` can recheck old decisions against saved checkpoints locally. Revalidated opinions are display-only and cannot be delivered as new operations.

Strategy settings: `follow_up` defaults to true. `reproduce_previous_experiments: true` repeats eligible recorded experiments on a changed comparison when the original configuration still matches. The `followup` role must have experiment access. Changed recipes, unavailable inputs, programs that could not run, nonzero exits and unsupported replays are distinguished from successful reproduction. Inspect `follow_ups[].experiments` and `evidence RUN` for the new observation IDs. Reproduction does not automatically prove a fix.

## Run lifecycle, investigation and evaluation

```sh
powerreviewer list --workspace trial
powerreviewer status RUN --workspace trial
powerreviewer watch RUN --after 15
powerreviewer show RUN --format markdown
powerreviewer explain RUN --finding f1
powerreviewer evidence RUN
powerreviewer evidence RUN --id EVIDENCE_ID
powerreviewer ask RUN --file Orders.cs --line 8 --end 10 --side right --question "Which clock supplies this value?"
powerreviewer investigate RUN --question "Trace callers of the expiry check."
powerreviewer challenge RUN --finding f1
powerreviewer cancel RUN
powerreviewer resume RUN
powerreviewer replay RUN --from verify --profile standard
powerreviewer replay RUN --from render
powerreviewer compare RUN OTHER_RUN
powerreviewer grade RUN --labels labels.json
powerreviewer rate RUN --finding f1 --rating useful --issue expiry-units
powerreviewer ratings RUN
powerreviewer grade RUN
powerreviewer baseline --workspace trial --format markdown
```

Use the same `--workspace` on every command (or `POWERREVIEW_WORKSPACE`). `ask` and `investigate` can receive proposed code via `--overlay-stdin`. Follow-ups are separate report-only runs with the original pinned subject. `explain` retrieves the original evidence without a model. `resume` restores completed steps under the original configuration. Only the pace can change: `seconds`, `agent_seconds` and `parallelism`. Raising call limits doesn't block a resume either, but the run keeps the allowance it started with. Replay creates a new report-only run: `investigate` reruns on the stored subject, `verify` reuses observations and recorded evidence, and `render` keeps judgments. Additional retrieval and execution can still require available Git objects, external services or tools. Replay is not a guarantee of deterministic model output.

Run files live under the workspace's `powerreviewer/runs/RUN` directory, including the pinned subject, tool evidence, checkpoints, event sequence and report. They can contain source, private references, overlays and experiment output. Keep them on appropriate local storage. `private` is a draft-publication constraint; trusted local clients including the reviewer MCP can inspect private data. Source retrieval through PowerReview reuses its configured Git cache. Model conversations use fresh temporary sessions.

`compare` compares runs on one version. For `grade`, supply human labels with stable issue keys. An explicit `null` issue means a false positive. Omit unrated findings. Recall is reported only for fully rated results with known issues. Optional cost uses your own unit.

Without a labels file, `grade` uses the local rating overlay. `rate` accepts `excellent`, `useful`, `valid_but_unnecessary`, `incorrect`, `duplicate`, `needs_investigation`, plus optional `--note` and `--issue`. Re-rating replaces the previous label on that finding. Ratings are separate from approvals. `baseline` includes completed original independent runs, excluding plans, questions and replays. Use `--profile` or `--url` to narrow it. Incomplete reports are counted explicitly. Confirmed means model-verified; human-rated precision excludes ungraded, duplicate and undecided findings. No ratings means no estimate. A clean report alone cannot establish recall.

```json
{"run_id":"RUN","known_issues":["expiry-units"],"cost":0.5,"labels":[{"finding":"f1","issue":"expiry-units","useful":true}]}
```

## Profiles, context and capabilities

See [examples/powerreviewer.json](examples/powerreviewer.json) and [orders.md](examples/orders.md). Supply `--config FILE` or put `powerreviewer.json` alongside `powerreview.json`. The base is `--profile`, then `default_profile`, then `default`. All matching `bindings` apply **on top of the base** in declaration order. A binding may supply a named `profile`, inline `overrides`, or both (inline last). Objects merge by field; arrays replace, including empty allow-lists. Omitted settings inherit. For example, a repository override of `budget.max_tools` leaves the deadlines and model intact. This also applies to private questions and re-reviews. Explicit per-run options apply last. Existing configurations that relied on a profile replacing all settings should explicitly clear inherited lists they do not need.

Matching uses exact, case-insensitive values of `module`, `workspace`, PR `organization`, `project`, `repository`, `provider`, `target_branch`, `path` or article `host`. Config paths and `file:` agent instructions resolve relative to the config file. A missing role uses the `default` agent, then Copilot `gpt-6.3-astra`. Configured roles inherit omitted model, runtime, effort and tools from the default agent. Use model and reasoning effort combinations supported by your runtime.

* `strategy.depth` or `--depth focused|automatic|deep`: focused skips extra delegated investigations, automatic (default) allows adaptive specialist involvement, deep adds an independent counterexample pass. All retain verification and use the same call limits. Default planning is adaptive. New shareable finding drafts require medium severity or higher and at least 0.75 confidence by default. Adjust `minimum_severity` or `minimum_confidence` under `strategy`.

* `strategy.planning`: `adaptive`, `related` (deterministic grouping), `whole_only` (bounded whole pass). Other switches: `article_review`, `integration_pass`, `semantic_reconciliation`, `reply_with_evidence`, `slice_chars`, `minimum_confidence`, `minimum_severity`, `specialists`, `editorial`. Reviewer roles include `planner`, `whole`, `investigator`, `article`, `integrator`, `reconciler`, `verifier`, `coverage`, `followup`, `fidelity`, `ask` and configured specialists/editors. `max_recovery_slices` (default 4; 0 disables) bounds one second pass over unacknowledged parts. Output consolidation can suppress redundant prose with a `covered_by` link while keeping both assessments. A timed-out tool-enabled assignment can retry once without tools within the retry budget. `usage.recovered_without_tools` reports this fallback.
* `budget`: `max_agents` (256 calls), `parallelism` (3), `max_tools` (512 calls), `max_tools_per_agent` (default 12 calls, including parallel tool calls), `max_experiments`, `max_delegation_depth`, `seconds` (7200), `agent_seconds` (2400), `max_input_chars`, `max_evidence_chars`. The planner and slice workers receive smaller allowances to preserve room for verification. Run-wide agent/tool counts and their original limits persist across resume; timeouts apply per invocation. `ReviewHarness.ResumeAsync(runId, seconds, agentSeconds, ct)` lets a trusted host extend the clocks while preserving the original configuration and step keys. `retries` bounds invalid-output/HTTP retries. `max_tool_turns` bounds Copilot turns. `delegate_to` allows selected nested roles; children use their own model and capabilities within the run budget.

### Review timing and concurrency

Set the limits under each profile in `powerreviewer.json`. For example:

```json
{
  "profiles": {
    "default": {
      "budget": { "seconds": 7200, "agent_seconds": 2400, "parallelism": 3 }
    }
  }
}
```

`seconds` is elapsed time for the whole harness invocation. Azure service delay and retry waits are credited to the invocation deadline, capped at 25% of its allowance or 15 minutes, whichever is smaller. Overlapping waits are counted once. `agent_seconds` starts when an attempt obtains a slot. Retries receive a new attempt clock but share the same overall deadline. Both clocks accept 1–86400 seconds. `parallelism` (1–64) is the number of simultaneous assignments in one review. For example, six independent 40-minute assignments can take two waves of 40 minutes with three slots, leaving at most 40 minutes of a two-hour review for planning, dependencies, verification, and other work. The review deadline always wins. Studio's PR queue concurrency is a separate limit.

Work that adds to an already verified review gives way before the deadline. Rechecking discussions and earlier findings stops with 10% of the time left, and comparing with existing feedback or editing prose with 2% left, so the report and its drafts are still written. Whatever was skipped is listed under `limitations`. A review that reaches the deadline earlier, during discovery or verification, stops as `timed_out`; `resume` continues from its saved steps.

For supporting operations, the optional **top-level** `timeouts` object in [the example configuration](examples/powerreviewer.json) lists the defaults in seconds. `model_discovery_seconds` and `connection_check_seconds` bound Studio model discovery and individual preflight probes. `mcp_setup_seconds` controls explicit MCP setup, `mcp_catalog_seconds` controls imported MCP catalog access and `sign_in_seconds` covers interactive connection setup. `http_seconds` configures the reviewer HTTP clients for documentation, articles and packages. `cleanup_seconds` bounds Copilot abort and container cleanup. `experiment_seconds` sets the default for Studio's built-in experiment profiles (1–3600); custom recipes use their profile's `experiments.seconds`. An enclosing cancellation or deadline can end any of these operations earlier.

### Evidence and guidance

* Profile `guidance` adds repository-relative files to `.powerreview/review.md`, `.powerreview/conventions.md`, `.powerreview/config.json`. Guidance is read from the pinned **target**, avoiding both an edited checkout and changes authored in the PR. Guidance is advisory. Repository text cannot install tools. `peer_workspaces` names optional same-comparison draft sources.
* `references` adds named local files (private by default). Built-in tools include `part_list`, `part_read`, `context_list`, `context_search`, `context_read`, PR `source_read` and `source_search`. `source_read` supports unchanged paths on the right, left or target. `documentation_hosts` enables `documentation_read` on exact public HTTPS hosts. Set `agents.ROLE.tools` to a smaller allow-list; `[]` disables tools for that role.
* `nuget` adds `nuget_inspect`. Only explicitly listed package names and exact versions are accepted. Uses a configured `directory` (flat archives or NuGet cache layout), otherwise the global package cache. Optional `service_index` (e.g. `https://api.nuget.org/v3/index.json`) enables downloading missing packages via NuGet v3. Inspect archive entries, search XML docs or decompile a fully qualified managed type from a selected DLL without executing it. Each observation includes a package digest. Decompilation is an approximation of source.

Example profile fields for company documentation and personal guidance:

```json
{
  "references": [{"name":"standards","path":"~/review-context/orders.md"}],
  "mcp": [
    {"name":"enghub","url":"https://docs.example.org/mcp","header_environment":{"Authorization":"DOCS_AUTH_HEADER"},"tools":["search"],"roles":["verifier"]},
    {"name":"library","command":"company-docs","arguments":["mcp"],"tools":["read_contract"],"roles":["compatibility"]}
  ]
}
```

Configure actual server names, endpoints and read-only tool names for your organization. HTTP header values come from the named environment variables. Local servers and custom runtimes are explicitly trusted programs. The model sees only the selected tools (`enghub_search`, `library_read_contract`). MCP and NuGet evidence defaults to private: a finding using it is retained in the report and withheld from drafts. Set `private: false` only for shareable sources. Keep public documentation lookups and restricted corporate information in separate role tool sets.

## Experiments and playground

The default review and Ask policy lets investigative roles check a claim with a small program, in whichever of these is on PATH: C# (.NET 10+ SDK), PowerShell, Python and JavaScript (Node.js). Agents decide when a trial adds evidence and which language suits it. Set `check_languages` in the profile to narrow them, for example `["powershell"]`. `csharp_experiments: false` turns all of these built-in checks off, `budget.max_experiments: 0` every experiment. The default also offers the configured PowerReview `test_command` on PR and Git reviews. Custom runner settings retain their role restrictions. Container-backed experiments never fall back to the host. See the [explicit C# recipe](examples/local-csharp.json) for customization:

```powershell
dotnet run --project harness/src/PowerReviewer -c Release -- review --staged --independent --config harness/examples/local-csharp.json --temp-dir D:\ReviewScratch
```

`temp_directory` can be set globally or per profile. `--temp-dir` overrides `POWERREVIEWER_TEMP_DIR`, then the profile, then the global setting. Config paths are relative to the config file; `~/` is supported. Copilot runtime state, trial files and editable playgrounds each use a unique child directory. Automatic trials remove disposable build output, including on failure. PowerReview retains a copy of generated inputs and measurements by workspace, session, comparison and execution until cleanup. See [managed artifacts](../doc/independent-reviews.md#managed-review-artifacts) for retention policies and the `powerreview artifacts` commands.

`scratch_recipes` start in an empty directory, even without Git or when reviewing an article. The agent supplies new files as `edits` and the host executes the configured command once. For example the `csharp` recipe can run a generated `Program.cs` with `dotnet run --file Program.cs`. `powerreviewer playground RUN --experiment ID --file Program.cs` recreates the editable snippet. A temp path alone never enables execution.

On Windows, the `local` runner starts scratch programs write-protected: at low integrity, without privileges or administrator rights, and on a desktop of their own that nobody sees. Windows then refuses every change outside the trial's folder, including the registry, PATH and your clipboard. It keeps one corner open for programs like these: `AppData\LocalLow` and `HKCU\Software\AppDataLow`. They can still read your files and use the network. `experiments.protected: false` lifts this. On other systems, and for `recipes`, a program has your own permissions, so configure only what you trust.

On Windows, whatever a local program leaves running ends with it, whether it is protected or not. .NET can leave a sign-in helper that would otherwise stay for good.

Packages for a C# trial come from your package folder first and then from the sources in your own `NuGet.Config`. Failed sources are skipped. A protected program can't sign in to a private feed, but it can use what your builds have already downloaded from it.

A measurement has a `problem` when the program never got to answer: `packages`, `build`, `syntax`, `start` or `time`. That is not a result, and agents are told so. Running out of time still records what was printed until then. PowerShell checks stop at the first error, unless the script sets `$ErrorActionPreference` itself. Otherwise one that failed halfway would end like one that worked.

Each local trial gets its own home folder. The runner turns off what .NET would otherwise do on its first run there: add that folder's `.dotnet\tools` to your Windows PATH and create a developer certificate. Nothing else PowerReviewer starts may add to your PATH either. Earlier versions left such PATH entries behind. They contain `powerreviewer-…\.trial-home\.dotnet\tools`; PowerReviewer Studio offers to remove them, or delete them under **Edit environment variables for your account**.

`recipes` run against an exported Git tree: the pinned source, optional base, and optional edited variant. Existing text must match exactly once, or the edit must create a new file. Measurements include revision, exit status, process elapsed time and the first and last part of the output; process startup time is not a microbenchmark. Docker and Podman are optional. Example container configuration:

```json
{
  "experiments": {
    "runner":"docker", "image":"my-prepared-dotnet-sdk:10", "seconds":180,
    "roles":["verifier"],
    "recipes":{
      "build":["dotnet","build","Orders.slnx","-c","Release"],
      "tests":["dotnet","test","Orders.slnx"],
      "benchmark":["dotnet","run","-c","Release","--project","benchmarks"]
    }
  }
}
```

Docker and Podman require an installed image with the needed dependencies. The runner disables networking and image pulling, limits resources, and mounts only the temporary copy. With recipes configured, omitting `runner` selects `local` unless an image was specified, which retains Docker behavior. `trusted-local` remains an alias. A failed container run does not fall back to local execution. `share_scope` opts cooperating processes into PowerReview's host-local work receipts for equivalent experiments. It stores measurement results in the workspace. Omit for independent measurements. Duplicate reads within a run are coalesced.

```sh
powerreviewer reproduce RUN --experiment EVIDENCE_ID
powerreviewer playground RUN --file Orders.cs
powerreviewer playground RUN --experiment EVIDENCE_ID --file Orders.cs
```

The editable playground persists at `directory` across submissions and iterations. Closing the review cleans up unchanged managed copies by default. Edited playgrounds are preserved; standalone article scratch playgrounds are outside the PowerReview session lifecycle. `--variant base|source|variant|scratch` selects the version. Repository export requires local Git objects, regular files, no links/submodules, and a tree up to 512 MiB. A trial does not become an author-facing fix automatically.

## Studio conversations and research sources

[PowerReviewer Studio](../studio/README.md) hosts the same harness. Private turns can target the current PR, a historical comparison, a local article, a selection, a published discussion or a finding's original run and reviewer role. Results include the answer, optional proposed wording, consultations, citations and table/bar exhibits tied to observed evidence or part IDs. Edits require an explicit application in the client. A private question has report-only delivery. Studio's per-workspace queue limits concurrent subjects separately from each run's agent budget.

`powerreviewer connections` lists `mcp.servers` definitions from `PowerReview/connections.json` or, as a fallback, the user's global OpenCode V2 file. `powerreviewer connections --server zakira-recall` tests a single catalog. To authorize a Microsoft source use Studio **Connections → Sign in** or `powerreviewer connections --server enghub --connect` from an interactive terminal. Mofta7 coordinates account-bound silent renewal with the OS-protected MSAL cache. Interactive sign-in can be required for initial access, MFA, new permissions or changed policy. A supported single-service EngHub registration uses the native Microsoft connection. Other local proxies manage their own authentication. The reviewer does not edit OpenCode or import its tokens.

`Mofta7.Core` coordinates concurrent jobs sharing the same protected PowerReviewer MSAL identity. A transport is bound to the chosen account and HTTPS resource, with silent renewal. Studio and CLI use the same protected cache per configured connection. A background job cannot open a login prompt. Research failures emit `connection_issue` events. The run's wall clock emits `timed_out` separately from `cancelled`. The effective review plan is saved before investigation so clients can show progress without waiting for report delivery. `strategy.planner_specialists` offers optional roles to the planner; `strategy.specialists` requests additional passes.

Set top-level `open_code_config` in `powerreviewer.json` or `POWERREVIEWER_OPENCODE_CONFIG` for an explicit file. The default is `opencode/opencode.json` or `.jsonc` under `XDG_CONFIG_HOME` (otherwise `~/.config`). `open_code_servers` at the root or within a profile chooses a subset; an empty list disables import. Studio also intersects the selected profile with its workspace connection list. Without a selection the known sources are `calendar`, `enghub`, `m365-copilot`, `mail`, `me`, `teams`, `workiq-remote`, `zakira-recall` and `zakira-replay`.

The two agent capabilities are `mcp_catalog` (`server`, optional `query`) and `mcp_research` (`server`, `tool`, `arguments`). They connect on demand and filter the advertised operations for research. Neither starts an interactive login. The local Replay adapter supports analysis, transcripts, timestamps, and bounded recording frames. The standard Windows `dnx Zakira.Replay` definition uses the same package's one-shot `frames` command with closed stdin for synchronous capture. Binary image data stays in the private evidence record; the tool result sent to the model contains text and asset descriptors. Keep the definitions global and trusted. A global local-server command runs with your account's access.

## Neovim, MCP and RPC

With the PowerReview plugin, set `reviewer = { executable = "powerreviewer", profile = "standard" }` or use an argv prefix such as `{ "dotnet", "/absolute/path/PowerReviewer.dll" }`. Omit `profile` for binding-based selection. Optional `reviewer.config` specifies the config file.

* `:PowerReview workbench [run]` displays findings, leads, experiments, coverage and history. Enter/e inspects evidence and prior discussion details. `o` opens code, `g` grades, `d` opens the draft editor or existing drafts, `a` asks, `c` challenges, `p` opens the playground, `r` reproduces, `R` refreshes. `:PowerReview reviewer rereview [drafts]`, `history`, `independent`, `baseline`, `rate f1` and `:PowerReview artifacts [clean]` expose the same workflows. Use `:PowerReview workspace NAME` for a separate evaluation store.
* Additional trusted `serve` methods: `history`, `rereview`, `workbench`, `ratings`, `rate`, `baseline`. The MCP `review_history` tool exposes previously captured history by run ID. Grading and publication are reserved for trusted clients.

* `:PowerReview reviewer plan`, `review [profile]`, `drafts [profile]`, `runs`, `status`, `cancel`, `resume`, `report`, `findings`, `leads`, `evidence [id]`, `explain f1`, `challenge f1`, `replay [stage]`. `:PowerReview assessments` shows recorded assessments.
* Select lines, then `:PowerReview playground`. This pins context on demand and opens an editable real project in a linked tab with its own working directory. `:PowerReview reviewer ask <question>` includes selected playground lines as an alternative. `:PowerReview reviewer suggest` opens the existing suggestion editor at the original right-side selection. `:PowerReview reviewer sidekick <question>` sends the workspace, URL, run ID and selection to Sidekick.
* Start `powerreviewer mcp --workspace NAME` alongside `powerreview mcp` in the same workspace. Tools: `list_reviews`, `review_status`, `review_report`, `explain_finding`, `get_evidence`, `investigate`. Investigation starts a report-only follow-up on an existing run without experiment capabilities. Use `tools/list` for schemas.
* `powerreviewer serve` is a trusted local JSON-RPC client protocol over UTF-8 lines. Methods: `start` (`url` or `article`, optional `profile`, `snapshot`, `since`, `delivery`), `list`, `status`, `events` (`run`, `after`), `report`, `explain` (`run`, `finding`), `ask` (`run`, `question`), `cancel`, `resume`. Long operations return `run_id`; subsequent calls use `run`. EOF waits for active runs. Events persist across reconnects.

```jsonl
{"jsonrpc":"2.0","id":1,"method":"start","params":{"article":"/work/README.md"}}
{"jsonrpc":"2.0","id":2,"method":"events","params":{"run":"RUN","after":0}}
```

## Embed or extend

The core `PowerReview.Harness` package is independent of Git, PowerReview.Core, Copilot and the host. The `Articles`, `PullRequests`, `Sources`, `Copilot` and `PowerReviewer.Strategies` projects are separate packages. Example using the SDK and three first-party packages:

```csharp
using PowerReview.Harness;
using PowerReview.Harness.Articles;
using PowerReview.Harness.Copilot;
using PowerReviewer.Strategies;

await using var copilot = new CopilotRuntime();
var settings = new StrategySettings(Planning: PlanningMode.Related);
var harness = new ReviewHarness(
    new RunStore("./runs"),
    new HarnessOptions("ArticleReviewer", new Budget(), new(), ReviewJson.Hash(settings)),
    [new ArticleModule()], new VerifiedReview(settings),
    new Dictionary<string, IAgentRuntime> { ["copilot"] = copilot });
var handle = harness.Start(new ReviewRequest(new ReviewTarget("article", "README.md")));
await foreach (var e in harness.Open(handle.Id).WatchAsync()) Console.WriteLine(e.Step);
var report = await handle.Completion;
Console.WriteLine(ReportRenderer.Markdown(report));
```

Implement `IReviewModule` to capture versioned parts, `IContextProvider` to register typed evidence capabilities, `IAgentRuntime` to run an assignment, `IReviewStrategy` to control execution and `IReviewPublisher` to deliver results. A strategy can use `ReviewContext.AskAsync<T>`, `ObserveAsync`, `StepAsync` and `CheckpointAsync`. Checkpoint only retry-safe operations and give each step a stable ID. Include all configuration that affects execution in `ConfigurationId`. Register event hooks for observation and typed draft transforms for custom editorial behavior. The host owns provider and runtime disposal.

To integrate a separate CLI agent, register a trusted process under `processes` (name → argv array) and choose that name as an agent `runtime`. It receives one JSON line with `id`, `role`, `settings`, `instructions`, `input`, `output_schema` and `tools`. Write `{"tool":"part_read","arguments":{"id":"p1"}}` to stdout and read a line containing `evidence` or `error`. Finish with `{"result":...}` matching the supplied schema, optional `input_tokens` and `output_tokens`, then exit successfully. If it ends without a result, the last lines it wrote to stderr are part of the error. See [the executable contract fixture](../tests/reviewer_contract.py).

## Verification

```sh
dotnet test cli/PowerReview.slnx -c Release
dotnet build harness/PowerReviewer.slnx -c Release
dotnet test harness/PowerReviewer.slnx -c Release --no-build
python tests/reviewer_contract.py cli/src/PowerReview.Cli/bin/Release/net10.0/PowerReview.Cli.dll harness/src/PowerReviewer/bin/Release/net10.0/PowerReviewer.dll
```

Append `--live` to the last command to use the signed-in Copilot runtime on a disposable synthetic fixture. The default suite uses a deterministic process agent. See [implementation research](../doc/powerreviewer-design.md) for initial measurements and design decisions.

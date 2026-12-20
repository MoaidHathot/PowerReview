# PowerReview workspace and client protocol v1

## Local Git

Run these inside a repository. Each `open` returns a session ID and a `session.pull_request.url` (`local://…`). Keep the URL for subsequent CLI and MCP calls. `--repo-path` selects a different checkout.

```sh
powerreview open --base main --head HEAD         # merge base → named branch/commit
powerreview open --commit HEAD                   # first parent → commit (including root commits)
powerreview open --staged                        # HEAD → index
powerreview open --working-tree                  # HEAD → tracked contents, including staged changes
powerreview open --working-tree --include-untracked
```

Working-tree capture uses a temporary Git index. These snapshots write Git objects without creating a commit or staging edits in the user's index. As with other unreachable Git objects, old snapshots can expire during Git garbage collection. Run `sync` to take a new snapshot. The session ID is stable for the same checkout and comparison. Use `--pr-url <url>`, `--session <session-id>` or a unique numeric PR ID. With no selector, the CLI uses the closest matching directory only if it's unambiguous.

```sh
powerreview sessions list
powerreview status --session <session-id> --format table
powerreview files --pr-url <url>
powerreview diff src/example.cs --format raw --pr-url <url>
powerreview diff src/example.cs --format sides --pr-url <url>
powerreview read-file --file src/example.cs --offset 10 --limit 30 --pr-url <url>
powerreview export --format markdown --pr-url <url>
powerreview transfer --pr-url <local-url> --value <opened-azure-pr-url>
```

Transfer copies unpublished comments as new drafts. It skips duplicates, missing files, outdated comments and mismatched contents. It never copies approvals. Local sessions have no remote vote or submission. `capabilities` reports which features are available.

## Azure profiles and inbox

Use `powerreview config --path-only` to locate the user configuration. `organization` is a cloud organization name or the full HTTPS Server collection root, including any port and virtual directory. Specify `auth` per Server collection. Each entry may set its own `api_version` and identity. `projects` is an optional allow-list. `teams` accepts team identity IDs; omit it to discover memberships or set `[]` to skip team lookups.

```json
{
  "providers": {
    "azdo": {
      "profiles": [
        { "organization": "contoso", "projects": ["App", "Platform"] },
        {
          "organization": "https://ado.example.org/tfs/DefaultCollection",
          "api_version": "7.0",
          "auth": { "method": "pat", "pat_env_var": "ADO_SERVER_PAT" }
        }
      ]
    }
  },
  "git": {
    "repositories": {
      "contoso/App/Api": "D:/reviews/api",
      "contoso/Platform/SDK": "D:/reviews/sdk"
    },
    "always_separate_worktree": true,
    "auto_clone": true
  },
  "test_command": ["dotnet", "test"],
  "max_diff_chars": 2000000
}
```

```sh
powerreview inbox --org contoso --project App --scope assigned
powerreview inbox --scope team --sort repository
powerreview inbox --scope required --search cache
powerreview open https://dev.azure.com/contoso/App/_git/Api/pullrequest/42 --discover-repo
```

The inbox starts with `--org`, configured profiles and subscriptions, or organizations from saved sessions and discovery snapshots. It resolves `connectionData.authenticatedUser.id`, reads [team memberships](https://learn.microsoft.com/en-us/rest/api/azure/devops/core/teams/get-all-teams?view=azure-devops-rest-7.1), and enumerates [projects](https://learn.microsoft.com/en-us/rest/api/azure/devops/core/projects/list?view=azure-devops-rest-7.1) when none are specified. It uses [targeted searches or a project-wide scan](https://learn.microsoft.com/en-us/rest/api/azure/devops/git/pull-requests/get-pull-requests-by-project?view=azure-devops-rest-7.1) depending on the number of subscriptions and tracked PRs. A PR can match multiple reasons and still appears once. See [PR discovery and automation](discovery.md) for matching, cache, event and evidence semantics.

- `all` includes relevant active PRs; `mine`, `assigned`, `team`, `required` filter by live identity. Review assignments can include PRs already voted on.
- `recent`, `replies` and `rereview` use saved review checkpoints and unread discussions. The inbox compares `lastMergeSourceCommit` with local progress. Unread totals and build badges are cached, not a fresh thread/build query for every PR. Use `sync` and `checks` on a selected PR. Sort by `attention`, `created`, `reviewed`, or `repository`.
- `--discover-repo` uses a configured mapping or backing checkout and otherwise checks whether `origin` matches the PR. Without a checkout, metadata, discussions and Azure snapshot views remain available. Native patches, local file listing and proposal worktrees require Git. Fork reviews use the source repository for fetching missing commits; proposal pushes are restricted to same-repository PRs.

## Incremental review and feedback

In these examples add `--pr-url` or `--session` if several reviews share the same directory.

```sh
powerreview sync
powerreview catchup
powerreview unreviewed
powerreview iterations
powerreview commits
powerreview diff src/example.cs --format sides --from 2 --to 4
powerreview diff src/example.cs --since-review
powerreview hunks --file src/example.cs
powerreview context --file src/example.cs --line 42 --side left
powerreview mark-reviewed --file src/example.cs
powerreview history
powerreview threads --unresolved --search timeout
powerreview replies --scope to_me
powerreview ack --thread-id 37 --through 5
powerreview permalink --file src/example.cs --line 42 --end 46
```

`catchup` reads the cache. It includes unreviewed files, unresolved discussions, unread replies, pending feedback, outdated draft IDs and published comments to revisit. Per-file checkpoints advance when you mark the file reviewed. `--agent NAME` selects separate AI progress. `threads.last_deltas` is a notification batch, `threads.unread` persists until acknowledgement. Acknowledgement is shared across clients; use `--through` to avoid clearing unseen replies.

```sh
powerreview comment create --file src/example.cs --side left --line-start 42 --body "Was this check removed intentionally?" --severity high --category correctness --blocking
powerreview findings --blocking
powerreview follow-up --draft-id <id> --value addressed
powerreview reanchor --draft-id <id> --file src/example.cs --line-start 49
powerreview undo
powerreview approve-all --revision <revision-from-status>
powerreview submit --dry-run
powerreview submit --ids <id1>,<id2> --revision <revision-from-preview>
```

For inline suggestions pass a fenced `suggestion` block via `--body-stdin`. Supply `--expected-commit` from a view's right revision and `--base-iteration` for an iteration comparison. A changed file marks its unpublished comments outdated. Re-anchoring always revokes approval. `undo` restores the last deleted draft; up to 100 are retained. `follow-up` accepts `addressed`, `partial`, `open`, `obsolete`, `needs_human` and changes local metadata only.

`submit` returns per-operation errors on stdout even for partial failure (exit 1). Retry only the returned IDs. If the process lost a response, verify the outcome in Azure DevOps, then use `reconcile --draft-id <id> --value published` or `not-published`. The latter reverts to a draft.

## Checks and PR actions

```sh
powerreview checks --details
powerreview readiness
powerreview pr create --org contoso --project App --repo Api --source feature/cache --target main --title "Cache results" --draft
powerreview pr title --value "Cache results per request"
powerreview pr require-reviewer --value <identity-guid>
powerreview pr add-label --value cache
powerreview pr link --value 12345
powerreview pr retarget --value main
powerreview pr publish
powerreview pr auto-complete --strategy squash
```

`checks` reads statuses, policy evaluations and PR validation builds. `--details` includes failed steps, diagnostics, tests and coverage where the service returns data. Missing permissions or unavailable APIs yield warnings. `readiness` is a conservative local summary, not authorization to merge. The service enforces its policies.

`pr` also supports `add-reviewer`, `remove-reviewer`, `remove-label`, `unlink`, `draft`, `abandon`, `reactivate`, `cancel-auto-complete` and `complete`. Completion strategies: `noFastForward`, `squash`, `rebase`, `rebaseMerge`. These commands directly mutate Azure DevOps. Refresh afterward. For description editing use `update-description --body-stdin` or `e` in Neovim's description panel.

## Proposals and worktree maintenance

The engine records the proposal's exact base and tip. `proposal diff` returns `tip_commit`; pass it to `proposal approve --tip <commit>`. Each proposal action takes `--proposal-id <id>` except bulk actions and `push`.

- `checkout` selects the isolated branch. Commit edits there, then `revise` to pin the new revision. `request --note "…"` records a revision request. `select --file <path> [--hunks 0,2]` creates a new draft revision with only the chosen file or hunks.
- `test` runs `test_command` from **user configuration** on the proposal checkout. This executes repository code. Results are associated with the tested commit.
- `approve`, `reject` and `apply` are separate actions. A stale approval cannot be applied. `apply` cherry-picks onto `powerreview/applied/<pr-id>` inside the fix worktree. Use `--push` or `proposal push` to push this integration to the PR source. A linked reply is blocked from submission until the proposal is applied. Resolve and stage conflicts there, then use `proposal continue` or `proposal abort`.
- `worktrees list`, `worktrees doctor` and `worktrees prune --dry-run` report managed state. Prune only removes missing registrations. `sessions prune --older-than 30 --dry-run` previews old session removal. Omit `--dry-run` to apply.

## Repository guidance

`.powerreview/review.md` and `.powerreview/conventions.md` are optional text guidance. `powerreview rules` also reads `.powerreview/config.json`:

```json
{
  "review": {
    "ignore": ["**/generated/**", "**/package-lock.json"],
    "focus": ["compatibility", "testing"],
    "minimum_severity": "medium",
    "templates": { "coverage": "Which test covers this case?" }
  }
}
```

Ignore patterns filter `unreviewed` suggestions only. Focus and minimum severity are agent guidance. The complete file list and human progress remain visible.

## Implementing a client

`PowerReview.Core` owns state and Git operations. Use `powerreview contract` for the command tree, option types, `protocol_version`, `session_version` and JSON Schemas for common read models. `powerreview doctor` is a smaller compatibility probe. Bind one session URL per view. Treat session IDs as opaque and never write the session file directly. After mutations, fetch `session --pr-url <url>` and discard responses older than the current revision. Watch the containing directory for atomic replacements or query `session --if-modified-since <updated_at>`.

`session --since-revision N [--if-modified-since TIMESTAMP]` and MCP `GetSessionUpdate` return the `session_update` schema. Supply the exact `updated_at` too, to identify the base across session recreation. A missing review returns `found: false` in the CLI. Otherwise:

* `unchanged: true`: keep the snapshot.
* `changes`: require the same ID, `previous_revision`, `changes.last_change.previous_updated_at` and history length (`history_start`). Remove `removed` IDs and merge `upsert` into `draft_operations`. Append `history`; replace `metadata`, `last_change`, and any supplied `review` or `deleted_drafts`. Set `revision` and `updated_at` from the envelope.
* `session`: replace the snapshot. This is also the recovery path after missed revisions, legacy writes, remote refresh and operations without a compact change descriptor. Discard responses to superseded requests. Fetch a full session if patch validation fails.

Use `powerreview serve` for a persistent trusted desktop/editor process. One JSON-RPC 2.0 request per UTF-8 line. `params.args` is an argument vector, `stdin` optional body text, and `timeout_ms` bounds cancellable work including queue time. `execute` retains FIFO execution and `result.code`, `stdout`, `stderr` as in a one-shot invocation. `execute_json` returns JSON values directly in `result.data`; non-JSON output still uses `stdout`. Check `code` and retain partial submission failures. Discover supported methods via `contract.rpc_methods`.

Structured requests can complete out of order: a separate bounded queue handles network and Git work while local queries and drafting remain available. Match IDs and await dependencies before issuing the next mutation. The process uses its launch directory, so supply explicit URLs and absolute repository paths. End with EOF. Check persisted state after timeout or disconnect; never replay uncertain mutations automatically.

```jsonl
{"jsonrpc":"2.0","id":1,"method":"contract"}
{"jsonrpc":"2.0","id":2,"method":"execute","params":{"args":["sessions","list"]}}
{"jsonrpc":"2.0","id":3,"method":"execute","params":{"args":["comment","create","--pr-url","<url>","--body-stdin"],"stdin":"First line\nSecond line"}}
{"jsonrpc":"2.0","id":4,"method":"execute_json","params":{"args":["session","--pr-url","<url>","--since-revision","42"]}}
```

Use `powerreview mcp` for agents. It exposes draft and context tools without human approval, publication, test execution or merge commands. See [the tool reference](../skills/reviewing-prs/references/TOOLS.md). The [cross-client test](../tests/client_contract.py) demonstrates the protocols end to end with a disposable repository.

## Neovim

The default `cli.executable = "auto"` probes `powerreview` (`powerreview.exe` on Windows) once at first use. It accepts stable 0.x versions from 0.28.0 and uses `dnx --yes PowerReview@0.28.0 --` with the machine's configured NuGet sources otherwise. Set an explicit argv prefix to override detection. The persistent client closes after `cli.idle_ms` (120000 by default), on directory change or editor exit. The next request starts a new service. `open` and synchronous API calls run as one-shot commands. For an explicit older executable set `cli.structured = false` to use `execute` and full reads. Set `cli.persistent = false` to disable reuse. See [independent reviews](independent-reviews.md) for workspace isolation and the new cockpit.

Opening a different PR in an active review creates a separate tab. Native diff tabs share the owning review. `cli.persistent = true` uses `serve` for asynchronous requests. `watcher.sync_seconds` and `inbox.refresh_seconds` enable optional polling. `remember_layout` restores built-in panels, last diff and cursor on explicit close/resume. Native views show pinned snapshots. Optional `codediff`/`diffview` use commit pairs on supported checkouts. Workspace selections support `snacks` and `mini.pick`, falling back to `vim.ui.select`.

In `:PowerReview proposals`, use Enter to inspect, `a` approve, `r` reject, `p` apply, `P` apply and push, `e` edit, `s` select, `u` pin edits, `t` test, `R` request changes, `c` read the discussion, `C` continue or `X` abort. `:PowerReview checks` populates quickfix for failed tests and diagnostics. In the comment editor type `@` or `#` for reviewer and linked work-item completion. Use `:PowerReview diagnostics trouble` for Trouble or `:PowerReview worktree` for Oil.

`:PowerReview pr` opens an Azure DevOps management picker. `:PowerReview pr create <org> <project> <repository> <source> <target> <title>` creates a draft PR. Use `:PowerReview commits` to inspect a commit, `:PowerReview preview` before submitting and `:PowerReview transfer <url>` to copy local comments to an open PR.

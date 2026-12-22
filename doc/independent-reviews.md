# Independent reviews in PowerReview 0.28

A person, an editor, a group of reviewers and a separate automation tool can all review the same resource concurrently. The engine provides facts, locations, local state and optional coordination. The caller chooses participants, schedules work, interprets findings and delivers reports.

## Choose what to share

| Identity | Purpose |
|---|---|
| Review resource | PR URL or local Git comparison. Same session ID across workspaces. |
| Workspace | Mutable session, drafts, proposal branches, human/agent progress, acknowledgements, discovery, history and coordination database. |
| Comparison | Source, target, comparison base, iteration and target branch. Independent of draft edits and votes. |
| Snapshot | Immutable factual observation, including discussion/check freshness. Multiple snapshots may describe one comparison. |
| Origin | Optional `--client-id`, `--reviewer-id` and `--execution-id` for attribution. These are labels, not authentication. |
| Work unit | Caller-defined scope, key and optional event on one resource and comparison. |

```sh
powerreview workspaces
powerreview open --pr-url <url> --workspace independent
powerreview status --pr-url <url> --workspace independent
powerreview mcp --workspace independent --reviewer-id reviewer-17 --execution-id run-84
powerreview serve --workspace independent
```

`--workspace` overrides `POWERREVIEW_WORKSPACE`, then `workspace` in `powerreview.json`. The default is `default`, using the original directories. Names are case-insensitive, 1–64 ASCII letters/digits, `-` or `_`. Named stores live in `workspaces/ws-<name>` under the data directory. The environment also accepts `POWERREVIEW_CLIENT_ID`, `POWERREVIEW_REVIEWER_ID`, `POWERREVIEW_EXECUTION_ID`. Start a separate MCP process per desired workspace. Trusted `serve` requests can override the launch selection in `params.args` for one call.

For independent reviews open the same resource in each workspace. Named managed worktrees and fix branches get dedicated paths. `cwd` and local Git review still read your chosen checkout. Use distinct clones if working directories themselves must be isolated. Workspaces share local immutable Git caching by default. Use different OS accounts, storage, config and access permissions for separate trust boundaries. Published Azure comments and votes remain visible according to the provider's permissions.

## Read reuse and freshness

Example `powerreview.json` settings (defaults):

```json
{
  "workspace": "default",
  "cache": {
    "enabled": true,
    "memory_limit_mb": 32,
    "disk_limit_mb": 256,
    "retention_days": 14,
    "shared_across_processes": true,
    "cache_git_blobs": true,
    "cache_diffs": true,
    "cache_remote_content": false,
    "scope": "default"
  }
}
```

The read cache stores bounded serialized values in memory and under `cache/` in the local data directory. Limits apply to payload bytes; SQLite pages and journals have additional overhead. Expired entries are ignored and pruned on writes. Set `shared_across_processes: false` for memory only, choose a different `scope` for a separate cache, or use `enabled: false` to bypass the shared read cache. The session summary index and authoritative JSON are independent. The cache may contain source code. Only enable remote content persistence on storage appropriate for the review. Remote observations and pinned blobs require verification of the signed-in identity and are keyed by account and collection. Credentials are never part of cache entries.

```sh
powerreview sync --freshness cached
powerreview sync --freshness prefer-cached --max-age 30
powerreview sync --freshness refresh
powerreview sync --freshness force-refresh
```

`cached` reads workspace state offline. `prefer-cached` permits an observation within the maximum age in seconds. `refresh` is the default for sync and can reuse an overlapping compatible fetch when remote caching is enabled. `force-refresh` always requests a new observation. Inspect `cached`, `observed_at` and `warning`. A cached session hit does not classify a second notification batch; read `replies` for outstanding unread comments. Classification, prior snapshots and acknowledgement watermarks belong to the workspace. Only raw factual observations are reusable. Refresh failures and uncertain mutations are never replayed by the read cache.

## Inspect comments by location

```sh
powerreview comments locations --group-by hunk --details --context 4
powerreview comments locations --group-by overlap --workspaces default,independent
powerreview comments locations --group-by nearby --distance 3 --file src/Order.cs
powerreview comments locations --group-by exact --drafts-only --no-draft-replies
```

`file`, `thread`, `none`, `exact`, `overlap`, `nearby` and `hunk` are derived views. No text comparison or author threshold is involved. Members retain IDs, workspace, status, anchor and author. `--details` includes original values. Replies stay with their thread; `--drafts-only` uses parent references without published bodies. Explicit publication IDs link submitted operations to remote discussions. `--unresolved`, `--published-only`, `--location-id`, `--offset` and `--limit` restrict results. Use the same grouping and filters when looking up an ID. Group membership may change on refresh.

Paths use normalized separators and ordinal case. Left and right positions, historical coordinates and comparisons stay separate. `overlap` requires a shared line across the entire group. `nearby` permits a maximum distance from the common endpoint, not an unbounded chain of neighbors. `hunk` uses complete containment in a Git hunk with three context lines; remaining anchors use recorded ranges. Context is capped at 500 lines per location. A combined view is read-only. To change a draft, select its original workspace and ID. `comment approve`, `unapprove`, `edit` and `delete` accept `--revision` for optimistic concurrency.

## Pin and compare

```sh
powerreview snapshot prepare --expected-source <sha> --expected-target <sha>
powerreview snapshot files --snapshot <id>
powerreview snapshot hunks --snapshot <id> --file src/Order.cs
powerreview snapshot context --snapshot <id> --file src/Order.cs --offset 10 --limit 30
powerreview snapshot discussions --snapshot <id>
powerreview snapshot get --snapshot <id>
powerreview snapshot changes --from <old-id> --snapshot <new-id>
powerreview snapshot track --snapshot <id> --file src/Order.cs --line 14 --end 16 --side right
powerreview snapshot track --draft-id <id>
```

Use an explicit URL or session selector if directory selection is ambiguous. `prepare` uses the current local facts by default; `--freshness` requests a discussion/iteration check. Use `refresh` first to update the PR description and other provider metadata. Each reader can prepare its own snapshot or use a supplied ID in the same workspace. A snapshot lives under `sessions/.snapshots/` and excludes draft bodies, proposals, acknowledgements and progress. Immutable Git data remains referenced by object ID: keep the underlying objects available. Missing objects never fall back to a moving branch. Snapshot files persist independently of the read-cache lifetime.

Tracking returns `unchanged`, `shifted`, `renamed`, `modified`, `deleted`, `ambiguous` or `unavailable`. These describe code positions, not whether feedback has been addressed. Local mapping uses change ranges and checks the anchored text. Azure returns original/current iteration and position metadata where available. `track` only suggests a position. Explicit `reanchor` keeps the previous anchor and resets approval. Legacy drafts with unknown revision information remain unverified.

## Optional work coordination

Manual review and ordinary reads never require a lease. Work coordination is local to one workspace and data directory on one host. For cooperating processes, use one key per independently retryable unit; use separate scopes or keys for independent assessments. An event key can distinguish a new discussion on an unchanged comparison.

```sh
powerreview work acquire --scope team --key unit-17 --owner run-a --minutes 30
powerreview work heartbeat --scope team --key unit-17 --owner run-a --lease-id <id> --revision <comparison>
powerreview work complete --scope team --key unit-17 --owner run-a --lease-id <id> --revision <comparison> --result-stdin
powerreview work evidence --scope team --key unit-17 --revision <comparison>
powerreview work status --scope team --key unit-17 --event-key reply-43
powerreview work history --scope team --key unit-17
powerreview work list --scope team
```

Only `state: acquired` grants a new lease. Persist the returned `identity.revision` and `lease_id`. Use `--revision` consistently; omitted revision selects the current open comparison. Check for `already_claimed`, `already_completed`, `deferred` or `superseded`. `work release` accepts the same ownership fields and `--retry-minutes`. Lease and retry durations are bounded to 1–1440 minutes (zero retry means immediate). Only the live owner and exact lease ID can renew, release or complete. The caller supplies optional opaque JSON via `--result-stdin` and controls all scheduling. Store references to results rather than credentials or prompts. A completed unit and its downstream delivery are different operations. `review next` and the existing profile-based commands continue to support full-review receipts; use `--channel` to select a discovery stream.

For retried local draft creation use `--client-operation-id` or MCP `clientOperationId`. Use the same client/reviewer identity, key and input across retries. This is scoped to the session and workspace. Reusing a key for different input fails; deletion prevents resurrection. Choose a new key for independent work. A batch may supply one batch key or per-item keys. An uncertain remote submission still requires explicit verification and reconciliation.

```sh
powerreview timeline --by-client neovim --kind approved
powerreview timeline --draft-id <id> --since-revision 10
powerreview timeline --by-reviewer reviewer-17 --by-execution run-84 --limit 50
```

Timeline results represent recorded lifecycle actions. Older sessions can lack event history. Deletion is not evidence of rejection, and a receipt does not imply human approval.

## Neovim

- `:PowerReview workspace second` selects a named workspace in its own tab. `:PowerReview workspaces` opens the picker (`<leader>pW`). Open the review there if it hasn't been saved yet.
- `:PowerReview cockpit` or `:PowerReview discussions [grouping] [comma-separated-workspaces]` (`<leader>pG`): Enter inspects original threads and code, `o` opens a diff, `]c`/`[c` move between locations, `]p`/`[p` change page, `/` filters the page, `R` refreshes. Individual drafts support approve, unapprove, edit and delete. `s` previews the submission. Combined views are read-only.
- `:PowerReview timeline [draft-id]` (`<leader>pH`), `:PowerReview snapshot` and `:PowerReview track [draft-id]` expose history, pinning and physical relocation. Set `cli.workspace` or `cli.reviewer_id` for explicit launch defaults.

## Managed review artifacts

`PowerReview.Core.Store.ReviewArtifacts` manages optional temporary resources for any client. The owning workspace has an `artifact-index` beside its session store. Each artifact has its own generated directory under a workspace, resource, iteration/comparison and execution path, an exact ID and an ownership marker. The catalog includes its original directory root, kind, assignment and editable baseline. An `IReviewArtifactStore` adapter connects PowerReviewer to these leases.

Example `powerreview.json` (the directory is optional; the flags below are defaults):

```json
{
  "artifacts": {
    "directory": "D:/Reviews/Artifacts",
    "cleanup_on_close": true,
    "cleanup_on_delete": true,
    "preserve_experiment_sources": true,
    "preserve_modified_playgrounds": true
  }
}
```

Use an absolute directory. A PowerReviewer temp-directory override takes precedence; otherwise retained files default to `artifacts` under the workspace data directory. Submitted feedback, new iterations, closing a diff tab or exiting the editor don't end the session. `powerreview close` and `:PowerReview close` clean managed artifacts by default, independently of Git worktree settings. The review and its run history remain available. `sessions delete`, `sessions clean` and actual session pruning apply `cleanup_on_delete`. Neither closing nor deleting a session erases the separate reviewer report/evidence archive. Turn off `preserve_experiment_sources` to skip exporting a separate copy of generated sources. The original input remains in the private experiment evidence for replay.

```sh
powerreview artifacts list --pr-url <url> --workspace team
powerreview artifacts clean --pr-url <url> --workspace team --dry-run
powerreview artifacts clean --session-id <id> --workspace team
powerreview artifacts list --all --workspace team
powerreview artifacts clean --all --workspace team --id <artifact-id> --discard-modified
```

Cleanup is limited to registered directories in this workspace. `--all` includes retained artifacts even when a session is no longer open. `--dry-run` previews eligible removals. Active writes are deferred until their lease is released. Content changes preserve the whole editable playground by default. Discarding such a copy requires a specific ID. Missing ownership markers, links and I/O failures are reported and preserved. Other directories under the same root are never adopted. For a third-party client, use `ReviewArtifacts.Create`, write only beneath the leased directory, call `Retain()` on success and dispose the lease. Unretained writes are discarded.

## Implementation references

[Git diff ranges and renames](https://git-scm.com/docs/git-diff) · [Azure tracked discussions](https://learn.microsoft.com/en-us/rest/api/azure/devops/git/pull-request-threads/list?view=azure-devops-rest-7.1) · [Azure iteration comparisons](https://learn.microsoft.com/en-us/rest/api/azure/devops/git/pull-request-iteration-changes/get?view=azure-devops-rest-6.0) · [SQLite WAL](https://sqlite.org/wal.html) · [Scheduler and worker recovery](https://learn.microsoft.com/en-us/azure/architecture/patterns/scheduler-agent-supervisor)

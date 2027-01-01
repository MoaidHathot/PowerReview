# PR discovery and automation

Discovery runs in PowerReview.Core. CLI, `serve`, MCP and Neovim share its results. It does not open review sessions, change a checkout, claim work or post feedback. Snapshots, events and review receipts live in `{data_dir}/discovery/inbox.db` (SQLite), outside the session directory. Use the commands below rather than editing that database.

## First scan

```sh
powerreview inbox --org contoso --project Engineering
powerreview discover --org contoso --project Engineering --hint-pr 1842,1845
powerreview inbox --cached
powerreview inbox explain --pr-url https://dev.azure.com/contoso/Engineering/_git/Api/pullrequest/1842
powerreview mentions --unread
powerreview inbox --scope mine --state needs-response --checks
```

`inbox` defaults to **fast**: query creator/reviewer/team IDs and subscribed whole repositories, reconcile tracked IDs, or scan all active PRs when targeting many identities or repositories. Offset pagination advances by the actual row count, including short pages, and detects repeated PR pages. `--refresh deep` also checks discussions and evaluates path and topic rules. `discover`, `mentions`, `watch`, and searches for `mentioned` or `subscribed` default to deep. `--cached` reads the latest saved snapshots without network access. `--preview` evaluates without committing discovery state.

`--mode all` is the default. `reviewer` excludes your own PRs and requires eligibility beyond local history. `authored` only lists your PRs. `health` uses the creator query without inspecting discussions. `--scope` filters results: `all`, `mine`, `assigned`, `required`, `team`, `personal`, `mentioned`, `subscribed`, `rereview`, `recent`, `replies`. `--sort` accepts `attention`, `activity`, `created`, `reviewed` or `repository`. Optional `--expected-user` and profile `expected_user` each check the authenticated identity ID or account name.

## Configuration

Merge these sections into the file located by `powerreview config --path-only`. Cloud names and configured HTTPS Server collection URLs are accepted. Scope discovery by listing projects in the corresponding profile. Git mappings are separate from subscriptions, so PRs can be found without a clone.

In [Studio → Preferences → Inbox repositories](../studio/README.md#choosing-inbox-repositories), **All active PRs** adds a repository subscription with `scope: "all"` to this file. **No subscription** removes it. The adjacent **Inbox filter** applies only to that Studio workspace. Use the file for custom scopes, branch limits and draft settings.

```json
{
  "providers": { "azdo": { "profiles": [
    { "organization": "contoso", "projects": ["Engineering"], "expected_user": "me@example.org" }
  ] } },
  "discovery": {
    "query_strategy": "auto",
    "concurrency": 6,
    "mention_sweep_page_size": 40,
    "include_drafts": true,
    "stale_reviewer_hours": 24,
    "stale_draft_hours": 168,
    "review_profiles": { "full": ["correctness", "performance"] },
    "repositories": [
      { "organization": "contoso", "project": "Engineering", "repository": "Api", "scope": "all" },
      { "organization": "contoso", "project": "Engineering", "repository": "Sdk", "scope": "personal" },
      {
        "organization": "contoso", "project": "Engineering", "repository": "Shared",
        "scope": "paths_or_topics", "include_drafts": false, "target_branches": ["main", "release/**"],
        "paths": ["/Hosting/", "**/Contracts/*.cs"], "exclude_paths": ["**/generated/**"],
        "topics": ["incident publisher", {
          "name": "Hosting", "keywords": ["ServiceHost", "HostingConfiguration"],
          "match": ["title", "description", "paths", "changed_lines"], "file_types": ["*.cs", "*.md", "*.yaml"]
        }]
      }
    ]
  },
  "git": {
    "search_roots": ["D:/work"], "review_clone_root": "D:/reviews",
    "prefer_dedicated_clones": true, "auto_prepare_review_clone": false
  }
}
```

* `query_strategy` controls retrieval. `auto` defaults to targeted reads and uses a bounded size probe before choosing a wide scan. `targeted` always uses identity and repository queries. `project` explicitly enumerates all active PRs for reviewer discovery. For large projects use `targeted` and restrict the teams and projects of interest.
* `all` includes every non-authored active PR in the repository. `personal` admits direct requests and verified mentions, excluding blanket team matches. `team` includes team assignments in addition to direct signals. `required` restricts assignments to required reviewers. `disabled` or `enabled: false` excludes the repository. `--no-teams` suppresses team discovery. Authorship takes precedence over reviewer routing.
* `paths`, `topics` and `paths_or_topics` add matches beyond assignments. Matching uses cumulative changes against the merge base and considers both sides of renames. Literal directories respect boundaries. `*` matches within a path component and `**` can cross directories. Exclusions affect file evidence, not a direct assignment or the PR title. Plain topics search titles, full descriptions, paths and added/removed lines in documentation formats. Structured topics can opt into source files. `incident publisher` matches `IncidentPublisher`; `hosting` does not match `ghosting`. Git is needed to compare blobs, but a checkout is not. Content matches are cached by source/target, metadata and policy.
* The `reasons` list remains compatible with short labels. `evidence` records identity matches, paths, topics, sides, line numbers and discussion IDs. A deep scan checks explicitly named repositories and a rotating page of other active PRs (0–100 per scan). Verified outside mentions stay tracked. This is eventual discovery; one scan is not exhaustive. Mail integrations can supply **IDs only** via `--hint-pr`; the engine checks project membership and verifies Azure identity markup. Display names, deleted comments, system messages and self mentions do not qualify.
* `--checks` fetches current policy/build summaries for matching PRs. Otherwise these are cached. Authored states include `draft`, `draft-stale`, `needs-response`, `blocked`, `waiting-reviewers`, `merge-conflict`, `merge-failed`, `policy-blocked`, `failing-build`, `approvals-complete`, `ready`, `in-progress`. Only required reviewers satisfy required approvals. `ready` requires verified checks for the revision. `last_changed_at` tracks observed activity rather than relying only on creation time. Check `warnings`, `pending`, `stale`, `activity_checked_at` and `checks_at` for partial or older information.

## Adaptive refresh

`--refresh adaptive` performs deep listing and verifies new PRs, changed metadata, hints, retries and the rotating sweep page immediately. Independent list queries overlap up to `discovery.concurrency`; each individual pagination chain stays ordered. Previously checked discussions, including negative mention checks, are revisited by deadline. Changes to comments require no new commit. Full description and content subscription matching remains independent of discussion refresh.

Set `discovery.adaptive_refresh: true` to use this policy by default for `watch` and `discover`. Override with `--refresh deep` to check all current candidates. The `discovery` settings `active_minutes` (5), `reviewed_minutes` (15), `subscription_minutes` (30), and `inactive_draft_minutes` (90) specify minimum intervals. `activity_budget` (40 per project per pass) limits only periodic checks, oldest due first. Actual detection time also depends on scan frequency and queue depth. `reused_activity` counts reused observations and `budget_deferred` counts overdue checks. Check `activity_checked_at` for each result. Transport failures are separate `pending_ids` and are retried on the next deep or adaptive scan.

An interactive client can read `inbox --cached` immediately and update the same view when a refresh completes. Neovim does this by default (`inbox.cache_first`); `:PowerReview inbox cached` stays offline.

## Incremental clients

```sh
powerreview discover --since 0
powerreview discover --refresh adaptive
powerreview watch --interval 900 --since 123
powerreview events --unacknowledged --since 123
powerreview events --ack 124
```

`events` uses exclusive increasing IDs. Advance to the returned `cursor` only after handling the batch. `watch` emits one JSON object per line; `--once` stops after one scan. Use repeated `discover` calls from `serve`. `--cursor-stdin` accepts `{"cursor":123,"hints":[1842]}`. Hints need a deep or adaptive scan with explicit `--org` and `--project`. Trusted clients may also pass a request-local `discovery` configuration with a separate `--channel` and explicit project. Modes other than `all` have separate streams, e.g. `--channel orchestra:reviewer` when reading `events`. Keep the same channel and project filters when resuming. Scope/search/state filter items; events describe the project stream.

Tokens separate code revisions, conversations, assignments, health and local availability. `event_token` stays stable across vote-only and checkout-only changes. `change_token` also responds to checkout availability. The same mention will not be reannounced on unchanged polls. Acknowledge a mention's `event_id` via `events --ack`; session `ack` continues to operate independently on discussion replies. No mailbox content is stored.

An existing single-project reviewer watcher can include `"sweep":{"before":"2026-06-01T01:00:00Z","skip":40}` in its stdin request to seed a fresh cache. After the first saved snapshot the engine uses its own position. The response includes the current `sweep` when active, and `pending_ids` for retries. A preview never advances the stored position.

## Checkouts

```sh
powerreview repos list
powerreview repos validate
powerreview repos prepare --pr-url <url>
powerreview open --pr-url <url> --discover-repo --expected-source <sha> --expected-target <sha>
```

`repos list`, `discover`, `doctor` and `validate` inspect configured roots and explicit `git.repositories` mappings. Validation exits 1 for wrong/missing mappings and ambiguous choices. Linked worktrees and reparse points are skipped. Verified `*-worktrees` clones and clones under `review_clone_root` are preferred. A unique development clone can be used for `prepare` with `--reference-if-able --dissociate`; publishing the prepared directory happens after origin verification. Automatic preparation is opt-in during open. Recheck the source and target when starting work from an earlier discovery result.

## Coordinating reviewers

```sh
powerreview review next --profile full --owner worker-1 --limit 3
powerreview review claim --pr-url <url> --commit <sha> --profile full --owner worker-1
powerreview review heartbeat --pr-url <url> --commit <sha> --profile full --owner worker-1 --lease-id <id>
powerreview review complete --pr-url <url> --commit <sha> --profile full --owner worker-1 --lease-id <id> < result.json
powerreview review evidence --pr-url <url> --commit <sha> --profile full
powerreview review release --pr-url <url> --commit <sha> --profile full --owner worker-1 --lease-id <id> --retry-minutes 30
```

Use `next` to reserve a bounded batch from the default discovery snapshot, **or** `claim` for a single revision. Batch selection counts active leases against capacity, favors untried work, and skips stale or unavailable checkouts. The default lease lasts 60 minutes. `release` is for abandoned or failed work. Only the lease owner and lease ID can renew, release or complete. A successful `complete` records an exact-revision receipt, separate from human reviewed marks. It reads JSON on stdin, for example:

```json
{"files_reviewed":2,"files_total":2,"outputs":[
  {"name":"correctness","status":"completed","summary":"Checked both files","findings":1},
  {"name":"performance","status":"completed","summary":"No regression found"}
]}
```

In Neovim use `:PowerReview inbox deep`, `:PowerReview inbox cached`, `:PowerReview mentions unread`, `:PowerReview events` and `:PowerReview repos`. In the inbox, press `i` for evidence, `D` for deep refresh and `C` for cache. In mentions, Enter opens the discussion and `a` acknowledges the event. `inbox.refresh`, `state`, `checks`, `org`, `project`, `sort`, `scope` and `refresh_seconds` configure the client.

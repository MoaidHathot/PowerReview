# PowerReviewer implementation plan and research notes

PowerReview is the shared review platform. PowerReview.Harness is the .NET SDK for
building reviewers of versioned subjects. PowerReviewer is the first-party reviewer,
with an independently installable host and a PR module that uses PowerReview.

## Evidence before implementation

Baseline: `c339269`, Windows x64, net10.0. `dotnet test cli/PowerReview.slnx -c Release`
passed 383 tests. `tests/client_contract.py` passed (CLI, RPC and 62 MCP tools);
`tests/nvim/run.lua` passed 18 tests. These are regression baselines, not measurements
of model quality.

* The [OpenCode SDK](https://opencode.ai/docs/build/sdk/) and
  [agent model](https://opencode.ai/docs/agents/) separate client, execution and
  delegation. The [runner](https://github.com/anomalyco/opencode/blob/v2.6.7/packages/core/src/session/runner/step.ts#L22-L36),
  [inbox](https://github.com/anomalyco/opencode/blob/v2.6.7/packages/core/src/session/inbox.ts#L166-L226)
  and [scoped hooks](https://github.com/anomalyco/opencode/blob/v2.6.7/packages/core/src/plugin/hooks.ts#L75-L108)
  informed typed outcomes, stable operation identities and ordered .NET steps.
  A review checkpoint needs exact evidence even after an agent context is compacted.
* A scratch .NET 10 client using [Copilot SDK](https://github.com/github/copilot-sdk/tree/main/dotnet)
  2.0.12 and installed Copilot 1.0.125 over spawned stdio returned `pong`. Empty
  mode rejected a missing base directory. With an isolated directory and only an
  application lookup tool, `auto` called it once and identified a seconds vs
  milliseconds contract mismatch in a synthetic order expiry fixture. Use fresh
  scoped sessions and application tools; keep the model loop in the runtime.
* `git diff --name-only HEAD~10 HEAD` at the baseline included 14 C# files across
  six directories. Directory grouping separated both changed tests from production.
  Ranking other files by the sum of inverse document frequencies of shared PascalCase
  identifiers in their patches put `CommentLocations.cs` first for `LocationTests.cs`
  and `ReviewService.cs` first for `ReviewServiceTests.cs`. This tiny sample motivates
  hints for an agent planner, overlapping slices and a separate whole-change pass.
  It does not establish recall. Keep explicit coverage and test omitted work.
* A real NuGet archive (`Microsoft.Copilot.SDK` 2.0.12) had 13 entries, zero `.cs`
  files and two DLLs. ILSpy's `CSharpDecompiler` recovered `CopilotClientMode`.
  Supply [version-specific NuGet](https://learn.microsoft.com/nuget/api/package-base-address-resource)
  and source inspection as evidence providers, distinct from running experiments.
* Instrumenting `Enumerable.Range(0,10000)` gave 1 vs 10,000 predicate calls for
  `Any` vs `Count > 0` with a first-element match; 10,000 each for a last-element
  match and for no match. The booleans agreed in all cases. This supports a claim
  about evaluations under specific inputs, not a latency multiplier.
* [PowerReview snapshot and work contracts](independent-reviews.md) already support
  independent opinions, immutable reads and optional host-local receipts. Existing
  draft creation checks the source commit only. Delivery needs the whole comparison
  and attribution, including a verdict when there are no drafts. Azure Repos
  [suggestions](https://learn.microsoft.com/azure/devops/repos/git/review-pull-requests#suggest-changes-in-comments)
  replace a range on the new side, so render only validated, applicable edits.

## Milestones and gates

1. Provide atomic, idempotent, comparison-bound assessments and AI draft delivery
   in PowerReview. Test target-only changes, concurrent reviews and retries.
2. Build the independent SDK: pluggable modules, strategies, runtimes, tools,
   budgets, evidence, checkpoints, cancellation, events and replay. Verify with
   a non-PR subject and deterministic adapters.
3. Add PR and article inputs, pinned contextual retrieval, package inspection,
   configurable MCP sources, optional disposable experiments and an editable
   playground. Check real Git tree snapshots and isolated fixtures.
4. Implement PowerReviewer's planning, independent whole and slice investigations,
   reconciliation, verification, editorial and rendering pipeline. Test coverage,
   duplicate handling, disproof, private information and stale delivery.
5. Wire Copilot, configuration, CLI, client protocol and MCP. Exercise with a
   repeatable controlled runtime and a live synthetic review. Validate packaging.
6. Integrate the Neovim workbench, document workflows and automate the cross-client
   checks. Review the resulting end-to-end behavior against the baselines.

At each gate inspect the change set, run the relevant checks, correct discrepancies
and commit the working increment. Keep quality comparisons independent: on the same
comparison withhold peer feedback until reconciliation, then judge unique actionable
findings, known misses, unsupported claims, duplicates, cost, coverage and duration.

## Implementation results

These are individual fixture runs on Windows, not a model leaderboard. The live
checks used the installed Copilot runtime and `auto`; repeat runs may differ.

| Check | Observed result |
|---|---|
| Two changed C# files: producer emits Unix seconds, consumer compares milliseconds | Both parts reviewed. Four independent observations, one confirmed issue, one local AI draft. Seven assignments, 27 tool calls, 55.1 seconds. |
| Article containing contradictory 100-item limits | Two observations reconciled to one verified finding. Four assignments, 30.0 seconds. |
| Consistent 100-item limit, installed tool | One part reviewed, no findings, two assignments, 14.4 seconds. |
| Deterministic process reviewer repeated on the same local comparison | Second assessment retained the issue, zero additional drafts. |
| `powerreviewer plan --base c339269 --head 3f10735` | All 97 parts assigned across 22 preliminary slices; no unavailable parts. No model call. |
| Real .NET trial, same first-element match as the initial probe | Both builds ran in fresh project copies, returned true and measured 10,000 vs one predicate call. The original source was preserved. |

The first live PR run exhausted the tool-turn limit. The small-input planner now
uses the supplied map directly and the adapter surfaces exhaustion as a review
limit. The first local .NET trial exposed Windows NuGet's platform discovery
requirements. The runner now retains discovery variables while redirecting
per-user state into the trial. The first package-consumer restore required
mapping the local feed for `PowerReview*` on this machine. A separate .NET 10
consumer then restored the packed modules, built and ran an embedded plan.

Validation included 384 platform tests, 10 harness tests, the existing CLI/RPC/62-tool
MCP contract, the new cross-process reviewer contract, and 18 headless Neovim tests
with a real editable playground. The NuGet download fixture serves an actual
managed assembly over a controlled HTTP handler. Hosted Azure writes, corporate
accounts, Docker/Podman execution and comparative accuracy on production PRs were
not exercised. See [PowerReviewer](../harness/README.md) for repeatable commands.

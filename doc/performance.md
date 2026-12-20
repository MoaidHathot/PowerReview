# PowerReview performance

## Reproduce locally

Requires Python 3.10+, Git and .NET 10. The harness creates a disposable repository and isolated config/data directories. It uses no remote provider or real review sessions.

```sh
dotnet build cli/PowerReview.slnx -c Release
python benchmarks/bench.py --cli cli/src/PowerReview.Cli/bin/Release/net10.0/PowerReview.Cli.dll --soak 200 --json results.json
```

For a previous release, pass its `powerreview` executable as `--cli`. Add `--legacy` to force the original `execute` transport on a newer build. For the headless client benchmark set `POWERREVIEW_TEST_NUI` to a nui.nvim checkout and add `--nvim`. On pushes to main the .NET workflow archives comparable JSON from Linux and Windows runners. Compare like hosts and workloads; there are no timing gates on shared runners.

Each RPC workload starts a separate server. The harness excludes four warmups, times writing the request through reading the entire response, and validates the reply outside the timed region. CPU and peak resident memory are measured on the server process only on Windows and Linux. CPU is mean process time per request, subject to OS timer granularity. Peak RSS includes warmup, runtime and native memory. The Git workloads use a 4,001-line file; the large review has 1,000 files, 1,000 threads and 500 drafts. `patch 1000` means a session update after one draft, not a Git patch.

Compare two runs with `python benchmarks/compare.py results.json --baseline previous.json`. Main CI also compares each OS with its previous successful benchmark artifact. The summary flags median increases over 25% and 0.5 ms, or RSS increases over 25% and 16 MiB. Treat these as leads to investigate on comparable hardware.

## 0.28 development measurements

On the Windows development host, projecting a single draft update from the authoritative file reduced the 1,000-file patch median from 13.39 to 8.12 ms and peak RSS from 67.4 to 53.4 MiB (24 requests after warmup). Full session reads in the latter run took 11.63 ms median. Timing varies with filesystem and host load. The client contract separately verifies a warm patch across two independent processes, with Git removed from the second process's PATH. Discussion coalescing tests use a controlled provider and separate stores.

## 0.22.0 measurements

Windows 11, Core i9-14900KF, .NET 10. Same Python harness, 0.21.0 installed CLI (`execute`) vs 0.22.0 Release build (`execute_json`). Median warm round trips, 20 measurements except 12 draft groups and 200 requests for the large brief, unchanged check and full snapshot. Launch and network time are excluded.

| Workload | 0.21.0 | 0.22.0 |
|---|---:|---:|
| List 126 sessions | 35.04 ms | 2.17 ms |
| Status by full session ID | 50.85 ms | 0.52 ms |
| Status from current directory | 94.70 ms | 2.27 ms |
| Two Git sides, repeated | 193.97 ms | 1.96 ms |
| 21-line Git context | 189.30 ms | 1.65 ms |
| 20 individual drafts | 227.63 ms | 101.01 ms |
| 20 drafts in one batch | 17.42 ms | 4.98 ms |
| Large review brief | 5.92 ms | 0.41 ms |
| Unchanged large session | 5.36 ms | 0.30 ms |
| Large unreviewed list | 27.38 ms | 11.46 ms |
| Full large session | 19.24 ms | 8.29 ms |

Full-session CPU fell from 22.66 to 10.23 ms/request, peak working set from 236 to 83 MiB and wire size from 1,570 to 737 KiB. A one-draft update transferred 2.2 KiB. Patches primarily save bandwidth and client-side work: reconstructing a patch still reads the authoritative session on the server. Use briefs for repeated status reads.

In headless Neovim 0.13, a warm 30-file load took 1.28 ms. Refreshing a 1,000-file Nui panel took 3.17 ms, or 4.33 ms including a new index. The previous panel measured 370 ms on a comparable synthetic fixture. Files and Sessions regression tests check row count, expansion, selection and action targets. The first service request still pays startup cost.

In a separate read-only Azure DevOps test, an adaptive scan between two full scans returned the same 43 reviewer PRs. The adaptive pass took 7.89 s (60 HTTP requests, 37 thread reads); the following full pass took 11.79 s (160 requests, 137 thread reads). Neither produced new events, warnings or pending work. Cached reads took 13.82 ms median over 60 samples. Network latency, authentication, subscription mix and sweep contents vary. See [adaptive refresh](discovery.md#adaptive-refresh) for freshness tradeoffs.

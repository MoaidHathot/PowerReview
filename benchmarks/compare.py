"""Compare equivalent benchmark workloads. Report deltas without noisy wall-time gates."""

import argparse
import json
import os
from pathlib import Path
import subprocess
import tempfile


def previous_artifact(name):
    repo = os.environ["GITHUB_REPOSITORY"]
    result = subprocess.check_output([
        "gh", "run", "list", "--repo", repo, "--workflow", "dotnet.yml", "--branch", "main",
        "--status", "success", "--event", "push", "--limit", "1", "--json", "databaseId",
    ], timeout=30)
    runs = json.loads(result)
    if not runs:
        return None
    with tempfile.TemporaryDirectory() as directory:
        subprocess.run(["gh", "run", "download", str(runs[0]["databaseId"]), "--repo", repo,
                        "--name", name, "--dir", directory], check=True, timeout=60)
        return json.loads(Path(directory, "performance.json").read_text())


def report(previous, current):
    if not previous:
        return "No prior benchmark for this runner."
    if previous["method"] != current["method"]:
        return "RPC transport changed. Compare results separately."
    lines = ["### PowerReview: warm workloads", "",
             "Workload | Previous median | Current median | Change | P95 | Peak RSS | Note",
             "---|---:|---:|---:|---:|---:|---"]
    for name, new in current["metrics"].items():
        old = previous["metrics"].get(name)
        if not old or not old["p50_ms"]:
            continue
        a, b = old["p50_ms"], new["p50_ms"]
        notes = []
        if b > a * 1.25 and b - a > 0.5:
            notes.append("check latency")
        peak = new.get("peak_mib")
        if peak and old.get("peak_mib") and peak > old["peak_mib"] * 1.25 and peak - old["peak_mib"] > 16:
            notes.append("check memory")
        rss = f"{peak:.1f} MiB" if peak else "—"
        lines.append(f"{name} | {a:.2f} ms | {b:.2f} ms | {b / a - 1:+.0%} | {new['p95_ms']:.2f} ms | {rss} | {', '.join(notes)}")
    return "\n".join(lines)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("current", type=Path)
    source = parser.add_mutually_exclusive_group(required=True)
    source.add_argument("--baseline", type=Path)
    source.add_argument("--previous-artifact")
    args = parser.parse_args()
    try:
        baseline = json.loads(args.baseline.read_text()) if args.baseline else previous_artifact(args.previous_artifact)
    except (subprocess.SubprocessError, OSError) as failure:
        if args.baseline:
            raise
        print(f"Previous artifact unavailable: {failure}")
        baseline = None
    output = report(baseline, json.loads(args.current.read_text()))
    print(output)
    if os.getenv("GITHUB_STEP_SUMMARY"):
        with open(os.environ["GITHUB_STEP_SUMMARY"], "a", encoding="utf-8") as target:
            print(output, file=target)

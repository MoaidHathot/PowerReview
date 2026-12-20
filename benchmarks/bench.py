"""Reproducible, network-free PowerReview workloads. Python 3.10+, Git and the CLI."""

import argparse
import json
import math
import os
from pathlib import Path
import shutil
import statistics
import subprocess
import tempfile
import time


def counters(proc):
    """Server CPU milliseconds and peak RSS in MiB (not child Git or client)."""
    if os.name == "nt":
        import ctypes as c
        from ctypes import wintypes as w

        class Memory(c.Structure):
            _fields_ = [("size", w.DWORD), ("faults", w.DWORD), ("peak", c.c_size_t), ("rest", c.c_size_t * 7)]

        handle = w.HANDLE(int(proc._handle))
        mem = Memory()
        times = [c.c_ulonglong() for _ in range(4)]
        if not c.windll.kernel32.GetProcessTimes(handle, *map(c.byref, times)):
            raise c.WinError()
        if not c.windll.psapi.GetProcessMemoryInfo(handle, c.byref(mem), c.sizeof(mem)):
            raise c.WinError()
        return (times[2].value + times[3].value) / 10000, mem.peak / 1048576
    folder = Path("/proc", str(proc.pid))
    if (folder / "stat").exists():
        ticks = (folder / "stat").read_text().rsplit(")", 1)[1].split()
        peak = next(row.split()[1] for row in (folder / "status").read_text().splitlines() if row.startswith("VmHWM:"))
        return sum(map(int, ticks[11:13])) * 1000 / os.sysconf("SC_CLK_TCK"), int(peak) / 1024
    return None, None


def fixture(basis, path, files=30, threads=32, drafts=16, other=0):
    s = basis.copy()
    if other:
        s.pop("local_review", None)
        s.update(id=f"azdo_fixture_demo_repo_{other}", git=dict(repo_path=str(path / f"other{other}")),
                 provider=dict(type="AzDo", organization="fixture", project="demo", repository="repo"),
                 pull_request=dict(s["pull_request"], id=other,
                                   url=f"https://dev.azure.com/fixture/demo/_git/repo/pullrequest/{other}"))
    paths = [f"src/Area{f % 10:02d}/file{f:05d}.cs" for f in range(files)]
    paths[0] = "src/Entry.cs"
    now = s["updated_at"]
    s["files"] = [dict(path=p, change_type="Edit", object_id=f"{i:040x}") for i, p in enumerate(paths)]
    s["review"] = dict(reviewed_files=paths[:files * 7 // 10], changed_since_review=[], reviewed_iteration_id=1,
                       reviewed_source_commit=s["iteration"]["source_commit"], checkpoints={}, agent_checkpoints={},
                       iterations=[s["iteration"]])
    s["draft_operations"] = {f"draft-{k}": dict(author="Ai", operation_type="Comment", status="Draft",
                             body="Consider adding a focused regression test for this case.", file_path=paths[k % files],
                             line_start=k % 14 + 1, created_at=now, updated_at=now) for k in range(drafts)}
    s["threads"] = dict(snapshot_initialized=True, items=[dict(id=k + 1, file_path=paths[k % files],
        line_start=k % 14 + 1, status="Active", comments=[dict(id=1, thread_id=k + 1, author=dict(name="Test User", id="author"),
        body="Review fixture: " + "This branch should be covered. " * 4, created_at=now, updated_at=now)]) for k in range(threads)])
    (path / (s["id"] + ".json")).write_bytes(json.dumps(s, indent=2).encode())


def run(root, opts):
    repo = root / "sample repository"
    (repo / "src").mkdir(parents=True)
    files = root / "PowerReview" / "sessions"
    env = dict(os.environ, XDG_DATA_HOME=str(root), XDG_CONFIG_HOME=str(root), GIT_TERMINAL_PROMPT="0")
    tool = ["dotnet", str(Path(opts.cli).resolve())] if opts.cli.endswith(".dll") else [shutil.which(opts.cli) or opts.cli]

    def command(*args):
        return subprocess.run(args, cwd=repo, env=env, capture_output=True, timeout=60, check=True).stdout

    command("git", "init", "-b", "main")
    command("git", "config", "core.autocrlf", "false")
    for label in ["before", "after"]:
        text = "// " + label + "\n" + "".join(f"public class A{i} {{ }}\n" for i in range(4000))
        (repo / "src" / "Entry.cs").write_bytes(text.encode())
        command("git", "add", ".")
        command("git", "-c", "user.name=Fixture", "-c", "user.email=test@example.test", "commit", "-m", label)
    contract = json.loads(command(*tool, "contract"))
    modern = "execute_json" in contract.get("rpc_methods", [])
    method = "execute_json" if modern and not opts.legacy else "execute"
    session = json.loads(command(*tool, "open", "--commit", "HEAD"))["session"]
    url = session["pull_request"]["url"]
    ref = ["--pr-url", url]
    metrics = {}
    print("PowerReview", command(*tool, "--version").decode().strip(), method, flush=True)
    print("warm RPC                   n    p50 ms    p95 ms    CPU ms  peak MiB  wire KiB")

    def bench(name, args, count=None, setup=None, body=None, repeat=1):
        count = count or opts.n
        req = dict(jsonrpc="2.0", method=method, id=1, params=dict(args=args, stdin=body))
        payload = json.dumps(req).encode() + b"\n"
        elapsed, sizes = [], []
        with subprocess.Popen([*tool, "serve"], cwd=repo, env=env, stdin=subprocess.PIPE, stdout=subprocess.PIPE) as p:
            try:
                for i in range(-4, count):
                    if setup:
                        setup()
                    if i == 0:
                        cpu_start, _ = counters(p)
                    duration, size = 0, 0
                    for _ in range(repeat):
                        start = time.perf_counter()
                        p.stdin.write(payload)
                        p.stdin.flush()
                        line = p.stdout.readline()
                        duration += (time.perf_counter() - start) * 1000
                        size += len(line)
                        result = json.loads(line)["result"]
                        assert result["code"] == 0, result.get("stderr")
                    if i >= 0:
                        elapsed.append(duration)
                        sizes.append(size / 1024)
                cpu_end, peak = counters(p)
            finally:
                p.stdin.close()
                p.wait(timeout=20)
        cpu = None if cpu_end is None else (cpu_end - cpu_start) / count
        row = dict(p50_ms=statistics.median(elapsed), p95_ms=sorted(elapsed)[math.ceil(.95 * count) - 1],
                   cpu_ms=cpu, peak_mib=peak, wire_kib=statistics.mean(sizes))
        metrics[name] = row
        print(f"{name:24} {count:3}", " ".join(f"{v:9.3f}" if v is not None else "        -" for v in row.values()), flush=True)
        return result.get("data") if method == "execute_json" else json.loads(result["stdout"])

    for i in range(126):
        fixture(session, files, other=i)
    assert len(bench("sessions list 126", ["sessions", "list"])) == 126
    for label, selector in [("url", ref), ("id", ["--session", session["id"]]), ("implicit", [])]:
        assert bench("status " + label, ["status", *selector])["id"] == session["id"]
    assert bench("sides", ["diff", "src/Entry.cs", "--format", "sides", *ref])["right"]["text"] == text
    assert len(bench("context", ["context", "--file", "src/Entry.cs", "--line", "502", *ref])["lines"]) == 21
    assert len(bench("session 30", ["session", *ref])["files"]) == 30
    for size in (1, 20):
        body = json.dumps([dict(file_path="src/Entry.cs", line_start=3, body=f"Finding {i}") for i in range(size)])
        bench(f"20 drafts batch={size}", ["draft-batch", *ref], min(opts.n, 12), lambda: fixture(session, files), body, 20 // size)
    fixture(session, files)
    if opts.nvim:
        env.update(PR_ROOT=str(Path(__file__).resolve().parents[1]), PR_TOOL=json.dumps(tool), PR_URL=url,
                   PR_STRUCTURED="1" if method == "execute_json" else "0")
        subprocess.run(["nvim", "--headless", "-u", "NONE", "-i", "NONE", "-l", str(Path(__file__).resolve().with_name("ui.lua"))],
                       cwd=repo, env=env, timeout=90, check=True)
    fixture(session, files, 1000, 1000, 500)
    for name, args in [("brief", ["status"]), ("unchanged", ["session", "--if-modified-since", session["updated_at"]]),
                       ("unreviewed", ["unreviewed"]), ("session", ["session"])]:
        bench(name + " 1000", [*args, *ref], opts.soak if name != "unreviewed" else opts.n)
    if modern:
        command(*tool, "comment", "create", *ref, "--file", "src/Entry.cs", "--body", "One finding")
        assert len(bench("patch 1000", ["session", *ref, "--since-revision", str(session["revision"])])["changes"]["upsert"]) == 1
    if opts.json:
        Path(opts.json).write_text(json.dumps(dict(version=contract["version"], method=method, metrics=metrics), indent=2) + "\n")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--cli", default="powerreview", help="PowerReview executable or built CLI DLL")
    parser.add_argument("--legacy", action="store_true", help="Force the original stdout wrapper")
    parser.add_argument("--nvim", action="store_true", help="Also run the headless UI benchmark (set POWERREVIEW_TEST_NUI)")
    parser.add_argument("-n", type=int, default=20)
    parser.add_argument("--soak", type=int, help="Override number of large snapshot/brief requests, e.g. 200")
    parser.add_argument("--json", help="Save results for comparisons between releases")
    with tempfile.TemporaryDirectory(prefix="powerreview-bench-") as directory:
        run(Path(directory), parser.parse_args())

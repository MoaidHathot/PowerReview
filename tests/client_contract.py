"""Smoke-test the packaged client protocols against a disposable local repository."""

import json
import os
from pathlib import Path
import re
import subprocess
import sys
import tempfile


def check_skill_reference(specs):
    """A wrong required argument in either direction breaks the agent handoff."""
    reference = Path(__file__).resolve().parents[1] / "skills/reviewing-prs/references/TOOLS.md"
    signatures = re.findall(r"^\| `([a-z0-9_]+)\(([^)]*)\)` \|", reference.read_text(encoding="utf-8"), re.M)
    documented = {}
    for name, args in signatures:
        assert name not in documented, f"Two signatures for {name}"
        documented[name] = sorted(args.split(", ")) if args else []
    expected = {}
    for tool in specs:
        schema = tool["inputSchema"]
        required = schema.get("required", [])
        expected[tool["name"]] = sorted(key if key in required else key + "?" for key in schema.get("properties", {}))
    differences = {k: (expected.get(k), documented.get(k)) for k in expected.keys() | documented.keys()
                   if expected.get(k) != documented.get(k)}
    assert not differences, f"Update {reference.name} (tools/list vs documented): {differences}"


def main():
    tool = ["dotnet", str(Path(sys.argv[1]).resolve())]
    with tempfile.TemporaryDirectory() as tmp:
        repo = Path(tmp, "sample repo")
        repo.mkdir()
        env = dict(os.environ, XDG_CONFIG_HOME=tmp, XDG_DATA_HOME=tmp)

        def run(args, check=True):
            return subprocess.run(args, cwd=repo, env=env, capture_output=True, encoding="utf-8",
                                  timeout=30, check=check)

        def cli(*args):
            return json.loads(run(tool + list(args)).stdout)

        def git(*args):
            run(["git", *args])

        def process(mode, *extra):
            return subprocess.Popen(tool + [mode, *extra], cwd=repo, env=env, stdin=subprocess.PIPE,
                                    stdout=subprocess.PIPE, encoding="utf-8")

        def rpc(proc, number, method, **params):
            request = dict(jsonrpc="2.0", method=method, params=params)
            if number is not None:
                request["id"] = number
            proc.stdin.write(json.dumps(request) + "\n")
            proc.stdin.flush()
            if number is not None:
                reply = json.loads(proc.stdout.readline())
                assert reply.get("id") == number and "error" not in reply, reply
                return reply["result"]

        git("init", "-b", "main")
        git("config", "user.name", "Test Reviewer")
        git("config", "user.email", "review@example.test")
        path = repo / "example file.txt"
        path.write_text("first\n", encoding="utf-8")
        git("add", ".")
        git("commit", "-m", "base")
        git("checkout", "-b", "feature")
        path.write_text("  reviewed\n", encoding="utf-8")
        git("commit", "-am", "feature")
        path.write_text("different working copy\n", encoding="utf-8")
        contract = cli("contract")
        assert contract["protocol_version"] == 1 and "session" in contract["schemas"]
        assert "session_update" in contract["schemas"] and "execute_json" in contract["rpc_methods"]
        assert {"inbox", "discovery_event", "review_claim", "review_evidence"} <= contract["schemas"].keys()
        assert cli("watch", "--once", "--cached")["items"] == []
        s = cli("open", "--base", "main", "--head", "feature")["session"]
        assert s["version"] == contract["session_version"]
        url = s["pull_request"]["url"]
        secondary = cli("open", "--base", "main", "--head", "feature", "--workspace", "Second")["session"]
        assert secondary["id"] == s["id"] and secondary["workspace"] == "second"
        assert cli("workspaces")["workspaces"] == ["default", "second"]
        assert run(tool + ["sessions", "list", "--workspace", "../invalid"], False).returncode != 0
        assert run(tool + ["sessions", "delete", "--session-id", "../unsafe"], False).returncode != 0
        with process("mcp", "--workspace", "second", "--reviewer-id", "independent") as second:
            try:
                rpc(second, 1, "initialize", protocolVersion="2025-06-18", capabilities={}, clientInfo={"name":"test", "version":"1"})
                rpc(second, None, "notifications/initialized")
                response = rpc(second, 2, "tools/call", name="create_draft_batch", arguments={"prUrl":url,
                              "comments":[{"filePath":path.name, "body":"Isolated", "lineStart":1}]})
                assert not response.get("isError"), response
            finally:
                second.stdin.close()
                second.wait(timeout=10)
        assert not cli("drafts")
        drafts = cli("drafts", "--workspace=second")
        assert len(drafts) == 1 and next(iter(drafts.values()))["origin"]["reviewer_id"] == "independent"
        entry = cli("timeline", "--workspace", "second", "--by-reviewer", "independent")["items"][0]
        assert entry["origin"]["client_id"] == "mcp" and entry["actor_type"] == "ai" and entry["workspace"] == "second"
        assert cli("read-file", "--file", path.name)["content"] == "  reviewed"
        assert not cli("status")["capabilities"]["remote"]
        assert "+  reviewed" in cli("diff", path.name)["diff"]
        # A separate process can use the immutable patch even without a Git executable.
        import shutil
        isolated = dict(env, PATH=str(repo))
        cached = subprocess.run([shutil.which("dotnet"), tool[1], "diff", path.name], cwd=repo, env=isolated,
                                capture_output=True, encoding="utf-8", check=True, timeout=30)
        assert "+  reviewed" in json.loads(cached.stdout)["diff"]
        assert cli("sync", "--freshness", "cached")["cached"]
        snap = cli("snapshot", "prepare")["id"]
        unit = ["--scope", "private-consumer", "--key", "unit"]
        acquired = cli("work", "acquire", *unit, "--owner", "one")
        assert acquired["state"] == "acquired"
        assert cli("work", "acquire", *unit, "--owner", "other")["state"] == "already_claimed"
        cli("work", "complete", *unit, "--owner", "one", "--lease-id", acquired["lease_id"])
        assert cli("work", "status", *unit)["state"] == "completed"
        assert cli("work", "status", *unit, "--event-key", "reply")["state"] == "available"
        assert cli("snapshot", "files", "--snapshot", snap)["total"] == 1
        assert cli("snapshot", "context", "--snapshot", snap, "--file", path.name)["content"] == "  reviewed"
        assert run(tool + ["snapshot", "get", "--snapshot", snap, "--workspace", "second"], False).returncode != 0
        revision = s["iteration"]["source_commit"]
        lease = cli("review", "claim", "--commit", revision, "--owner", "contract")
        args = ["--owner", "contract", "--lease-id", lease["lease_id"], "--commit", revision]
        assert cli("review", "heartbeat", *args)["commit"] == revision
        with process("mcp") as agent:
            try:
                rpc(agent, 1, "initialize", protocolVersion="2025-06-18", capabilities={},
                    clientInfo={"name": "contract-test", "version": "1"})
                rpc(agent, None, "notifications/initialized")
                specs = rpc(agent, 2, "tools/list")["tools"]
                check_skill_reference(specs)
                tools = {t["name"] for t in specs}
                assert {"get_review_brief", "get_diff_hunks", "get_review_delta"} <= tools
                assert {"get_discovery_events", "get_pull_request_mentions", "explain_inbox_item", "get_review_evidence"} <= tools
                assert not {"claim_review", "complete_review"} & tools
                assert not {"approve", "vote", "submit", "apply_proposal"} & tools

                def call(name, **args):
                    result = rpc(agent, 3, "tools/call", name=name, arguments=dict(prUrl=url, **args))
                    assert not result.get("isError"), result
                    payload = json.loads(result["content"][0]["text"])
                    assert "error" not in payload, payload
                    return payload

                assert call("get_review_brief")["id"] == s["id"]
                assert call("get_session_update", revision=s["revision"], updatedAt=s["updated_at"])["unchanged"]
                assert call("get_review_evidence", commit=revision) == {}
                assert call("get_code_context", filePath=path.name, line=1)["lines"][0] == "  reviewed"
                call("mark_agent_reviewed", agent="tests", files=[path.name], commit=s["iteration"]["source_commit"])
                assert call("list_unreviewed_files", agent="tests")["total"] == 0
                assert call("list_unreviewed_files")["total"] == 1
                batch = [dict(filePath=path.name, body="new finding", lineStart=1,
                              finding=dict(severity="high", category="testing", blocking=True))]
                ids = call("create_draft_batch", comments=batch, clientOperationId="batch-one")["ids"]
                assert call("create_draft_batch", comments=batch, clientOperationId="batch-one")["ids"] == ids
                assert call("get_review_timeline", draftId=ids[0])["total"] == 1
                assert len(ids) == 1
                pinned = call("get_review_snapshot", snapshotId=snap)
                assert "draft_operations" not in pinned and pinned["iteration"]["source_commit"] == revision
                assert call("get_snapshot_hunks", snapshotId=snap, filePath=path.name)["total"] == 1
                assert call("track_draft_location", draftId=ids[0])["state"] == "unchanged"
                locations = call("get_comment_locations")
                assert locations["total"] == 1 and locations["items"][0]["kind"] == "hunk"
                context = call("get_discussion_context", locationId=locations["items"][0]["id"])
                assert context["items"][0]["context"]["lines"][0] == "  reviewed"
                combined = cli("comments", "locations", "--workspaces", "second,default", "--group-by", "overlap")
                assert combined["total"] == 1 and set(combined["revisions"]) == {"default", "second"}
                assert {m["workspace"] for m in combined["items"][0]["members"]} == {"default", "second"}
            finally:
                agent.stdin.close()
                agent.wait(timeout=10)
        with process("serve") as client:
            try:
                def execute(*args, stdin="", expected=0):
                    response = rpc(client, 4, "execute", args=list(args), stdin=stdin)
                    assert response["code"] == expected, response
                    return json.loads(response["stderr" if expected else "stdout"])

                op = execute("drafts")[ids[0]]
                assert op["author"] == "Ai" and op["status"] == "Draft" and op["file_path"] == path.name
                assert execute("findings", "--blocking")[0]["id"] == ids[0]
                before = execute("status")["revision"]
                created = execute("comment", "create", "--file", path.name, "--body-stdin", stdin="two\nlines")
                def structured(*args):
                    reply = rpc(client, 5, "execute_json", args=list(args))
                    assert reply["code"] == 0 and not reply["stdout"], reply
                    return reply["data"]

                current = structured("session")
                assert structured("session", "--workspace", "second")["draft_operations"] == drafts
                assert structured("workspaces")["active"] == "default"
                assert execute("session") == current
                assert structured("session", "--if-modified-since", current["updated_at"]) == {"found": False}
                patch = structured("session", "--since-revision", str(before))
                assert "session" not in patch and patch["changes"]["upsert"][created["id"]]["body"] == "two\nlines"
                assert patch["changes"]["metadata"] == current["metadata"]
                assert structured("session", "--since-revision", str(before - 1))["session"] == current
                assert structured("session", "--since-revision", str(before), "--if-modified-since", "stale")["session"] == current
                assert "error" in execute("approve-all", "--revision", str(before), expected=1)
                assert "error" in execute("comment", "approve", "--draft-id", created["id"], "--revision", str(before), expected=1)
                assert execute("approve-all")["approved"] == 2
                assert len(execute("submit", "--dry-run")["operations"]) == 2
                assert "error" in execute("submit", expected=1)
                assert execute("status", "--session", s["id"])["metadata"]["draft_operations"]["pending"] == 2
                execute("comment", "unapprove", "--draft-id", ids[0])
                assert execute("comment", "approve-all", "--file", "other")['approved'] == 0
                assert "error" in execute("comment", "delete-all", "--author", "invalid", expected=2)
                assert execute("comment", "delete-all", "--author", "ai")["deleted"] == 1
                prior = structured("status")["revision"]
                assert structured("session", "--since-revision", str(prior - 1))["changes"]["removed"] == ids
                assert execute("undo")["status"] == "Draft"
                assert ids[0] in structured("session", "--since-revision", str(prior))["changes"]["upsert"]
                events = structured("timeline", "--draft-id", ids[0])["items"]
                assert [e["kind"] for e in events] == ["drafted", "approved", "unapproved", "deleted", "restored"]
                assert events[0]["origin"]["client_id"] == "mcp" and events[-1]["origin"]["client_id"] == "rpc"
                # Pipeline commands with different formats across the two lanes.
                requests = [["doctor"], ["status", "--format", "markdown"], ["status"], ["--version"]]
                for i, command in enumerate(requests):
                    client.stdin.write(json.dumps(dict(jsonrpc="2.0", id=i, method="execute_json", params=dict(args=command))) + "\n")
                client.stdin.flush()
                results = [json.loads(client.stdout.readline()) for _ in requests]
                replies = {r["id"]: r["result"] for r in results}
                assert replies[0]["data"]["protocol_version"] == 1 and "**" in replies[1]["stdout"]
                assert replies[2]["data"]["id"] == s["id"] and replies[3]["stdout"].strip()
                for method in ("execute", "execute_json"):
                    raw = rpc(client, 6, method, args=["diff", path.name, "--format", "raw"])
                    assert "+  reviewed" in raw["stdout"] and not raw["stderr"]
                receipt = dict(outputs=[dict(name="reviewer", status="completed", summary="Read the pinned changes.")],
                               files_reviewed=1, files_total=1)
                assert execute("review", "complete", *args, stdin=json.dumps(receipt))["commit"] == revision
                assert execute("review", "evidence", "--commit", revision)["receipt"]["owner"] == "contract"
                assert "error" in execute("review", "claim", "--commit", revision, "--owner", "dup", expected=1)
            finally:
                client.stdin.close()
                client.wait(timeout=10)
        print(f"Client contract v1 passed: CLI, JSON-RPC, {len(tools)} MCP tools discovered")


if __name__ == "__main__":
    main()

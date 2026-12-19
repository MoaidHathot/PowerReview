"""Smoke-test the packaged client protocols against a disposable local repository."""

import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile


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

        def process(mode):
            return subprocess.Popen(tool + [mode], cwd=repo, env=env, stdin=subprocess.PIPE,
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
        assert {"inbox", "discovery_event", "review_claim", "review_evidence"} <= contract["schemas"].keys()
        assert cli("watch", "--once", "--cached")["items"] == []
        s = cli("open", "--base", "main", "--head", "feature")["session"]
        assert s["version"] == contract["session_version"]
        url = s["pull_request"]["url"]
        assert cli("read-file", "--file", path.name)["content"] == "  reviewed"
        assert not cli("status")["capabilities"]["remote"]
        assert "+  reviewed" in cli("diff", path.name)["diff"]
        revision = s["iteration"]["source_commit"]
        lease = cli("review", "claim", "--commit", revision, "--owner", "contract")
        args = ["--owner", "contract", "--lease-id", lease["lease_id"], "--commit", revision]
        assert cli("review", "heartbeat", *args)["commit"] == revision
        with process("mcp") as agent:
            try:
                rpc(agent, 1, "initialize", protocolVersion="2025-06-18", capabilities={},
                    clientInfo={"name": "contract-test", "version": "1"})
                rpc(agent, None, "notifications/initialized")
                tools = {t["name"] for t in rpc(agent, 2, "tools/list")["tools"]}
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
                assert call("get_review_evidence", commit=revision) == {}
                assert call("get_code_context", filePath=path.name, line=1)["lines"][0] == "  reviewed"
                call("mark_agent_reviewed", agent="tests", files=[path.name], commit=s["iteration"]["source_commit"])
                assert call("list_unreviewed_files", agent="tests")["total"] == 0
                assert call("list_unreviewed_files")["total"] == 1
                ids = call("create_draft_batch", comments=[dict(filePath=path.name, body="new finding", lineStart=1,
                           finding=dict(severity="high", category="testing", blocking=True))])["ids"]
                assert len(ids) == 1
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
                execute("comment", "create", "--file", path.name, "--body-stdin", stdin="two\nlines")
                assert "error" in execute("approve-all", "--revision", str(before), expected=1)
                assert execute("approve-all")["approved"] == 2
                assert len(execute("submit", "--dry-run")["operations"]) == 2
                assert "error" in execute("submit", expected=1)
                assert execute("status", "--session", s["id"])["metadata"]["draft_operations"]["pending"] == 2
                execute("comment", "unapprove", "--draft-id", ids[0])
                assert execute("comment", "approve-all", "--file", "other")['approved'] == 0
                assert "error" in execute("comment", "delete-all", "--author", "invalid", expected=2)
                assert execute("comment", "delete-all", "--author", "ai")["deleted"] == 1
                assert execute("undo")["status"] == "Draft"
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

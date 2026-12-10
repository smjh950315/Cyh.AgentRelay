"""Verify the Release worker against a disposable Relay API and a simulated Codex App Server."""

import http.client
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
import json
import os
from pathlib import Path
import runpy
import secrets
import shutil
import subprocess
import sys
import tempfile
import threading
from urllib.parse import urlsplit
import uuid


HERE = Path(__file__).resolve().parent
PROMPT = "Worker fixture. Reply only WORKER_OK."


def new_id():
    return str(uuid.uuid4())


def ack_prompt(dispatch):
    return f"Reply only with AGENTRELAY-OK-{uuid.UUID(str(dispatch)).hex}. Do not run commands or change files."


def fake_app_server():
    # The worker runs the local Python executable with "app-server" as its script name.
    assert not any(k.upper().startswith(("RELAY_", "CONNECTIONSTRINGS__")) for k in os.environ)
    target = os.environ["FIXTURE_THREAD"]
    mode = os.environ["FIXTURE_MODE"]
    history = Path("turns.jsonl")

    def send(message):
        print(json.dumps(message), flush=True)

    calls = []
    for line in sys.stdin:
        req = json.loads(line)
        method = req["method"]
        params = req.get("params", {})
        calls.append(method)
        if method == "initialized":
            continue
        if method == "initialize":
            result = {}
        elif method in ("thread/read", "thread/resume"):
            assert params["threadId"] == target
            busy = mode == "busy" or (mode == "busy-resume" and method == "thread/resume")
            status = "active" if busy else "idle"
            if mode.startswith("unloaded"):
                if "thread/resume" not in calls:
                    status = "notLoaded"
                elif mode == "unloaded-busy":
                    status = "active"
            turns = [json.loads(s) for s in history.read_text().splitlines()] if history.exists() else []
            result = {"thread": {"id": target, "status": {"type": status},
                                 "turns": turns if params.get("includeTurns") else []}}
        elif method == "turn/start":
            assert set(params) == {"threadId", "input"} and params["threadId"] == target
            if mode.startswith("unloaded"):
                assert calls[-5:] == ["thread/read", "thread/resume", "thread/read", "thread/read", "turn/start"]
            message = params["input"][0]["text"]
            if mode == "ack":
                assert calls == ["initialize", "initialized", "thread/resume", "thread/read", "thread/read", "turn/start"]
                dispatch = uuid.UUID(message.split("]", 1)[0].split()[-1])
                assert message == f"[AgentRelay dispatch {dispatch}]\n\n{ack_prompt(dispatch)}"
            else:
                assert message.startswith("[AgentRelay dispatch ") and message.endswith("\n\n" + PROMPT)
            turn = {"id": new_id(), "status": "completed", "items": [
                {"type": "userMessage", "content": [{"type": "text", "text": message}]}]}
            with history.open("a") as out:
                out.write(json.dumps(turn) + "\n")
            if mode in ("lost-start", "unloaded-lost-start"):
                return
            for thread, turn_id, status in [(new_id(), turn["id"], "failed"),
                                            (target, new_id(), "failed"), (target, turn["id"], "completed")]:
                send({"method": "turn/completed", "params": {
                    "threadId": thread, "turn": {"id": turn_id, "status": status}}})
            result = {"turn": {"id": turn["id"]}}
        else:
            raise AssertionError(method)
        send({"id": req["id"], "result": result})


class FaultProxy(BaseHTTPRequestHandler):
    """Return one 503 after the upstream has committed the selected HTTP write."""

    def forward(self):
        api = self.server.upstream
        conn_type = http.client.HTTPSConnection if api.scheme == "https" else http.client.HTTPConnection
        conn = conn_type(api.hostname, api.port, timeout=10)
        try:
            body = self.rfile.read(int(self.headers.get("Content-Length", 0)))
            if self.headers.get("Transfer-Encoding", "").lower() == "chunked":
                chunks = []
                while size := int(self.rfile.readline().split(b";")[0].strip(), 16):
                    chunks.append(self.rfile.read(size))
                    self.rfile.readline()
                self.rfile.readline()
                body = b"".join(chunks)
            headers = {key: self.headers[key] for key in ("Authorization", "X-Relay-Task-Token", "Content-Type")
                       if key in self.headers}
            conn.request(self.command, api.path.rstrip("/") + self.path, body, headers)
            response = conn.getresponse()
            data = response.read()
            status = response.status
            if status == 200 and self.server.fault == "claim" and self.path.endswith("/claim"):
                self.server.fault = None
                status, data = 503, b""
            elif (status == 200 and self.server.fault == "finish" and self.path.endswith("/result")
                  and json.loads(body)["state"] == "completed"):
                self.server.fault = None
                status, data = 503, b""
            self.send_response(status)
            self.send_header("Content-Type", "application/json")
            self.send_header("Content-Length", str(len(data)))
            self.end_headers()
            self.wfile.write(data)
        finally:
            conn.close()

    do_GET = do_POST = do_PUT = forward

    def log_message(self, *args):
        pass


def verify(base, folder, proxy):
    request = runpy.run_path(str(HERE / "verify-stage1.py"))["request"]
    project, target_thread = new_id(), new_id()
    credentials = {}
    request("PUT", f"/projects/{project}", "host", body={"name": "Foreground worker fixture"})
    for device in ("host", "vm1", "vm2"):
        request("PUT", "/devices/me", device, body={"version": 1, "instanceId": new_id(), "displayName": device})
        checkout, task, token = new_id(), new_id(), secrets.token_urlsafe(32)
        request("PUT", f"/projects/{project}/checkouts/{checkout}", device, body={
            "physicalId": new_id(), "version": 1, "path": f"C:/worker-fixture/{device}"})
        request("PUT", f"/tasks/{task}", device, body={"checkoutId": checkout, "title": device, "goal": "test",
                "taskToken": token, "codexHostId": device, "codexThreadId": target_thread if device == "vm1" else new_id()})
        credentials[device] = task, token

    def api(device, method, path, body=None, status=200):
        task, token = credentials[device]
        return request(method, f"/tasks/{task}/codex/{path}", device, token, body, status)

    def queue(sender="host", receiver="vm1", ack=False):
        dispatch = new_id()
        api(sender, "PUT", "dispatches/" + dispatch, {"recipientTaskId": credentials[receiver][0], "prompt": ack_prompt(dispatch) if ack else PROMPT})
        return dispatch

    task, token = credentials["vm1"]
    prefix = f"/tasks/{task}/codex/dispatches"
    env = os.environ | {"RELAY_API_URL": base, "RELAY_TASK_ID": task, "RELAY_TASK_TOKEN": token,
                         "RELAY_DEVICE_TOKEN": os.environ["Relay__DeviceTokens__vm1"],
                         "RELAY_CODEX_HOST_ID": "vm1", "RELAY_CODEX_THREAD_ID": target_thread,
                         "RELAY_CODEX_EXECUTABLE": sys.executable, "RELAY_CODEX_TRANSPORT": "stdio",
                         "RELAY_STATE_DIR": str(folder / "journal"), "FIXTURE_THREAD": target_thread}
    dll = HERE.parent / "Cyh.AgentRelay.Worker/bin/Release/net10.0/Cyh.AgentRelay.Worker.dll"
    shutil.copyfile(__file__, folder / "app-server")
    journal = folder / "journal" / task / "dispatch.json"
    history = folder / "turns.jsonl"

    def worker(mode="idle", expected=0, args=("--once",)):
        result = subprocess.run(["dotnet", dll, *args], cwd=folder, env=env | {"FIXTURE_MODE": mode},
                                capture_output=True, text=True, timeout=40)
        output = result.stdout + result.stderr
        assert all(value not in output for value in (PROMPT, token, env["RELAY_DEVICE_TOKEN"]))
        assert result.returncode == expected, (result.returncode, output)

    def read(dispatch):
        return api("vm1", "GET", "dispatches/" + dispatch)

    oldest = queue()
    for _ in range(101):
        queue("vm1", "host")
    assert oldest not in {row["id"] for row in api("vm1", "GET", "dispatches")}
    assert [row["id"] for row in api("vm1", "GET", "dispatches?state=queued&limit=1")] == [oldest]
    for invalid in ("state=queued&limit=0", "state=queued&limit=101", "state=unknown", "limit=20"):
        api("vm1", "GET", "dispatches?" + invalid, status=400)
    request("GET", prefix + "?state=queued", "vm2", token, status=404)
    request("GET", prefix + "?state=queued", "vm1", credentials["host"][1], status=404)

    worker("busy")
    assert read(oldest)["state"] == "queued" and not journal.exists()
    proxy.fault = "claim"
    worker(expected=1)
    assert read(oldest)["state"] == "claimed"
    claim_id = json.loads(journal.read_text())["ClaimId"]
    worker("busy-resume")
    assert json.loads(journal.read_text())["ClaimId"] == claim_id and not history.exists()
    worker("unloaded-lost-start", expected=1)
    assert json.loads(journal.read_text())["Phase"] == "Sending"
    proxy.fault = "finish"
    worker(expected=1)
    assert read(oldest)["state"] == "completed" and journal.exists()
    worker()
    assert not journal.exists() and len(history.read_text().splitlines()) == 1
    events = api("vm1", "GET", "activity")
    assert len(events) == 2 and {e["kind"] for e in events} == {"turn_stopped", "prompt_submitted"}
    assert all(e["turnId"] == read(oldest)["codexTurnId"] for e in events)
    assert api("host", "GET", "dispatches/" + oldest)["state"] == "completed"

    early = queue()
    worker("unloaded-busy")
    assert read(early)["state"] == "queued" and not journal.exists()
    worker("unloaded")
    assert read(early)["state"] == "completed" and len(history.read_text().splitlines()) == 2
    delivered = history.read_bytes()
    worker("unloaded")
    assert history.read_bytes() == delivered and not journal.exists()
    for ambiguous in (False, True):
        uncertain = queue()
        worker("lost-start", expected=1)
        lines = history.read_text().splitlines()
        if ambiguous:
            duplicate = json.loads(lines[-1])
            duplicate["id"] = new_id()
            lines.append(json.dumps(duplicate))
        else:
            lines.pop()
        history.write_text("\n".join(lines) + "\n")
        worker(expected=1)
        assert read(uncertain)["state"] == "needs_review" and not journal.exists()
        assert history.read_text().splitlines() == lines
    reserved = new_id()
    worker(args=["--check-stdio", reserved])
    other = queue()
    target = queue(ack=True)
    worker(expected=1, args=["--check-stdio", reserved])
    worker(expected=1, args=["--once", "--stdio-ack", other])
    run_target = ["--once", "--stdio-ack", target]
    worker("busy-resume", expected=1, args=run_target)
    assert read(target)["state"] == "queued" and not journal.exists()
    proxy.fault = "claim"
    worker(expected=1, args=run_target)
    recorded = journal.read_bytes()
    worker(expected=1, args=["--once", "--stdio-ack", other])
    assert journal.read_bytes() == recorded
    before = len(history.read_text().splitlines())
    worker("ack", args=run_target)
    assert read(target)["state"] == "completed" and read(other)["state"] == "queued"
    worker(expected=1, args=run_target)
    assert not journal.exists() and len(history.read_text().splitlines()) == before + 1
    worker()
    assert read(other)["state"] == "completed"
    orphan = queue()
    api("vm1", "POST", f"dispatches/{orphan}/claim", {
        "claimId": new_id(), "codexHostId": "vm1", "codexThreadId": target_thread})
    waiting = queue()
    worker(expected=1)
    assert read(waiting)["state"] == "queued" and not journal.exists()
    print("PASS: queue, isolation, busy thread, claim replay, marked turn recovery, early completion, "
          "result replay, ambiguous history, orphan claim, exact-ID stdio preflight and delivery")


def main():
    upstream = urlsplit(sys.argv[1])
    if (upstream.scheme not in ("http", "https") or upstream.hostname not in ("localhost", "127.0.0.1", "::1")
            or upstream.username is not None or upstream.password is not None or upstream.query or upstream.fragment):
        raise ValueError("Use a disposable loopback API for this fixture.")
    with tempfile.TemporaryDirectory() as temp, ThreadingHTTPServer(("127.0.0.1", 0), FaultProxy) as proxy:
        proxy.upstream, proxy.fault = upstream, None
        threading.Thread(target=proxy.serve_forever, daemon=True).start()
        try:
            verify(f"http://127.0.0.1:{proxy.server_port}", Path(temp), proxy)
        finally:
            proxy.shutdown()


if __name__ == "__main__":
    if Path(__file__).name == "app-server":
        fake_app_server()
    else:
        main()

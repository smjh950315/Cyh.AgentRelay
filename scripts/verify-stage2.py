"""Verify Stage 2 against an AgentRelay test API using a simulated existing Codex thread."""

from concurrent.futures import ThreadPoolExecutor
import json
import os
from pathlib import Path
import runpy
import secrets
import subprocess
import sys
import uuid


HERE = Path(__file__).resolve().parent
PROMPT = "Stage 2 fixture. Reply STAGE2_OK."


def fake_app_server(busy):
    target = os.environ["FIXTURE_CODEX_THREAD_ID"]

    def receive(method):
        request = json.loads(sys.stdin.readline())
        assert request["method"] == method
        return request

    def send(message):
        print(json.dumps(message), flush=True)

    def reply(request, result):
        send({"id": request["id"], "result": result})

    reply(receive("initialize"), {})
    receive("initialized")
    resume = receive("thread/resume")
    assert resume["params"] == {"threadId": target, "excludeTurns": True}
    reply(resume, {"thread": {"id": target, "status": {"type": "active" if busy else "idle"}}})
    if busy:
        assert not sys.stdin.readline(), "A busy thread must receive no turn/start"
        return
    start = receive("turn/start")
    assert start["params"]["threadId"] == target
    message = start["params"]["input"][0]["text"]
    assert message.startswith("[AgentRelay dispatch ") and message.endswith("\n\n" + PROMPT)
    # The completion can arrive before the reply to turn/start.
    send({"method": "turn/completed", "params": {
        "threadId": target, "turn": {"id": "fixture-turn", "status": "completed"},
    }})
    reply(start, {"turn": {"id": "fixture-turn"}})


def main():
    request = runpy.run_path(str(HERE / "verify-stage1.py"))["request"]
    new_id = lambda: str(uuid.uuid4())
    project_id = new_id()
    host_binding = "WIN11-VM1-fixture"
    thread_binding = new_id()
    credentials = {}
    for device in ("host", "vm1", "vm2"):
        request("PUT", "/devices/me", device, body={
            "version": 1, "instanceId": new_id(), "displayName": f"Stage 2 {device}",
        })
    request("PUT", f"/projects/{project_id}", "host", body={"name": "Stage 2 dispatched thread fixture"})
    for device in ("host", "vm1", "vm2"):
        checkout_id, task_id, token = new_id(), new_id(), secrets.token_urlsafe(32)
        credentials[device] = f"/tasks/{task_id}/codex", token
        request("PUT", f"/projects/{project_id}/checkouts/{checkout_id}", device, body={
            "physicalId": new_id(), "version": 1, "path": f"C:/fixture/{device}",
        })
        request("PUT", f"/tasks/{task_id}", device, body={
            "checkoutId": checkout_id, "title": f"Stage 2 {device}", "goal": "Verification fixture",
            "taskToken": token, "codexHostId": host_binding if device == "vm1" else device,
            "codexThreadId": thread_binding if device == "vm1" else new_id(),
        })
        if device == "vm1":
            recipient = task_id

    source, source_token = credentials["host"]
    target, target_token = credentials["vm1"]
    outsider, outsider_token = credentials["vm2"]
    env = os.environ | {
        "RELAY_API_URL": sys.argv[1],
        "RELAY_TASK_ID": recipient,
        "RELAY_DEVICE_TOKEN": os.environ["Relay__DeviceTokens__vm1"],
        "RELAY_TASK_TOKEN": target_token,
        "RELAY_CODEX_HOST_ID": host_binding,
        "RELAY_CODEX_THREAD_ID": thread_binding,
        "FIXTURE_CODEX_THREAD_ID": thread_binding,
    }

    event_id = new_id()
    activity = {"kind": "session_started", "threadId": thread_binding}
    saved = request("PUT", f"{target}/activity/{event_id}", "vm1", target_token, activity)
    assert saved == request("PUT", f"{target}/activity/{event_id}", "vm1", target_token, activity)
    request("PUT", f"{target}/activity/{event_id}", "vm1", target_token,
            activity | {"threadId": new_id()}, 409)
    request("GET", f"{target}/activity", "vm2", target_token, status=404)
    for kind, session in (("UserPromptSubmit", thread_binding), ("Stop", thread_binding),
                          ("Stop", new_id())):
        subprocess.run([sys.executable, str(HERE / "codex-relay.py"), "hook"], env=env,
                       input=json.dumps({"hook_event_name": kind, "session_id": session,
                                         "turn_id": "existing-turn", "prompt": "private prompt",
                                         "last_assistant_message": "private answer"}),
                       text=True, check=True)
    events = request("GET", f"{target}/activity", "vm1", target_token)
    assert {x["kind"] for x in events} == {"session_started", "prompt_submitted", "turn_stopped"}
    assert len(events) == 3 and "private" not in json.dumps(events)
    task = request("GET", f"/tasks/{recipient}", "vm1", target_token)
    assert task["status"] == "pending" and task["version"] == 1

    def queue_dispatch():
        dispatch_id = new_id()
        suffix = f"/dispatches/{dispatch_id}"
        body = {"recipientTaskId": recipient, "prompt": PROMPT}
        row = request("PUT", source + suffix, "host", source_token, body)
        assert row == request("PUT", source + suffix, "host", source_token, body)
        assert row["state"] == "queued" and row["codexThreadId"] == thread_binding
        request("PUT", source + suffix, "host", source_token, body | {"prompt": "changed"}, 409)
        return dispatch_id, suffix

    dispatch_id, suffix = queue_dispatch()
    assert request("GET", f"{target}/dispatches", "vm1", target_token)[0]["id"] == dispatch_id
    request("GET", outsider + suffix, "vm2", outsider_token, status=404)
    claim = {"claimId": new_id(), "codexHostId": host_binding, "codexThreadId": thread_binding}
    request("POST", source + suffix + "/claim", "host", source_token, claim, 409)
    request("POST", target + suffix + "/claim", "vm1", target_token, claim | {"codexHostId": "other-vm"}, 409)
    request("POST", target + suffix + "/claim", "vm1", target_token, claim | {"codexThreadId": new_id()}, 409)

    def worker(dispatch_id, mode):
        command = [sys.executable, str(HERE / "codex-relay.py"), "dispatch", dispatch_id, "--timeout", "12",
                   "--codex-command", sys.executable, str(Path(__file__).resolve()), mode]
        return subprocess.run(command, env=env).returncode

    assert worker(dispatch_id, "fake-app-server") == 0
    result = request("GET", source + suffix, "host", source_token)
    assert result["state"] == "completed" and result["codexTurnId"] == "fixture-turn"
    request("POST", target + suffix + "/claim", "vm1", target_token, claim, 409)

    _, first = queue_dispatch()
    _, second = queue_dispatch()

    def try_claim(candidate):
        import urllib.error
        # Read after the race to establish exactly which row was claimed.
        try:
            request("POST", target + candidate + "/claim", "vm1", target_token, claim)
        except AssertionError as error:
            if not isinstance(error.__context__, urllib.error.HTTPError) or error.__context__.code != 409:
                raise

    with ThreadPoolExecutor(max_workers=2) as pool:
        list(pool.map(try_claim, (first, second)))
    states = {candidate: request("GET", target + candidate, "vm1", target_token)["state"]
              for candidate in (first, second)}
    assert sorted(states.values()) == ["claimed", "queued"]
    claimed = next(candidate for candidate, state in states.items() if state == "claimed")
    request("PUT", target + claimed + "/result", "vm1", target_token, {
        "claimId": new_id(), "state": "needs_review",
    }, 409)
    review = {"claimId": claim["claimId"], "state": "needs_review", "detail": "fixture recovery"}
    row = request("PUT", target + claimed + "/result", "vm1", target_token, review)
    assert row["state"] == "needs_review"
    assert row == request("PUT", target + claimed + "/result", "vm1", target_token, review)
    request("POST", target + claimed + "/claim", "vm1", target_token, claim, 409)

    busy_id, busy_suffix = queue_dispatch()
    assert worker(busy_id, "fake-busy-app-server") == 1
    busy = request("GET", source + busy_suffix, "host", source_token)
    assert busy["state"] == "needs_review" and busy["codexTurnId"] is None
    print("PASS: metadata-only activity, task isolation, existing-thread dispatch, claim races, and busy-thread protection")


if __name__ == "__main__":
    if len(sys.argv) > 1 and sys.argv[1].startswith("fake-"):
        fake_app_server(busy=sys.argv[1] == "fake-busy-app-server")
    else:
        main()

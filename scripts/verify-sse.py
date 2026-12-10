"""Verify live task visibility and durable SSE replay against an isolated loopback API."""

from concurrent.futures import ThreadPoolExecutor
from contextlib import ExitStack
import json
from pathlib import Path
import runpy
import secrets
import sys
from urllib.error import HTTPError
from urllib.parse import urlsplit
from urllib.request import Request, urlopen
import uuid


base = sys.argv[1].rstrip("/")
if urlsplit(base).hostname not in ("localhost", "127.0.0.1", "::1"):
    raise ValueError("Use a disposable loopback API.")
fixture = runpy.run_path(str(Path(__file__).with_name("verify-stage1.py")))
request, devices, new_id = fixture["request"], fixture["DEVICES"], fixture["new_id"]


def subscribe(task, device, token, cursor=None, status=200):
    headers = {"Accept": "text/event-stream"}
    if device:
        headers["Authorization"] = "Bearer " + devices[device]
    if token:
        headers["X-Relay-Task-Token"] = token
    if cursor is not None:
        headers["Last-Event-ID"] = cursor
    try:
        stream = urlopen(Request(f"{base}/api/v1/tasks/{task}/events", headers=headers), timeout=8)
    except HTTPError as error:
        with error:
            assert error.code == status, (error.code, status)
        return
    assert status == stream.status and stream.headers.get_content_type() == "text/event-stream"
    assert stream.headers["X-Accel-Buffering"] == "no"
    assert stream.readline().startswith(b":") and stream.readline() == b"\n"
    return stream


def event(stream, task, number):
    frame = {}
    while True:
        line = stream.readline()
        assert line, "stream closed before expected event"
        if line == b"\n" and frame:
            break
        if line != b"\n" and not line.startswith(b":"):
            key, value = line.decode().rstrip("\r\n").split(": ", 1)
            frame[key] = value
    assert frame["id"] == f"{task}:{number}", frame
    return frame["event"], json.loads(frame["data"])


def verify():
    project = "/projects/" + new_id()
    request("PUT", project, "host", body={"name": "SSE fixture"})
    tasks, tokens, owners = {}, {}, {"host": "host", "recipient": "vm1", "sibling": "vm1", "outsider": "vm2"}
    for alias, device in owners.items():
        task, token, checkout = new_id(), secrets.token_urlsafe(32), new_id()
        if alias != "sibling":
            request("PUT", "/devices/me", device, body={"version": 1, "instanceId": new_id(), "displayName": device})
        request("PUT", f"{project}/checkouts/{checkout}", device,
                body={"version": 1, "physicalId": new_id(), "path": f"C:/sse/{alias}"})
        request("PUT", "/tasks/" + task, device, body={"checkoutId": checkout, "title": alias,
                "goal": "verify SSE", "taskToken": token, "codexHostId": device, "codexThreadId": alias})
        tasks[alias], tokens[alias] = task, token

    def write(alias, path, body, method="PUT", status=200):
        return request(method, "/tasks/" + tasks[alias] + path, owners[alias], tokens[alias], body, status)

    def stream(alias, cursor=None):
        return subscribe(tasks[alias], owners[alias], tokens[alias], cursor)

    dest = tasks["recipient"]
    subscribe(dest, None, tokens["recipient"], status=401)
    subscribe(dest, "vm1", None, status=404)
    subscribe(dest, "vm2", tokens["recipient"], status=404)
    subscribe(dest, "vm1", tokens["sibling"], status=404)
    for bad in ("invalid", f"{dest}:-1", f"{dest}:1", f"{tasks['host']}:0"):
        subscribe(dest, "vm1", tokens["recipient"], bad, status=400)

    note, reply, dispatch, activity, claim = (new_id() for _ in range(5))
    with ExitStack() as stack:
        live = {a: stack.enter_context(stream(a)) for a in tasks}
        body = {"recipientTaskId": dest, "body": "task-private", "evidence": "fixture", "environment": "loopback"}
        write("host", "/notes/" + note, body)
        write("host", "/notes/" + note, body)
        write("host", "/notes/" + note, body | {"body": "conflict"}, status=409)
        for a in ("host", "recipient"):
            assert event(live[a], tasks[a], 1) == ("note.shared", {"id": note})
        live["recipient"].close()
        write("recipient", f"/notes/{note}/replies/{reply}",
              {"outcome": "verified", "evidence": "seen", "environment": "loopback"})
        assert event(live["host"], tasks["host"], 2) == (
            "note.replied", {"id": reply, "noteId": note, "outcome": "verified"})
        write("recipient", "/codex/activity/" + activity,
              {"kind": "prompt_submitted", "threadId": "recipient", "turnId": "fixture-turn"})
        path = "/codex/dispatches/" + dispatch
        write("host", path, {"recipientTaskId": dest, "prompt": "fixture"})
        for _ in range(2):
            write("recipient", path + "/claim", {"claimId": claim, "codexHostId": "vm1",
                  "codexThreadId": "recipient"}, method="POST")
        for state in ("accepted", "completed", "completed"):
            write("recipient", path + "/result", {"claimId": claim, "state": state, "codexTurnId": "fixture-turn"})
        for seq, state in enumerate(("queued", "claimed", "accepted", "completed"), 3):
            kind, data = event(live["host"], tasks["host"], seq)
            assert (kind, data["id"], data["state"]) == ("dispatch.changed", dispatch, state)

        # A later visible event bounds the negative assertion on each live stream.
        for a in ("sibling", "outsider"):
            operation = new_id()
            write(a, "/updates/" + operation, {"expectedVersion": 1, "status": "running",
                  "checkpoint": "private", "nextStep": ""})
            assert event(live[a], tasks[a], 1) == ("task.updated", {"id": operation, "status": "running", "version": 2})
            with stream(a) as replay:
                assert event(replay, tasks[a], 1)[1]["id"] == operation

    def report(i):
        turn = str(uuid.uuid4())
        write("recipient", "/codex/activity/" + i,
              {"kind": "turn_stopped", "threadId": "recipient", "turnId": turn})

    missed = [new_id() for _ in range(105)]
    with ThreadPoolExecutor(max_workers=6) as pool:
        list(pool.map(report, missed))
    with stream("recipient", f"{dest}:1") as replay:
        assert event(replay, dest, 2) == ("note.replied", {"id": reply, "noteId": note, "outcome": "verified"})
        assert event(replay, dest, 3)[1]["id"] == activity
        for seq, state in enumerate(("queued", "claimed", "accepted", "completed"), 4):
            kind, data = event(replay, dest, seq)
            assert (kind, data["id"], data["state"]) == ("dispatch.changed", dispatch, state)
        received = set()
        for seq in range(8, 8 + len(missed)):
            kind, data = event(replay, dest, seq)
            assert kind == "codex.activity"
            received.add(data["id"])
        assert received == set(missed)
        final = new_id()
        report(final)
        assert event(replay, dest, 8 + len(missed))[1]["id"] == final
    print("PASS: device/task auth, live and replay audiences, retries, concurrent writes, paged catch-up and live continuation")


if __name__ == "__main__":
    verify()

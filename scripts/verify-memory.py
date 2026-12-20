"""Exercise real API and hook subprocesses with disposable loopback PostgreSQL and simulated Codex events."""

from concurrent.futures import ThreadPoolExecutor
import json
import os
from pathlib import Path
import runpy
import secrets
import subprocess
import sys
from tempfile import TemporaryDirectory
import uuid


HERE = Path(__file__).resolve().parent
fixture = runpy.run_path(str(HERE / "verify-sse.py"))
request, devices, new_id = fixture["request"], fixture["devices"], fixture["new_id"]


def admin(sql):
    # Override any libpq host alias or remote service defaults.
    assert os.environ["PGHOST"] == "127.0.0.1" and os.environ["PGDATABASE"].startswith("fixture_")
    subprocess.run(["psql", "-X", "-w", "-q", "-v", "ON_ERROR_STOP=1", "-c", sql],
                   env=os.environ | {"PGHOSTADDR": "127.0.0.1"}, check=True)


def verify(root):
    project, other = new_id(), new_id()
    for parent in (project, other):
        request("PUT", "/projects/" + parent, "host", body={"name": "Memory fixture"})
    for device in devices:
        request("PUT", "/devices/me", device, body={"version": 1, "instanceId": new_id(), "displayName": device})
    tasks = {}

    def register(name, device, parent, access):
        cwd = root / name
        cwd.mkdir()
        checkout, task, token = new_id(), new_id(), secrets.token_urlsafe(32)
        request("PUT", f"/projects/{parent}/checkouts/{checkout}", device,
                body={"version": 1, "physicalId": new_id(), "path": str(cwd)})
        request("PUT", "/tasks/" + task, device, body={"checkoutId": checkout, "title": name,
                "goal": "Memory fixture", "taskToken": token})
        tasks[name] = task, device, token
        if access:
            admin(f"INSERT INTO relay.memory_members VALUES ('{task}', {access == 'global'})")

    register("host", "host", project, "global")
    register("vm1", "vm1", project, "project")
    register("vm2", "vm2", project, "global")
    register("outside", "vm2", other, "global")
    register("ordinary", "vm1", project, None)

    def call(name, method="GET", suffix="", body=None, status=200):
        task, device, token = tasks[name]
        return request(method, "/tasks/" + task + "/memories" + suffix, device, token, body, status)

    def hook(name, event, **extra):
        task, device, token = tasks[name]
        env = {k: v for k, v in os.environ.items()
               if not k.upper().startswith(("PG", "RELAY", "CONNECTIONSTRINGS__"))}
        env.update(RELAY_API_URL=fixture["base"], RELAY_DEVICE_TOKEN=devices[device],
                   RELAY_MEMORY_TASK_ID=task, RELAY_MEMORY_TASK_TOKEN=token,
                   RELAY_MEMORY_ROOT=str(root / name), RELAY_MEMORY_PUBLISH="1")
        result = subprocess.run([sys.executable, HERE / "codex-relay.py", "memory-hook"],
                                env=env | extra, input=json.dumps({"cwd": str(root / name)} | event).encode(),
                                capture_output=True, timeout=10, check=True)
        assert not result.stderr
        return json.loads(result.stdout)

    def recall(name, prompt):
        result = hook(name, {"hook_event_name": "UserPromptSubmit", "session_id": new_id(),
                             "turn_id": new_id(), "prompt": prompt})
        output = result["hookSpecificOutput"]
        assert output["hookEventName"] == "UserPromptSubmit"
        return output["additionalContext"]

    prompt = {"hook_event_name": "UserPromptSubmit", "prompt": "PostgreSQL"}
    assert "Relay memory:" in recall("host", "PostgreSQL")
    assert hook("vm1", prompt, RELAY_MEMORY_PUBLISH="0") == {}
    assert hook("vm1", dict(prompt, cwd=str(root / "outside"))) == {}
    assert "systemMessage" in hook("vm1", dict(prompt, cwd=str(root / "outside")),
                                   RELAY_MEMORY_ROOT=str(root / "outside"))
    assert "systemMessage" in hook("vm1", prompt, RELAY_API_URL="http://127.0.0.1:1")
    task, device, token = tasks["host"]
    url = f"/tasks/{task}/memories"
    request("GET", url, status=401)
    request("GET", url, device, tasks["vm1"][2], status=404)
    request("GET", url, "vm2", token, status=404)
    call("ordinary", status=404)

    fact = {"body": "PostgreSQL 斷線補取 uses a task cursor", "evidence": "verify-sse.py passed"}
    stop = {"hook_event_name": "Stop", "session_id": new_id(), "turn_id": new_id(),
            "last_assistant_message": "Private sentinel\n\nRelay memory: " + json.dumps(fact)}
    assert hook("host", dict(stop, last_assistant_message="ordinary answer")) == {}
    assert hook("host", dict(stop, last_assistant_message="```\n" + stop["last_assistant_message"])) == {}
    assert hook("host", stop, RELAY_MEMORY_PUBLISH="0") == {}
    assert "systemMessage" in hook("host", dict(stop, last_assistant_message=
        stop["last_assistant_message"].replace("PostgreSQL", "password=hidden")))
    assert not call("host")["items"]
    assert hook("host", stop) == hook("host", stop) == {}
    item, = call("vm1")["items"]
    assert item["sourceTaskId"] == task and item["status"] == "author_verified"
    assert item["body"] == fact["body"] and "sentinel" not in json.dumps(item)
    assert fact["body"] in recall("vm1", "postgresql")
    assert fact["body"] in hook("vm1", prompt, RELAY_MEMORY_PUBLISH="0")["hookSpecificOutput"]["additionalContext"]
    assert fact["body"] in recall("vm2", "請測試斷線補取")
    assert fact["body"] not in recall("vm2", "unrelated prompt")
    assert not call("outside")["items"]
    assert request("GET", f"/tasks/{task}/notes", device, token) == []

    path = "/" + item["id"]
    edit = {"version": 2, "scope": "project", "body": "PostgreSQL corrected"}
    call("vm1", "PUT", path, edit, 409)
    call("ordinary", "PUT", "/" + new_id(), dict(edit, version=1), 409)
    call("vm1", suffix=path + "/history", status=404)
    call("host", "PUT", path, dict(edit, scope="global"), 409)
    call("host", "PUT", path, dict(edit, body="bad\nline"), 400)
    call("host", "PUT", path, dict(edit, version=3), 409)
    with ThreadPoolExecutor(5) as pool:
        results = list(pool.map(lambda _: call("host", "PUT", path, edit), range(5)))
    assert results == [results[0]] * 5
    assert len(call("host", suffix=path + "/history")) == 2
    call("host", "PUT", path, dict(edit, body="stale"), 409)
    assert "corrected" in recall("vm2", "PostgreSQL")
    forget = {"version": 3, "scope": "project", "forget": True}
    for _ in range(2):
        assert call("host", "PUT", path, forget)["forgotten"]
    history = call("host", suffix=path + "/history")
    assert len(history) == 1 and history[0]["entry"] is None
    assert "systemMessage" in hook("host", stop)
    call("host", "PUT", path, dict(edit, version=4), 409)
    assert not call("vm2")["items"]

    shared = {"version": 1, "scope": "global", "body": "Shared global example"}
    call("vm1", "PUT", "/" + new_id(), shared, 409)
    call("host", "PUT", "/" + new_id(), shared)
    assert not call("vm1")["items"]
    for name in ("vm2", "outside"):
        assert call(name)["items"][0]["body"] == shared["body"]

    # More than a page. The best match is deliberately last by UUID.
    for i in range(1, 105):
        call("vm2", "PUT", "/" + str(uuid.UUID(int=i)),
             dict(shared, scope="project", body=f"pagination example {i}"))
    call("vm1", "PUT", "/ffffffff-ffff-ffff-ffff-ffffffffffff",
         dict(shared, scope="project", body="pagination firstchoice"))
    context = recall("host", "pagination firstchoice")
    assert context.count("pagination") == 3 and "firstchoice" in context
    admin(f"DELETE FROM relay.memory_members WHERE task_id = '{task}'")
    call("host", status=404)
    call("host", "PUT", "/" + new_id(), shared, 409)
    print("PASS: memory hooks, scopes, enrollment, replay, corrections, forgetting, ranking and pagination")


if __name__ == "__main__":
    with TemporaryDirectory() as directory:
        verify(Path(directory).resolve())

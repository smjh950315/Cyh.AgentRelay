"""Exercise stage one against a disposable AgentRelay database through a running API."""

import concurrent.futures
import json
import os
import secrets
import sys
import urllib.error
import urllib.request
import uuid

BASE = sys.argv[1].rstrip("/") + "/api/v1"
DEVICES = {name: os.environ[f"Relay__DeviceTokens__{name}"] for name in ("host", "vm1", "vm2")}


def new_id():
    return str(uuid.uuid4())


def request(method, path, device=None, task_token=None, body=None, status=200):
    headers = {"Content-Type": "application/json"}
    if device:
        headers["Authorization"] = "Bearer " + DEVICES[device]
    if task_token:
        headers["X-Relay-Task-Token"] = task_token
    req = urllib.request.Request(BASE + path, None if body is None else json.dumps(body).encode(),
                                 headers, method=method)
    try:
        with urllib.request.urlopen(req, timeout=8) as response:
            assert status == response.status, (method, path, status, response.status)
            data = response.read()
            return json.loads(data) if data else None
    except urllib.error.HTTPError as error:
        assert status == error.code, (method, path, status, error.code)
        return None


def main():
    request("GET", "/projects", status=401)
    for device in DEVICES:
        registration = {"version": 1, "instanceId": new_id(), "displayName": device,
                        "capabilities": ["dotnet"], "environmentManifest": {"os": "Windows"}}
        request("PUT", "/devices/me", device, body=registration)
        assert request("GET", "/devices/me", device)["instanceId"] == registration["instanceId"]

    project_id, physical_id = new_id(), new_id()
    project = f"/projects/{project_id}"
    request("PUT", project, "host", body={"name": "VoiceFoundry fixture"})
    assert any(item["id"] == project_id for item in request("GET", "/projects", "vm1"))

    checkout_paths = {"host": r"Z:\Codex_Env_Win\VoiceFoundry", "vm1": r"Z:\VoiceFoundry",
                      "vm2": r"D:\Work\VoiceFoundry"}
    checkouts = {}
    for device in DEVICES:
        checkout_id = checkouts[device] = new_id()
        body = {"physicalId": physical_id if device != "vm2" else new_id(),
                "version": 1, "path": checkout_paths[device], "branch": "main", "commit": "d4161aa6",
                "trackedChanges": 0, "untrackedFiles": 0 if device == "host" else 10,
                "observedAt": "2026-12-09T00:00:00Z"}
        endpoint = f"{project}/checkouts/{checkout_id}"
        request("PUT", endpoint, device, body=body)
        request("PUT", endpoint, device, body=body)
        request("PUT", endpoint, device, body=body | {"untrackedFiles": 3}, status=409)
        if device == "vm1":
            request("PUT", endpoint, "vm2", body=body | {"version": 2}, status=409)
            request("PUT", endpoint, device, body=body | {"version": 2, "untrackedFiles": 11})
            request("PUT", endpoint, device, body=body, status=409)

    views = {item["deviceId"]: item for item in request("GET", f"{project}/checkouts", "host")}
    assert views["host"]["physicalId"] == views["vm1"]["physicalId"] != views["vm2"]["physicalId"]
    assert views["host"]["commit"] == views["vm1"]["commit"]
    assert views["host"]["untrackedFiles"] == 0 and views["vm1"]["untrackedFiles"] == 11

    tasks = {}

    def register(alias, device):
        task_id, token = tasks[alias] = (new_id(), secrets.token_urlsafe(32))
        req = {"checkoutId": checkouts[device], "title": alias, "goal": "fixture goal", "taskToken": token,
               "codexHostId": device, "codexThreadId": alias}
        path = f"/tasks/{task_id}"
        request("PUT", path, device, body=req)
        request("PUT", path, device, body=req)
        request("PUT", f"/tasks/{new_id()}", device, body=req, status=409)
        assert request("GET", path, device, token)["codexThreadId"] == alias

    for name, owner in (("host", "host"), ("vm1", "vm1"), ("vm1-other", "vm1"), ("vm2", "vm2")):
        register(name, owner)
    directory = request("GET", f"{project}/tasks", "host")
    assert len(directory) == 4 and all("goal" not in task and "tokenHash" not in task for task in directory)
    host, host_token = tasks["host"]
    vm1, vm1_token = tasks["vm1"]
    vm2, vm2_token = tasks["vm2"]
    vm1_other, other_token = tasks["vm1-other"]
    note_id = new_id()
    note = {"recipientTaskId": vm1, "body": "Can you reproduce the build finding?", "evidence": "fixture log",
            "environment": "Host, main"}
    source = f"/tasks/{host}/notes/{note_id}"
    saved = request("PUT", source, "host", host_token, note)
    assert saved == request("PUT", source, "host", host_token, note)
    request("PUT", source, "host", host_token, note | {"body": "Different"}, status=409)
    inbox = f"/tasks/{vm1}/notes"
    received = request("GET", inbox, "vm1", vm1_token)
    assert len(received) == 1 and received[0]["status"] == "pending_verification"
    assert received[0]["sourceTaskId"] == host and received[0]["body"] == note["body"]
    request("GET", inbox, "vm1", status=404)
    request("GET", inbox, "vm1", other_token, status=404)
    request("GET", inbox, "vm2", vm1_token, status=404)
    assert request("GET", f"/tasks/{vm1_other}/notes", "vm1", other_token) == []
    assert request("GET", f"/tasks/{vm2}/notes", "vm2", vm2_token) == []

    reply_id = new_id()
    reply = {"outcome": "verified", "evidence": "fixture reproduction", "environment": "VM1, main"}
    reply_path = f"{inbox}/{note_id}/replies/{reply_id}"
    request("PUT", f"/tasks/{vm1_other}/notes/{note_id}/replies/{reply_id}", "vm1", other_token, reply, 404)
    request("PUT", f"{source}/replies/{reply_id}", "host", host_token, reply, 404)
    saved = request("PUT", reply_path, "vm1", vm1_token, reply)
    assert saved == request("PUT", reply_path, "vm1", vm1_token, reply)
    result = request("GET", f"/tasks/{host}/notes", "host", host_token)
    assert len(result) == 1 and result[0]["status"] == "verified"
    assert len(result[0]["replies"]) == 1 and result[0]["replies"][0]["id"] == reply_id

    # Concurrent retries with the same ID return the same snapshot and only advance the version once.
    updates = f"/tasks/{vm1}/updates"
    start = {"expectedVersion": 1, "status": "running", "checkpoint": "Reproducing", "nextStep": "Build"}
    start_path = f"{updates}/{new_id()}"
    with concurrent.futures.ThreadPoolExecutor(max_workers=4) as pool:
        attempts = [pool.submit(request, "PUT", start_path, "vm1", vm1_token, start) for _ in range(4)]
        assert all(attempt.result()["version"] == 2 for attempt in attempts)
    request("PUT", f"{updates}/{new_id()}", "vm1", vm1_token, start, 409)
    request("PUT", f"{updates}/{new_id()}", "vm1", vm1_token,
            {"expectedVersion": 2, "status": "completed", "checkpoint": "Too soon", "nextStep": ""}, 409)
    for version, status in ((2, "finalizing"), (3, "completed")):
        updated = request("PUT", f"{updates}/{new_id()}", "vm1", vm1_token,
                          {"expectedVersion": version, "status": status, "checkpoint": "Report", "nextStep": ""})
        assert updated["version"] == version + 1
    assert request("GET", f"/tasks/{vm1}", "vm1", vm1_token)["status"] == "completed"
    assert request("PUT", start_path, "vm1", vm1_token, start)["version"] == 2
    print("PASS: registration, path aliases, task isolation, directed notes, replies, retries, and lifecycle")


if __name__ == "__main__":
    main()

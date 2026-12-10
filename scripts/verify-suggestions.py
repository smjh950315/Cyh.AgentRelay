"""Verify recipient suggestions on a fresh loopback database with migrations 001–004."""

from concurrent.futures import ThreadPoolExecutor
from pathlib import Path
import runpy
import secrets


fixture = runpy.run_path(str(Path(__file__).with_name("verify-sse.py")))
request, new_id = fixture["request"], fixture["new_id"]
subscribe, event = fixture["subscribe"], fixture["event"]


def verify():
    project, other = ("/projects/" + new_id() for _ in range(2))
    for path in (project, other):
        request("PUT", path, "host", body={"name": "Suggestion fixture"})
    for owner in ("host", "vm1", "vm2"):
        request("PUT", "/devices/me", owner, body={"version": 1, "instanceId": new_id(), "displayName": owner})

    tasks = {}

    def register(alias, device, title, parent=project):
        checkout, task_id, token = new_id(), new_id(), secrets.token_urlsafe(32)
        request("PUT", f"{parent}/checkouts/{checkout}", device,
                body={"version": 1, "physicalId": new_id(), "path": "C:/fixture/" + alias})
        request("PUT", "/tasks/" + task_id, device, body={"checkoutId": checkout, "title": title,
                "goal": "private sentinel mongoose", "taskToken": token})
        tasks[alias] = (task_id, device, token)
        return task_id

    host = register("host", "host", "Publisher")
    vm1 = register("vm1", "vm1", "Replay cursor 斷線補取")
    vm2 = register("vm2", "vm2", "Test session on VM2")
    foreign = register("foreign", "vm2", "Replay cursor recovery", other)
    done = register("done", "vm1", "Archived mongoose")

    def call(alias, method, suffix, body=None, status=200):
        task, device, token = tasks[alias]
        return request(method, "/tasks/" + task + suffix, device, token, body, status)

    for version, state in enumerate(("running", "finalizing", "completed"), 1):
        call("done", "PUT", "/updates/" + new_id(), {"expectedVersion": version, "status": state,
             "checkpoint": "done", "nextStep": ""})

    def preview(body, expected, reason):
        path = "/suggestions/" + new_id()
        draft = {"body": body, "evidence": "private evidence", "environment": "disposable"}
        result = call("host", "PUT", path, draft)
        assert (result["proposedTaskId"], result["reason"]["code"]) == (expected, reason), result
        assert result["decision"] is None and result["noteId"] is None
        return path, draft

    a, draft = preview("Replay cursor recovery", vm1, "title_overlap")
    b, _ = preview("測試斷線補取資料", vm1, "title_overlap")
    c, _ = preview("cursor", vm1, "title_overlap")
    d, _ = preview("mongoose", None, "no_title_overlap")
    preview("VM2 inventory", vm2, "title_overlap")
    assert call("host", "GET", a)["reason"]["matchedTerms"] == ["cursor", "replay"]
    register("tie", "vm1", "Cursor replay")
    preview("cursor replay", None, "tied_titles")
    assert call("host", "PUT", a, draft)["proposedTaskId"] == vm1
    call("host", "PUT", a, draft | {"body": "changed"}, 409)
    for alias in ("vm1", "vm2"):
        call(alias, "GET", a, status=404)
        call(alias, "PUT", a + "/decision", {"action": "accept"}, 404)
        assert call(alias, "GET", "/notes") == []
    request("GET", "/tasks/" + host + a, "vm2", tasks["host"][2], status=404)
    request("GET", "/tasks/" + host + a, "host", status=404)

    def decide(path, action, target=None, status=200):
        body = {"action": action}
        if target is not None:
            body["recipientTaskId"] = target
        return call("host", "PUT", path + "/decision", body, status)

    decide(d, "accept", status=409)
    for target in (foreign, done, vm1):
        decide(b, "redirect", target, 409)
    decide(b, "redirect", host, 400)
    decide(b, "redirect", status=400)
    with ThreadPoolExecutor(max_workers=5) as pool:
        results = list(pool.map(lambda _: decide(a, "accept"), range(5)))
    accepted = results[0]["noteId"]
    assert accepted and all(row == results[0] for row in results)
    redirected = decide(b, "redirect", vm2)
    assert redirected == decide(b, "redirect", vm2)
    assert redirected["recipientTaskId"] == vm2 and redirected["proposedTaskId"] == vm1
    decide(b, "redirect", tasks["tie"][0], 409)
    for path in (c, d):
        assert decide(path, "skip")["noteId"] is None
        decide(path, "skip")
        decide(path, "redirect", vm2, 409)
    decide(a, "skip", status=409)
    assert call("host", "GET", a)["outcome"] == "pending_verification"
    reply = new_id()
    call("vm1", "PUT", f"/notes/{accepted}/replies/{reply}",
         {"outcome": "verified", "evidence": "confirmed", "environment": "fixture"})
    assert call("host", "GET", a)["outcome"] == "verified"

    for alias, expected in (("vm1", [accepted]), ("vm2", [redirected["noteId"]]), ("tie", []), ("foreign", [])):
        assert [n["id"] for n in call(alias, "GET", "/notes")] == expected
        # The task's own update bounds the assertion that no other event reached this inbox.
        fence = new_id()
        call(alias, "PUT", "/updates/" + fence,
             {"expectedVersion": 1, "status": "running", "checkpoint": "fence", "nextStep": ""})
        task, owner, token = tasks[alias]
        expected_events = [("note.shared", n) for n in expected]
        if alias == "vm1":
            expected_events.append(("note.replied", reply))
        expected_events.append(("task.updated", fence))
        with subscribe(task, owner, token) as stream:
            for seq, pair in enumerate(expected_events, 1):
                kind, data = event(stream, task, seq)
                assert (kind, data["id"]) == pair
    metrics = call("host", "GET", "/suggestions/metrics")
    assert metrics == {"previews": 6, "decided": 4, "accepted": 1, "redirected": 1,
                       "skipped": 2, "decidedWithProposal": 3, "adoptionRate": 1 / 3}
    assert call("vm2", "GET", "/suggestions/metrics")["previews"] == 0
    print("PASS: 6/6 labeled recommendations, 2/2 chosen destinations, adoption 1/3 in fixture;"
          " private previews, atomic retries, skip, replies and isolated SSE verified")


if __name__ == "__main__":
    verify()

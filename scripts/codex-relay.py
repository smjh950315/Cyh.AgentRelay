"""A Codex lifecycle hook and a one-shot dispatcher for an existing task."""

import argparse
from collections import deque
import json
import os
import queue
import subprocess
import sys
import threading
import time
import urllib.error
import urllib.parse
import urllib.request
import uuid


EVENTS = {
    "SessionStart": "session_started",
    "UserPromptSubmit": "prompt_submitted",
    "Stop": "turn_stopped",
    "Interrupt": "turn_interrupted",
}


class NoRedirect(urllib.request.HTTPRedirectHandler):
    def redirect_request(self, req, fp, code, msg, headers, newurl):
        return None


class Relay:
    def __init__(self, *, memory=False):
        url = os.environ["RELAY_API_URL"].rstrip("/")
        target = urllib.parse.urlsplit(url)
        if (not target.hostname or target.username or target.password or target.query or target.fragment
                or (target.scheme != "https" and
                    (target.scheme != "http" or target.hostname not in ("127.0.0.1", "::1", "localhost")))):
            raise ValueError("Use an HTTPS Relay URL or a loopback HTTP URL.")
        prefix = "RELAY_MEMORY_TASK_" if memory else "RELAY_TASK_"
        self.task_id = str(uuid.UUID(os.environ[prefix + "ID"]))
        resource = "memories" if memory else "codex"
        self.url = f"{url}/api/v1/tasks/{self.task_id}/{resource}"
        self.timeout = 2 if memory else 8
        self.headers = {
            "Authorization": "Bearer " + os.environ["RELAY_DEVICE_TOKEN"],
            "X-Relay-Task-Token": os.environ[prefix + "TOKEN"],
            "Content-Type": "application/json",
        }
        self.opener = urllib.request.build_opener(NoRedirect())

    def request(self, method, path, data=None):
        payload = None if data is None else json.dumps(data).encode("utf-8")
        request = urllib.request.Request(self.url + path, payload, self.headers, method=method)
        with self.opener.open(request, timeout=self.timeout) as response:
            return json.load(response)


class CodexError(Exception):
    pass


class AppServer:
    def __init__(self, command, timeout):
        self.timeout = timeout
        child_env = {key: value for key, value in os.environ.items() if not key.startswith("RELAY_")}
        self.child = subprocess.Popen(command + ["app-server", "--listen", "stdio://"],
                                      stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.DEVNULL,
                                      text=True, encoding="utf-8", env=child_env)
        self.messages = queue.Queue()
        self.completions = deque(maxlen=32)
        self.next_id = 0
        self.reader = threading.Thread(target=self.read, daemon=True)
        self.reader.start()

    def __enter__(self):
        return self

    def __exit__(self, *_):
        try:
            self.child.stdin.close()
        except OSError:
            pass
        try:
            self.child.wait(timeout=5)
        except subprocess.TimeoutExpired:
            self.child.kill()
            self.child.wait()
        self.reader.join(timeout=1)
        self.child.stdout.close()

    def read(self):
        try:
            for line in self.child.stdout:
                self.messages.put(json.loads(line))
        except (OSError, UnicodeError, json.JSONDecodeError):
            pass
        finally:
            self.messages.put(None)

    def send(self, message):
        self.child.stdin.write(json.dumps(message) + "\n")
        self.child.stdin.flush()

    def receive(self, deadline):
        try:
            message = self.messages.get(timeout=max(0, deadline - time.monotonic()))
        except queue.Empty as error:
            raise CodexError("Codex app-server timed out.") from error
        if not isinstance(message, dict):
            raise CodexError("Codex app-server closed or returned invalid data.")
        if "method" in message and "id" in message:
            raise CodexError("Codex requires an interactive client to handle a request.")
        return message

    def call(self, method, **params):
        self.next_id += 1
        self.send({"method": method, "id": self.next_id, "params": params})
        deadline = time.monotonic() + min(self.timeout, 30)
        while True:
            message = self.receive(deadline)
            if message.get("method") == "turn/completed":
                self.completions.append(message["params"])
            if message.get("id") == self.next_id:
                if "error" in message:
                    raise CodexError(f"Codex rejected {method}.")
                return message["result"]

    def wait_turn(self, thread_id, turn_id):
        deadline = time.monotonic() + self.timeout
        while True:
            if self.completions:
                event = self.completions.popleft()
            else:
                message = self.receive(deadline)
                if message.get("method") != "turn/completed":
                    continue
                event = message["params"]
            if event["threadId"] == thread_id and event["turn"]["id"] == turn_id:
                return event["turn"]["status"]


def hook():
    thread_id = os.environ.get("RELAY_CODEX_THREAD_ID")
    if not thread_id:
        return

    event = json.load(sys.stdin)
    kind = EVENTS.get(event.get("hook_event_name"))
    if not kind or event.get("session_id") != thread_id:
        return
    body = {"kind": kind, "threadId": thread_id}
    if kind != "session_started":
        if not event.get("turn_id"):
            return
        body["turnId"] = event["turn_id"]
    relay = Relay()
    relay.request("PUT", f"/activity/{uuid.uuid4()}", body)


def dispatch(args):
    relay = Relay()
    host_id = os.environ["RELAY_CODEX_HOST_ID"]
    thread_id = os.environ["RELAY_CODEX_THREAD_ID"]
    path = f"/dispatches/{args.id}"
    claim_id = str(uuid.uuid4())
    if not args.codex_command:
        raise ValueError("Provide a Codex executable.")
    claimed = relay.request("POST", path + "/claim", {
        "claimId": claim_id, "codexHostId": host_id, "codexThreadId": thread_id,
    })
    turn_id = None

    def report(state, detail=None):
        return relay.request("PUT", path + "/result", {
            "claimId": claim_id, "state": state, "codexTurnId": turn_id, "detail": detail,
        })

    try:
        with AppServer(args.codex_command, args.timeout) as codex:
            codex.call("initialize", clientInfo={"name": "cyh_agentrelay", "version": "0.1.0"})
            codex.send({"method": "initialized"})
            thread = codex.call("thread/resume", threadId=thread_id, excludeTurns=True)["thread"]
            if thread["id"] != thread_id or thread.get("status", {}).get("type") != "idle":
                raise CodexError("The existing Codex thread could not be confirmed idle.")

            # The dispatch UUID provides a marker if delivery must be reconciled against the thread.
            prompt = f"[AgentRelay dispatch {args.id}]\n\n{claimed['prompt']}"
            candidate = codex.call("turn/start", threadId=thread_id, input=[{"type": "text", "text": prompt}])["turn"]["id"]
            if not isinstance(candidate, str) or not candidate.strip() or len(candidate) > 512:
                raise CodexError("Codex returned no turn ID.")
            turn_id = candidate
            report("accepted")
            outcome = codex.wait_turn(thread_id, turn_id)
            if outcome not in ("completed", "failed", "interrupted"):
                raise CodexError("Codex returned an unknown terminal state.")
            report("completed" if outcome == "completed" else "failed", outcome)
            print(f"Codex dispatch {args.id}: {outcome}")
            return 0 if outcome == "completed" else 1
    except (CodexError, KeyError, ValueError, OSError, subprocess.SubprocessError):
        try:
            report("needs_review", "Delivery or outcome could not be confirmed. Check the Codex thread before retrying.")
        except OSError:
            pass
        print("Dispatch requires review. Check the existing Codex thread for the dispatch marker.", file=sys.stderr)
        return 1


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    modes = parser.add_subparsers(dest="mode", required=True)
    modes.add_parser("hook")
    modes.add_parser("memory-hook")
    worker = modes.add_parser("dispatch")
    worker.add_argument("id", type=uuid.UUID)
    worker.add_argument("--timeout", type=int, default=300, choices=range(1, 1801), metavar="SECONDS")
    worker.add_argument("--codex-command", nargs=argparse.REMAINDER, default=["codex"])
    args = parser.parse_args()
    if args.mode == "memory-hook":
        from relay_memory import run_hook
        return run_hook(Relay)
    try:
        if args.mode == "hook":
            hook()
            return 0
        return dispatch(args)
    except urllib.error.HTTPError as error:
        print(f"AgentRelay returned HTTP {error.code}.", file=sys.stderr)
    except (OSError, ValueError, KeyError):
        print("AgentRelay configuration, hook input, or connection failed.", file=sys.stderr)
    # Hook delivery is best effort and must allow Codex to continue its turn.
    return 0 if args.mode == "hook" else 1


if __name__ == "__main__":
    sys.exit(main())

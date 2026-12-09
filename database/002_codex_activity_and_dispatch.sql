BEGIN;

CREATE TABLE relay.codex_activity (
    task_id uuid NOT NULL REFERENCES relay.tasks,
    id uuid NOT NULL,
    kind text NOT NULL CHECK (kind IN ('session_started', 'prompt_submitted', 'turn_stopped', 'turn_interrupted')),
    thread_id text NOT NULL,
    turn_id text,
    reported_at timestamptz NOT NULL DEFAULT clock_timestamp(),
    PRIMARY KEY (task_id, id),
    CHECK ((kind = 'session_started') = (turn_id IS NULL))
);

CREATE INDEX ON relay.codex_activity (task_id, reported_at DESC, id DESC);

CREATE TABLE relay.codex_dispatches (
    id uuid PRIMARY KEY,
    source_task_id uuid NOT NULL REFERENCES relay.tasks,
    recipient_task_id uuid NOT NULL REFERENCES relay.tasks,
    codex_host_id text NOT NULL,
    codex_thread_id text NOT NULL,
    prompt text NOT NULL,
    state text NOT NULL DEFAULT 'queued'
        CHECK (state IN ('queued', 'claimed', 'accepted', 'completed', 'failed', 'needs_review')),
    claim_id uuid,
    codex_turn_id text,
    detail text,
    created_at timestamptz NOT NULL DEFAULT clock_timestamp(),
    updated_at timestamptz NOT NULL DEFAULT clock_timestamp(),
    CHECK (source_task_id <> recipient_task_id),
    CHECK ((state = 'queued') = (claim_id IS NULL)),
    CHECK ((state NOT IN ('accepted', 'completed', 'failed')) OR codex_turn_id IS NOT NULL)
);

CREATE INDEX ON relay.codex_dispatches (recipient_task_id, state, created_at, id);
CREATE INDEX ON relay.codex_dispatches (source_task_id, created_at, id);
CREATE UNIQUE INDEX codex_dispatches_active_thread_idx
    ON relay.codex_dispatches (codex_host_id, codex_thread_id)
    WHERE state IN ('claimed', 'accepted');

COMMIT;

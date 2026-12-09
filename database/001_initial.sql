BEGIN;

CREATE SCHEMA relay;

CREATE TABLE relay.devices (
    id text PRIMARY KEY,
    version integer NOT NULL,
    details jsonb NOT NULL
);

CREATE TABLE relay.projects (
    id uuid PRIMARY KEY,
    name text NOT NULL
);

CREATE TABLE relay.checkouts (
    id uuid PRIMARY KEY,
    project_id uuid NOT NULL REFERENCES relay.projects,
    physical_id uuid NOT NULL,
    device_id text NOT NULL REFERENCES relay.devices,
    version integer NOT NULL,
    details jsonb NOT NULL,
    UNIQUE (id, project_id, device_id)
);

CREATE TABLE relay.tasks (
    id uuid PRIMARY KEY,
    project_id uuid NOT NULL,
    checkout_id uuid NOT NULL,
    device_id text NOT NULL,
    token_hash bytea NOT NULL UNIQUE CHECK (octet_length(token_hash) = 32),
    codex_host_id text,
    codex_thread_id text,
    title text NOT NULL,
    goal text NOT NULL,
    status text NOT NULL DEFAULT 'pending'
        CHECK (status IN ('pending', 'running', 'blocked', 'finalizing', 'completed')),
    checkpoint text,
    next_step text,
    version integer NOT NULL DEFAULT 1,
    FOREIGN KEY (checkout_id, project_id, device_id) REFERENCES relay.checkouts (id, project_id, device_id)
);

CREATE INDEX ON relay.tasks (project_id, id);

CREATE TABLE relay.task_updates (
    task_id uuid NOT NULL REFERENCES relay.tasks,
    id uuid NOT NULL,
    expected_version integer NOT NULL,
    status text NOT NULL,
    checkpoint text NOT NULL,
    next_step text NOT NULL,
    result jsonb NOT NULL,
    PRIMARY KEY (task_id, id)
);

CREATE TABLE relay.notes (
    id uuid PRIMARY KEY,
    source_task_id uuid NOT NULL REFERENCES relay.tasks,
    recipient_task_id uuid NOT NULL REFERENCES relay.tasks,
    body text NOT NULL,
    evidence text NOT NULL,
    environment text NOT NULL,
    created_at timestamptz NOT NULL DEFAULT now(),
    CHECK (source_task_id <> recipient_task_id)
);

CREATE INDEX ON relay.notes (recipient_task_id, created_at, id);
CREATE INDEX ON relay.notes (source_task_id, created_at, id);

CREATE TABLE relay.replies (
    id uuid PRIMARY KEY,
    note_id uuid NOT NULL REFERENCES relay.notes,
    outcome text NOT NULL CHECK (outcome IN ('verified', 'not_reproduced', 'not_applicable')),
    evidence text NOT NULL,
    environment text NOT NULL,
    created_at timestamptz NOT NULL DEFAULT now()
);

CREATE INDEX ON relay.replies (note_id, created_at, id);

COMMIT;

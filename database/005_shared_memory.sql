BEGIN;

-- Only an administrator can enrol a task. Registering a checkout in a public
-- project directory does not by itself confer access to shared memories.
CREATE TABLE relay.memory_members (
    task_id uuid PRIMARY KEY REFERENCES relay.tasks,
    allow_global boolean NOT NULL DEFAULT false
);

CREATE TABLE relay.memories (
    id uuid PRIMARY KEY,
    source_task_id uuid NOT NULL REFERENCES relay.tasks,
    scope text NOT NULL CHECK (scope IN ('project', 'global')),
    version integer NOT NULL CHECK (version > 0),
    entry jsonb,
    history jsonb NOT NULL DEFAULT '[]',
    created_at timestamptz NOT NULL DEFAULT now(),
    updated_at timestamptz NOT NULL DEFAULT now(),
    CHECK (entry IS NOT NULL OR history = '[]'::jsonb)
);

-- A null entry is a permanent tombstone preventing late delivery from
-- restoring forgotten content. The source task's project is immutable.
CREATE INDEX ON relay.memories (source_task_id, id) WHERE entry IS NOT NULL;

COMMIT;

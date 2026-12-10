BEGIN;

CREATE TABLE relay.recipient_suggestions (
    source_task_id uuid NOT NULL REFERENCES relay.tasks,
    id uuid NOT NULL,
    body text NOT NULL,
    evidence text NOT NULL,
    environment text NOT NULL,
    proposed_task_id uuid REFERENCES relay.tasks,
    reason jsonb NOT NULL,
    created_at timestamptz NOT NULL DEFAULT now(),
    decision text CHECK (decision IN ('accept', 'redirect', 'skip')),
    decided_at timestamptz,
    note_id uuid UNIQUE REFERENCES relay.notes,
    PRIMARY KEY (source_task_id, id),
    CHECK (source_task_id <> proposed_task_id),
    CHECK ((decision IS NULL) = (decided_at IS NULL)),
    CHECK ((note_id IS NOT NULL) = coalesce(decision IN ('accept', 'redirect'), false)),
    CHECK (decision <> 'accept' OR proposed_task_id IS NOT NULL)
);

COMMIT;

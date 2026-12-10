BEGIN;

CREATE TABLE relay.task_event_heads (
    task_id uuid PRIMARY KEY REFERENCES relay.tasks,
    last_id bigint NOT NULL
);

CREATE TABLE relay.task_events (
    task_id uuid NOT NULL REFERENCES relay.tasks,
    event_id bigint NOT NULL,
    kind text NOT NULL,
    payload jsonb NOT NULL,
    PRIMARY KEY (task_id, event_id)
);

-- The domain write and its audience-specific events commit together. Per-task
-- counters serialize allocation through commit, so a reader cannot skip a
-- still-uncommitted lower ID. Lock both audiences in the same order.
CREATE FUNCTION relay.capture_task_event() RETURNS trigger
LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog, pg_temp AS $$
DECLARE
    audiences uuid[];
    audience uuid;
    position bigint;
    kind text;
    payload jsonb := jsonb_build_object('id', NEW.id);
BEGIN
    CASE TG_TABLE_NAME
        WHEN 'task_updates' THEN
            audiences := ARRAY[NEW.task_id];
            kind := 'task.updated';
            payload := payload || jsonb_build_object('status', NEW.status, 'version', NEW.expected_version + 1);
        WHEN 'notes' THEN
            audiences := ARRAY[NEW.source_task_id, NEW.recipient_task_id];
            kind := 'note.shared';
        WHEN 'replies' THEN
            SELECT ARRAY[n.source_task_id, n.recipient_task_id] INTO STRICT audiences
            FROM relay.notes n WHERE n.id = NEW.note_id;
            kind := 'note.replied';
            payload := payload || jsonb_build_object('noteId', NEW.note_id, 'outcome', NEW.outcome);
        WHEN 'codex_activity' THEN
            audiences := ARRAY[NEW.task_id];
            kind := 'codex.activity';
            payload := payload || jsonb_build_object('kind', NEW.kind, 'threadId', NEW.thread_id, 'turnId', NEW.turn_id);
        WHEN 'codex_dispatches' THEN
            audiences := ARRAY[NEW.source_task_id, NEW.recipient_task_id];
            kind := 'dispatch.changed';
            payload := payload || jsonb_build_object('state', NEW.state, 'turnId', NEW.codex_turn_id);
    END CASE;
    FOR audience IN SELECT unnest(audiences) ORDER BY 1 LOOP
        INSERT INTO relay.task_event_heads AS h (task_id, last_id) VALUES (audience, 1)
        ON CONFLICT (task_id) DO UPDATE SET last_id = h.last_id + 1 RETURNING last_id INTO position;
        INSERT INTO relay.task_events VALUES (audience, position, kind, payload);
    END LOOP;
    RETURN NULL;
END;
$$;
REVOKE ALL ON FUNCTION relay.capture_task_event() FROM PUBLIC;

CREATE TRIGGER task_updated AFTER INSERT ON relay.task_updates
    FOR EACH ROW EXECUTE FUNCTION relay.capture_task_event();
CREATE TRIGGER note_shared AFTER INSERT ON relay.notes
    FOR EACH ROW EXECUTE FUNCTION relay.capture_task_event();
CREATE TRIGGER note_replied AFTER INSERT ON relay.replies
    FOR EACH ROW EXECUTE FUNCTION relay.capture_task_event();
CREATE TRIGGER activity_reported AFTER INSERT ON relay.codex_activity
    FOR EACH ROW EXECUTE FUNCTION relay.capture_task_event();
CREATE TRIGGER dispatch_created AFTER INSERT ON relay.codex_dispatches
    FOR EACH ROW EXECUTE FUNCTION relay.capture_task_event();
CREATE TRIGGER dispatch_changed AFTER UPDATE ON relay.codex_dispatches
    FOR EACH ROW WHEN (OLD.state IS DISTINCT FROM NEW.state)
    EXECUTE FUNCTION relay.capture_task_event();

COMMIT;

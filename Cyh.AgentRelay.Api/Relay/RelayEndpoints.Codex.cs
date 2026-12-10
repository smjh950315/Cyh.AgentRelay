using Npgsql;

namespace Cyh.AgentRelay.Api.Relay;

internal static partial class RelayEndpoints
{
    private const string DispatchFields = """
        jsonb_build_object('id', id, 'sourceTaskId', source_task_id, 'recipientTaskId', recipient_task_id,
            'codexHostId', codex_host_id, 'codexThreadId', codex_thread_id, 'prompt', prompt,
            'state', state, 'codexTurnId', codex_turn_id, 'detail', detail,
            'createdAt', created_at, 'updatedAt', updated_at)
        """;

    private static void MapCodex(RouteGroupBuilder task)
    {
        task.MapGet("/codex/activity", ListActivity);
        task.MapPut("/codex/activity/{eventId:guid}", ReportActivity);
        task.MapGet("/codex/dispatches", ListDispatches);
        task.MapPut("/codex/dispatches/{dispatchId:guid}", QueueDispatch);
        task.MapGet("/codex/dispatches/{dispatchId:guid}", ReadDispatch);
        task.MapPost("/codex/dispatches/{dispatchId:guid}/claim", ClaimDispatch);
        task.MapPut("/codex/dispatches/{dispatchId:guid}/result", ReportDispatch);
    }

    private static async Task<IResult> ReportActivity(
        RelayStore store, Guid taskId, Guid eventId, CodexActivity input, CancellationToken ct)
    {
        if (eventId == Guid.Empty || !Text(input.ThreadId, 512) ||
            input.Kind is not ("session_started" or "prompt_submitted" or "turn_stopped" or "turn_interrupted") ||
            (input.Kind == "session_started" ? input.TurnId is not null : !Text(input.TurnId, 512)))
        {
            return Results.BadRequest();
        }

        return Written(await store.Query("""
            INSERT INTO relay.codex_activity AS activity (task_id, id, kind, thread_id, turn_id)
            SELECT id, @event, @kind, @thread, @turn
            FROM relay.tasks WHERE id = @task AND codex_thread_id = @thread
            ON CONFLICT (task_id, id) DO UPDATE SET kind = activity.kind
            WHERE activity.kind = excluded.kind AND activity.thread_id = excluded.thread_id
                AND activity.turn_id IS NOT DISTINCT FROM excluded.turn_id
            RETURNING jsonb_build_object('id', id, 'kind', kind, 'threadId', thread_id, 'turnId', turn_id,
                'reportedAt', reported_at)
            """, ct, ("task", taskId), ("event", eventId), ("kind", input.Kind), ("thread", input.ThreadId),
            ("turn", input.TurnId)));
    }

    private static async Task<IResult> ListActivity(RelayStore store, Guid taskId, CancellationToken ct) =>
        Results.Ok(await store.Query("""
            SELECT coalesce(jsonb_agg(jsonb_build_object('id', id, 'kind', kind, 'threadId', thread_id,
                'turnId', turn_id, 'reportedAt', reported_at) ORDER BY reported_at DESC, id DESC), '[]'::jsonb)
            FROM (
                SELECT id, kind, thread_id, turn_id, reported_at
                FROM relay.codex_activity WHERE task_id = @task ORDER BY reported_at DESC, id DESC LIMIT 100
            ) recent
            """, ct, ("task", taskId)));

    private static async Task<IResult> QueueDispatch(
        RelayStore store, Guid taskId, Guid dispatchId, DispatchRequest input, CancellationToken ct)
    {
        if (dispatchId == Guid.Empty || input.RecipientTaskId == Guid.Empty ||
            input.RecipientTaskId == taskId || !Text(input.Prompt, 16000))
        {
            return Results.BadRequest();
        }

        return Written(await store.Query($"""
            INSERT INTO relay.codex_dispatches AS dispatch
                (id, source_task_id, recipient_task_id, codex_host_id, codex_thread_id, prompt)
            SELECT @dispatch, source.id, recipient.id, recipient.codex_host_id, recipient.codex_thread_id, @prompt
            FROM relay.tasks source JOIN relay.tasks recipient ON source.project_id = recipient.project_id
            WHERE source.id = @task AND recipient.id = @recipient
                AND nullif(btrim(recipient.codex_host_id), '') IS NOT NULL
                AND nullif(btrim(recipient.codex_thread_id), '') IS NOT NULL
            ON CONFLICT (id) DO UPDATE SET prompt = dispatch.prompt
            WHERE dispatch.source_task_id = excluded.source_task_id
                AND dispatch.recipient_task_id = excluded.recipient_task_id AND dispatch.prompt = excluded.prompt
            RETURNING {DispatchFields}
            """, ct, ("task", taskId), ("dispatch", dispatchId), ("recipient", input.RecipientTaskId),
            ("prompt", input.Prompt)));
    }

    private static async Task<IResult> ReadDispatch(RelayStore store, Guid taskId, Guid dispatchId, CancellationToken ct)
    {
        var row = await store.Query($"""
            SELECT {DispatchFields} FROM relay.codex_dispatches
            WHERE id = @dispatch AND (source_task_id = @task OR recipient_task_id = @task)
            """, ct, ("task", taskId), ("dispatch", dispatchId));
        return row.HasValue ? Results.Ok(row.Value) : Results.NotFound();
    }

    private static async Task<IResult> ListDispatches(
        RelayStore store, Guid taskId, string? state, int? limit, CancellationToken ct)
    {
        if (state is null && limit is null)
        {
            return Results.Ok(await store.Query($"""
                SELECT coalesce(jsonb_agg({DispatchFields} ORDER BY created_at DESC, id DESC), '[]'::jsonb)
                FROM (
                    SELECT * FROM relay.codex_dispatches
                    WHERE source_task_id = @task OR recipient_task_id = @task
                    ORDER BY created_at DESC, id DESC LIMIT 100
                ) recent
                """, ct, ("task", taskId)));
        }

        if (state is not ("queued" or "claimed" or "accepted") || limit is < 1 or > 100)
        {
            return Results.BadRequest();
        }

        return Results.Ok(await store.Query($"""
            SELECT coalesce(jsonb_agg({DispatchFields} ORDER BY created_at, id), '[]'::jsonb)
            FROM (
                SELECT * FROM relay.codex_dispatches
                WHERE recipient_task_id = @task AND state = @state
                ORDER BY created_at, id LIMIT @limit
            ) incoming
            """, ct, ("task", taskId), ("state", state), ("limit", limit ?? 20)));
    }

    private static async Task<IResult> ClaimDispatch(
        RelayStore store, Guid taskId, Guid dispatchId, DispatchClaim input, CancellationToken ct)
    {
        if (input.ClaimId == Guid.Empty || !Text(input.CodexHostId, 512) || !Text(input.CodexThreadId, 512))
        {
            return Results.BadRequest();
        }

        try
        {
            return Written(await store.Query($"""
                UPDATE relay.codex_dispatches
                SET state = 'claimed', claim_id = @claim,
                    updated_at = CASE WHEN state = 'queued' THEN clock_timestamp() ELSE updated_at END
                WHERE id = @dispatch AND recipient_task_id = @task
                    AND codex_host_id = @host AND codex_thread_id = @thread
                    AND (state = 'queued' OR (state = 'claimed' AND claim_id = @claim))
                RETURNING {DispatchFields}
                """, ct, ("task", taskId), ("dispatch", dispatchId), ("claim", input.ClaimId),
                ("host", input.CodexHostId), ("thread", input.CodexThreadId)));
        }
        catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.UniqueViolation &&
            exception.ConstraintName == "codex_dispatches_active_thread_idx")
        {
            return Results.Conflict();
        }
    }

    private static async Task<IResult> ReportDispatch(
        RelayStore store, Guid taskId, Guid dispatchId, DispatchResult input, CancellationToken ct)
    {
        if (input.ClaimId == Guid.Empty || input.State is not ("accepted" or "completed" or "failed" or "needs_review") ||
            (input.CodexTurnId is not null || input.State != "needs_review") && !Text(input.CodexTurnId, 512) ||
            !OptionalText(input.Detail, 2000))
        {
            return Results.BadRequest();
        }

        return Written(await store.Query($"""
            UPDATE relay.codex_dispatches
            SET state = @state, codex_turn_id = coalesce(@turn, codex_turn_id), detail = @detail,
                updated_at = CASE WHEN state <> @state THEN clock_timestamp() ELSE updated_at END
            WHERE id = @dispatch AND recipient_task_id = @task AND claim_id = @claim
                AND (codex_turn_id IS NULL OR @turn IS NULL OR codex_turn_id = @turn)
                AND (state = 'claimed' AND @state IN ('accepted', 'needs_review')
                    OR state = 'accepted' AND @state IN ('completed', 'failed', 'needs_review')
                    OR state = @state AND (codex_turn_id IS NOT DISTINCT FROM @turn OR @turn IS NULL)
                        AND detail IS NOT DISTINCT FROM @detail)
            RETURNING {DispatchFields}
            """, ct, ("task", taskId), ("dispatch", dispatchId), ("claim", input.ClaimId),
            ("state", input.State), ("turn", input.CodexTurnId), ("detail", input.Detail)));
    }

    private sealed record CodexActivity(string? Kind, string? ThreadId, string? TurnId);
    private sealed record DispatchRequest(Guid RecipientTaskId, string? Prompt);
    private sealed record DispatchClaim(Guid ClaimId, string? CodexHostId, string? CodexThreadId);
    private sealed record DispatchResult(Guid ClaimId, string? State, string? CodexTurnId, string? Detail);
}

using System.Text.Json;

namespace Cyh.AgentRelay.Api.Relay;

internal static partial class RelayEndpoints
{
    private static void MapMemory(RouteGroupBuilder task)
    {
        var memory = task.MapGroup("/memories");
        memory.AddEndpointFilter(async (invocation, next) =>
        {
            invocation.HttpContext.Response.Headers.CacheControl = "no-store";
            return await next(invocation);
        });
        memory.MapGet("", ReadMemories);
        memory.MapGet("/{memoryId:guid}/history", ReadMemoryHistory);
        memory.MapPut("/{memoryId:guid}", WriteMemory);
    }

    // The prompt stays on the client. Use a stable keyset so even older
    // project knowledge can be matched without uploading search terms.
    private static async Task<IResult> ReadMemories(RelayStore store, Guid taskId, Guid? after, CancellationToken ct)
    {
        var result = await store.Query("""
            SELECT jsonb_build_object('projectId', reader.project_id, 'checkoutPath', c.details->>'path',
                'items', coalesce((
                    SELECT jsonb_agg(page.item ORDER BY page.id) FROM (
                        SELECT m.id, m.entry || jsonb_build_object(
                            'id', m.id, 'sourceTaskId', author.id, 'deviceId', author.device_id,
                            'scope', m.scope, 'version', m.version, 'createdAt', m.created_at,
                            'updatedAt', m.updated_at) AS item
                        FROM relay.memories m JOIN relay.tasks author ON author.id = m.source_task_id
                        WHERE m.entry IS NOT NULL AND m.id > @after
                          AND (m.scope = 'project' AND author.project_id = reader.project_id
                               OR m.scope = 'global' AND member.allow_global)
                        ORDER BY m.id LIMIT 100
                    ) page
                ), '[]'::jsonb))
            FROM relay.memory_members member JOIN relay.tasks reader ON reader.id = member.task_id
            JOIN relay.checkouts c ON c.id = reader.checkout_id
            WHERE reader.id = @task
            """, ct, ("task", taskId), ("after", after ?? Guid.Empty));
        return result.HasValue ? Results.Ok(result.Value) : Results.NotFound();
    }

    private static async Task<IResult> ReadMemoryHistory(
        RelayStore store, Guid taskId, Guid memoryId, CancellationToken ct)
    {
        var result = await store.Query("""
            SELECT m.history || jsonb_build_object('version', m.version, 'entry', m.entry, 'updatedAt', m.updated_at)
            FROM relay.memories m JOIN relay.memory_members member ON member.task_id = m.source_task_id
            WHERE m.id = @id AND member.task_id = @task AND (m.scope = 'project' OR member.allow_global)
            """, ct, ("task", taskId), ("id", memoryId));
        return result.HasValue ? Results.Ok(result.Value) : Results.NotFound();
    }

    public sealed record MemoryWrite(int Version, string? Scope, string? Body,
        string? Evidence, string? SessionId, string? TurnId, bool Forget = false);

    private static bool MemoryText(string? value, int max) =>
        Text(value, max) && !value!.Any(char.IsControl);

    private static async Task<IResult> WriteMemory(
        RelayStore store, Guid taskId, Guid memoryId, MemoryWrite input, CancellationToken ct)
    {
        if (memoryId == Guid.Empty || input.Version < 1 || input.Scope is not ("project" or "global") ||
            (input.SessionId is null) != (input.TurnId is null) ||
            input.SessionId != null && (!MemoryText(input.SessionId, 128) || !MemoryText(input.TurnId, 128)))
            return Results.BadRequest();

        JsonElement? entry = null;
        if (input.Forget)
        {
            if (input.Version == 1 || input.Body != null || input.Evidence != null || input.SessionId != null)
                return Results.BadRequest();
        }
        else
        {
            if (!MemoryText(input.Body, 480) || input.Evidence != null && !MemoryText(input.Evidence, 240))
                return Results.BadRequest();
            entry = JsonSerializer.SerializeToElement(new
            {
                body = input.Body, evidence = input.Evidence, sessionId = input.SessionId, turnId = input.TurnId,
                status = input.Evidence == null ? "reported" : "author_verified"
            });
        }

        // Keep the access check and compare-and-set in the same statement.
        // An identical retry returns the original receipt without changing history.
        return Written(await store.Query("""
            INSERT INTO relay.memories AS m (id, source_task_id, scope, version, entry)
            SELECT @id, @task, @scope, @version, CAST(@entry AS jsonb)
            FROM relay.memory_members member
            WHERE member.task_id = @task AND (@scope = 'project' OR member.allow_global)
              AND (@version = 1 OR EXISTS (SELECT 1 FROM relay.memories
                   WHERE id = @id AND source_task_id = @task AND scope = @scope))
            ON CONFLICT (id) DO UPDATE SET
                version = excluded.version, entry = excluded.entry,
                updated_at = CASE WHEN m.version = excluded.version THEN m.updated_at ELSE now() END,
                history = CASE
                    WHEN excluded.entry IS NULL THEN '[]'::jsonb
                    WHEN m.version = excluded.version THEN m.history
                    ELSE m.history || jsonb_build_object('version', m.version,
                        'entry', m.entry, 'updatedAt', m.updated_at)
                END
            WHERE m.source_task_id = excluded.source_task_id AND m.scope = excluded.scope
              AND (m.version = excluded.version AND m.entry IS NOT DISTINCT FROM excluded.entry
                   OR m.entry IS NOT NULL AND excluded.version = m.version + 1)
            RETURNING jsonb_build_object('id', id, 'version', version, 'updatedAt', updated_at,
                'forgotten', entry IS NULL)
            """, ct, ("task", taskId), ("id", memoryId), ("version", input.Version),
            ("scope", input.Scope), ("entry", entry)));
    }
}

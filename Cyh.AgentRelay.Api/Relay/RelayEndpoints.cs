using System.Security.Cryptography;
using System.Text.Json;
using Npgsql;

namespace Cyh.AgentRelay.Api.Relay;

internal static partial class RelayEndpoints
{
    public static void MapRelay(this WebApplication app)
    {
        var api = app.MapGroup("/api/v1");
        api.AddEndpointFilter(async (invocation, next) =>
        {
            var context = invocation.HttpContext;
            var device = context.RequestServices.GetRequiredService<RelayIdentity>().Authenticate(context);
            if (device is null)
            {
                return Results.Unauthorized();
            }
            context.Items[typeof(RelayIdentity)] = device;
            return await next(invocation);
        });

        api.MapGet("/devices/me", ReadDevice);
        api.MapPut("/devices/me", RegisterDevice);
        api.MapGet("/projects", ListProjects);
        api.MapPut("/projects/{projectId:guid}", RegisterProject);
        api.MapGet("/projects/{projectId:guid}/checkouts", ListCheckouts);
        api.MapPut("/projects/{projectId:guid}/checkouts/{checkoutId:guid}", RegisterCheckout);
        api.MapGet("/projects/{projectId:guid}/tasks", ListTasks);
        api.MapPut("/tasks/{taskId:guid}", RegisterTask);

        var task = api.MapGroup("/tasks/{taskId:guid}");
        task.AddEndpointFilter(async (invocation, next) =>
        {
            var context = invocation.HttpContext;
            var taskId = Guid.Parse((string)context.Request.RouteValues["taskId"]!);
            var token = context.Request.Headers["X-Relay-Task-Token"];
            if (token.Count != 1 || !RelayIdentity.TryHash(token[0], out var hash))
            {
                return Results.NotFound();
            }

            var store = context.RequestServices.GetRequiredService<RelayStore>();
            var expected = await store.GetTaskHash(taskId, Device(context), context.RequestAborted);
            if (expected is null || !CryptographicOperations.FixedTimeEquals(hash, expected))
            {
                return Results.NotFound();
            }
            return await next(invocation);
        });
        task.MapGet("", ReadTask);
        task.MapGet("/events", StreamTaskEvents);
        task.MapPut("/updates/{operationId:guid}", UpdateTask);
        task.MapGet("/notes", ListNotes);
        task.MapPut("/notes/{noteId:guid}", ShareNote);
        task.MapPut("/notes/{noteId:guid}/replies/{replyId:guid}", ReplyToNote);
        MapCodex(task);
        MapSuggestions(task);
        MapMemory(task);
    }

    private static async Task<IResult> ReadDevice(HttpContext context, RelayStore store, CancellationToken ct)
    {
        var result = await store.Query("""
            SELECT jsonb_build_object('id', id, 'version', version) || details
            FROM relay.devices WHERE id = @device
            """, ct, ("device", Device(context)));
        return result.HasValue ? Results.Ok(result.Value) : Results.NotFound();
    }

    private static async Task<IResult> RegisterDevice(
        HttpContext context, RelayStore store, DeviceRegistration input, CancellationToken ct)
    {
        if (input.Version < 1 || input.InstanceId == Guid.Empty || !Text(input.DisplayName, 120) ||
            input.EnvironmentManifest is { ValueKind: not JsonValueKind.Object } ||
            input.Capabilities is { Length: > 32 } ||
            input.Capabilities?.Any(capability => !Text(capability, 80)) == true)
        {
            return Results.BadRequest();
        }

        var details = JsonSerializer.SerializeToElement(new
        {
            displayName = input.DisplayName,
            instanceId = input.InstanceId,
            capabilities = input.Capabilities,
            environmentManifest = input.EnvironmentManifest
        });
        return Written(await store.Query("""
            INSERT INTO relay.devices AS device (id, version, details)
            SELECT @device, @version, @details
            WHERE @version = 1 OR EXISTS (SELECT 1 FROM relay.devices WHERE id = @device)
            ON CONFLICT (id) DO UPDATE SET version = excluded.version, details = excluded.details
                WHERE excluded.version = device.version + 1 OR
                    excluded.version = device.version AND excluded.details = device.details
            RETURNING jsonb_build_object('id', id, 'version', version) || details
            """, ct, ("device", Device(context)), ("version", input.Version), ("details", details)));
    }

    private static async Task<IResult> ListProjects(RelayStore store, CancellationToken ct) =>
        Results.Ok(await store.Query("""
            SELECT coalesce(jsonb_agg(jsonb_build_object('id', id, 'name', name) ORDER BY name, id), '[]'::jsonb)
            FROM relay.projects
            """, ct));

    private static async Task<IResult> RegisterProject(
        RelayStore store, Guid projectId, ProjectRegistration input, CancellationToken ct)
    {
        if (projectId == Guid.Empty || !Text(input.Name, 160))
        {
            return Results.BadRequest();
        }

        return Written(await store.Query("""
            INSERT INTO relay.projects AS project (id, name) VALUES (@project, @name)
            ON CONFLICT (id) DO UPDATE SET name = project.name WHERE project.name = excluded.name
            RETURNING jsonb_build_object('id', id, 'name', name)
            """, ct, ("project", projectId), ("name", input.Name)));
    }

    private static async Task<IResult> RegisterCheckout(HttpContext context, RelayStore store,
        Guid projectId, Guid checkoutId, CheckoutRegistration input, CancellationToken ct)
    {
        if (checkoutId == Guid.Empty || input.PhysicalId == Guid.Empty || input.Version < 1 ||
            !Text(input.Path, 2048) || !OptionalText(input.Branch, 512) || !OptionalText(input.Commit, 128) ||
            input.TrackedChanges < 0 || input.UntrackedFiles < 0)
        {
            return Results.BadRequest();
        }

        var details = JsonSerializer.SerializeToElement(new
        {
            path = input.Path, branch = input.Branch, commit = input.Commit,
            trackedChanges = input.TrackedChanges, untrackedFiles = input.UntrackedFiles, observedAt = input.ObservedAt
        });
        return Written(await store.Query("""
            INSERT INTO relay.checkouts AS checkout (id, project_id, physical_id, device_id, version, details)
            SELECT @checkout, @project, @physical, @device, @version, @details
            FROM relay.projects p CROSS JOIN relay.devices d
            WHERE p.id = @project AND d.id = @device AND (
                @version = 1 OR EXISTS (SELECT 1 FROM relay.checkouts WHERE id = @checkout)
            )
            ON CONFLICT (id) DO UPDATE SET version = excluded.version, details = excluded.details
            WHERE checkout.project_id = excluded.project_id AND checkout.device_id = excluded.device_id
                AND checkout.physical_id = excluded.physical_id AND (
                    excluded.version = checkout.version + 1 OR
                    excluded.version = checkout.version AND excluded.details = checkout.details
                )
            RETURNING jsonb_build_object('id', id, 'projectId', project_id, 'physicalId', physical_id,
                'deviceId', device_id, 'version', version) || details
            """, ct, ("checkout", checkoutId), ("project", projectId), ("physical", input.PhysicalId),
            ("device", Device(context)), ("version", input.Version), ("details", details)));
    }

    private static async Task<IResult> ListCheckouts(RelayStore store, Guid projectId, CancellationToken ct) =>
        Results.Ok(await store.Query("""
            SELECT coalesce(jsonb_agg(jsonb_build_object('id', id, 'physicalId', physical_id,
                'deviceId', device_id, 'version', version) || details ORDER BY id), '[]'::jsonb)
            FROM relay.checkouts WHERE project_id = @project
            """, ct, ("project", projectId)));

    private static async Task<IResult> ListTasks(RelayStore store, Guid projectId, CancellationToken ct) =>
        Results.Ok(await store.Query("""
            SELECT coalesce(jsonb_agg(jsonb_build_object('id', id, 'title', title, 'deviceId', device_id,
                'checkoutId', checkout_id, 'status', status) ORDER BY id), '[]'::jsonb)
            FROM relay.tasks WHERE project_id = @project
            """, ct, ("project", projectId)));

    private static async Task<IResult> RegisterTask(HttpContext context, RelayStore store,
        Guid taskId, TaskRegistration input, CancellationToken ct)
    {
        if (taskId == Guid.Empty || !Text(input.Title, 160) || !Text(input.Goal, 4000) ||
            !OptionalText(input.CodexHostId, 512) || !OptionalText(input.CodexThreadId, 512) ||
            !RelayIdentity.TryHash(input.TaskToken, out var hash))
        {
            return Results.BadRequest();
        }

        try
        {
            return Written(await store.Query("""
                INSERT INTO relay.tasks AS task (id, project_id, checkout_id, device_id, token_hash, title, goal,
                    codex_host_id, codex_thread_id)
                SELECT @task, project_id, id, device_id, @hash, @title, @goal, @codexHost, @codexThread
                FROM relay.checkouts WHERE id = @checkout AND device_id = @device
                ON CONFLICT (id) DO UPDATE SET title = task.title
                WHERE task.checkout_id = excluded.checkout_id AND task.token_hash = excluded.token_hash
                    AND task.title = excluded.title AND task.goal = excluded.goal
                    AND task.codex_host_id IS NOT DISTINCT FROM excluded.codex_host_id
                    AND task.codex_thread_id IS NOT DISTINCT FROM excluded.codex_thread_id
                RETURNING jsonb_build_object('id', id, 'projectId', project_id, 'status', status, 'version', version)
                """, ct, ("task", taskId), ("checkout", input.CheckoutId), ("device", Device(context)),
                ("hash", hash), ("title", input.Title), ("goal", input.Goal), ("codexHost", input.CodexHostId),
                ("codexThread", input.CodexThreadId)));
        }
        catch (PostgresException exception) when (
            exception.SqlState == PostgresErrorCodes.UniqueViolation && exception.ConstraintName == "tasks_token_hash_key")
        {
            return Results.Conflict();
        }
    }

    private static async Task<IResult> ReadTask(RelayStore store, Guid taskId, CancellationToken ct)
    {
        var result = await store.Query("""
            SELECT jsonb_build_object('id', id, 'projectId', project_id, 'checkoutId', checkout_id, 'deviceId', device_id,
                'title', title, 'goal', goal, 'status', status, 'checkpoint', checkpoint,
                'nextStep', next_step, 'version', version, 'codexHostId', codex_host_id, 'codexThreadId', codex_thread_id)
            FROM relay.tasks WHERE id = @task
            """, ct, ("task", taskId));
        return result.HasValue ? Results.Ok(result.Value) : Results.NotFound();
    }

    private static async Task<IResult> UpdateTask(RelayStore store, Guid taskId, Guid operationId,
        TaskUpdate input, CancellationToken ct)
    {
        if (operationId == Guid.Empty || input.ExpectedVersion < 1 ||
            input.Status is not ("pending" or "running" or "blocked" or "finalizing" or "completed") ||
            !Text(input.Checkpoint, 16000) || input.NextStep is null || !OptionalText(input.NextStep, 4000))
        {
            return Results.BadRequest();
        }
        return Written(await store.AppendTaskUpdate(taskId, operationId, input, ct));
    }

    private static async Task<IResult> ListNotes(RelayStore store, Guid taskId, CancellationToken ct) =>
        Results.Ok(await store.Query("""
            SELECT coalesce(jsonb_agg(jsonb_build_object('id', n.id, 'sourceTaskId', n.source_task_id,
                'recipientTaskId', n.recipient_task_id, 'body', n.body, 'evidence', n.evidence,
                'environment', n.environment, 'createdAt', n.created_at,
                'status', coalesce(responses.items->0->>'outcome', 'pending_verification'),
                'replies', coalesce(responses.items, '[]'::jsonb)) ORDER BY n.created_at, n.id), '[]'::jsonb)
            FROM relay.notes n
            LEFT JOIN LATERAL (
                SELECT jsonb_agg(jsonb_build_object('id', r.id, 'outcome', r.outcome, 'evidence', r.evidence,
                    'environment', r.environment, 'createdAt', r.created_at) ORDER BY r.created_at DESC, r.id DESC) AS items
                FROM relay.replies r WHERE r.note_id = n.id
            ) responses ON true
            WHERE n.source_task_id = @task OR n.recipient_task_id = @task
            """, ct, ("task", taskId)));

    private static async Task<IResult> ShareNote(RelayStore store, Guid taskId, Guid noteId,
        NoteRegistration input, CancellationToken ct)
    {
        if (noteId == Guid.Empty || input.RecipientTaskId == taskId ||
            !Text(input.Body, 16000) || !Text(input.Evidence, 16000) || !Text(input.Environment, 4000))
        {
            return Results.BadRequest();
        }
        return Written(await store.Query("""
            INSERT INTO relay.notes AS note (id, source_task_id, recipient_task_id, body, evidence, environment)
            SELECT @note, src.id, dest.id, @body, @evidence, @environment
            FROM relay.tasks src JOIN relay.tasks dest ON src.project_id = dest.project_id
            WHERE src.id = @source AND dest.id = @recipient
            ON CONFLICT (id) DO UPDATE SET body = note.body
            WHERE note.source_task_id = excluded.source_task_id AND note.recipient_task_id = excluded.recipient_task_id
                AND note.body = excluded.body AND note.evidence = excluded.evidence AND note.environment = excluded.environment
            RETURNING jsonb_build_object('id', id, 'sourceTaskId', source_task_id, 'recipientTaskId', recipient_task_id,
                'status', 'pending_verification', 'createdAt', created_at)
            """, ct, ("note", noteId), ("source", taskId), ("recipient", input.RecipientTaskId),
            ("body", input.Body), ("evidence", input.Evidence), ("environment", input.Environment)));
    }

    private static async Task<IResult> ReplyToNote(RelayStore store, Guid taskId, Guid noteId, Guid replyId,
        NoteReply input, CancellationToken ct)
    {
        if (replyId == Guid.Empty || input.Outcome is not ("verified" or "not_reproduced" or "not_applicable") ||
            !Text(input.Evidence, 16000) || !Text(input.Environment, 4000))
        {
            return Results.BadRequest();
        }
        var visible = await store.Query("""
            SELECT 'true'::jsonb FROM relay.notes WHERE id = @note AND recipient_task_id = @task
            """, ct, ("note", noteId), ("task", taskId));
        if (!visible.HasValue)
        {
            return Results.NotFound();
        }

        return Written(await store.Query("""
            INSERT INTO relay.replies AS reply (id, note_id, outcome, evidence, environment)
            VALUES (@reply, @note, @outcome, @evidence, @environment)
            ON CONFLICT (id) DO UPDATE SET evidence = reply.evidence
            WHERE reply.note_id = excluded.note_id AND reply.outcome = excluded.outcome
                AND reply.evidence = excluded.evidence AND reply.environment = excluded.environment
            RETURNING jsonb_build_object('id', id, 'noteId', note_id, 'outcome', outcome, 'createdAt', created_at)
            """, ct, ("reply", replyId), ("note", noteId), ("outcome", input.Outcome),
            ("evidence", input.Evidence), ("environment", input.Environment)));
    }

    private static string Device(HttpContext context) => (string)context.Items[typeof(RelayIdentity)]!;
    private static bool Text(string? value, int max) => value is not null && value.Length <= max &&
        !string.IsNullOrWhiteSpace(value) && !value.Contains('\0');
    private static bool OptionalText(string? value, int max) => value is null ||
        value.Length <= max && !value.Contains('\0');
    private static IResult Written(JsonElement? result) => result.HasValue
        ? Results.Ok(result.Value)
        : Results.Conflict();

    public sealed record DeviceRegistration(int Version, Guid InstanceId, string? DisplayName,
        string[]? Capabilities, JsonElement? EnvironmentManifest);
    public sealed record ProjectRegistration(string? Name);
    public sealed record CheckoutRegistration(Guid PhysicalId, int Version, string? Path, string? Branch,
        string? Commit, int? TrackedChanges, int? UntrackedFiles, DateTimeOffset? ObservedAt);
    public sealed record TaskRegistration(Guid CheckoutId, string? Title, string? Goal, string? TaskToken,
        string? CodexHostId, string? CodexThreadId);
    public sealed record NoteRegistration(Guid RecipientTaskId, string? Body, string? Evidence, string? Environment);
    public sealed record NoteReply(string? Outcome, string? Evidence, string? Environment);
}

using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Http.Features;

namespace Cyh.AgentRelay.Api.Relay;

internal static partial class RelayEndpoints
{
    private static async Task<IResult> StreamTaskEvents(HttpContext context, RelayStore store, Guid taskId,
        CancellationToken ct)
    {
        var header = context.Request.Headers["Last-Event-ID"];
        long after = 0;
        var prefix = $"{taskId:D}:";
        if (header.Count > 0 && (header.Count != 1 || header[0] is not string cursor ||
            !cursor.StartsWith(prefix, StringComparison.Ordinal) ||
            !long.TryParse(cursor.AsSpan(prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out after)))
            return Results.BadRequest();

        // The group filter authenticates the request. Bind each batch to the same
        // credentials so a removed or reassigned task cannot keep receiving data.
        var device = Device(context);
        if (!RelayIdentity.TryHash(context.Request.Headers["X-Relay-Task-Token"], out var hash))
            return Results.NotFound();

        Task<JsonElement?> ReadBatch() => store.Query("""
            SELECT jsonb_build_object(
                'head', coalesce((SELECT max(event_id) FROM relay.task_events WHERE task_id = @task), 0),
                'events', (SELECT coalesce(jsonb_agg(page ORDER BY page.seq), '[]'::jsonb)
                    FROM (SELECT event_id AS seq, kind, payload FROM relay.task_events
                          WHERE task_id = @task AND event_id > @after ORDER BY event_id LIMIT 100) page))
            FROM relay.tasks WHERE id = @task AND device_id = @device AND token_hash = @hash
            """, ct, ("task", taskId), ("device", device), ("hash", hash), ("after", after));

        var batch = await ReadBatch();
        if (batch is null) return Results.NotFound();
        if (after > batch.Value.GetProperty("head").GetInt64()) return Results.BadRequest();

        var response = context.Response;
        response.ContentType = "text/event-stream; charset=utf-8";
        response.Headers.CacheControl = "no-store";
        response.Headers["X-Accel-Buffering"] = "no";
        context.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();
        await response.WriteAsync(": connected\n\n", ct);
        await response.Body.FlushAsync(ct);
        var lastFlush = Stopwatch.StartNew();
        while (batch.HasValue)
        {
            var events = batch.Value.GetProperty("events");
            foreach (var item in events.EnumerateArray())
            {
                after = item.GetProperty("seq").GetInt64();
                var kind = item.GetProperty("kind").GetString();
                var data = item.GetProperty("payload").GetRawText();
                await response.WriteAsync($"id: {prefix}{after.ToString(CultureInfo.InvariantCulture)}\nevent: {kind}\ndata: {data}\n\n", ct);
            }
            if (events.GetArrayLength() > 0 || lastFlush.Elapsed >= TimeSpan.FromSeconds(15))
            {
                if (events.GetArrayLength() == 0) await response.WriteAsync(": keep-alive\n\n", ct);
                await response.Body.FlushAsync(ct);
                lastFlush.Restart();
            }
            if (after == batch.Value.GetProperty("head").GetInt64())
                await Task.Delay(TimeSpan.FromSeconds(1), ct);
            batch = await ReadBatch();
        }
        return Results.Empty;
    }
}

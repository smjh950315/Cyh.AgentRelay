using System.Text.Json;
using Npgsql;
using NpgsqlTypes;

namespace Cyh.AgentRelay.Api.Relay;

internal sealed partial class RelayStore(NpgsqlDataSource dataSource)
{
    public async Task<JsonElement?> Query(
        string sql, CancellationToken ct, params (string Name, object? Value)[] parameters)
    {
        await using var command = dataSource.CreateCommand(sql);
        AddParameters(command, parameters);
        return await ReadJson(command, ct);
    }

    public async Task<byte[]?> GetTaskHash(Guid task, string device, CancellationToken ct)
    {
        await using var command = dataSource.CreateCommand(
            "SELECT token_hash FROM relay.tasks WHERE id = @task AND device_id = @device");
        AddParameters(command, [("task", task), ("device", device)]);
        return await command.ExecuteScalarAsync(ct) as byte[];
    }

    public async Task<JsonElement?> AppendTaskUpdate(Guid task, Guid operation, TaskUpdate update, CancellationToken ct)
    {
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        AddParameters(command, [("task", task), ("operation", operation), ("version", update.ExpectedVersion),
            ("status", update.Status), ("checkpoint", update.Checkpoint), ("next", update.NextStep)]);

        // Serialize writers for this task so retries can read the original operation's result.
        command.CommandText = "SELECT version FROM relay.tasks WHERE id = @task FOR NO KEY UPDATE";
        await command.ExecuteScalarAsync(ct);
        command.CommandText = """
            SELECT CASE WHEN expected_version = @version AND status = @status
                AND checkpoint = @checkpoint AND next_step = @next
                THEN result ELSE 'null'::jsonb END
            FROM relay.task_updates WHERE task_id = @task AND id = @operation
            """;
        var previous = await ReadJson(command, ct);
        if (previous.HasValue)
        {
            await transaction.CommitAsync(ct);
            return previous.Value.ValueKind == JsonValueKind.Null ? null : previous;
        }

        command.CommandText = """
            WITH changed AS (
                UPDATE relay.tasks
                SET status = @status, checkpoint = @checkpoint, next_step = @next, version = version + 1
                WHERE id = @task AND version = @version AND (
                    status = 'pending' AND @status IN ('running', 'blocked') OR
                    status = 'running' AND @status IN ('running', 'blocked', 'finalizing') OR
                    status = 'blocked' AND @status IN ('running', 'blocked') OR
                    status = 'finalizing' AND @status IN ('finalizing', 'completed', 'blocked')
                )
                RETURNING id, status, checkpoint, next_step, version
            )
            INSERT INTO relay.task_updates (task_id, id, expected_version, status, checkpoint, next_step, result)
            SELECT id, @operation, @version, status, checkpoint, next_step,
                jsonb_build_object('id', id, 'status', status, 'checkpoint', checkpoint,
                    'nextStep', next_step, 'version', version)
            FROM changed
            RETURNING result
            """;
        var result = await ReadJson(command, ct);
        await transaction.CommitAsync(ct);
        return result;
    }

    private static void AddParameters(NpgsqlCommand command, (string Name, object? Value)[] values)
    {
        foreach (var (name, value) in values)
        {
            if (value is JsonElement json)
            {
                command.Parameters.AddWithValue(name, NpgsqlDbType.Jsonb, json.GetRawText());
            }
            else if (value is null)
            {
                command.Parameters.AddWithValue(name, NpgsqlDbType.Text, DBNull.Value);
            }
            else
            {
                command.Parameters.AddWithValue(name, value);
            }
        }
    }

    private static async Task<JsonElement?> ReadJson(NpgsqlCommand command, CancellationToken ct)
    {
        if (await command.ExecuteScalarAsync(ct) is not string json)
        {
            return null;
        }
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }
}

internal sealed record TaskUpdate(int ExpectedVersion, string? Status, string? Checkpoint, string? NextStep);

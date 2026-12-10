using System.Text.Json;

namespace Cyh.AgentRelay.Api.Relay;

internal sealed partial class RelayStore
{
    public async Task<int> ApplySuggestionDecision(Guid task, Guid id,
        RelayEndpoints.SuggestionDecision input, CancellationToken ct)
    {
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        AddParameters(command, [("source", task), ("id", id), ("action", input.Action)]);
        command.CommandText = """
            SELECT jsonb_build_object('action', decision, 'proposed', proposed_task_id)
            FROM relay.recipient_suggestions WHERE source_task_id = @source AND id = @id FOR UPDATE
            """;
        var suggestion = await ReadJson(command, ct);
        if (!suggestion.HasValue)
            return StatusCodes.Status404NotFound;

        var prior = suggestion.Value.GetProperty("action").GetString();
        var proposedId = suggestion.Value.GetProperty("proposed").Deserialize<Guid?>();
        var recipient = input.Action == "accept" ? proposedId : input.RecipientTaskId;
        AddParameters(command, [("recipient", recipient)]);
        if (prior != null)
        {
            if (prior != input.Action)
                return StatusCodes.Status409Conflict;
            if (prior == "redirect")
            {
                command.CommandText = """
                    SELECT n.recipient_task_id = CAST(@recipient AS uuid)
                    FROM relay.recipient_suggestions s JOIN relay.notes n ON n.id = s.note_id
                    WHERE s.source_task_id = @source AND s.id = @id
                    """;
                if (await command.ExecuteScalarAsync(ct) is not true)
                    return StatusCodes.Status409Conflict;
            }
            return StatusCodes.Status200OK;
        }

        Guid? note = input.Action == "skip" ? null : Guid.NewGuid();
        AddParameters(command, [("note", note)]);
        if (input.Action != "skip")
        {
            if (recipient == null || input.Action == "redirect" && recipient == proposedId)
                return StatusCodes.Status409Conflict;
            command.CommandText = """
                SELECT dest.id FROM relay.tasks src JOIN relay.tasks dest ON dest.project_id = src.project_id
                WHERE src.id = @source AND dest.id = CAST(@recipient AS uuid)
                    AND dest.id <> src.id AND dest.status <> 'completed' FOR SHARE OF dest
                """;
            if (await command.ExecuteScalarAsync(ct) is not Guid)
                return StatusCodes.Status409Conflict;
            command.CommandText = """
                INSERT INTO relay.notes (id, source_task_id, recipient_task_id, body, evidence, environment)
                SELECT @note, source_task_id, CAST(@recipient AS uuid), body, evidence, environment
                FROM relay.recipient_suggestions WHERE source_task_id = @source AND id = @id
                """;
            await command.ExecuteNonQueryAsync(ct);
        }

        command.CommandText = """
            UPDATE relay.recipient_suggestions SET decision = @action, note_id = CAST(@note AS uuid), decided_at = now()
            WHERE source_task_id = @source AND id = @id
            """;
        await command.ExecuteNonQueryAsync(ct);
        await transaction.CommitAsync(ct);
        return StatusCodes.Status200OK;
    }
}

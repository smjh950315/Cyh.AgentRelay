using System.Text.Json;
using System.Text.RegularExpressions;

namespace Cyh.AgentRelay.Api.Relay;

internal static partial class RelayEndpoints
{
    private static void MapSuggestions(RouteGroupBuilder task)
    {
        task.MapPut("/suggestions/{id:guid}", PreviewSuggestion);
        task.MapGet("/suggestions/{id:guid}", GetSuggestion);
        task.MapPut("/suggestions/{id:guid}/decision", DecideSuggestion);
        task.MapGet("/suggestions/metrics", SuggestionMetrics);
    }

    public sealed record Finding(string? Body, string? Evidence, string? Environment);
    public sealed record SuggestionDecision(string? Action, Guid? RecipientTaskId);

    private static async Task<IResult> PreviewSuggestion(RelayStore store, Guid taskId, Guid id,
        Finding input, CancellationToken ct)
    {
        if (id == Guid.Empty || !Text(input.Body, 16000) || !Text(input.Evidence, 16000) ||
            !Text(input.Environment, 4000))
            return Results.BadRequest();

        var candidates = await store.Query("""
            SELECT coalesce(jsonb_agg(jsonb_build_object('id', dest.id, 'title', dest.title)), '[]'::jsonb)
            FROM relay.tasks src JOIN relay.tasks dest ON src.project_id = dest.project_id
            WHERE src.id = @source AND dest.id <> src.id AND dest.status <> 'completed'
            """, ct, ("source", taskId));
        var terms = FindingTerms(input.Body!);
        var ranked = candidates!.Value.EnumerateArray()
            .Select(t => new { Id = t.GetProperty("id").GetGuid(),
                Terms = FindingTerms(t.GetProperty("title").GetString()!).Where(terms.Contains)
                    .Order(StringComparer.Ordinal).ToArray() })
            .Where(match => match.Terms.Length > 0)
            .OrderByDescending(match => match.Terms.Length).Take(2).ToArray();
        var tie = ranked.Length == 2 && ranked[0].Terms.Length == ranked[1].Terms.Length;
        var best = ranked.Length > 0 && !tie ? ranked[0] : null;
        var reason = JsonSerializer.SerializeToElement(new {
            code = best != null ? "title_overlap" : tie ? "tied_titles" : "no_title_overlap",
            matchedTerms = best?.Terms ?? []
        });
        var saved = await store.Query("""
            INSERT INTO relay.recipient_suggestions AS s
                (source_task_id, id, body, evidence, environment, proposed_task_id, reason)
            VALUES (@task, @id, @body, @evidence, @environment, CAST(@proposed AS uuid), @reason)
            ON CONFLICT (source_task_id, id) DO UPDATE SET id = s.id
            WHERE (s.body, s.evidence, s.environment) = (excluded.body, excluded.evidence, excluded.environment)
            RETURNING 'true'::jsonb
            """, ct, ("task", taskId), ("id", id), ("body", input.Body), ("evidence", input.Evidence),
            ("environment", input.Environment), ("proposed", best?.Id), ("reason", reason));
        return saved.HasValue ? await GetSuggestion(store, taskId, id, ct) : Results.Conflict();
    }

    // Han bigrams allow an unspaced Chinese title to match terms inside a longer finding.
    [GeneratedRegex(@"[\p{IsCJKUnifiedIdeographs}]+|[\p{L}\p{Nd}-[\p{IsCJKUnifiedIdeographs}]]+")]
    private static partial Regex WordPattern();

    private static readonly HashSet<string> CommonTerms = new(StringComparer.Ordinal)
    {
        "an", "and", "at", "by", "for", "from", "in", "is", "of", "on", "or", "the", "to", "with",
        "this", "that", "task", "test", "session", "project"
    };

    private static HashSet<string> FindingTerms(string text)
    {
        var terms = new HashSet<string>(StringComparer.Ordinal);
        foreach (Match match in WordPattern().Matches(text.ToLowerInvariant()))
        {
            var word = match.Value;
            if (word[0] is >= '\u4e00' and <= '\u9fff')
            {
                for (var i = 1; i < word.Length; i++)
                    terms.Add(word.Substring(i - 1, 2));
            }
            else if (word.Length >= 2 && word.Any(char.IsLetter) && !CommonTerms.Contains(word))
                terms.Add(word);
        }
        return terms;
    }

    private static async Task<IResult> GetSuggestion(RelayStore store, Guid taskId, Guid id, CancellationToken ct)
    {
        var result = await store.Query("""
            SELECT jsonb_build_object('id', s.id, 'body', s.body, 'evidence', s.evidence,
                'environment', s.environment, 'proposedTaskId', s.proposed_task_id, 'reason', s.reason,
                'createdAt', s.created_at, 'decision', s.decision, 'decidedAt', s.decided_at,
                'recipientTaskId', n.recipient_task_id, 'noteId', n.id,
                'outcome', CASE WHEN n.id IS NOT NULL THEN coalesce((
                    SELECT outcome FROM relay.replies WHERE note_id = n.id ORDER BY created_at DESC, id DESC LIMIT 1
                ), 'pending_verification') END)
            FROM relay.recipient_suggestions s LEFT JOIN relay.notes n ON n.id = s.note_id
            WHERE s.source_task_id = @task AND s.id = @id
            """, ct, ("task", taskId), ("id", id));
        return result.HasValue ? Results.Ok(result.Value) : Results.NotFound();
    }

    private static async Task<IResult> DecideSuggestion(RelayStore store, Guid taskId, Guid id,
        SuggestionDecision input, CancellationToken ct)
    {
        if (input.Action is not ("accept" or "redirect" or "skip") ||
            (input.Action == "redirect") != input.RecipientTaskId.HasValue ||
            input.RecipientTaskId == Guid.Empty || input.RecipientTaskId == taskId)
            return Results.BadRequest();
        return await store.ApplySuggestionDecision(taskId, id, input, ct) switch
        {
            StatusCodes.Status200OK => await GetSuggestion(store, taskId, id, ct),
            StatusCodes.Status404NotFound => Results.NotFound(),
            _ => Results.Conflict()
        };
    }

    private static async Task<IResult> SuggestionMetrics(RelayStore store, Guid taskId, CancellationToken ct) =>
        Results.Ok(await store.Query("""
            SELECT jsonb_build_object('previews', count(*), 'decided', count(decision),
                'accepted', count(*) FILTER (WHERE decision = 'accept'),
                'redirected', count(*) FILTER (WHERE decision = 'redirect'),
                'skipped', count(*) FILTER (WHERE decision = 'skip'),
                'decidedWithProposal', count(proposed_task_id) FILTER (WHERE decision IS NOT NULL),
                'adoptionRate', count(*) FILTER (WHERE decision = 'accept')::numeric /
                    nullif(count(proposed_task_id) FILTER (WHERE decision IS NOT NULL), 0))
            FROM relay.recipient_suggestions WHERE source_task_id = @task
            """, ct, ("task", taskId)));
}

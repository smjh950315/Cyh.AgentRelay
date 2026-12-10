using System.Net;
using System.Text.Json;

namespace Cyh.AgentRelay.Worker;

internal sealed class DispatchWorker(Settings settings, RelayClient relay, Journal journal,
    IHostApplicationLifetime lifetime, ILogger<DispatchWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        log.LogInformation("Task {Task}, host {Host}, thread {Thread}", settings.TaskId, settings.HostId, settings.ThreadId);
        try
        {
            do
            {
                try
                {
                    var success = await Poll(stoppingToken);
                    if (settings.Once && !success) Environment.ExitCode = 1;
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
                catch (Exception error) when (error is IOException or InvalidDataException or HttpRequestException or JsonException or
                    OperationCanceledException or InvalidOperationException or System.ComponentModel.Win32Exception)
                {
                    // Raw API and Codex errors may contain prompts or local configuration.
                    log.LogWarning("Poll stopped ({Category}, HTTP {Status}).", error.GetType().Name,
                        (int?)((error as HttpRequestException)?.StatusCode));
                    if (settings.Once) Environment.ExitCode = 1;
                }
                if (settings.Once) break;
                await Task.Delay(settings.Poll, stoppingToken);
            } while (!stoppingToken.IsCancellationRequested);
        }
        finally { lifetime.StopApplication(); }
    }

    private async Task<bool> Poll(CancellationToken ct)
    {
        var entry = journal.Read();
        await relay.CheckBinding(ct);
        if (settings.AckId is Guid expected &&
            (journal.HasPendingWrite || entry is not null && (settings.CheckOnly || entry.Id != expected)))
            throw new InvalidDataException("Pending journal requires reconciliation.");

        Dispatch? row = null;
        if (entry is null)
        {
            // A restored VM may lack the journal containing its original claim ID.
            foreach (var state in new[] { "claimed", "accepted" })
            {
                var orphan = (await relay.List(state, ct)).FirstOrDefault(relay.Matches);
                if (orphan is not null)
                {
                    log.LogWarning("Dispatch {Dispatch} is {State} without its local claim record. Reconcile manually.",
                        orphan.Id, orphan.State);
                    return false;
                }
            }
            if (settings.CheckOnly)
            {
                if ((await relay.List("queued", ct)).Length != 0) return false;
            }
            else if (settings.AckId is Guid id)
            {
                row = await relay.Read(id, ct);
                if (row.State != "queued" || !IsAckPrompt(row)) return false;
            }
            else
            {
                row = (await relay.List("queued", ct)).FirstOrDefault(item => relay.Matches(item) && item.State == "queued");
                if (row is null) return true;
            }
        }

        if (entry?.Phase is Phase.Finished or Phase.Review) return await Finish(entry, ct);
        await using var codex = new AppServer(settings);
        await codex.Initialize(ct);
        bool resumedForPickup = false;
        if (settings.AckId.HasValue && (entry is null || entry.Phase is Phase.Claim or Phase.Claimed))
        {
            if (!await IsIdle(codex, resume: true, ct) || !await IsIdle(codex, resume: false, ct)) return false;
            log.LogInformation("Confirmed stdio resume and read for idle thread {Thread}.", settings.ThreadId);
            if (settings.CheckOnly) return true;
        }
        else if (!settings.AckId.HasValue && (entry is null || entry.Phase is Phase.Claim or Phase.Claimed))
        {
            var thread = await codex.Thread(resume: false, history: false, ct);
            if (!AppServer.Idle(thread))
            {
                if (settings.Transport != "stdio" || (string?)thread["status"]?["type"] != "notLoaded")
                    return true;
                if (!await IsIdle(codex, resume: true, ct) || !await IsIdle(codex, resume: false, ct))
                    return true;
                resumedForPickup = true;
                log.LogInformation("Resumed unloaded thread {Thread} for polling and confirmed idle.", settings.ThreadId);
            }
        }
        if (entry is null)
        {
            entry = journal.Save(Entry.New(settings, row!.Id));
        }
        log.LogInformation("Dispatch {Dispatch}, phase {Phase}, turn {Turn}", entry.Id, entry.Phase, entry.TurnId);
        if (entry.Phase is Phase.Claim or Phase.Claimed)
        {
            try { row = await relay.Claim(entry, ct); }
            catch (HttpRequestException error) when (error.StatusCode == HttpStatusCode.Conflict && entry.Phase == Phase.Claim)
            {
                // This local candidate never passed the claim gate.
                journal.Clear();
                return !settings.AckId.HasValue;
            }
            entry = journal.Save(entry with { Phase = Phase.Claimed });
            if (settings.AckId.HasValue)
            {
                if (!IsAckPrompt(row) || !await IsIdle(codex, resume: false, ct)) return false;
            }
            else if (!await IsIdle(codex, resume: false, ct) ||
                (!resumedForPickup && !await IsIdle(codex, resume: true, ct))) return true;
            entry = journal.Save(entry with { Phase = Phase.Sending });
            var turn = await codex.Start(entry.Id, row.Prompt, ct);
            entry = journal.Save(entry with { Phase = Phase.Started, TurnId = turn });
            return await Observe(codex, entry, live: true, ct);
        }
        if (entry.Phase == Phase.Sending)
        {
            var history = await codex.Thread(resume: false, history: true, ct);
            var turn = AppServer.FindMarkedTurn(history, entry.Id);
            if (turn is null) return await Finish(journal.Save(entry with { Phase = Phase.Review }), ct);
            entry = journal.Save(entry with { Phase = Phase.Started, TurnId = turn });
        }
        return await Observe(codex, entry, live: false, ct);
    }

    private static bool IsAckPrompt(Dispatch row) =>
        row.Prompt == $"Reply only with AGENTRELAY-OK-{row.Id:N}. Do not run commands or change files.";

    private async Task<bool> IsIdle(AppServer codex, bool resume, CancellationToken ct)
    {
        var thread = await codex.Thread(resume, history: false, ct);
        if (AppServer.Idle(thread)) return true;
        log.LogInformation("Waiting for confirmed idle thread {Thread}.", settings.ThreadId);
        return false;
    }

    private async Task<bool> Observe(AppServer codex, Entry entry, bool live, CancellationToken ct)
    {
        if (entry.Phase == Phase.Started)
        {
            await relay.Result(entry, "accepted", ct);
            await relay.Activity(entry, entry.SubmittedEvent, "prompt_submitted", ct);
            entry = journal.Save(entry with { Phase = Phase.Accepted });
        }

        string? outcome;
        if (live)
        {
            try { outcome = await codex.Wait(entry.TurnId!, ct); }
            catch (ApprovalRequiredException)
            {
                return await Finish(journal.Save(entry with { Phase = Phase.Review }), ct);
            }
        }
        else
        {
            var history = await codex.Thread(resume: false, history: true, ct);
            outcome = AppServer.FindOutcome(history, entry.TurnId!);
            if (outcome == "inProgress")
            {
                if (history["status"]?["activeFlags"] is System.Text.Json.Nodes.JsonArray flags &&
                    flags.Any(flag => (string?)flag is "waitingOnApproval" or "waitingOnUserInput"))
                    return await Finish(journal.Save(entry with { Phase = Phase.Review }), ct);

                log.LogInformation("Dispatch {Dispatch} still has an active turn {Turn}.", entry.Id, entry.TurnId);
                return true;
            }
        }
        var phase = outcome is "completed" or "interrupted" or "failed" ? Phase.Finished : Phase.Review;
        return await Finish(journal.Save(entry with { Phase = phase, Outcome = phase == Phase.Finished ? outcome : null }), ct);
    }

    private async Task<bool> Finish(Entry entry, CancellationToken ct)
    {
        var state = "needs_review";
        if (entry.Phase == Phase.Finished)
        {
            state = entry.Outcome == "completed" ? "completed" : "failed";
            await relay.Activity(entry, entry.StoppedEvent,
                entry.Outcome == "interrupted" ? "turn_interrupted" : "turn_stopped", ct);
        }
        await relay.Result(entry, state, ct);
        var confirmed = await relay.Read(entry.Id, ct);
        if (confirmed.State != state || confirmed.CodexTurnId != entry.TurnId)
            throw new InvalidDataException("Final state not confirmed.");
        journal.Clear();
        log.LogInformation("Dispatch {Dispatch}, turn {Turn}, result {State}.", entry.Id, entry.TurnId, state);
        return state != "needs_review";
    }
}

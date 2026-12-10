using System.Text.Json;
using System.Text.Json.Serialization;

namespace Cyh.AgentRelay.Worker;

[JsonConverter(typeof(JsonStringEnumConverter<Phase>))]
internal enum Phase { Claim, Claimed, Sending, Started, Accepted, Finished, Review }

internal sealed record Entry(Uri Api, Guid TaskId, string HostId, string ThreadId, Guid Id, Guid ClaimId,
    Guid SubmittedEvent, Guid StoppedEvent, [property: JsonRequired] Phase Phase, string? TurnId = null, string? Outcome = null)
{
    public static Entry New(Settings s, Guid id) => new(s.Api, s.TaskId, s.HostId, s.ThreadId, id,
        Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Phase.Claim);
}

internal sealed class Journal : IDisposable
{
    private readonly Settings settings;
    private readonly string path;
    private readonly FileStream owner;

    public Journal(Settings settings)
    {
        this.settings = settings;
        var directory = Directory.CreateDirectory(Path.Combine(settings.StateRoot, settings.TaskId.ToString()));
        path = Path.Combine(directory.FullName, "dispatch.json");
        owner = new FileStream(Path.Combine(directory.FullName, "worker.lock"),
            FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    }

    public bool HasPendingWrite => File.Exists(path + ".tmp");

    public Entry? Read()
    {
        if (!File.Exists(path)) return null;
        var entry = JsonSerializer.Deserialize<Entry>(File.ReadAllBytes(path));
        if (entry is null || entry.Api != settings.Api || entry.TaskId != settings.TaskId ||
            entry.HostId != settings.HostId || entry.ThreadId != settings.ThreadId ||
            entry.Id == Guid.Empty || entry.ClaimId == Guid.Empty ||
            entry.SubmittedEvent == Guid.Empty || entry.StoppedEvent == Guid.Empty || !Enum.IsDefined(entry.Phase) ||
            !ValidProgress(entry))
            throw new InvalidDataException("Journal binding or identifiers invalid.");
        return entry;
    }

    private static bool ValidProgress(Entry entry)
    {
        var hasTurn = !string.IsNullOrWhiteSpace(entry.TurnId) && entry.TurnId.Length <= 512;
        return entry.Phase switch
        {
            Phase.Claim or Phase.Claimed or Phase.Sending => entry.TurnId is null && entry.Outcome is null,
            Phase.Started or Phase.Accepted => hasTurn && entry.Outcome is null,
            Phase.Finished => hasTurn && entry.Outcome is "completed" or "failed" or "interrupted",
            Phase.Review => (entry.TurnId is null || hasTurn) && entry.Outcome is null,
            _ => false,
        };
    }

    public Entry Save(Entry entry)
    {
        using (var stream = new FileStream(path + ".tmp", FileMode.Create, FileAccess.Write, FileShare.None))
        {
            JsonSerializer.Serialize(stream, entry);
            stream.Flush(flushToDisk: true);
        }
        File.Move(path + ".tmp", path, overwrite: true);
        return entry;
    }

    public void Clear() => File.Delete(path);
    public void Dispose() => owner.Dispose();
}

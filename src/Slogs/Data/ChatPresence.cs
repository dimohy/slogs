namespace Slogs.Data;

public sealed class ChatPresence(TimeProvider clock, ChatUpdates updates)
{
    private static readonly TimeSpan LeaseLifetime = TimeSpan.FromSeconds(45);
    private readonly object sync = new();
    private readonly Dictionary<Guid, Lease> leases = [];
    private readonly Dictionary<Guid, long> streamRevisions = [];
    private int people;

    public Guid OpenStream()
    {
        lock (sync)
        {
            var id = Guid.NewGuid();
            streamRevisions.Add(id, 0);
            return id;
        }
    }

    public bool UpdateStream(Guid id, long revision, string? actorKey)
    {
        lock (sync)
        {
            if (!streamRevisions.TryGetValue(id, out var previous)) return false;
            if (revision <= previous) return true;
            streamRevisions[id] = revision;
            var now = clock.GetTimestamp();
            if (actorKey is null) leases.Remove(id);
            else leases[id] = new(actorKey, now);
            UpdateCount(now);
            return true;
        }
    }

    public void CloseStream(Guid id)
    {
        lock (sync)
        {
            if (!streamRevisions.Remove(id)) return;
            leases.Remove(id);
            UpdateCount(clock.GetTimestamp());
        }
    }

    public void Renew(Guid connectionId, string actorKey)
    {
        lock (sync)
        {
            var now = clock.GetTimestamp();
            // A leave can reach the server before a heartbeat already in flight.
            if (!leases.TryGetValue(connectionId, out var lease) || lease.ActorKey is not null || IsExpired(lease, now))
                leases[connectionId] = new(actorKey, now);

            UpdateCount(now);
        }
    }

    public void Leave(Guid connectionId)
    {
        lock (sync)
        {
            var now = clock.GetTimestamp();
            leases[connectionId] = new(null, now);
            UpdateCount(now);
        }
    }

    public int Count()
    {
        lock (sync)
        {
            UpdateCount(clock.GetTimestamp());
            return people;
        }
    }

    private void UpdateCount(long now)
    {
        foreach (var (id, lease) in leases)
        {
            if (IsExpired(lease, now))
                leases.Remove(id);
        }

        var count = leases.Values.Where(lease => lease.ActorKey is not null).Select(lease => lease.ActorKey).Distinct().Count();
        if (count == people) return;

        people = count;
        updates.PublishPresence();
    }

    private bool IsExpired(Lease lease, long now) => clock.GetElapsedTime(lease.UpdatedAt, now) >= LeaseLifetime;

    private readonly record struct Lease(string? ActorKey, long UpdatedAt);
}

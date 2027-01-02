namespace NosGM.PacketInspector;

public enum PacketKind { NoS0577, Parameter, Enter, Select, Walk, Other, NoS0576 }
public enum PacketWarning
{
    MalformedLogin, Deadline, InvalidWorldPacket, OversizedWorldPacket, OversizedHandshake,
    HandshakeTimeout, RateLimited, OutboundOverflow, SessionFault, TransportFault
}

public readonly record struct PacketEvent(long Sequence, long UnixMs, long Connection,
    string Direction, string Kind, int Bytes, bool Alert);

public sealed record PacketSnapshot(long Frames, long Writes, long BytesIn, long BytesOut,
    long NoReplies, long Alerts, long Overwritten, PacketEvent[] Events);

/// <summary>One instance per listener. Never takes a payload, endpoint, user name or ticket.</summary>
public sealed class PacketTrace
{
    public const int Capacity = 256;
    private readonly PacketEvent[] ring;
    private readonly Lock gate = new();
    private readonly TimeProvider clock;
    private readonly Queue<long> failures = new(3);
    private long sequence, frames, writes, bytesIn, bytesOut, noReplies, alerts;

    public PacketTrace(TimeProvider? clock = null) : this(false, clock) { }

    internal PacketTrace(bool world, TimeProvider? clock = null)
    {
        this.clock = clock ?? TimeProvider.System;
        ring = new PacketEvent[world ? 2 * Capacity : Capacity];
    }

    public void Received(long connection, PacketKind kind, int bytes)
    {
        lock (gate)
        {
            frames++;
            bytesIn += bytes;
            Add(connection, "IN", kind.ToString(), bytes);
        }
    }

    public void Written(long connection, int bytes)
    {
        lock (gate)
        {
            writes++;
            bytesOut += bytes;
            Add(connection, "OUT", "Write", bytes);
        }
    }

    public void Warning(long connection, PacketWarning reason)
    {
        lock (gate) Add(connection, "INFO", reason.ToString(), 0, true);
    }

    // An aggregate signal for this listener, never a per-player accusation or block.
    public void LoginWithoutReply(long connection)
    {
        lock (gate)
        {
            noReplies++;
            Add(connection, "INFO", "NoReply", 0);
            long now = clock.GetTimestamp();
            while (failures.TryPeek(out long first) && clock.GetElapsedTime(first, now) > TimeSpan.FromSeconds(10))
                failures.Dequeue();
            failures.Enqueue(now);
            if (failures.Count == 3)
            {
                failures.Clear();
                Add(connection, "INFO", "NoReplyBurst", 0, true);
            }
        }
    }

    private void Add(long connection, string direction, string kind, int bytes, bool alert = false)
    {
        if (alert) alerts++;
        int slot = (int)(sequence % ring.Length);
        ring[slot] = new(++sequence, clock.GetUtcNow().ToUnixTimeMilliseconds(), connection,
            direction, kind, bytes, alert);
    }

    public PacketSnapshot Capture()
    {
        lock (gate)
        {
            int length = (int)Math.Min(sequence, ring.Length);
            long lost = sequence - length;
            var copy = new PacketEvent[length];
            for (int i = 0; i < length; i++) copy[i] = ring[(lost + i) % ring.Length];
            return new(frames, writes, bytesIn, bytesOut, noReplies, alerts, lost, copy);
        }
    }
}

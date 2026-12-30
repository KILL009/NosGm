using NosGm.World.Runtime;

// One hub per channel. Map IDs and character handles come from server admission.
// Only live endpoints and a short, per-character timestamp history are retained.
internal sealed class LocalChat(TimeProvider clock)
{
    private sealed record Peer(WorldCombatHandle Handle, short Map, Func<bool> Live,
        Func<string, ValueTask<bool>> Send);
    private readonly object gate = new();
    private readonly Dictionary<long, Peer> online = new();
    private readonly Dictionary<long, Queue<long>> attempts = new();
    private static readonly TimeSpan Window = TimeSpan.FromSeconds(10);

    public void Join(WorldCombatHandle handle, short map, Func<bool> live, Func<string, ValueTask<bool>> send)
    {
        lock (gate)
        {
            online[handle.Key.Id] = new(handle, map, live, send);
            attempts.TryAdd(handle.Key.Id, new());
        }
    }

    public void Leave(WorldCombatHandle handle)
    {
        lock (gate)
            if (online.TryGetValue(handle.Key.Id, out var current) && current.Handle == handle)
                online.Remove(handle.Key.Id);
    }

    private bool Current(Peer peer)
    {
        lock (gate)
            return online.TryGetValue(peer.Handle.Key.Id, out var current) &&
                ReferenceEquals(current, peer) && peer.Live();
    }

    private bool Admit(long id)
    {
        var recent = attempts[id];
        long now = clock.GetTimestamp();
        while (recent.TryPeek(out long time) && clock.GetElapsedTime(time, now) >= Window) recent.Dequeue();
        if (recent.Count >= 4) return false;
        recent.Enqueue(now);
        return true;
    }

    public async ValueTask<bool> PublishAsync(WorldCombatHandle handle, string frame, CancellationToken token)
    {
        long id = handle.Key.Id;
        Peer sender;
        bool allowed;
        lock (gate)
        {
            if (!online.TryGetValue(id, out sender) || sender.Handle != handle || !sender.Live()) return false;
            allowed = Admit(id);
        }
        if (!allowed) return await sender.Send("chat_error rate");
        var fields = frame.Split(' ', 4);
        if (fields.Length != 4 || fields[1] != "lab_chat") return await sender.Send("chat_error format");
        string kind = fields[2], body = fields[3];
        long target = 0;
        if (kind == "pm")
        {
            int space = body.IndexOf(' ');
            if (space <= 0 || !long.TryParse(body.AsSpan(0, space), System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out target) || target <= 0 || target == id)
                return await sender.Send("chat_error format");
            body = body[(space + 1)..];
        }
        else if (kind is not ("map" or "channel")) return await sender.Send("chat_error format");
        if (body.Length is < 1 or > 80 || body.Trim() != body || body.Any(c => c < ' ' || c > '~'))
            return await sender.Send("chat_error format");

        Peer[] recipients;
        lock (gate)
            recipients = online.Values.Where(p => kind switch
            {
                "map" => p.Map == sender.Map,
                "pm" => p.Handle.Key.Id == target,
                _ => true
            }).ToArray();

        // Never hold the roster lock while waiting for a socket. Do not redirect
        // a queued whisper to a replacement connection on the same character.
        bool delivered = false;
        foreach (var peer in recipients)
        {
            token.ThrowIfCancellationRequested();
            if (!Current(sender)) return false;
            if (!Current(peer)) continue;
            bool sent = await peer.Send($"chat {kind} {id} {body}");
            if (peer == sender && !sent) return false;
            delivered |= sent;
        }
        return kind != "pm" || await sender.Send(delivered ? $"chat_sent {target}" : "chat_error offline");
    }

    private sealed class TestClock : TimeProvider
    {
        public long Ticks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => Ticks;
    }

    // The live SQL fixture has one map. Exercise multi-map and third-party
    // isolation against the same router before opening the listener.
    public static async Task VerifyAsync()
    {
        var time = new TestClock();
        var hub = new LocalChat(time);
        var other = new LocalChat(time);
        var received = new List<int>();
        WorldCombatHandle Add(LocalChat channel, int id, short map)
        {
            var player = new WorldCombatHandle(new(WorldCombatKind.Player, id), Guid.NewGuid());
            channel.Join(player, map, () => true, _ => { received.Add(id); return ValueTask.FromResult(true); });
            return player;
        }
        var sender = Add(hub, 1, 10);
        var old = Add(hub, 2, 10);
        Add(hub, 3, 11);
        Add(other, 4, 10);
        async Task Check(string command, params int[] expected)
        {
            received.Clear();
            if (!await hub.PublishAsync(sender, "1 lab_chat " + command, CancellationToken.None) ||
                !received.OrderBy(n => n).SequenceEqual(expected)) throw new InvalidOperationException("Chat isolation");
        }
        await Check("map hello", 1, 2);
        await Check("channel hello", 1, 2, 3);
        await Check("pm 3 hello", 1, 3);
        Add(hub, 2, 10);
        hub.Leave(old);
        await Check("pm 2 hello", 1, 2);
        sender = Add(hub, 1, 10);
        await Check("channel limited", 1);
        time.Ticks = Window.Ticks;
        await Check("channel ready", 1, 2, 3);
    }
}

using NosGM.PacketInspector;

internal static class PacketInspectorScenarios
{
    private sealed class Clock : TimeProvider
    {
        public long Seconds { get; set; }
        public override long TimestampFrequency => 1;
        public override long GetTimestamp() => Seconds;
    }

    private static void Check(bool ok, string label)
    {
        if (!ok) throw new InvalidOperationException("PacketInspector " + label);
    }

    internal static void Run()
    {
        var clock = new Clock();
        var login = new PacketTrace(clock);
        login.LoginWithoutReply(1);
        clock.Seconds = 11;
        login.LoginWithoutReply(2);
        login.LoginWithoutReply(3);
        Check(login.Capture().Alerts == 0, "expired sample");
        clock.Seconds = 21;
        login.LoginWithoutReply(4);
        login.LoginWithoutReply(5);
        var burst = login.Capture();
        Check(burst.NoReplies == 5 && burst.Alerts == 1 &&
            burst.Events.Single(e => e.Alert).Kind == "NoReplyBurst", "inclusive window and reset");

        var trace = new PacketTrace();
        const int count = PacketTrace.Capacity * 4;
        Parallel.For(0, count, i =>
        {
            trace.Received(i, PacketKind.Walk, 11);
            trace.Written(i, 7);
        });
        var snapshot = trace.Capture();
        Check(snapshot.Frames == count && snapshot.Writes == count && snapshot.BytesIn == count * 11 &&
            snapshot.BytesOut == count * 7 && snapshot.Events.Length == PacketTrace.Capacity &&
            snapshot.Overwritten == 2 * count - PacketTrace.Capacity, "bounded concurrent totals");
        Check(snapshot.Events.Select(e => e.Sequence).SequenceEqual(
            Enumerable.Range(1, PacketTrace.Capacity).Select(n => snapshot.Overwritten + n)), "ring order");
        snapshot.Events[0] = default;
        Check(trace.Capture().Events[0].Sequence > 0, "detached snapshot");
        Console.WriteLine("[PASS] NosGM.PacketInspector framing, redaction, alerts, concurrency and rollover.");
    }
}

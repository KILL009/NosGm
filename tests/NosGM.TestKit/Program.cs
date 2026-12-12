using NosGm.Master.Library.Interface;

// Run twice with clean stores. Compare only stable semantic outcomes;
// random synthetic ticket identifiers, wall-clock times and thread ordering
// are deliberately absent from the transcript.
var expected = File.ReadAllLines(Path.Combine(
    AppContext.BaseDirectory, "Scenarios", "session-lifecycle.expected.txt"));
var first = await RunSessionLifecycleAsync();
var second = await RunSessionLifecycleAsync();
if (!first.SequenceEqual(expected, StringComparer.Ordinal) ||
    !second.SequenceEqual(expected, StringComparer.Ordinal))
{
    Console.Error.WriteLine("Session lifecycle transcript differs from the reviewed expectation.");
    return 1;
}

foreach (var line in first)
    Console.WriteLine(line);
Console.WriteLine("[PASS] Both isolated runs match the reviewed transcript.");
PacketReplay.Run();
WorldPacketReplay.Run();
WorldChannelScenarios.Run();
MovementScenarios.Run();
CombatScenarios.Run();
CombatV2Scenarios.Run();
CombatV3Scenarios.Run();
InventoryPersistenceScenarios.Run();
return 0;

static async Task<string[]> RunSessionLifecycleAsync()
{
    var tickets = GameforgeAuthTicketStore.Instance;
    var permits = GameforgeWorldPermitStore.Instance;
    tickets.Clear();
    permits.Clear();
    var transcript = new List<string>();
    var installation = Guid.NewGuid();
    var token = Guid.NewGuid().ToString("D");
    const long account = 101;
    const int session = 4242;
    const byte country = 5;
    const string ip = "127.0.0.1";
    var lifetime = TimeSpan.FromMinutes(2);

    void Check(bool condition, string outcome)
    {
        if (!condition)
            throw new InvalidOperationException("Scenario failed: " + outcome);
        transcript.Add(outcome);
    }

    try
    {
        Check(tickets.TryIssue("testkit_synthetic", token, installation, country, lifetime),
            "login.ticket-issued");
        for (int entry = 1; entry <= 5; entry++)
        {
            bool consumed = tickets.TryConsume(token, installation, country,
                session + entry - 1, out var result);
            Check(consumed && result != null && result.SessionId == session &&
                result.ConsumptionNumber == entry && result.AccountName == "testkit_synthetic",
                $"login.stable-session.entry-{entry}");
        }

        Check(permits.TryIssue(account, session, ip, lifetime), "world.permit-issued");
        Check(!permits.TryIssue(account, session, ip, lifetime), "world.duplicate-issue-rejected");
        Check(!permits.TryConsume(account, session + 1, ip), "world.wrong-session-rejected");
        Check(permits.TryConsume(account, session, ip), "world.first-entry-accepted");
        Check(!permits.TryConsume(account, session, ip), "world.replay-rejected");

        // Models the permit boundary on character reselection, not the
        // character-screen packet handler or Master registration itself.
        Check(permits.TryIssue(account, session, ip, lifetime), "reselection.fresh-permit-issued");
        Check(permits.TryConsume(account, session, ip), "reselection.entry-accepted");
        Check(!permits.TryConsume(account, session, ip), "reselection.replay-rejected");

        Check(permits.TryIssue(account, session, ip, lifetime), "reconnect.permit-issued");
        permits.Revoke(account, session);
        Check(!permits.TryConsume(account, session, ip), "reconnect.revoked-permit-rejected");
        Check(permits.TryIssue(account, session, ip, lifetime), "reconnect.new-permit-issued");
        Check(!permits.TryConsume(account, session, "127.0.0.2"), "reconnect.wrong-ip-rejected");
        Check(!permits.TryConsume(account, session, ip), "reconnect.invalidated-permit-rejected");

        Check(permits.TryIssue(account, session, ip, lifetime), "race.permit-issued");
        // Multiple consumers contend for the same one-use permit. Only the
        // aggregate result is observable, not which task wins.
        var contenders = Enumerable.Range(0, 32)
            .Select(_ => Task.Run(() => permits.TryConsume(account, session, ip)))
            .ToArray();
        var outcomes = await Task.WhenAll(contenders);
        Check(outcomes.Count(success => success) == 1, "race.exactly-one-consumer");
        Check(permits.Count == 0, "world.no-outstanding-permits");
        return transcript.ToArray();
    }
    finally
    {
        tickets.Clear();
        permits.Clear();
    }
}

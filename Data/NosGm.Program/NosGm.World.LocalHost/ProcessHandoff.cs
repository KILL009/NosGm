using System.Collections.Concurrent;
using NosGm.Core.Networking.Modern;
using NosGm.DAL;
using NosGm.DAL.EF;
using NosGm.Master.Library.Client;
using NosGm.World.Runtime;
using Result = NosGm.Communication.Client.CommunicationTransportResultCode;

// Test orchestration only. The private parent pipe chooses the destination.
// No client packet can request a transfer or supply the selected character.
internal sealed class ProcessHandoff
{
    private readonly ConcurrentDictionary<long, ModernWorldSessionAdmission> selected = new();
    private long movedAccount;

    internal IModernTcpSession Create(ModernTcpConnection socket, Guid id, RuntimePersistenceScope scope,
        ModernWorldPermitAdmission authority, IReadOnlyDictionary<string, long> accounts, WorldAdmissionIngressOptions timing)
    {
        ModernWorldSessionAdmission admission = null;
        var policy = new LocalPolicy(accounts, verify: snapshot => selected[snapshot.AccountId] = admission);
        return ModernWorldAdmissionSessions.Create(socket, id, scope, authority, policy, timing, out admission);
    }

    internal async Task SendAsync(string command, Func<NosGmContext> open, RuntimePersistenceScope scope, Guid id)
    {
        if (command.Split(' ') is not ["send", var target, var first, var second, var third] ||
            !Guid.TryParseExact(target, "D", out var destination) || destination == Guid.Empty || destination == id)
            throw new InvalidOperationException("Transfer command");
        long[] ids = [long.Parse(first), long.Parse(second), long.Parse(third)];
        if (ids.Distinct().Count() != 3 || selected.Count != 3 || !ids.All(selected.ContainsKey))
            throw new InvalidOperationException("Selected accounts");
        var releases = await Task.WhenAll(ids.Select(key => selected[key].CloseForTransferAsync(destination)));
        if (WorldMapPresence.For(scope).Read(id, 20001).Occupants.Count != 0)
            throw new InvalidOperationException("Source presence");
        using var db = open();
        for (int i = 0; i < ids.Length; i++)
        {
            var release = releases[i];
            long account = ids[i];
            var row = db.Character.Single(c => c.AccountId == account);
            if (release.Status != Result.Success || release.AccountId != account || release.CharacterId != row.CharacterId ||
                row.MapId != 20001 || row.MapX != (i == 0 ? 1 : 0) || row.MapY != (i == 1 ? 1 : 0))
                throw new InvalidOperationException("Source position");
        }
        movedAccount = ids[0];
        Console.WriteLine("SENT " + string.Join(" ", releases.Select(r => r.CharacterId)));
        Console.Out.Flush();
    }

    internal async Task WaitForCheckpointAsync(string command, Func<NosGmContext> open)
    {
        if (command != "checkpoint") throw new InvalidOperationException("Expected checkpoint");
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        while (true)
        {
            using (var db = open())
            {
                long account = movedAccount;
                if (db.Character.Any(c => c.AccountId == account && c.MapId == 20001 && c.MapX == 2 && c.MapY == 0))
                    break;
            }
            await Task.Delay(200, deadline.Token);
        }
        Console.WriteLine("COMMITTED");
        Console.Out.Flush();
    }
}

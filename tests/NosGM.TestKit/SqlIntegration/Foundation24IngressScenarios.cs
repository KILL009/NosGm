#if NET11_0_OR_GREATER
using System;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using NosGm.Core.Networking.Modern;
using NosGm.DAL;
using NosGm.World.Runtime;
using Result = NosGm.Communication.Client.CommunicationTransportResultCode;
using static SyntheticWorldFrames;

internal static partial class TradeSqlIntegration
{
    private static void RunFoundation24IngressScenarios() =>
        RunFoundation24IngressScenariosAsync().GetAwaiter().GetResult();

    private static async Task RunFoundation24IngressScenariosAsync()
    {
        using var scope = new RuntimePersistenceScope(CreateSecondaryDefinitionContext);
        var owner = scope.WorldEntryIdentity.ResolveAccountByName(EntryOwner);
        var character = scope.WorldEntryIdentity.ResolveCharacterBySlot(owner.AccountId, 0);
        Check(owner.Status == WorldEntryIdentityStatus.Success && character.Status == WorldEntryIdentityStatus.Success,
            "isolated identity fixture ready for socket admission");
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(1));
        var token = timeout.Token;

        // Operational test timing only. No production protocol/entry parser or
        // public listener; exercise the real existing transport with synthetic frames.
        var normal = new WorldAdmissionIngressOptions(2, TimeSpan.FromSeconds(10),
            TimeSpan.FromMilliseconds(100), TimeSpan.FromSeconds(30));
        bool invalidHeartbeat = false;
        try { _ = new WorldAdmissionIngressOptions(2, TimeSpan.FromSeconds(10),
            TimeSpan.FromSeconds(20), TimeSpan.FromSeconds(30)); }
        catch (ArgumentOutOfRangeException) { invalidHeartbeat = true; }
        Check(invalidHeartbeat, "heartbeat policy cannot exceed half the configured authority TTL");

        await ExerciseIngressAsync(scope, normal, Result.Success, token, async (client, policy, port) =>
        {
            var stream = client.GetStream();
            byte[] parameter = ParameterFrame("65535 1");
            byte[] part = PacketFrame("0 fixture-entry-one", 1);
            await stream.WriteAsync(parameter.AsMemory(0, 1), token);
            await stream.WriteAsync(parameter[1..].Concat(part[..2]).ToArray(), token);
            await stream.WriteAsync(part[2..], token);
            await policy.FirstEntry.Task.WaitAsync(token);
            Equal(0, port.Admissions, "partial entry never invokes authority");
            await stream.WriteAsync(PacketFrame("1 fixture-entry-two", 1)
                .Concat(PacketFrame("2 fixture-select", 1)).ToArray(), token);
            Equal(owner.AccountId, await policy.Account.Task.WaitAsync(token), "socket entry uses actual persisted account");
            Equal((owner.AccountId, character.CharacterId), await policy.Character.Task.WaitAsync(token),
                "coalesced selection uses actual owned slot");
            AssertFoundation26Bootstrap(await policy.Bootstrap.Task.WaitAsync(token), owner.AccountId, character.CharacterId);
            await port.FirstHeartbeat.Task.WaitAsync(token);
            Equal(1, port.Admissions, "one socket admission");
            Equal(1, port.Binds, "one socket character reservation");
            await stream.WriteAsync(PacketFrame("3 fixture-blocked-after-reservation", 1), token);
            Equal(Result.Success, await policy.Closed.Task.WaitAsync(token), "post-reservation input closes and releases");
            Equal(1, port.Releases, "post-reservation input cannot leak lease");
            Equal(2, policy.EntryFrames, "only complete entry frames reached policy");
            Equal(1, policy.SelectionFrames, "no gameplay or second selection dispatch");
        });

        // Normal peer EOF must go through the same actual socket close path.
        await ExerciseIngressAsync(scope, normal, Result.Success, token, async (client, policy, port) =>
        {
            await client.GetStream().WriteAsync(ParameterFrame("65535 1")
                .Concat(PacketFrame("0 fixture-entry-one", 1)).Concat(PacketFrame("1 fixture-entry-two", 1)).ToArray(), token);
            await policy.Account.Task.WaitAsync(token);
            client.Close();
            Equal(Result.Success, await policy.Closed.Task.WaitAsync(token), "peer EOF releases account lease");
            Equal(1, port.Releases, "EOF cleanup once");
        });

        var shortEntry = new WorldAdmissionIngressOptions(2, TimeSpan.FromMilliseconds(500),
            TimeSpan.FromMilliseconds(100), TimeSpan.FromSeconds(30));
        await ExerciseIngressAsync(scope, shortEntry, Result.Success, token, async (client, policy, port) =>
        {
            await client.GetStream().WriteAsync(ParameterFrame("65535 1"), token);
            await policy.Parameter.Task.WaitAsync(token);
            Equal(Result.NotFound, await policy.Closed.Task.WaitAsync(token), "incomplete entry expires without lease");
            Equal(0, port.Admissions, "entry timeout never spends permit");
            Equal(0, port.Releases, "no fabricated cleanup tuple");
        });

        var oneFrame = new WorldAdmissionIngressOptions(1, TimeSpan.FromSeconds(10),
            TimeSpan.FromMilliseconds(100), TimeSpan.FromSeconds(30));
        await ExerciseIngressAsync(scope, oneFrame, Result.Success, token, async (client, policy, port) =>
        {
            await client.GetStream().WriteAsync(ParameterFrame("65535 1")
                .Concat(PacketFrame("0 fixture-entry-one", 1)).Concat(PacketFrame("1 fixture-entry-two", 1)).ToArray(), token);
            Equal(Result.NotFound, await policy.Closed.Task.WaitAsync(token), "frame-budget exhaustion closes before admission");
            Equal(1, policy.EntryFrames, "coalesced tail is not dispatched after frame budget");
            Equal(0, port.Admissions, "frame budget never spends permit");
        });

        await ExerciseIngressAsync(scope, normal, Result.Conflict, token, async (client, policy, port) =>
        {
            await client.GetStream().WriteAsync(ParameterFrame("65535 1")
                .Concat(PacketFrame("0 fixture-entry-one", 1)).Concat(PacketFrame("1 fixture-entry-two", 1)).ToArray(), token);
            await policy.Account.Task.WaitAsync(token);
            await port.FirstHeartbeat.Task.WaitAsync(token);
            Equal(Result.Success, await policy.Closed.Task.WaitAsync(token), "rejected heartbeat closes and releases exact lease");
            Equal(1, port.Releases, "heartbeat denial cleanup once");
            Equal(0, policy.SelectionFrames, "failed heartbeat never dispatches character selection");
        });

        VerifyFoundation22IdentityScenarios();
        Pass("Foundation 24 real loopback TCP and SQL session ingress, bounded entry, heartbeat and exact cleanup (controlled authority)");
    }

    private static async Task ExerciseIngressAsync(RuntimePersistenceScope scope, WorldAdmissionIngressOptions options,
        Result heartbeatResult, CancellationToken token, Func<TcpClient, IngressPolicy, SocketLeaseProbe, Task> exercise)
    {
        var policy = new IngressPolicy();
        var portReady = new TaskCompletionSource<SocketLeaseProbe>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var server = new ModernTcpServer(new IPEndPoint(IPAddress.Loopback, 0), true,
            1, 8, 8192, TimeSpan.FromSeconds(10), connection =>
            {
                var port = new SocketLeaseProbe(connection, heartbeatResult);
                portReady.SetResult(port);
                return new ModernWorldIngressSession(new ModernWorldAdmissionIngress(connection,
                    new ModernWorldSessionAdmission(scope, port), policy, options));
            });
        using var client = new TcpClient(AddressFamily.InterNetwork);
        await client.ConnectAsync(server.LocalEndPoint.Address, server.LocalEndPoint.Port, token);
        var probe = await portReady.Task.WaitAsync(token);
        await exercise(client, policy, probe);
        await server.StopAsync().WaitAsync(token);
        Equal(0, server.ActiveConnections, "real listener drains socket and workers");
        Equal(1, policy.CloseCount, "close policy invoked once");
    }

    private sealed class IngressPolicy : IModernWorldAdmissionPolicy
    {
        public readonly TaskCompletionSource<bool> Parameter = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource<bool> FirstEntry = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource<long> Account = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource<(long, long)> Character = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource<WorldCharacterBootstrap> Bootstrap = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource<Result> Closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int EntryFrames, SelectionFrames, CloseCount;

        public ValueTask<bool> AcceptParameterAsync(ModernTcpConnection connection, int sessionId, ushort initialPacketId, CancellationToken token)
        {
            Check(connection.NegotiatedWorldSessionId == 0 && sessionId == 1 &&
                IPAddress.IsLoopback(connection.RemoteEndPoint.Address), "actual negotiated peer not packet supplied");
            Parameter.TrySetResult(true);
            return ValueTask.FromResult(true);
        }

        public ValueTask<WorldEntryDecision> ReadEntryAsync(ModernTcpConnection connection, string orderedFrame, CancellationToken token)
        {
            Check(connection.NegotiatedWorldSessionId == 1, "ordered entry follows negotiation");
            EntryFrames++;
            if (EntryFrames == 1 && orderedFrame == "0 fixture-entry-one")
            {
                FirstEntry.TrySetResult(true);
                return ValueTask.FromResult(new WorldEntryDecision(WorldEntryAction.NeedMore));
            }
            return ValueTask.FromResult(EntryFrames == 2 && orderedFrame == "1 fixture-entry-two"
                ? new WorldEntryDecision(WorldEntryAction.Admit, EntryOwner)
                : new WorldEntryDecision(WorldEntryAction.Reject));
        }

        public ValueTask AccountReadyAsync(ModernTcpConnection connection, long accountId, CancellationToken token)
        {
            Account.TrySetResult(accountId);
            return ValueTask.CompletedTask;
        }

        public ValueTask<byte?> ReadCharacterSlotAsync(ModernTcpConnection connection, string orderedFrame, CancellationToken token)
        {
            SelectionFrames++;
            return ValueTask.FromResult<byte?>(orderedFrame == "2 fixture-select" ? (byte)0 : null);
        }

        public ValueTask CharacterPreparedAsync(ModernTcpConnection connection, WorldCharacterBootstrap bootstrap, CancellationToken token)
        {
            Bootstrap.TrySetResult(bootstrap);
            Character.TrySetResult((bootstrap.AccountId, bootstrap.CharacterId));
            return ValueTask.CompletedTask;
        }

        public ValueTask ClosedAsync(ModernTcpConnection connection, TcpCloseReason reason, Result releaseResult)
        {
            Interlocked.Increment(ref CloseCount);
            Closed.TrySetResult(releaseResult);
            return ValueTask.CompletedTask;
        }
    }

    // Deterministic authority only; IsReady, disconnect and peer lifetime are
    // the actual accepted socket. Real mTLS authority remains tested separately.
    private sealed class SocketLeaseProbe(ModernTcpConnection connection, Result heartbeatResult) : IWorldSessionLeasePort
    {
        public bool IsReady => connection.IsConnected && connection.NegotiatedWorldSessionId == 1;
        public int Admissions, Binds, Releases;
        private long _account;
        private Guid _lease;
        public readonly TaskCompletionSource<bool> FirstHeartbeat = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public void Disconnect() => connection.Disconnect();

        public Task<Result> AdmitAsync(long accountId, Guid lease, CancellationToken token)
        {
            Check(IsReady && accountId > 0 && lease != Guid.Empty, "only negotiated real socket admits");
            _account = accountId;
            _lease = lease;
            Admissions++;
            return Task.FromResult(Result.Success);
        }

        private void Exact(long accountId, Guid lease) =>
            Check(accountId == _account && lease == _lease && lease != Guid.Empty, "exact admitted lease on socket lifecycle");

        public Task<Result> PulseAsync(long accountId, Guid lease, CancellationToken token)
        {
            Exact(accountId, lease);
            FirstHeartbeat.TrySetResult(true);
            return Task.FromResult(heartbeatResult);
        }

        public Task<Result> BindAsync(long accountId, Guid lease, long characterId, CancellationToken token)
        {
            Exact(accountId, lease);
            Check(characterId > 0 && IsReady, "owned ID and live socket at bind");
            Binds++;
            return Task.FromResult(Result.Success);
        }

        public Task<Result> ReleaseAsync(long accountId, Guid lease)
        {
            Exact(accountId, lease);
            Check(!connection.IsConnected && connection.NegotiatedWorldSessionId == 1,
                "closed socket retains exact session for cleanup");
            Releases++;
            return Task.FromResult(Result.Success);
        }
    }
}
#endif

using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Channels;
using NosGm.DAL;
using NosGm.PathFinder;
using System.Threading;
using System.Threading.Tasks;

namespace NosGm.World.Runtime;

// Host-only projection. Neither account credentials nor the authority lease
// are part of the synchronization surface.
public readonly record struct WorldMapOccupant(long CharacterId, short X, short Y);
public sealed record WorldMapSnapshot(Guid WorldId, short MapId, long Revision,
    IReadOnlyList<WorldMapOccupant> Occupants);

public enum WorldMapChange { Initial, Enter, Leave, Move, Correction }
public sealed record WorldMapUpdate(WorldMapChange Change, WorldMapSnapshot Map);

public sealed class WorldMapPresence
{
    private static readonly ConditionalWeakTable<RuntimePersistenceScope, WorldMapPresence> Scopes = new();
    private readonly object _gate = new();
    private readonly Dictionary<(Guid World, long Character), (Guid Lease, short Map, string Terrain)> _owners = new();
    private readonly Dictionary<(Guid World, short Map), Dictionary<long, WorldMapOccupant>> _maps = new();
    private readonly Dictionary<(Guid World, short Map), Dictionary<long, Channel<WorldMapUpdate>>> _feeds = new();
    private long _revision;
    private readonly WorldRouteCache _routes = new();

    internal async Task<RouteResult?> PlanAsync(Guid world, long id, Guid lease, WorldMapDefinition map,
        RouteCell target, CancellationToken token)
    {
        RouteCell origin;
        lock (_gate)
        {
            if (!_owners.TryGetValue((world, id), out var owner) || owner.Lease != lease ||
                owner.Map != map.MapId) return null;
            var key = (world, owner.Map);
            if (!_feeds.TryGetValue(key, out var peers) || !peers.ContainsKey(id)) return null;
            var current = _maps[key][id];
            origin = new(current.X, current.Y);
        }
        // The immutable terrain and origin are captured under the membership lock.
        // Search and its bounded cache never run while holding that lock.
        return await _routes.FindAsync(world, map, origin, target, token).ConfigureAwait(false);
    }

    // Trusted navigation uses only currently enrolled players on the exact
    // map terrain. The lease never leaves the internal target handle.
    internal bool TryCaptureNavigationTarget(Guid world, WorldMapDefinition map, long id,
        out WorldNavigationTarget target)
    {
        lock (_gate)
        {
            target = default;
            var key = (world, map.MapId);
            if (!_owners.TryGetValue((world, id), out var owner) || owner.Map != map.MapId ||
                owner.Terrain != map.TerrainVersion ||
                !_feeds.TryGetValue(key, out var peers) || !peers.ContainsKey(id)) return false;
            var member = _maps[key][id];
            target = new(id, owner.Lease, new(member.X, member.Y));
            return true;
        }
    }

    // Called only by the serial map navigation tick after terrain validation.
    // Recheck the captured target and apply one position atomically with
    // respect to player departure or movement. No host callback under this lock.
    internal bool TryCommitNavigationStep(Guid world, WorldMapDefinition map,
        WorldNavigationTarget expected, WorldNavigationActor actor, RouteCell next)
    {
        lock (_gate)
        {
            var key = (world, map.MapId);
            if (!_owners.TryGetValue((world, expected.CharacterId), out var owner) ||
                owner.Lease != expected.Lease || owner.Map != map.MapId || owner.Terrain != map.TerrainVersion ||
                !_feeds.TryGetValue(key, out var peers) || !peers.ContainsKey(expected.CharacterId)) return false;
            var member = _maps[key][expected.CharacterId];
            if (new RouteCell(member.X, member.Y) != expected.Position) return false;
            actor.Position = next;
            return true;
        }
    }

    // Enrollment and the initial view share the same lock as departures.
    // Only prepared, opted-in sessions see each other. Never run a host
    // callback or wait for a socket while holding this lock.
    internal ChannelReader<WorldMapUpdate> Subscribe(Guid world, long id, Guid lease)
    {
        lock (_gate)
        {
            if (!_owners.TryGetValue((world, id), out var owner) || owner.Lease != lease) return null;
            var key = (world, owner.Map);
            if (!_feeds.TryGetValue(key, out var peers))
                _feeds.Add(key, peers = new());
            if (peers.ContainsKey(id)) return null;

            var channel = Channel.CreateBounded<WorldMapUpdate>(new BoundedChannelOptions(256)
            {
                SingleReader = true, AllowSynchronousContinuations = false,
                FullMode = BoundedChannelFullMode.Wait
            });
            var members = _maps[key];
            var others = peers.Keys.OrderBy(x => x).Select(x => members[x]).ToArray();
            long revision = ++_revision;
            channel.Writer.TryWrite(new(WorldMapChange.Initial,
                new(world, owner.Map, revision, Array.AsReadOnly(others))));
            Notify(peers, WorldMapChange.Enter, world, owner.Map, revision, members[id]);
            peers.Add(id, channel);
            return channel.Reader;
        }
    }

    private static void Notify(Dictionary<long, Channel<WorldMapUpdate>> peers, WorldMapChange change,
        Guid world, short map, long revision, WorldMapOccupant occupant)
    {
        if (peers.Count == 0) return;
        var update = new WorldMapUpdate(change, new(world, map, revision, Array.AsReadOnly(new[] { occupant })));
        foreach (var peer in peers.Values)
        {
            // A missed delta invalidates this view. Terminate only that feed.
            if (!peer.Writer.TryWrite(update)) peer.Writer.TryComplete(new InvalidOperationException("Map feed full"));
        }
    }

    private WorldMapPresence() { }

    // All connections on a host share the existing catalog scope. Its lifetime
    // bounds the registry, which holds no reference back to the host or sockets.
    public static WorldMapPresence For(RuntimePersistenceScope scope) =>
        Scopes.GetValue(scope, static _ => new WorldMapPresence());

    internal bool TryEnter(Guid world, Guid lease, WorldCharacterBootstrap character)
    {
        if (world == Guid.Empty || lease == Guid.Empty || character == null || character.CharacterId <= 0)
            return false;
        lock (_gate)
        {
            var id = character.CharacterId;
            if (!_owners.TryAdd((world, id), (lease, character.MapId, character.Map?.TerrainVersion))) return false;
            var key = (world, character.MapId);
            if (!_maps.TryGetValue(key, out var members))
                _maps.Add(key, members = new());
            members.Add(id, new(id, character.MapX, character.MapY));
            _revision++;
            return true;
        }
    }

    // Called by the one paced worker for this session. Resolve the origin
    // from the live lease, never from client input or the login snapshot.
    internal bool Step(Guid world, long id, Guid lease, WorldMapDefinition map, short x, short y, bool canMove)
    {
        lock (_gate)
        {
            if (!_owners.TryGetValue((world, id), out var owner) || owner.Lease != lease ||
                owner.Map != map.MapId) return false;
            var key = (world, owner.Map);
            if (!_feeds.TryGetValue(key, out var peers) || !peers.TryGetValue(id, out var self)) return false;
            var members = _maps[key];
            var current = members[id];
            if (current.X == x && current.Y == y) return false;
            short nx = (short)(current.X + Math.Sign(x - current.X));
            short ny = (short)(current.Y + Math.Sign(y - current.Y));
            if (!canMove || Math.Abs(x - current.X) > 1 || Math.Abs(y - current.Y) > 1 || !map.CanEnter(x, y) || !map.CanEnter(nx, ny) ||
                (nx != current.X && ny != current.Y &&
                 (!map.CanEnter(nx, current.Y) || !map.CanEnter(current.X, ny))))
            {
                // Only the rejected mover needs to resynchronize.
                var fix = new WorldMapUpdate(WorldMapChange.Correction,
                    new(world, owner.Map, ++_revision, Array.AsReadOnly(new[] { current })));
                if (!self.Writer.TryWrite(fix)) self.Writer.TryComplete(new InvalidOperationException("Map feed full"));
                return false;
            }
            var next = new WorldMapOccupant(id, nx, ny);
            members[id] = next;
            Notify(peers, WorldMapChange.Move, world, owner.Map, ++_revision, next);
            return true;
        }
    }

    internal void Leave(Guid world, long characterId, Guid lease)
    {
        lock (_gate)
        {
            var owner = (world, characterId);
            if (!_owners.TryGetValue(owner, out var entry) || entry.Lease != lease) return;
            var key = (world, entry.Map);
            var members = _maps[key];
            if (_feeds.TryGetValue(key, out var peers) && peers.Remove(characterId, out var channel))
            {
                channel.Writer.TryComplete();
                Notify(peers, WorldMapChange.Leave, world, entry.Map, _revision + 1, members[characterId]);
                if (peers.Count == 0) _feeds.Remove(key);
            }
            members.Remove(characterId);
            if (members.Count == 0) _maps.Remove(key);
            _owners.Remove(owner);
            _revision++;
        }
    }

    // Revision is scope-wide. Compare only snapshots from this same scope.
    public WorldMapSnapshot Read(Guid world, short mapId)
    {
        WorldMapOccupant[] copy;
        long revision;
        lock (_gate)
        {
            revision = _revision;
            copy = _maps.TryGetValue((world, mapId), out var members)
                ? members.Values.ToArray() : Array.Empty<WorldMapOccupant>();
        }
        Array.Sort(copy, static (a, b) => a.CharacterId.CompareTo(b.CharacterId));
        return new(world, mapId, revision, Array.AsReadOnly(copy));
    }
}

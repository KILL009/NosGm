using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using NosGm.DAL;

namespace NosGm.World.Runtime;

// Host-only projection. Neither account credentials nor the authority lease
// are part of the synchronization surface.
public readonly record struct WorldMapOccupant(long CharacterId, short X, short Y);
public sealed record WorldMapSnapshot(Guid WorldId, short MapId, long Revision,
    IReadOnlyList<WorldMapOccupant> Occupants);

public sealed class WorldMapPresence
{
    private static readonly ConditionalWeakTable<RuntimePersistenceScope, WorldMapPresence> Scopes = new();
    private readonly object _gate = new();
    private readonly Dictionary<(Guid World, long Character), (Guid Lease, short Map)> _owners = new();
    private readonly Dictionary<(Guid World, short Map), Dictionary<long, WorldMapOccupant>> _maps = new();
    private long _revision;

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
            if (!_owners.TryAdd((world, id), (lease, character.MapId))) return false;
            var key = (world, character.MapId);
            if (!_maps.TryGetValue(key, out var members))
                _maps.Add(key, members = new());
            members.Add(id, new(id, character.MapX, character.MapY));
            _revision++;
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

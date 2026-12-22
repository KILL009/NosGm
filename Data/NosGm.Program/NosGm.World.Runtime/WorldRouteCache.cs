using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using NosGm.DAL;
using NosGm.PathFinder;

namespace NosGm.World.Runtime;

// Per host/catalog cache. Exact terrain content, world and endpoints are part
// of every key. Entry and path sizes place an absolute bound on retained routes.
internal sealed class WorldRouteCache
{
    internal const int Capacity = 128;
    private readonly object _gate = new();
    private readonly SemaphoreSlim _workers = new(8, 8);
    private readonly Dictionary<Key, LinkedListNode<(Key Key, RouteResult Result)>> _entries = new();
    private readonly LinkedList<(Key Key, RouteResult Result)> _recent = new();
    private readonly record struct Key(Guid World, short Map, string Terrain, RouteCell Start, RouteCell Goal);

    internal int Count { get { lock (_gate) return _entries.Count; } }

    internal async Task<RouteResult> FindAsync(Guid world, WorldMapDefinition map,
        RouteCell start, RouteCell goal, CancellationToken token)
    {
        var key = new Key(world, map.MapId, map.TerrainVersion, start, goal);
        token.ThrowIfCancellationRequested();
        if (TryRead(key, out var cached)) return cached;
        await _workers.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (TryRead(key, out cached)) return cached;
            // Conservative default: bounded A* under strict collisions.
            // The separate benchmark runs both A* and JPS on the same grids.
            var result = BoundedRouteSearch.Find(start, goal, map.CanEnter, false, token);
            if (result.Status == RouteStatus.Found && map.TerrainVersion != null)
            {
                lock (_gate)
                {
                    if (!_entries.ContainsKey(key))
                    {
                        _entries.Add(key, _recent.AddFirst((key, result)));
                        if (_entries.Count > Capacity)
                        {
                            var last = _recent.Last;
                            _entries.Remove(last.Value.Key);
                            _recent.RemoveLast();
                        }
                    }
                }
            }
            return result;
        }
        finally { _workers.Release(); }
    }

    private bool TryRead(Key key, out RouteResult result)
    {
        lock (_gate)
        {
            if (key.Terrain != null && _entries.TryGetValue(key, out var node))
            {
                _recent.Remove(node);
                _recent.AddFirst(node);
                result = node.Value.Result;
                return true;
            }
        }
        result = default;
        return false;
    }
}

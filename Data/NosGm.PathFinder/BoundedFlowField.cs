using System;
using System.Collections.Generic;
using System.Threading;

namespace NosGm.PathFinder;

public enum FlowFieldStatus { Complete, InvalidGoal, BudgetExceeded }

/// <summary>
/// Immutable reverse Dijkstra field. Distances are octile costs on the same
/// strict diagonal terrain as the bounded A*. A single field answers every
/// actor targeting the same cell. Outside the radius is unknown, not blocked.
/// </summary>
public sealed class BoundedFlowField
{
    public const int MaxRadius = 32;
    public const int MaxCells = 4096;
    public const int MaxWork = 100_000;
    private static readonly (int X, int Y)[] Directions =
        { (0, -1), (1, 0), (0, 1), (-1, 0), (1, -1), (1, 1), (-1, 1), (-1, -1) };
    private readonly Dictionary<RouteCell, Entry> _settled;
    private readonly record struct Entry(double Distance, RouteCell Next);

    private BoundedFlowField(RouteCell goal, int radius, FlowFieldStatus status,
        Dictionary<RouteCell, Entry> settled, int work)
    {
        Goal = goal;
        Radius = radius;
        Status = status;
        _settled = settled;
        Work = work;
    }

    public RouteCell Goal { get; }
    public int Radius { get; }
    public FlowFieldStatus Status { get; }
    public int Count => _settled.Count;
    public int Work { get; }

    // A successful lookup always returns a settled shortest distance. Goal
    // maps to itself, with cost zero. No mutable vectors or raw grid escape.
    public bool TryNext(RouteCell from, out RouteCell next, out double distance)
    {
        if (_settled.TryGetValue(from, out var entry))
        {
            next = entry.Next;
            distance = entry.Distance;
            return true;
        }
        next = default;
        distance = double.PositiveInfinity;
        return false;
    }

    public static bool CanStep(RouteCell from, RouteCell to, Func<short, short, bool> terrain)
    {
        int dx = Math.Abs(from.X - to.X), dy = Math.Abs(from.Y - to.Y);
        return dx <= 1 && dy <= 1 && dx + dy > 0 && from.X >= 0 && from.Y >= 0 &&
            to.X >= 0 && to.Y >= 0 && terrain(from.X, from.Y) && terrain(to.X, to.Y) &&
            (dx == 0 || dy == 0 || (terrain(from.X, to.Y) && terrain(to.X, from.Y)));
    }

    public static BoundedFlowField Build(RouteCell goal, Func<short, short, bool> terrain,
        int radius = MaxRadius, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(terrain);
        if (radius < 1 || radius > MaxRadius) throw new ArgumentOutOfRangeException(nameof(radius));
        token.ThrowIfCancellationRequested();
        var settled = new Dictionary<RouteCell, Entry>();
        int work = 0;
        BoundedFlowField Finish(FlowFieldStatus status) => new(goal, radius, status, settled, work);
        bool Open(int x, int y)
        {
            if (work == MaxWork) throw new WorkLimitException();
            work++;
            if ((work & 255) == 0) token.ThrowIfCancellationRequested();
            return x >= 0 && x <= short.MaxValue && y >= 0 && y <= short.MaxValue &&
                terrain((short)x, (short)y);
        }

        try
        {
            if (!Open(goal.X, goal.Y)) return Finish(FlowFieldStatus.InvalidGoal);
            var pending = new Dictionary<RouteCell, Entry> { [goal] = new(0, goal) };
            var queue = new PriorityQueue<RouteCell, (double Distance, int Order)>();
            int order = 0;
            queue.Enqueue(goal, (0, order++));
            while (queue.TryDequeue(out var current, out _))
            {
                token.ThrowIfCancellationRequested();
                if (settled.ContainsKey(current)) continue;
                if (settled.Count == MaxCells) return Finish(FlowFieldStatus.BudgetExceeded);
                var entry = pending[current];
                settled.Add(current, entry);
                foreach (var (dx, dy) in Directions)
                {
                    int x = current.X + dx, y = current.Y + dy;
                    double cost = entry.Distance + (dx != 0 && dy != 0 ? Math.Sqrt(2) : 1);
                    if (cost > radius + 1e-9 || !Open(x, y)) continue;
                    if (dx != 0 && dy != 0 && (!Open(current.X + dx, current.Y) ||
                        !Open(current.X, current.Y + dy))) continue;
                    var cell = new RouteCell((short)x, (short)y);
                    if (settled.ContainsKey(cell)) continue;
                    if (pending.TryGetValue(cell, out var known) && cost >= known.Distance - 1e-9) continue;
                    pending[cell] = new(cost, current);
                    queue.Enqueue(cell, (cost, order++));
                }
            }
            return Finish(FlowFieldStatus.Complete);
        }
        catch (WorkLimitException)
        {
            // Settled entries remain usable even when the search is partial.
            return Finish(FlowFieldStatus.BudgetExceeded);
        }
    }

    private sealed class WorkLimitException : Exception { }
}

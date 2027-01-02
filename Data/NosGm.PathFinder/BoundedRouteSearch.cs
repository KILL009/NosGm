using System;
using System.Collections.Generic;
using System.Threading;

namespace NosGm.PathFinder;

/// <summary>Immutable grid coordinates. Paths exclude the origin and include the goal.</summary>
public readonly record struct RouteCell(short X, short Y);
public enum RouteStatus { Found, Unreachable, BudgetExceeded }
public readonly record struct RouteResult(RouteStatus Status, IReadOnlyList<RouteCell> Steps, int Work);

/// <summary>
/// Modern, bounded search on the same strict diagonal policy as the classic A*.
/// Jump search scans straight runs and adds jump points at forced turns.
/// Both strategies share the same terrain predicate, cost, queue and budgets.
/// </summary>
public static class BoundedRouteSearch
{
    public const int MaxWork = 100_000;
    public const int MaxExpanded = 4096;
    public const int MaxSteps = 512;
    private static readonly (int X, int Y)[] Directions =
        { (-1, -1), (0, -1), (1, -1), (-1, 0), (1, 0), (-1, 1), (0, 1), (1, 1) };

    // Local movement favors cheap A*. Longer requests try jump search first.
    // Any unsuccessful jump search falls back to the bounded A* baseline.
    // Both have independent limits, so total terrain work is at most 2*MaxWork.
    public static RouteResult FindAdaptive(RouteCell start, RouteCell goal, Func<short, short, bool> terrain,
        CancellationToken token = default)
    {
        if (Math.Max(Math.Abs(start.X - goal.X), Math.Abs(start.Y - goal.Y)) < 16)
            return Find(start, goal, terrain, false, token);
        var jump = Find(start, goal, terrain, true, token);
        if (jump.Status == RouteStatus.Found) return jump;
        var fallback = Find(start, goal, terrain, false, token);
        return fallback with { Work = jump.Work + fallback.Work };
    }

    public static RouteResult Find(RouteCell start, RouteCell goal, Func<short, short, bool> terrain,
        bool jumpSearch, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(terrain);
        int work = 0;
        bool Open(int x, int y)
        {
            if (++work > MaxWork) throw new SearchLimitException();
            if ((work & 255) == 0) token.ThrowIfCancellationRequested();
            return x >= 0 && x <= short.MaxValue && y >= 0 && y <= short.MaxValue &&
                terrain((short)x, (short)y);
        }

        bool CanStep(int x, int y, int dx, int dy) =>
            Open(x + dx, y + dy) &&
            (dx == 0 || dy == 0 || (Open(x + dx, y) && Open(x, y + dy)));

        RouteResult Empty(RouteStatus status) => new(status, Array.Empty<RouteCell>(), work);
        static double Cost(RouteCell a, RouteCell b)
        {
            int x = Math.Abs(a.X - b.X), y = Math.Abs(a.Y - b.Y);
            return Math.Max(x, y) + (Math.Sqrt(2) - 1) * Math.Min(x, y);
        }

        // Strict corner rule: an axial run must stop where a side cell is newly
        // accessible relative to the preceding cell. A diagonal run additionally
        // stops when either of its component axial runs finds a jump point.
        RouteCell? Jump(int x, int y, int dx, int dy)
        {
            while (CanStep(x, y, dx, dy))
            {
                x += dx;
                y += dy;
                var cell = new RouteCell((short)x, (short)y);
                if (cell == goal) return cell;
                if (dx != 0 && dy != 0)
                {
                    if (Jump(x, y, dx, 0).HasValue || Jump(x, y, 0, dy).HasValue) return cell;
                }
                else if (dx != 0)
                {
                    if ((Open(x, y + 1) && !Open(x - dx, y + 1)) ||
                        (Open(x, y - 1) && !Open(x - dx, y - 1))) return cell;
                }
                else if ((Open(x + 1, y) && !Open(x + 1, y - dy)) ||
                    (Open(x - 1, y) && !Open(x - 1, y - dy))) return cell;
            }
            return null;
        }

        token.ThrowIfCancellationRequested();
        try
        {
            if (!Open(start.X, start.Y) || !Open(goal.X, goal.Y)) return Empty(RouteStatus.Unreachable);
            if (start == goal) return Empty(RouteStatus.Found);
            if (Math.Max(Math.Abs(start.X - goal.X), Math.Abs(start.Y - goal.Y)) > MaxSteps)
                return Empty(RouteStatus.BudgetExceeded);

            var queue = new PriorityQueue<RouteCell, (double F, double H)>();
            var costs = new Dictionary<RouteCell, double> { [start] = 0 };
            var previous = new Dictionary<RouteCell, RouteCell>();
            var closed = new HashSet<RouteCell>();
            double heuristic = Cost(start, goal);
            queue.Enqueue(start, (heuristic, heuristic));
            while (queue.TryDequeue(out var current, out _))
            {
                token.ThrowIfCancellationRequested();
                if (!closed.Add(current)) continue;
                if (closed.Count > MaxExpanded) return Empty(RouteStatus.BudgetExceeded);
                if (current == goal)
                {
                    var reversed = new List<RouteCell>();
                    while (current != start)
                    {
                        var parent = previous[current];
                        int dx = Math.Sign(parent.X - current.X), dy = Math.Sign(parent.Y - current.Y);
                        while (current != parent)
                        {
                            if (reversed.Count == MaxSteps) return Empty(RouteStatus.BudgetExceeded);
                            reversed.Add(current);
                            current = new RouteCell((short)(current.X + dx), (short)(current.Y + dy));
                        }
                    }
                    reversed.Reverse();
                    return new(RouteStatus.Found, reversed.AsReadOnly(), work);
                }

                foreach (var (dx, dy) in Directions)
                {
                    RouteCell? candidate = jumpSearch ? Jump(current.X, current.Y, dx, dy) :
                        CanStep(current.X, current.Y, dx, dy)
                            ? new RouteCell((short)(current.X + dx), (short)(current.Y + dy)) : null;
                    if (!candidate.HasValue || closed.Contains(candidate.Value)) continue;
                    var next = candidate.Value;
                    double g = costs[current] + Cost(current, next);
                    if (costs.TryGetValue(next, out var known) && g >= known - 1e-9) continue;
                    costs[next] = g;
                    previous[next] = current;
                    double h = Cost(next, goal);
                    queue.Enqueue(next, (g + h, h));
                }
            }
            return Empty(RouteStatus.Unreachable);
        }
        catch (SearchLimitException)
        {
            return Empty(RouteStatus.BudgetExceeded);
        }
    }

    private sealed class SearchLimitException : Exception { }
}

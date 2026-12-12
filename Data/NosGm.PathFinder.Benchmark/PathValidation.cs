using System;
using System.Collections.Generic;
using NosGm.PathFinder;

namespace NosGm.PathFinder.Benchmark
{
    // Shared by the legacy assembly benchmark and the linked-source TestKit.
    // Validation is deliberately outside the measured allocation interval.
    internal static class PathValidation
    {
        internal static bool Walkable(byte value)
        {
            return value == 0 || value == 2 || (value >= 16 && value <= 19);
        }

        internal static double Validate(GridPos[][] grid, GridPos start, GridPos end,
            IReadOnlyList<GridPos> path, string name, int maxX = -1, int maxY = -1)
        {
            if (maxX == -1) maxX = grid.Length;
            if (maxY == -1) maxY = grid[0].Length;
            if (path == null || path.Count == 0)
                throw new InvalidOperationException(name + ": expected a nonempty route.");
            if (start.X == end.X && start.Y == end.Y)
            {
                if (path.Count != 1 || path[0].X != start.X || path[0].Y != start.Y)
                    throw new InvalidOperationException(name + ": same-cell route changed.");
                return 0;
            }

            int x = start.X, y = start.Y;
            double cost = 0;
            var visited = new HashSet<int> { x * maxY + y };
            foreach (var cell in path)
            {
                if (cell == null || cell.X < 0 || cell.X >= maxX || cell.Y < 0 || cell.Y >= maxY)
                    throw new InvalidOperationException(name + ": route leaves map bounds.");
                int dx = Math.Abs(cell.X - x), dy = Math.Abs(cell.Y - y);
                if (dx > 1 || dy > 1 || dx + dy == 0 || !Walkable(grid[cell.X][cell.Y].Value))
                    throw new InvalidOperationException(name + ": nonadjacent or blocked movement.");
                if (dx == 1 && dy == 1 &&
                    (!Walkable(grid[x][cell.Y].Value) || !Walkable(grid[cell.X][y].Value)))
                    throw new InvalidOperationException(name + ": diagonal cuts a blocked corner.");
                if (!visited.Add(cell.X * maxY + cell.Y))
                    throw new InvalidOperationException(name + ": route revisits a cell.");
                cost += dx == 1 && dy == 1 ? Math.Sqrt(2) : 1;
                x = cell.X;
                y = cell.Y;
            }
            if (x != end.X || y != end.Y)
                throw new InvalidOperationException(name + ": route does not reach its destination.");
            return cost;
        }
    }
}

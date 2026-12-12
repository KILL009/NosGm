using NosGm.PathFinder;
using NosGm.PathFinder.Benchmark;
using NosGm.Packets.Packets.ClientPackets;

internal static class MovementScenarios
{
    internal static void Run()
    {
        for (int i = 0; i < 256; i++)
            Check(new GridPos { Value = (byte)i }.IsWalkable() == PathValidation.Walkable((byte)i), "terrain value " + i);

        var grid = Grid(12, 12);
        Verify(grid, grid[1][1], grid[1][9], 8, "straight");
        Verify(grid, grid[1][1], grid[9][9], 8 * Math.Sqrt(2), "diagonal");
        Verify(grid, grid[4][4], grid[4][4], 0, "same-cell");
        var walk = new WalkPacket { XCoordinate = 10, YCoordinate = 8 };
        Verify(grid, grid[1][1], grid[walk.XCoordinate][walk.YCoordinate], 2 + 7 * Math.Sqrt(2), "walk destination coordinates");

        // A gap in a wall, then removal of that gap on the same map.
        for (int y = 0; y < 12; y++) grid[5][y].Value = 1;
        grid[5][9].Value = 0;
        CompareOracle(grid, grid[1][2], grid[10][2], "wall detour");
        grid[5][9].Value = 1;
        Empty(grid, grid[1][2], grid[10][2], "wall closed");
        grid[5][3].Value = 2;
        CompareOracle(grid, grid[1][2], grid[10][2], "wall reopened");

        var corner = Grid(2, 2);
        corner[0][1].Value = 1;
        Empty(corner, corner[0][0], corner[0][1], "blocked destination");
        Verify(corner, corner[0][0], corner[1][1], 2, "single corner obstruction");
        corner[1][0].Value = 1;
        Empty(corner, corner[0][0], corner[1][1], "double corner obstruction");

        var bounds = Grid(8, 8);
        Empty(bounds, null, bounds[3][3], "null start");
        Empty(bounds, bounds[0][0], null, "null end");
        Empty(bounds, new GridPos { X = -1, Y = 0 }, bounds[3][3], "negative start");
        Empty(bounds, bounds[0][0], new GridPos { X = 8, Y = 7 }, "outside destination");
        Empty(Array.Empty<GridPos[]>(), new GridPos(), new GridPos(), "empty grid");
        Check(AStarPathFinder.FindPath(bounds[0][0], bounds[5][5], bounds, 4, 4).Count == 0, "restricted bounds");
        var restricted = AStarPathFinder.FindPath(bounds[0][0], bounds[3][3], bounds, 4, 4);
        EqualCost(3 * Math.Sqrt(2), PathValidation.Validate(bounds, bounds[0][0], bounds[3][3], restricted, "restricted route", 4, 4), "restricted cost");

        // Small maps are below the production search-expansion budget.
        // A separate Dijkstra implementation is the optimal-cost oracle.
        for (int seed = 0; seed < 40; seed++)
        {
            var sample = Sample(seed);
            CompareOracle(sample, sample[0][0], sample[11][11], "seed " + seed);
            CompareOracle(sample, sample[11][11], sample[0][0], "reverse seed " + seed);
        }

        // Force the production per-thread scratch arrays beyond 256 cells,
        // then revisit small and changed maps on the same thread.
        var large = Grid(300, 4);
        Verify(large, large[0][0], large[299][0], 299, "capacity growth");
        Verify(bounds, bounds[7][7], bounds[0][0], 7 * Math.Sqrt(2), "reuse after growth");
        for (int i = 0; i < 20; i++)
        {
            bounds[4][4].Value = (byte)(i % 2);
            CompareOracle(bounds, bounds[0][0], bounds[7][7], "generation " + i);
        }
        Parallel.For(0, 64, new ParallelOptions { MaxDegreeOfParallelism = 4 }, i =>
        {
            var local = Sample(i + 100);
            CompareOracle(local, local[0][0], local[11][11], "parallel " + i);
        });

        // Preserve the BrushFire distance field / trace conventions. This
        // does not assert A* corner rules for the different BrushFire engine.
        var fireMap = Grid(8, 8);
        fireMap[7][7].Value = 1;
        var fire = BestFirstSearch.LoadBrushFireJagged(fireMap[1][1], fireMap, 3);
        Check(fire[1][1].Value == 0 && fire[2][1].Value == 10 &&
            fire[2][2].Value == 14 && fire[3][1].Value == 20, "brushfire costs");
        Check(fire[7][7].Value == 255 && fire[7][6].Value == 255, "brushfire unreachable");
        var trace = BestFirstSearch.TracePathJagged(fireMap[3][1], fire, fireMap);
        Check(trace.Count == 2 && trace[0].X == 3 && trace[0].Y == 1 &&
            trace[1].X == 2 && trace[1].Y == 1, "brushfire trace excludes root");
        Check(BestFirstSearch.TracePathJagged(fireMap[7][7], fire, fireMap).Count == 0, "brushfire blocked trace");
        Check(BestFirstSearch.TracePathJagged(fireMap[1][1], fire, fireMap).Count == 0, "brushfire root trace");
        var wrapper = BestFirstSearch.FindPathJagged(grid[1][2], grid[10][2], grid);
        EqualCost(Oracle(grid, grid[1][2], grid[10][2]),
            PathValidation.Validate(grid, grid[1][2], grid[10][2], wrapper, "legacy wrapper"), "legacy wrapper cost");

        // Exercise the expansion cap with an enclosed, otherwise walkable
        // destination. This is a bounded-search assertion, not a timing gate.
        var capped = Grid(100, 100);
        for (int x = 49; x <= 51; x++)
        for (int y = 49; y <= 51; y++)
            if (x != 50 || y != 50) capped[x][y].Value = 1;
        Empty(capped, capped[0][0], capped[50][50], "bounded impossible route");
        Console.WriteLine("[PASS] Movement/pathfinding: 256 terrain values, 80 seeded forward/reverse oracle routes, 64 parallel routes, 20 state-reuse routes, boundaries, movement coordinates, legacy wrapper and BrushFire.");
    }

    private static GridPos[][] Grid(int width, int height)
    {
        return Enumerable.Range(0, width).Select(x => Enumerable.Range(0, height)
            .Select(y => new GridPos { X = (short)x, Y = (short)y }).ToArray()).ToArray();
    }

    private static GridPos[][] Sample(int seed)
    {
        var grid = Grid(12, 12);
        var random = new Random(seed);
        foreach (var column in grid)
        foreach (var cell in column)
            cell.Value = random.Next(100) < 27 ? (byte)1 : (byte)0;
        grid[0][0].Value = grid[11][11].Value = 0;
        return grid;
    }

    private static void Verify(GridPos[][] grid, GridPos start, GridPos end, double expected, string name)
    {
        var path = AStarPathFinder.FindPath(start, end, grid);
        EqualCost(expected, PathValidation.Validate(grid, start, end, path, name), name);
    }

    private static void Empty(GridPos[][] grid, GridPos start, GridPos end, string name)
    {
        Check(AStarPathFinder.FindPath(start, end, grid).Count == 0, name);
    }

    private static void CompareOracle(GridPos[][] grid, GridPos start, GridPos end, string name)
    {
        double expected = Oracle(grid, start, end);
        if (double.IsPositiveInfinity(expected))
            Empty(grid, start, end, name);
        else
            Verify(grid, start, end, expected, name);
    }

    // Independent exhaustive shortest-path search without a heuristic or
    // production heap. Exact path coordinates may differ for equal costs.
    private static double Oracle(GridPos[][] grid, GridPos start, GridPos end)
    {
        int width = grid.Length, height = grid[0].Length;
        var distances = new double[width, height];
        var done = new bool[width, height];
        for (int x = 0; x < width; x++)
        for (int y = 0; y < height; y++)
            distances[x, y] = double.PositiveInfinity;
        distances[start.X, start.Y] = 0;
        while (true)
        {
            int bx = -1, by = -1;
            double best = double.PositiveInfinity;
            for (int x = 0; x < width; x++)
            for (int y = 0; y < height; y++)
                if (!done[x, y] && distances[x, y] < best)
                {
                    bx = x; by = y; best = distances[x, y];
                }
            if (bx == -1 || (bx == end.X && by == end.Y)) return best;
            done[bx, by] = true;
            for (int dx = -1; dx <= 1; dx++)
            for (int dy = -1; dy <= 1; dy++)
            {
                int nx = bx + dx, ny = by + dy;
                if ((dx == 0 && dy == 0) || nx < 0 || ny < 0 || nx >= width || ny >= height ||
                    !PathValidation.Walkable(grid[nx][ny].Value)) continue;
                bool diagonal = dx != 0 && dy != 0;
                if (diagonal && (!PathValidation.Walkable(grid[bx][ny].Value) ||
                    !PathValidation.Walkable(grid[nx][by].Value))) continue;
                double next = best + (diagonal ? Math.Sqrt(2) : 1);
                if (next < distances[nx, ny]) distances[nx, ny] = next;
            }
        }
    }

    private static void EqualCost(double expected, double actual, string name) =>
        Check(Math.Abs(expected - actual) < 0.000001, name + $" cost expected {expected}, actual {actual}");

    private static void Check(bool condition, string name)
    {
        if (!condition) throw new InvalidOperationException("Movement scenario failed: " + name);
    }
}

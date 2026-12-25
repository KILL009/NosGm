#if NET11_0_OR_GREATER
using System;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NosGm.DAL;
using NosGm.PathFinder;
using NosGm.World.Runtime;

internal static partial class TradeSqlIntegration
{
    private sealed class NavigationClock : TimeProvider
    {
        private long _timestamp;
        public override long TimestampFrequency => 1000;
        public int NextReadAdvance { get; set; }
        public override long GetTimestamp()
        {
            long current = _timestamp;
            _timestamp += NextReadAdvance;
            NextReadAdvance = 0;
            return current;
        }
        public void Advance(int milliseconds) => _timestamp += milliseconds;
    }

    private static async Task RunFoundation34NavigationScenariosAsync(RuntimePersistenceScope scope,
        WorldCharacterBootstrap seed, CancellationToken token)
    {
        CheckFlowFieldOracle(token);
        BenchmarkFlowField(token);
        CheckGroupNavigation(scope, seed, token);
        await CheckDistantNavigationAsync(scope, seed, token);
    }

    private static void CheckFlowFieldOracle(CancellationToken token)
    {
        for (int seed = 0; seed < 100; seed++)
        {
            var random = new Random(seed + 34100);
            var grid = new bool[14, 14];
            for (int x = 0; x < 14; x++)
            for (int y = 0; y < 14; y++) grid[x, y] = random.NextDouble() >= .27;
            bool Open(short x, short y) => x >= 0 && x < 14 && y >= 0 && y < 14 && grid[x, y];
            var goal = new RouteCell((short)random.Next(14), (short)random.Next(14));
            grid[goal.X, goal.Y] = true;
            var field = BoundedFlowField.Build(goal, Open, token: token);
            Equal(FlowFieldStatus.Complete, field.Status, "small field complete");
            Check(field.Count <= BoundedFlowField.MaxCells && field.Work <= BoundedFlowField.MaxWork,
                "field resource bounds");
            for (int n = 0; n < 10; n++)
            {
                var start = new RouteCell((short)random.Next(14), (short)random.Next(14));
                var route = BoundedRouteSearch.Find(start, goal, Open, false, token);
                bool located = field.TryNext(start, out _, out var actualCost);
                double referenceCost = Cost(start, route);
                bool reachable = route.Status == RouteStatus.Found && referenceCost <= field.Radius;
                Equal(reachable, located, "reverse Dijkstra reachability matches independent A*");
                if (!located) continue;
                Check(Math.Abs(referenceCost - actualCost) < 1e-6, "reverse Dijkstra shortest distance");
                var current = start;
                int steps = 0;
                while (current != goal)
                {
                    Check(++steps <= BoundedFlowField.MaxRadius &&
                        field.TryNext(current, out _, out _), "field path bounded");
                    Check(field.TryNext(current, out var next, out var remaining) &&
                        BoundedFlowField.CanStep(current, next, Open) &&
                        field.TryNext(next, out _, out var nextCost) && nextCost < remaining,
                        "every field step legal and strictly descending");
                    current = next;
                }
            }
        }

        var invalid = BoundedFlowField.Build(new(0, 0), (_, _) => false, token: token);
        Check(invalid.Status == FlowFieldStatus.InvalidGoal && invalid.Count == 0, "blocked goal rejected");
        var bounded = BoundedFlowField.Build(new(0, 0), (_, _) => true, 4, token);
        Check(!bounded.TryNext(new(5, 0), out _, out _) && bounded.TryNext(new(4, 0), out _, out _),
            "radius bounded, outside is unknown");
        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        bool observed = false;
        try { BoundedFlowField.Build(new(0, 0), (_, _) => true, token: canceled.Token); }
        catch (OperationCanceledException) { observed = true; }
        Check(observed, "field cancellation");
        Pass("Foundation 34 strict reverse flow field oracle, radius and cancellation");
    }

    private static double Cost(RouteCell start, RouteResult route)
    {
        if (route.Status != RouteStatus.Found) return double.PositiveInfinity;
        double result = 0;
        foreach (var cell in route.Steps)
        {
            result += start.X != cell.X && start.Y != cell.Y ? Math.Sqrt(2) : 1;
            start = cell;
        }
        return result;
    }

    private static void BenchmarkFlowField(CancellationToken token)
    {
        const int size = 64;
        var random = new Random(3400);
        var grid = new bool[size, size];
        for (int x = 0; x < size; x++)
        for (int y = 0; y < size; y++) grid[x, y] = random.NextDouble() >= .18;
        bool Open(short x, short y) => x >= 0 && y >= 0 && x < size && y < size && grid[x, y];
        var goal = new RouteCell(32, 32);
        grid[32, 32] = true;
        // Select identical reachable/same-goal origins within the shared field.
        var setupField = BoundedFlowField.Build(goal, Open, token: token);
        var starts = Enumerable.Range(0, size).SelectMany(x => Enumerable.Range(0, size)
            .Select(y => new RouteCell((short)x, (short)y)))
            .Where(c => c != goal && setupField.TryNext(c, out _, out var distance) && distance > 2)
            .OrderBy(_ => random.Next()).Take(500).ToArray();
        Equal(500, starts.Length, "500 distinct reachable origins");
        _ = BoundedRouteSearch.FindAdaptive(starts[0], goal, Open, token);
        for (int mode = 0; mode < 2; mode++)
        {
            var samples = new double[starts.Length];
            var costs = new double[starts.Length];
            using var process = Process.GetCurrentProcess();
            long alloc = GC.GetAllocatedBytesForCurrentThread();
            var cpuStart = process.TotalProcessorTime;
            var wall = Stopwatch.StartNew();
            BoundedFlowField field = mode == 1 ? BoundedFlowField.Build(goal, Open, token: token) : null;
            double buildMs = field == null ? 0 : wall.Elapsed.TotalMilliseconds;
            for (int i = 0; i < starts.Length; i++)
            {
                long stamp = Stopwatch.GetTimestamp();
                if (field != null)
                {
                    Check(field.TryNext(starts[i], out _, out costs[i]), "bench field lookup");
                }
                else costs[i] = Cost(starts[i], BoundedRouteSearch.FindAdaptive(starts[i], goal, Open, token));
                samples[i] = Stopwatch.GetElapsedTime(stamp).TotalMilliseconds;
            }
            wall.Stop();
            long bytes = GC.GetAllocatedBytesForCurrentThread() - alloc;
            double cpu = (process.TotalProcessorTime - cpuStart).TotalMilliseconds;
            for (int i = 0; i < starts.Length; i++)
            {
                Check(setupField.TryNext(starts[i], out _, out var expected) && Math.Abs(costs[i] - expected) < 1e-6,
                    "benchmark routes preserve shortest cost");
            }
            Array.Sort(samples);
            double P(double q) => samples[(int)Math.Ceiling(samples.Length * q) - 1];
            Console.WriteLine(FormattableString.Invariant(
                $"[FLOW-BENCH] {(mode == 0 ? "HYBRID" : "SHARED")} actors=500 build_ms={buildMs:F3} total_ms={wall.Elapsed.TotalMilliseconds:F3} p50_ms={P(.5):F6} p95_ms={P(.95):F6} p99_ms={P(.99):F6} cpu_ms={cpu:F1} allocated_bytes={bytes}"));
        }
        Pass("Foundation 34 shared navigation benchmark for 500 distinct same-goal actors");
    }

    private static void CheckGroupNavigation(RuntimePersistenceScope scope, WorldCharacterBootstrap seed,
        CancellationToken token)
    {
        var world = Guid.NewGuid();
        var presence = WorldMapPresence.For(scope);
        var lease = Guid.NewGuid();
        var owner = seed with { MapX = 3, MapY = 0 };
        Check(presence.TryEnter(world, lease, owner) && presence.Subscribe(world, owner.CharacterId, lease) != null,
            "owner admitted on exact map");
        var clock = new NavigationClock();
        using var nav = new WorldMapNavigation(presence, world, seed.Map, clock);
        try
        {
            // Simulate a 149ms expensive tick. Speed 10 requires 150ms
            // between completed decisions, independent of tick duration.
            var pacingClock = new NavigationClock();
            using (var pacing = new WorldMapNavigation(presence, world, seed.Map, pacingClock))
            {
                Check(pacing.TryAddMonster(1, new(1, 0), 10) && pacing.TrySetMonsterTarget(1, owner.CharacterId),
                    "paced navigation entity");
                pacingClock.NextReadAdvance = 149;
                Equal(1, pacing.Tick(token).Moves, "first step after simulated work");
                pacingClock.Advance(1);
                Equal(0, pacing.Tick(token).Moves, "slow tick cannot shorten time between steps");
                pacingClock.Advance(149);
                Equal(1, pacing.Tick(token).Moves, "next step only after full interval");
            }
            Check(!nav.TryAddCompanion(WorldNavigationKind.Pet, 1, long.MaxValue, new(0, 0), 10),
                "foreign owner rejected");
            Check(!nav.TryAddMonster(1, new(2, 0), 10), "blocked spawn rejected");
            for (int i = 1; i <= 500; i++)
                Check(nav.TryAddMonster(i, new(1, 0), 10) && nav.TrySetMonsterTarget(i, owner.CharacterId),
                    "trusted monster target on live map");
            Check(nav.TryAddCompanion(WorldNavigationKind.Pet, 1, owner.CharacterId, new(0, 0), 10),
                "pet follows live owner");
            Check(nav.TryAddCompanion(WorldNavigationKind.Partner, 1, owner.CharacterId, new(0, 0), 0),
                "partner can be frozen");
            int builds = 0, hits = 0, moves = 0;
            for (int turn = 0; turn < 10; turn++)
            {
                var tick = nav.Tick(token);
                Check(tick.Decisions <= WorldMapNavigation.MaxDecisionsPerTick &&
                    tick.FieldBuilds <= WorldMapNavigation.MaxFieldBuildsPerTick &&
                    tick.FallbackSearches <= WorldMapNavigation.MaxFallbacksPerTick, "tick budgets");
                builds += tick.FieldBuilds;
                hits += tick.FieldHits;
                moves += tick.Moves;
                Equal(0, nav.Tick(token).Moves, "same-time tick cannot accelerate entities");
                clock.Advance(150);
            }
            var group = nav.Read();
            Equal(502, group.Count, "monsters, pet and partner separate identity namespaces");
            Check(group.Where(x => x.Key.Kind == WorldNavigationKind.Monster)
                .All(x => x.State == WorldNavigationState.InRange && x.Position == new RouteCell(3, 1)),
                "all 500 monsters detour around the strict corner and stop at range");
            Check(group.Single(x => x.Key.Kind == WorldNavigationKind.Pet).State == WorldNavigationState.InRange,
                "pet follows to stopping distance");
            Check(group.Single(x => x.Key.Kind == WorldNavigationKind.Partner) is
                { State: WorldNavigationState.Frozen, Position: { X: 0, Y: 0 } }, "zero speed stays frozen");
            Equal(1, builds, "one field shared by same-goal monster and companion group");
            Check(hits >= 500 && moves >= 1500, "reused field and actual server steps");
            Check(nav.TrySetSpeed(new(WorldNavigationKind.Partner, 1), 10), "unfreeze partner");
            Check(presence.Step(world, owner.CharacterId, lease, seed.Map, 4, 0, true), "target moves");
            for (int i = 0; i < 8; i++)
            {
                nav.Tick(token);
                clock.Advance(150);
            }
            Check(nav.Read().Where(x => x.Key.Kind == WorldNavigationKind.Monster)
                .All(x => x.State == WorldNavigationState.InRange && x.Position != new RouteCell(3, 1)),
                "moving target replans group");
            Check(nav.Read().Single(x => x.Key.Kind == WorldNavigationKind.Partner).State == WorldNavigationState.InRange,
                "unfrozen partner follows");

            // A fresh lease for the same character may not inherit old companions
            // or the old monsters' aggro.
            presence.Leave(world, owner.CharacterId, lease);
            Guid newLease = Guid.NewGuid();
            Check(presence.TryEnter(world, newLease, owner) && presence.Subscribe(world, owner.CharacterId, newLease) != null,
                "replacement owner session");
            try
            {
                int removed = 0;
                for (int i = 0; i < 12; i++)
                {
                    removed += nav.Tick(token).Changes.Count(c => c.State == WorldNavigationState.Removed);
                    clock.Advance(150);
                }
                Equal(2, removed, "old lease companions removed");
                Check(nav.Read().Count == 500 && nav.Read().All(x => x.Position == new RouteCell(1, 0) &&
                    x.State == WorldNavigationState.Idle), "old aggro dropped and monsters return to spawn");
            }
            finally { presence.Leave(world, owner.CharacterId, newLease); }

            Pass("Foundation 34 group AI pursuit, moving target, companion follow and lease cleanup");
        }
        finally { presence.Leave(world, owner.CharacterId, lease); }
    }

    private static void CheckFieldCacheFairness(WorldMapPresence presence, WorldCharacterBootstrap seed,
        CancellationToken token)
    {
        var world = Guid.NewGuid();
        var clock = new NavigationClock();
        using var nav = new WorldMapNavigation(presence, world, seed.Map, clock);
        var leases = Enumerable.Range(0, 20).Select(_ => Guid.NewGuid()).ToArray();
        try
        {
            for (int i = 0; i < leases.Length; i++)
            {
                var other = seed with { CharacterId = seed.CharacterId + i + 1, MapX = (short)(5 + i), MapY = 1 };
                Check(presence.TryEnter(world, leases[i], other) &&
                    presence.Subscribe(world, other.CharacterId, leases[i]) != null, "distinct target");
                Check(nav.TryAddMonster(i + 1, new(0, 1), 10) &&
                    nav.TrySetMonsterTarget(i + 1, other.CharacterId), "distinct goal");
            }
            for (int i = 0; i < 10; i++)
            {
                var tick = nav.Tick(token);
                Check(tick.FieldBuilds <= WorldMapNavigation.MaxFieldBuildsPerTick &&
                    nav.CachedFieldCount <= WorldMapNavigation.FieldCapacity, "field cache and build cap");
                clock.Advance(150);
            }
            Check(nav.Read().All(x => x.Position.X > 0) && nav.CachedFieldCount == WorldMapNavigation.FieldCapacity,
                "distinct goals fairly scheduled through bounded LRU eviction");
            Pass("Foundation 34 field build budget and LRU fairness for distinct targets");
        }
        finally
        {
            for (int i = 0; i < leases.Length; i++) presence.Leave(world, seed.CharacterId + i + 1, leases[i]);
        }
    }

    private static async Task CheckDistantNavigationAsync(RuntimePersistenceScope scope, WorldCharacterBootstrap seed,
        CancellationToken token)
    {
        byte[] original;
        using (var db = CreateSecondaryDefinitionContext())
        {
            var map = db.Map.Single(m => m.MapId == seed.MapId);
            original = map.Data;
            var longGrid = new byte[4 + 80 * 3];
            longGrid[0] = 80;
            longGrid[2] = 3;
            map.Data = longGrid;
            db.SaveChanges();
        }
        try
        {
            var loaded = await scope.WorldCharacterBootstrap.ReadAsync(seed.AccountId, seed.Slot, seed.CharacterId, token);
            Check(loaded.Status == WorldEntryIdentityStatus.Success && loaded.Snapshot.Map.TerrainVersion != seed.Map.TerrainVersion,
                "new immutable terrain version");
            var world = Guid.NewGuid();
            var presence = WorldMapPresence.For(scope);
            var lease = Guid.NewGuid();
            var owner = loaded.Snapshot with { MapX = 70, MapY = 1 };
            Check(presence.TryEnter(world, lease, owner) && presence.Subscribe(world, owner.CharacterId, lease) != null,
                "distant scoped owner");
            var clock = new NavigationClock();
            using var nav = new WorldMapNavigation(presence, world, owner.Map, clock);
            using var wrongMap = new WorldMapNavigation(presence, world, seed.Map, clock);
            using var wrongWorld = new WorldMapNavigation(presence, Guid.NewGuid(), owner.Map, clock);
            try
            {
                Check(!wrongMap.TryAddCompanion(WorldNavigationKind.Pet, 1, owner.CharacterId, new(0, 0), 10) &&
                    !wrongWorld.TryAddCompanion(WorldNavigationKind.Pet, 1, owner.CharacterId, new(0, 0), 10),
                    "terrain revision and world isolation");
                Check(nav.TryAddMonster(1, new(0, 1), 10) && !nav.TrySetMonsterTarget(1, owner.CharacterId),
                    "monster leash rejects distant target");
                for (int i = 1; i <= 20; i++)
                    Check(nav.TryAddCompanion(WorldNavigationKind.Pet, i, owner.CharacterId, new((short)(i - 1), 1), 10),
                        "distant authorized mate");
                var first = nav.Tick(token);
                Check(first.FallbackSearches <= WorldMapNavigation.MaxFallbacksPerTick &&
                    first.Moves <= WorldMapNavigation.MaxFallbacksPerTick, "fallback CPU budget");
                for (int i = 0; i < 8; i++)
                {
                    clock.Advance(150);
                    nav.Tick(token);
                }
                Check(nav.Read().Where(x => x.Key.Kind == WorldNavigationKind.Pet)
                    .All(x => x.Position.X > x.Key.Id - 1 && x.Position.Y == 1), "round robin no distant mate starvation");
                Check(nav.CachedFieldCount <= WorldMapNavigation.FieldCapacity, "field cache bounded");
                CheckFieldCacheFairness(presence, owner, token);
                Pass("Foundation 34 distant fallback fairness, same-map terrain revision and world isolation");
            }
            finally { presence.Leave(world, owner.CharacterId, lease); }
        }
        finally
        {
            using var db = CreateSecondaryDefinitionContext();
            db.Map.Single(m => m.MapId == seed.MapId).Data = original;
            db.SaveChanges();
        }
    }
}
#endif

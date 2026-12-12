using NosGm.Algorithm;
using NosGm.Data;
using NosGm.Domain;
using NosGm.GameObject.Helpers;

internal static class CombatScenarios
{
    internal static void Run()
    {
        RunDamageTables();
        RunRules();
        RunPipeline();
        Console.WriteLine("[PASS] Combat/BCard: 495 class-level damage pairs, 40 golden damage table values, critical and monster bonus boundaries, BCard scaling, strict skill/buff deadlines, buff categories and pipeline counters.");
    }

    private static void RunDamageTables()
    {
        IDamageService primary = new DamageService();
        ISecondaryDamageService secondary = new SecondaryDamageService();
        var golden = new[]
        {
            (Level: (byte)1, Primary: new long[] {10,10,60,10,10}, Secondary: new long[] {10,10,10,10,30}),
            (Level: (byte)2, Primary: new long[] {11,11,61,11,11}, Secondary: new long[] {11,11,11,11,31}),
            (Level: (byte)11, Primary: new long[] {20,28,76,28,25}, Secondary: new long[] {20,22,23,22,43}),
            (Level: (byte)99, Primary: new long[] {108,186,216,186,157}, Secondary: new long[] {108,127,146,127,166})
        };
        for (int c = 0; c < 5; c++)
        {
            var kind = (ClassType)c;
            long previousPrimary = 0, previousSecondary = 0;
            for (byte level = 1; level <= 99; level++)
            {
                long p = primary.GetMinDamage(kind, level);
                long s = secondary.GetSecondaryMinDamage(kind, level);
                Check(p > previousPrimary && s > previousSecondary, "increasing damage tables");
                Check(primary.GetMaxDamage(kind, level) == p &&
                    secondary.GetSecondaryMaxDamage(kind, level) == s, "current min/max contract");
                previousPrimary = p;
                previousSecondary = s;
            }
            foreach (var row in golden)
            {
                Equal(row.Primary[c], primary.GetMinDamage(kind, row.Level), "primary golden " + kind + "/" + row.Level);
                Equal(row.Secondary[c], secondary.GetSecondaryMinDamage(kind, row.Level), "secondary golden " + kind + "/" + row.Level);
            }
        }
    }

    private static void RunRules()
    {
        foreach (var item in new[] {
            (Rate: -25, Player: 100.0, Other: 35.0),
            (Rate: 0, Player: 100.0, Other: 60.0),
            (Rate: 50, Player: 150.0, Other: 110.0),
            (Rate: 99, Player: 199.0, Other: 159.0),
            (Rate: 100, Player: 200.0, Other: 100.0),
            (Rate: 150, Player: 250.0, Other: 150.0)
        })
        {
            Near(item.Player, CombatRules.ApplyCritical(100, item.Rate, true), "player critical " + item.Rate);
            Near(item.Other, CombatRules.ApplyCritical(100, item.Rate, false), "nonplayer critical " + item.Rate);
        }
        foreach (var item in new[] {(44,0),(45,45),(54,54),(55,110),(59,118),(60,180),
            (64,192),(65,260),(69,276),(70,350),(99,495)})
            Equal(item.Item2, CombatRules.MonsterDamageBonus((byte)item.Item1), "monster boundary " + item.Item1);

        foreach (var item in new[] {
            (Value: 7, Level: 23, Scaled: false, Divided: false, Expected: 7),
            (Value: -7, Level: 23, Scaled: false, Divided: true, Expected: -7),
            (Value: 3, Level: 23, Scaled: true, Divided: false, Expected: 69),
            (Value: -3, Level: 23, Scaled: true, Divided: false, Expected: -69),
            (Value: 4, Level: 23, Scaled: true, Divided: true, Expected: 5),
            (Value: -4, Level: 23, Scaled: true, Divided: true, Expected: -5),
            (Value: 0, Level: 23, Scaled: false, Divided: false, Expected: 0)
        })
        {
            var card = new BCardDTO { FirstData = item.Value, IsLevelScaled = item.Scaled, IsLevelDivided = item.Divided };
            Equal(item.Expected, CombatRules.ScaleFirstData(card.FirstData, item.Level,
                card.IsLevelScaled, card.IsLevelDivided), "BCard scaling");
        }
        // Preserve current division semantics; a zero divisor is invalid data,
        // not a silently accepted buff.
        bool rejected = false;
        try { CombatRules.ScaleFirstData(0, 23, true, true); }
        catch (DivideByZeroException) { rejected = true; }
        Check(rejected, "invalid zero divisor");

        var start = new DateTime(2035, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        foreach (var units in new[] { 0, 1, 10, 300 })
        {
            var deadline = start.AddMilliseconds(units * 100);
            Check(!CombatRules.HasElapsed(deadline, deadline.AddTicks(-1)), "not ready before deadline");
            Check(!CombatRules.HasElapsed(deadline, deadline), "strict deadline equality");
            Check(CombatRules.HasElapsed(deadline, deadline.AddTicks(1)), "ready after deadline");
        }
        var buffs = new BuffHelper();
        Check(buffs.Freeze.SequenceEqual(new[] {27,200}), "freeze category");
        Check(buffs.Syncope.SequenceEqual(new[] {7,100,195,196}), "syncope category");
        Check(buffs.BleedingGlobal.SequenceEqual(new[] {1,21,42,82,189,190,191,192}), "bleeding category");
        Check(buffs.PoisonParalysis.SequenceEqual(new[] {22,54,224,225,226,227}), "poison category");
    }

    private static void RunPipeline()
    {
        BCardPipelineMonitor.Reset();
        try
        {
            Parallel.For(0, 64, i =>
            {
                BCardPipelineMonitor.RecordExecuted();
                BCardPipelineMonitor.RecordPassiveSkipped();
                BCardPipelineMonitor.RecordMissing(i % 2 == 0);
                BCardPipelineMonitor.RecordPreInitializationAttempt();
                BCardPipelineMonitor.RecordHandlerFailure();
            });
            var snapshot = BCardPipelineMonitor.Capture();
            Check(snapshot.Executed == 64 && snapshot.PassiveSkipped == 64 &&
                snapshot.Missing == 64 && snapshot.MissingUnique == 32 &&
                snapshot.PreInitializationAttempts == 64 && snapshot.HandlerFailures == 64, "atomic BCard counters");
            BCardPipelineMonitor.Reset();
            var cleared = BCardPipelineMonitor.Capture();
            Check(cleared.Executed == 0 && cleared.PassiveSkipped == 0 &&
                cleared.Missing == 0 && cleared.MissingUnique == 0 &&
                cleared.PreInitializationAttempts == 0 && cleared.HandlerFailures == 0, "clean isolated counters");
            Check(snapshot.Executed == 64, "captured snapshot is stable");
        }
        finally { BCardPipelineMonitor.Reset(); }
    }

    private static void Equal(long expected, long actual, string name) =>
        Check(expected == actual, name + ": expected " + expected + ", got " + actual);
    private static void Near(double expected, double actual, string name) =>
        Check(Math.Abs(expected - actual) < 0.000001, name);
    private static void Check(bool condition, string name)
    {
        if (!condition) throw new InvalidOperationException("Combat scenario failed: " + name);
    }
}

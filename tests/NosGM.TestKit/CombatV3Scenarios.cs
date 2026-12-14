using NosGm.Domain;
using NosGm.GameObject.Helpers;

internal static class CombatV3Scenarios
{
    internal static void Run()
    {
        var dedicated = new HashSet<MapInstanceType> {
            MapInstanceType.ArenaInstance, MapInstanceType.TalentArenaMapInstance,
            MapInstanceType.IceBreakerInstance, MapInstanceType.RainbowBattleInstance,
            MapInstanceType.PVPInstance, MapInstanceType.Act4Instance, MapInstanceType.CaligorInstance
        };
        // Enumerate every declared map kind, including the legacy enum alias.
        foreach (var map in Enum.GetValues<MapInstanceType>())
        {
            bool expected = dedicated.Contains(map);
            Check(CombatRules.IsDedicatedPvpInstance(map) == expected, "dedicated map " + map);
            foreach (bool pve in new[] { false, true })
            foreach (bool allow in new[] { false, true })
                Check(CombatRules.BlocksPlayerCombat(pve, allow, expected) ==
                    (pve && !(allow && expected)), "PvE policy gate " + map);
        }
        Check(!CombatRules.IsDedicatedPvpInstance((MapInstanceType)255), "unknown map");

        foreach (var row in new[] {
            (Shield:100.0, Cost:30, Remaining:70.0, Residual:0, Notify:1),
            (Shield:30.0, Cost:30, Remaining:0.0, Residual:0, Notify:1),
            (Shield:12.0, Cost:30, Remaining:0.0, Residual:18, Notify:1),
            (Shield:12.75, Cost:30, Remaining:0.0, Residual:18, Notify:1),
            (Shield:0.0, Cost:30, Remaining:0.0, Residual:30, Notify:0),
            (Shield:0.5, Cost:1, Remaining:0.0, Residual:1, Notify:1),
            (Shield:10.0, Cost:0, Remaining:10.0, Residual:0, Notify:1)
        })
        {
            double shield = row.Shield;
            int notifications = 0;
            int residual = CombatRules.AbsorbAdditionalResource(row.Cost, () => shield,
                value => shield = value, () => notifications++);
            Check(shield == row.Remaining && residual == row.Residual &&
                notifications == row.Notify, "shield arithmetic " + row);
        }

        double additionalHp = 40, additionalMp = 25;
        int hp = 100, mp = 80;
        int hpNotices = 0, mpNotices = 0;
        hp -= CombatRules.AbsorbAdditionalResource(15, () => additionalHp,
            value => additionalHp = value, () => hpNotices++);
        hp -= CombatRules.AbsorbAdditionalResource(40, () => additionalHp,
            value => additionalHp = value, () => hpNotices++);
        int cost = CombatRules.DiscountMp(60, 25);
        cost = CombatRules.AbsorbAdditionalResource(cost, () => additionalMp,
            value => additionalMp = value, () => mpNotices++);
        CombatRules.DebitMp(() => mp, value => mp = value, cost);
        Check(hp == 85 && mp == 60 && additionalHp == 0 && additionalMp == 0 &&
            hpNotices == 2 && mpNotices == 1, "composed shield and debit");
        ModernSpecialistGauge();
        Console.WriteLine("[PASS] Combat v3 components: dedicated PvP map policy, HP/MP shield boundaries, notification count and composed resource consumption.");
    }

    private static void ModernSpecialistGauge()
    {
        // Compare the actual production helper with the legacy model over
        // every valid gauge/level and representative positive/negative costs.
        int cases = 0;
        for (int level = 0; level <= 3; level++)
        for (int gauge = 0; gauge < 100; gauge++)
        for (int delta = -350; delta <= 350; delta++)
        {
            int expectedLevel = level;
            int expectedGauge = Math.Max(0, gauge + delta);
            while (expectedGauge >= 100 && expectedLevel < 3)
            {
                expectedGauge -= 100;
                expectedLevel++;
            }
            if (expectedLevel == 3) expectedGauge = 0;
            ModernSpecialistRules.AdvanceGauge(gauge, level, delta, out int actualGauge, out int actualLevel);
            Check(actualGauge == expectedGauge && actualLevel == expectedLevel, "legacy specialist gauge parity");
            cases++;
        }

        ModernSpecialistRules.AdvanceGauge(99, 0, int.MaxValue, out int extremeGauge, out int extremeLevel);
        Check(extremeGauge == 0 && extremeLevel == 3, "large positive gauge cannot wrap");
        ModernSpecialistRules.AdvanceGauge(99, 1, long.MinValue, out extremeGauge, out extremeLevel);
        Check(extremeGauge == 0 && extremeLevel == 1, "large negative gauge cannot demote");
        ModernSpecialistRules.AdvanceGauge(0, 0, Math.Abs((long)int.MinValue), out extremeGauge, out extremeLevel);
        Check(extremeGauge == 0 && extremeLevel == 3, "minimum Int32 magnitude");
        ModernSpecialistRules.AdvanceGauge(99, 0, long.MaxValue, out extremeGauge, out extremeLevel);
        Check(extremeGauge == 0 && extremeLevel == 3, "maximum Int64 delta");
        Check(ModernSpecialistRules.DurationSeconds(0) == 0 &&
            ModernSpecialistRules.DurationSeconds(1) == 60 &&
            ModernSpecialistRules.DurationSeconds(2) == 40 &&
            ModernSpecialistRules.DurationSeconds(3) == 15, "existing synchronization durations");

        foreach (var type in new[] { BCardType.CardType.TokenGauge, BCardType.CardType.TokenSpecialistEffects,
            BCardType.CardType.DimensionalSynchronization, BCardType.CardType.UseResourcePoints })
        for (int subtype = 0; subtype <= byte.MaxValue; subtype++)
        {
            bool expected = type == BCardType.CardType.TokenGauge ? subtype == 41 || subtype == 42
                : type == BCardType.CardType.TokenSpecialistEffects ? subtype == 31
                : type == BCardType.CardType.DimensionalSynchronization &&
                    (subtype == 21 || subtype == 31 || subtype == 41 || subtype == 51 || subtype == 52);
            Check(ModernSpecialistRules.HasHandledSubtype(type, (byte)subtype) == expected,
                "modern subtype coverage " + type + "/" + subtype);
        }
        Console.WriteLine($"[PASS] Specialist gauge: {cases} legacy parity cases, extreme deltas, level durations and 1024 subtype classifications.");
    }

    private static void Check(bool condition, string name)
    {
        if (!condition) throw new InvalidOperationException("Combat v3 scenario failed: " + name);
    }
}

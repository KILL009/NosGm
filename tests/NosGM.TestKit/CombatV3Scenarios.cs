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
        Console.WriteLine("[PASS] Combat v3 components: dedicated PvP map policy, HP/MP shield boundaries, notification count and composed resource consumption.");
    }

    private static void Check(bool condition, string name)
    {
        if (!condition) throw new InvalidOperationException("Combat v3 scenario failed: " + name);
    }
}

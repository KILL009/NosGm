using System;

namespace NosGm.GameObject.Helpers
{
    // Pure arithmetic shared with the isolated combat regression harness.
    // Keep the existing integer truncation and strict time comparisons.
    internal static class CombatRules
    {
        internal static double ApplyCritical(double damage, double criticalRate, bool playerTarget)
        {
            double multiplier = criticalRate / 100D;
            return playerTarget
                ? damage + damage * (multiplier < 0 ? 0 : multiplier)
                : damage * (multiplier < 1 ? 0.6 + multiplier : multiplier);
        }

        internal static int MonsterDamageBonus(byte level)
        {
            if (level < 45) return 0;
            if (level < 55) return level;
            if (level < 60) return level * 2;
            if (level < 65) return level * 3;
            if (level < 70) return level * 4;
            return level * 5;
        }

        internal static int ScaleFirstData(int value, int level, bool scaled, bool divided)
        {
            return !scaled ? value : divided ? level / value : value * level;
        }

        internal static bool HasElapsed(DateTime deadline, DateTime now)
        {
            return deadline < now;
        }
    }
}

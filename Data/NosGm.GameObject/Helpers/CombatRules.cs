using System;
using NosGm.Domain;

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

        // Rows: none, fire, water, light, shadow. Preserve legacy
        // advantage values, including unknown-element behavior.
        private static readonly double[,] ElementAdvantage =
        {
            { 0, 0, 0, 0, 0 },
            { 1.3, 1, 2, 1, 1.5 },
            { 1.3, 2, 1, 1.5, 1 },
            { 1.3, 1.5, 1, 1, 3 },
            { 1.3, 1, 1.5, 3, 1 }
        };

        internal static double ElementMultiplier(short attacker, short defender) =>
            attacker >= 0 && attacker <= 4 && defender >= 0 && defender <= 4
                ? ElementAdvantage[attacker, defender] : 0;

        internal static int FairyDamage(int baseDamage, int elementRate) =>
            (int)((baseDamage + 100) * elementRate / 100D);

        internal static int ElementDamage(int staticBoost, int fairyDamage,
            double elementalBoost, int resistance, double boost, double shellBoost)
        {
            int damage = (int)((int)((int)((int)((staticBoost + fairyDamage) * elementalBoost)
                          * (1 - (resistance / 100D))) * boost) * shellBoost);
            return damage < 0 ? 0 : damage;
        }

        internal static bool RollBelow(int roll, int chance) => roll < chance;
        internal static int BuffChance(int firstData, int thirdData) =>
            firstData == 0 ? thirdData : firstData;
        internal static int AntiDebuffChance(int bonus) => bonus >= 100 ? 97 : bonus;

        // Equipment MP discounts must not turn a cost into a resource credit.
        // Keep the original truncation for valid percentages, without narrowing
        // the result to Int16 (the runtime MP balance is Int32).
        internal static int DiscountMp(int amount, int usageReduction)
        {
            int boundedReduction = Math.Min(100, Math.Max(0, usageReduction));
            return (int)(Math.Max(0, amount) * ((100 - boundedReduction) / 100D));
        }

        // Keep the original two property writes for a negative balance.
        internal static void DebitMp(Func<int> read, Action<int> write, int amount)
        {
            write(read() - amount);
            if (read() < 0) write(0);
        }

        // HPMP handler's MPReduced effect: preserve both the one-MP floor
        // and the adjusted bonus captured by subsequent periodic ticks.
        internal static bool ReduceMpEffect(int current, ref int bonus, out int next)
        {
            next = current;
            if (current - bonus > 1)
            {
                next = current - bonus;
                return true;
            }
            if (current == 1) return false;
            bonus = current - 1;
            next = 1;
            return true;
        }

        // Shared by the actual player-versus-player eligibility gate.
        internal static bool IsDedicatedPvpInstance(MapInstanceType type) =>
            type == MapInstanceType.ArenaInstance ||
            type == MapInstanceType.TalentArenaMapInstance ||
            type == MapInstanceType.IceBreakerInstance ||
            type == MapInstanceType.RainbowBattleInstance ||
            type == MapInstanceType.PVPInstance ||
            type == MapInstanceType.Act4Instance ||
            type == MapInstanceType.CaligorInstance;

        internal static bool BlocksPlayerCombat(bool pveWorld, bool allowDedicated, bool dedicated) =>
            pveWorld && (!allowDedicated || !dedicated);

        // Preserve the legacy double shield, integer conversion, comparison
        // order and notification behavior. Do not clamp or rebalance values.
        internal static int AbsorbAdditionalResource(int amount, Func<double> read,
            Action<double> write, Action notify)
        {
            if (read() > amount)
            {
                write(read() - amount);
                notify();
                return 0;
            }
            if (read() > 0)
            {
                amount -= (int)read();
                write(0);
                notify();
            }
            return amount;
        }

        internal static bool HasElapsed(DateTime deadline, DateTime now)
        {
            return deadline < now;
        }
    }
}

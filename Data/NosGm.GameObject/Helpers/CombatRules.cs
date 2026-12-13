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

    // Pure modern-SP rules shared by the actual handlers, startup audit
    // and database-free regression tests. No new gameplay assumptions.
    public static class ModernSpecialistRules
    {
        public const int GaugeCapacity = 100;
        public const int MaximumLevel = 3;

        public const byte GaugeIncrease = 41;
        public const byte GaugeDecrease = 42;
        public const byte GaugeWhenHit = 31;
        public const byte HeroSummonChance = 21;
        public const byte HeroAttack = 31;
        public const byte AttackPerLevel = 51;
        public const byte DefencePerLevel = 52;

        public static bool HasHandledSubtype(BCardType.CardType type, byte subType)
        {
            switch (type)
            {
                case BCardType.CardType.TokenGauge:
                    return subType == GaugeIncrease || subType == GaugeDecrease;
                case BCardType.CardType.TokenSpecialistEffects:
                    return subType == GaugeWhenHit;
                case BCardType.CardType.DimensionalSynchronization:
                    return subType == GaugeIncrease || subType == HeroSummonChance ||
                           subType == HeroAttack || subType == AttackPerLevel || subType == DefencePerLevel;
                default:
                    return false;
            }
        }

        public static int DurationSeconds(int level)
        {
            switch (level)
            {
                case 1: return 60;
                case 2: return 40;
                case 3: return 15;
                default: return 0;
            }
        }

        // The existing model carries overflow into the next level, stops
        // at level 3 and never demotes on a negative gauge adjustment.
        // Bound the delta before addition so even malformed extreme data
        // cannot wrap the gauge or require an unbounded promotion loop.
        public static void AdvanceGauge(int gauge, int level, long delta,
            out int nextGauge, out int nextLevel)
        {
            if (gauge < 0 || gauge >= GaugeCapacity || level < 0 || level > MaximumLevel)
                throw new ArgumentOutOfRangeException(nameof(gauge), "Invalid specialist gauge state.");
            nextLevel = level;
            if (level == MaximumLevel)
            {
                nextGauge = 0;
                return;
            }

            long bounded = Math.Max(-GaugeCapacity, Math.Min((long)GaugeCapacity * MaximumLevel, delta));
            long total = Math.Max(0L, gauge + bounded);
            while (total >= GaugeCapacity && nextLevel < MaximumLevel)
            {
                total -= GaugeCapacity;
                nextLevel++;
            }
            nextGauge = nextLevel == MaximumLevel ? 0 : (int)total;
        }
    }
}

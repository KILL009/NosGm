using System;
using System.Collections.Generic;
using NosGm.Data;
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

    // The 2026-12-13 client/DB cross-check confirms these three direct
    // skill rows. Scope the rule to Dragon Knight and the active Sharp
    // Lance buff; other Type 118 shapes remain unimplemented.
    public static class PinpointCriticalRules
    {
        public const short SharpLance = 1462;
        public const int DragonKnightMorph = 45;

        public static void GetBonuses(int morph, bool usingSpecialist, short skillVNum,
            bool sharpLanceActive, IEnumerable<BCardDTO> rows, out int chance, out int damage)
        {
            chance = damage = 0;
            if (!usingSpecialist || morph != DragonKnightMorph || !sharpLanceActive ||
                (skillVNum != 1729 && skillVNum != 1731) || rows == null) return;

            foreach (BCardDTO row in rows)
            {
                if (row == null || row.Type != (byte)BCardType.CardType.PinpointSkill ||
                    row.SkillVNum != skillVNum || row.CardId.HasValue || row.ItemVNum.HasValue ||
                    row.NpcMonsterVNum.HasValue || row.CastType != 0 || row.IsLevelScaled ||
                    row.IsLevelDivided || row.SecondData != SharpLance || row.ThirdData != 0 ||
                    row.FirstData <= 0 || row.FirstData > 100) continue;

                // The audited skill has at most one row for each effect.
                // Repeated imports must not stack identical bonuses.
                if (row.SubType == 41)
                    chance = Math.Max(chance, row.FirstData);
                else if (skillVNum == 1731 && row.SubType == 31)
                    damage = Math.Max(damage, row.FirstData);
            }
        }

        internal static int AddBonus(int current, int bonus) =>
            (int)Math.Min(int.MaxValue, (long)current + Math.Max(0, bonus));
    }

    // Exact direct-skill shapes observed in the December 13 DAT/SQL exports.
    // Do not generalize these effects to other morphs or arbitrary BCard rows.
    public static class DragonKnightRules
    {
        public const short PiercedArmour = 1470;
        public const short FullyPiercedArmour = 1471;
        public const short SeriousWound = 1472;
        public const int SharpLanceCost = 250;
        // Community rotation evidence reports 300; this is a provisional
        // activation threshold, not a value established by the DAT format.
        public const int ActivationThreshold = 300;

        public static bool IsDirect(BCardDTO row, short skill, byte type, byte subtype) =>
            row != null && row.SkillVNum == skill && row.Type == type && row.SubType == subtype &&
            !row.CardId.HasValue && !row.ItemVNum.HasValue && !row.NpcMonsterVNum.HasValue &&
            row.CastType == 0 && !row.IsLevelScaled && !row.IsLevelDivided && row.ThirdData == 0;

        public static int SharpnessGain(short skill, IEnumerable<BCardDTO> rows)
        {
            int expected;
            switch (skill)
            {
                case 1721: expected = 5; break;
                case 1722: expected = 20; break;
                case 1724: expected = 30; break;
                case 1725: expected = 50; break;
                case 1726: expected = 40; break;
                case 1727: expected = 60; break;
                default: return 0;
            }
            if (rows != null)
                foreach (var row in rows)
                    if (IsDirect(row, skill, 120, 21) && row.FirstData == expected && row.SecondData == 0)
                        return expected;
            return 0;
        }

        public static bool IsSharpnessGainRow(BCardDTO row) =>
            row != null && row.Type == 120 && row.SubType == 21 && row.SkillVNum.HasValue &&
            SharpnessGain(row.SkillVNum.Value, new[] { row }) > 0;

        public static bool IsSharpnessCostRow(BCardDTO row) =>
            row != null && row.Type == 120 && row.SubType == 22 && row.CardId == PinpointCriticalRules.SharpLance &&
            !row.SkillVNum.HasValue && !row.ItemVNum.HasValue && !row.NpcMonsterVNum.HasValue &&
            row.CastType == 0 && !row.IsLevelScaled && !row.IsLevelDivided &&
            row.FirstData == SharpLanceCost && row.SecondData == 0 && row.ThirdData == 0;

        // Verified direct rows 24946 and 24957 from the supplied SQL.
        public static bool IsArmourDebuffRow(BCardDTO row, short skill) =>
            IsDirect(row, skill, 25, 11) &&
            ((skill == 1726 && row.FirstData == 50 && row.SecondData == PiercedArmour) ||
             (skill == 1729 && row.FirstData == 100 && row.SecondData == FullyPiercedArmour));

        public static bool CanApplyArmourDebuff(bool usingSpecialist, int morph,
            int damage, int hitMode, double remainingHp) =>
            usingSpecialist && morph == PinpointCriticalRules.DragonKnightMorph &&
            damage > 0 && (hitMode == 0 || hitMode == 3) && remainingHp > 0;

        public static bool IsConditionalWound(BCardDTO row) =>
            IsDirect(row, 1721, 118, 52) && row.FirstData == PinpointCriticalRules.SharpLance &&
            row.SecondData == SeriousWound;

        public static int PinpointPercent(short skill, IEnumerable<BCardDTO> rows)
        {
            int expected;
            switch (skill)
            {
                case 1722:
                case 1724: expected = 15; break;
                case 1727: expected = 25; break;
                case 1731: expected = 50; break;
                default: return 0;
            }
            if (rows != null)
                foreach (var row in rows)
                    if (IsDirect(row, skill, 118, 21) && row.FirstData == expected && row.SecondData == 0)
                        return expected;
            return 0;
        }

        public static bool IsImplementedPinpointCalculation(BCardDTO row)
        {
            if (row == null || row.Type != 118 || !row.SkillVNum.HasValue) return false;
            short skill = row.SkillVNum.Value;
            if (PinpointPercent(skill, new[] { row }) > 0) return true;
            PinpointCriticalRules.GetBonuses(45, true, skill, true, new[] { row }, out int chance, out int damage);
            return chance > 0 || damage > 0;
        }

        public static int ApplyPinpoint(int damage, int percent, bool pierced) =>
            !pierced || damage <= 0 || percent <= 0 || percent > 100 ? damage :
                (int)Math.Min(int.MaxValue, damage + (long)damage * percent / 100);

        // The additional 1471 multiplier has not been established. Both cards
        // qualify for the evidenced base modifier, once, including coexistence.
        public static int ApplyPinpointForArmour(int damage, int percent, bool pierced, bool fullyPierced) =>
            ApplyPinpoint(damage, percent, pierced || fullyPierced);

        // Called under one per-character lock. No cast or target loop may
        // debit the points twice; the caller commits only after buff admission.
        public static int Accumulate(int current, int gain) =>
            (int)Math.Min(ActivationThreshold, Math.Max(0L, current) + Math.Max(0L, gain));

        public static int ConsumeSharpLance(int current) =>
            (int)Math.Max(0L, (long)current - SharpLanceCost);
    }

    // One instance per character. The same lock covers gain, activation
    // and debit. A rejected buff application leaves the accumulated points.
    // One token per TargetHit invocation; never one token per AoE target.
    public sealed class SharpnessCastTicket
    {
        internal readonly SharpnessCounter Owner;
        internal readonly long Generation;
        internal bool Consumed;

        internal SharpnessCastTicket(SharpnessCounter owner, long generation)
        {
            Owner = owner;
            Generation = generation;
        }
    }

    internal sealed class SharpnessCounter
    {
        private readonly object _sync = new object();
        private int _points;
        private long _generation;

        internal void Reset()
        {
            lock (_sync)
            {
                _points = 0;
                _generation++;
            }
        }

        // Mutate specialist identity and invalidate outstanding casts atomically.
        internal void SetValue<T>(ref T field, T value)
        {
            lock (_sync)
            {
                if (EqualityComparer<T>.Default.Equals(field, value)) return;
                field = value;
                _points = 0;
                _generation++;
            }
        }

        internal SharpnessCastTicket BeginCast(Func<bool> eligible)
        {
            lock (_sync)
                return eligible() ? new SharpnessCastTicket(this, _generation) : null;
        }

        internal bool TryRecordCast(SharpnessCastTicket ticket, int gain,
            Func<bool> eligible, Func<bool> activate, out bool activated, out int before, out int after) =>
            TryRecordCast(ticket, gain, eligible, activate, out activated, out before, out after, out _, out _);

        internal bool TryRecordCast(SharpnessCastTicket ticket, int gain,
            Func<bool> eligible, Func<bool> activate, out bool activated, out int before, out int after,
            out int credited, out int debited)
        {
            lock (_sync)
            {
                before = after = _points;
                credited = debited = 0;
                activated = false;
                if (ticket == null || !ReferenceEquals(ticket.Owner, this) ||
                    ticket.Generation != _generation || ticket.Consumed || gain <= 0 || !eligible())
                    return false;

                ticket.Consumed = true;
                activated = Record(gain, activate, out before, out after, out credited, out debited);
                return true;
            }
        }

        internal bool Record(int gain, Func<bool> activate, out int before, out int after) =>
            Record(gain, activate, out before, out after, out _, out _);

        private bool Record(int gain, Func<bool> activate, out int before, out int after,
            out int credited, out int debited)
        {
            lock (_sync)
            {
                before = _points;
                long generation = _generation;
                _points = DragonKnightRules.Accumulate(_points, gain);
                credited = _points - before;
                debited = 0;
                bool activated = _points >= DragonKnightRules.ActivationThreshold && activate();
                // A synchronous buff callback may itself change specialist identity.
                if (activated && generation == _generation)
                {
                    int remaining = DragonKnightRules.ConsumeSharpLance(_points);
                    debited = _points - remaining;
                    _points = remaining;
                }
                after = _points;
                return activated;
            }
        }
    }

    // Bounded diagnostic state: no character IDs, unbounded keys or damage changes.
    internal enum BlazeHoundZeroReason
    {
        InvalidAttack, TimespaceSpecialist, SelfAttack, RangeOrSelf, DrainHpToMp,
        SpecialistOrNonDamagingEntity, MonsterNonDamaging, NoDamageBuff, NoDamageSkill,
        UndeadOnly, RecentPvpRevive, GodMode, AttackDisabled, Dodge, Absorption,
        DamageToHp, Buff475, TimeCircleNoHp, FinalZero, AppliedGodMode, AppliedNoHpConsumption,
        AppliedZero, Count
    }

    internal enum BlazeHoundDirection { None, Attacker, Defender, Both }

    internal sealed class BlazeHoundTraceGate
    {
        private const long Interval = TimeSpan.TicksPerSecond * 5;
        private readonly long[] _next = new long[(int)BlazeHoundZeroReason.Count * 3];

        internal bool TryTake(int? attackerMonster, int? defenderMonster, BlazeHoundZeroReason reason,
            long now, out BlazeHoundDirection direction)
        {
            direction = attackerMonster == 1045
                ? (defenderMonster == 1045 ? BlazeHoundDirection.Both : BlazeHoundDirection.Attacker)
                : (defenderMonster == 1045 ? BlazeHoundDirection.Defender : BlazeHoundDirection.None);
            if (direction == BlazeHoundDirection.None || (int)reason < 0 || (int)reason >= (int)BlazeHoundZeroReason.Count ||
                now < 0 || now > long.MaxValue - Interval) return false;

            int index = (int)reason * 3 + (int)direction - 1;
            long previous = System.Threading.Interlocked.Read(ref _next[index]);
            return now >= previous && System.Threading.Interlocked.CompareExchange(
                ref _next[index], now + Interval, previous) == previous;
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

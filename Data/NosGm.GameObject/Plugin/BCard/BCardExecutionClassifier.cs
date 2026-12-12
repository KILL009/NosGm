using NosGm.Domain;

namespace Game.Configuration.BCards
{
    /// <summary>
    /// Separates values consumed by the damage/stat calculators from executable effects.
    /// </summary>
    public enum BCardExecutionKind : byte
    {
        Executable = 0,
        PassiveCalculation = 1,
        Hybrid = 2
    }

    /// <summary>
    /// Conservative classification used while the legacy combat routes are unified.
    /// Only types that are consumed as values by stat/damage code and have no action lifecycle
    /// are marked as calculation-only. Hybrid types must still reach their registered handler.
    /// </summary>
    public static class BCardExecutionClassifier
    {
        private const byte DistanceDamagePerCellSubtype = 21;
        private const byte DisableHpConsumptionSubtype = 41;
        private const byte SurroundingsExplosionSubtype = 21;
        private const byte SurroundingsAttackSubtype = 31;

        public static BCardExecutionKind GetKind(BCardType.CardType type, byte subtype)
        {
            if (type == BCardType.CardType.StealBuff)
            {
                switch (subtype)
                {
                    case (byte)AdditionalTypes.StealBuff.IgnoreDefenceChance:
                    case (byte)AdditionalTypes.StealBuff.IgnoreDefenceChanceNegated:
                    case (byte)AdditionalTypes.StealBuff.ReduceCriticalReceivedChance:
                    case (byte)AdditionalTypes.StealBuff.ReduceCriticalReceivedChanceNegated:
                    case (byte)AdditionalTypes.StealBuff.ChanceSummonOnyxDragon:
                    case (byte)AdditionalTypes.StealBuff.ChanceSummonOnyxDragonNegated:
                        return BCardExecutionKind.PassiveCalculation;
                    default:
                        return BCardExecutionKind.Executable;
                }
            }

            // Modern SP12 data reuses the old HideBarrelSkill numeric type for the
            // Festering Curse distance-based damage modifier. It is consumed by the
            // structured damage adapter and has no executable lifecycle of its own.
            if (type == BCardType.CardType.HideBarrelSkill && subtype == DistanceDamagePerCellSubtype)
            {
                return BCardExecutionKind.PassiveCalculation;
            }

            // DisableHPConsumption is read directly by DamageHelper before damage is returned.
            // Sending it through executable dispatch produces a false missing-handler warning.
            if (type == BCardType.CardType.TimeCircleSkills && subtype == DisableHpConsumptionSubtype)
            {
                return BCardExecutionKind.PassiveCalculation;
            }

            // Type 29 subtypes 21 and 31 are persistent offensive rules consumed by the
            // structured hit pipeline. Subtype 12 remains executable/pending because its
            // negated semantics are not implemented by the modern reference handler.
            if (type == BCardType.CardType.SpecialDamageAndExplosions &&
                (subtype == SurroundingsExplosionSubtype || subtype == SurroundingsAttackSubtype))
            {
                return BCardExecutionKind.PassiveCalculation;
            }

            // These two shapes are consumed directly by the legacy combat routes:
            // - DecreaseHPNoDeath protects the defending monster/mate and leaves it at 1 HP.
            // - DecreaseHPNoKill prevents a monster attacker from reducing its target below 1 HP.
            // They describe damage constraints, not actions with an independent lifecycle.
            if (type == BCardType.CardType.NoDefeatAndNoDamage &&
                (subtype == (byte)AdditionalTypes.NoDefeatAndNoDamage.DecreaseHPNoDeath ||
                 subtype == (byte)AdditionalTypes.NoDefeatAndNoDamage.DecreaseHPNoKill))
            {
                return BCardExecutionKind.PassiveCalculation;
            }

            return GetKind(type);
        }

        public static BCardExecutionKind GetKind(BCardType.CardType type)
        {
            switch (type)
            {
                case BCardType.CardType.AttackPower:
                case BCardType.CardType.RecoveryAndDamagePercent:
                    return BCardExecutionKind.Hybrid;

                case BCardType.CardType.SpecialAttack:
                case BCardType.CardType.SpecialDefence:
                case BCardType.CardType.Target:
                case BCardType.CardType.Critical:
                case BCardType.CardType.SpecialCritical:
                case BCardType.CardType.Element:
                case BCardType.CardType.IncreaseDamage:
                case BCardType.CardType.Defence:
                case BCardType.CardType.DodgeAndDefencePercent:
                case BCardType.CardType.Block:
                case BCardType.CardType.Absorption:
                case BCardType.CardType.ElementResistance:
                case BCardType.CardType.EnemyElementResistance:
                case BCardType.CardType.Damage:
                case BCardType.CardType.GuarantedDodgeRangedAttack:
                case BCardType.CardType.Morale:
                case BCardType.CardType.Casting:
                case BCardType.CardType.CalculatingLevel:
                case BCardType.CardType.MaxHPMP:
                case BCardType.CardType.MultAttack:
                case BCardType.CardType.MultDefence:
                case BCardType.CardType.NoCharacteristicValue:
                case BCardType.CardType.DebuffResistance:
                case BCardType.CardType.FairyXPIncrease:
                case BCardType.CardType.ElementalBonusDamage:
                case BCardType.CardType.IncreaseResistanceByPercent:
                case BCardType.CardType.IncreaseDamageVsEntity:
                case BCardType.CardType.IncreaseDamageVsFaction:
                case BCardType.CardType.IncreaseDamageVsMonsterInMap:
                case BCardType.CardType.IncreaseSlPoint:
                case BCardType.CardType.IncreaseDamageVsChar:
                case BCardType.CardType.IncreaseHpMp:
                    return BCardExecutionKind.PassiveCalculation;

                default:
                    return BCardExecutionKind.Executable;
            }
        }

        public static bool IsPassiveCalculationOnly(BCardType.CardType type, byte subtype) =>
            GetKind(type, subtype) == BCardExecutionKind.PassiveCalculation;

        public static bool IsPassiveCalculationOnly(BCardType.CardType type) =>
            GetKind(type) == BCardExecutionKind.PassiveCalculation;
    }

}

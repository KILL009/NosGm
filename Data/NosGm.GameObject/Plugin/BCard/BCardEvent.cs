using NosGm.Domain;
using NosGm.GameObject;
using NosGm.GameObject.Battle;
using System;

namespace Game.Configuration.BCards
{
    /// <summary>
    /// Describes the point of the combat pipeline in which a BCard is being evaluated.
    /// Unspecified keeps backwards compatibility with callers that have not been migrated yet.
    /// </summary>
    public enum BCardExecutionPhase : byte
    {
        Unspecified = 0,
        Cast = 1,
        Hit = 2,
        ReceiveHit = 3,
        Kill = 4,
        BuffApply = 5,
        BuffRemove = 6,
        Periodic = 7
    }

    /// <summary>
    /// Shared state for every target produced by one skill activation.
    /// </summary>
    public sealed class SkillCastContext
    {
        public Guid CastId { get; set; }

        public DateTime CreatedAtUtc { get; set; }

        public BattleEntity Caster { get; set; }

        public Skill Skill { get; set; }

        public short OriginX { get; set; }

        public short OriginY { get; set; }

        public bool IsPvp { get; set; }

        public static SkillCastContext Create(BattleEntity caster, Skill skill, short originX, short originY,
            bool isPvp = false)
        {
            return new SkillCastContext
            {
                CastId = Guid.NewGuid(),
                CreatedAtUtc = DateTime.UtcNow,
                Caster = caster,
                Skill = skill,
                OriginX = originX,
                OriginY = originY,
                IsPvp = isPvp
            };
        }
    }

    /// <summary>
    /// Per-target state belonging to a SkillCastContext.
    /// Damage values are populated progressively by the combat pipeline.
    /// </summary>
    public sealed class HitContext
    {
        public Guid HitId { get; set; } = Guid.NewGuid();

        public SkillCastContext CastContext { get; set; }

        public BattleEntity Target { get; set; }

        public int HitIndex { get; set; }

        public TargetHitType TargetHitType { get; set; }

        public int RawDamage { get; set; }

        public int FinalDamage { get; set; }

        public int HitMode { get; set; }

        public bool IsCritical { get; set; }

        public DamageCalculationResult DamageResult { get; set; }

        private int _dragonKnightArmourAttempted;
        internal bool TryMarkDragonKnightArmour() =>
            System.Threading.Interlocked.Exchange(ref _dragonKnightArmourAttempted, 1) == 0;

        private int _dragonKnightWoundApplied;

        internal bool TryMarkDragonKnightWound() =>
            System.Threading.Interlocked.Exchange(ref _dragonKnightWoundApplied, 1) == 0;
    }

    public class BCardEvent
    {
        #region Properties

        public BCard BCard { get; set; }

        public Card? Card { get; set; }

        public int LevelUpgraded { get; set; }

        public BattleEntity Target { get; set; }

        public BattleEntity Caster { get; set; }

        public Skill? Skill { get; set; }

        public short X { get; set; }

        public short Y { get; set; }

        public int FirstData { get; set; }

        public int CasterLevel { get; set; }

        public int DelayTime { get; set; }

        public int Duration { get; set; }

        public BCardExecutionPhase ExecutionPhase { get; set; }

        public SkillCastContext CastContext { get; set; }

        public HitContext HitContext { get; set; }

        #endregion Properties
    }
}
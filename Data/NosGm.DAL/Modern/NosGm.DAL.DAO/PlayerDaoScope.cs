using System;
using System.Threading;
using NosGm.DAL.EF;

namespace NosGm.DAL.DAO
{
    /// <summary>
    /// Modern player-state and quest DAOs bound to a fixed private database factory.
    /// Uncached, with a new owned context per operation; no global factory or server cutover.
    /// </summary>
    public sealed class PlayerDaoScope : IDisposable
    {
        private readonly Func<NosGmContext> _createContext;
        private int _disposed;

        public MateDAO Mates { get; }
        public PartnerSkillDAO PartnerSkills { get; }
        public QuestDAO Quests { get; }
        public QuestObjectiveDAO QuestObjectives { get; }
        public QuestRewardDAO QuestRewards { get; }
        public CharacterQuestDAO CharacterQuests { get; }
        public QuestLogDAO QuestLogs { get; }
        public CharacterRelationDAO CharacterRelations { get; }
        public CharacterTitleDAO CharacterTitles { get; }
        public StaticBuffDAO StaticBuffs { get; }
        public StaticBonusDAO StaticBonuses { get; }
        public FamilyDAO Families { get; }
        public FamilyCharacterDAO FamilyCharacters { get; }
        public FamilyLogDAO FamilyLogs { get; }
        public BazaarItemDAO BazaarItems { get; }
        public MailDAO Mail { get; }
        public ShellEffectDAO ShellEffects { get; }
        public CellonOptionDAO CellonOptions { get; }
        public RuneEffectDAO RuneEffects { get; }

        public PlayerDaoScope(Func<NosGmContext> createContext)
        {
            _createContext = createContext ?? throw new ArgumentNullException(nameof(createContext));
            Mates = new MateDAO(CreateContext);
            PartnerSkills = new PartnerSkillDAO(CreateContext);
            Quests = new QuestDAO(CreateContext);
            QuestObjectives = new QuestObjectiveDAO(CreateContext);
            QuestRewards = new QuestRewardDAO(CreateContext);
            CharacterQuests = new CharacterQuestDAO(CreateContext);
            QuestLogs = new QuestLogDAO(CreateContext);
            CharacterRelations = new CharacterRelationDAO(CreateContext);
            CharacterTitles = new CharacterTitleDAO(CreateContext);
            StaticBuffs = new StaticBuffDAO(CreateContext);
            StaticBonuses = new StaticBonusDAO(CreateContext);
            Families = new FamilyDAO(CreateContext);
            FamilyCharacters = new FamilyCharacterDAO(CreateContext);
            FamilyLogs = new FamilyLogDAO(CreateContext);
            BazaarItems = new BazaarItemDAO(CreateContext);
            Mail = new MailDAO(CreateContext);
            ShellEffects = new ShellEffectDAO(CreateContext);
            CellonOptions = new CellonOptionDAO(CreateContext);
            RuneEffects = new RuneEffectDAO(CreateContext);
        }

        private NosGmContext CreateContext()
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            return _createContext();
        }

        public void Dispose() => Interlocked.Exchange(ref _disposed, 1);
    }
}

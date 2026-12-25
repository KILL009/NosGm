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
        public MinilandObjectDAO MinilandObjects { get; }
        public MinigameLogDAO MinigameLogs { get; }
        public ComboDAO Combos { get; }
        public ScriptedInstanceDAO ScriptedInstances { get; }
        public CharacterTimespaceLogDAO TimeSpaceLogs { get; }
        public RaidboxDAO Raidboxes { get; }
        public FairyEnchantmentDAO FairyEnchantments { get; }

        public BattlePassAccountLogDAO BattlePassLogs { get; }
        public BattlePassQuestProgressDAO BattlePassProgress { get; }
        public BattlePassQuestDAO BattlePassQuests { get; }
        public CharacterFishDao CharacterFish { get; }
        public FishingInformationsDao FishingInformations { get; }
        public FishingPositionDao FishingPositions { get; }
        public BattlePassPrizeDAO BattlePassPrizes { get; }
        public FamilySkillMissionDAO FamilyMissions { get; }
        public AccountDailyActionDAO DailyActions { get; }

        public BazaarListingDAO BazaarListings { get; }
        public BazaarPurchaseDAO BazaarPurchases { get; }
        public BazaarPriceChangeDAO BazaarPriceChanges { get; }
        public BazaarRecollectDAO BazaarRecollections { get; }
        public BazaarAuditDAO BazaarAudit { get; }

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
            MinilandObjects = new MinilandObjectDAO(CreateContext);
            MinigameLogs = new MinigameLogDAO(CreateContext);
            Combos = new ComboDAO(CreateContext);
            ScriptedInstances = new ScriptedInstanceDAO(CreateContext);
            TimeSpaceLogs = new CharacterTimespaceLogDAO(CreateContext);
            Raidboxes = new RaidboxDAO(CreateContext);
            FairyEnchantments = new FairyEnchantmentDAO(CreateContext);
            BattlePassLogs = new BattlePassAccountLogDAO(CreateContext);
            BattlePassProgress = new BattlePassQuestProgressDAO(CreateContext);
            BattlePassQuests = new BattlePassQuestDAO(CreateContext);
            CharacterFish = new CharacterFishDao(CreateContext);
            FishingInformations = new FishingInformationsDao(CreateContext);
            FishingPositions = new FishingPositionDao(CreateContext);
            BattlePassPrizes = new BattlePassPrizeDAO(CreateContext);
            FamilyMissions = new FamilySkillMissionDAO(CreateContext);
            DailyActions = new AccountDailyActionDAO(CreateContext);
            BazaarListings = new BazaarListingDAO(CreateContext);
            BazaarPurchases = new BazaarPurchaseDAO(CreateContext);
            BazaarPriceChanges = new BazaarPriceChangeDAO(CreateContext);
            BazaarRecollections = new BazaarRecollectDAO(CreateContext);
            BazaarAudit = new BazaarAuditDAO(CreateContext);
        }

        private NosGmContext CreateContext()
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            return _createContext();
        }

        public void Dispose() => Interlocked.Exchange(ref _disposed, 1);
    }
}

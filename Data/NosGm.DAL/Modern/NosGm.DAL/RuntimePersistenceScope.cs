using System;
using System.Threading;
using NosGm.DAL.DAO;
using NosGm.DAL.EF;

namespace NosGm.DAL
{
    /// <summary>
    /// Opt-in composition root for one server runtime's fixed database.
    /// The trusted host supplies an immutable catalog configuration and a fresh owned
    /// context per operation. No global factory, schema initialization or legacy fallback.
    /// This is persistence composition, NOT a caller authorization boundary. Only
    /// already-authorized in-process application code may invoke mutation services.
    /// Stop/drain callers before disposing the host scope.
    /// </summary>
    public sealed class RuntimePersistenceScope : IDisposable
    {
        private readonly Func<NosGmContext> _createContext;
        private readonly StaffDaoScope _staff;
        private int _disposed;

        public WorldEntryIdentityReader WorldEntryIdentity { get; }
        public WorldCharacterBootstrapReader WorldCharacterBootstrap { get; }
        public WorldCharacterCreationService CharacterCreation { get; }
        public WorldPositionCheckpointWriter WorldPositionCheckpoint { get; }
        public WorldEntityReader WorldEntities { get; }
        public AccountDAO Accounts { get; }
        public CharacterDAO Characters { get; }
        public ItemInstanceDAO Inventory { get; }
        public CharacterSkillDAO CharacterSkills { get; }
        public QuicklistEntryDAO Quicklist { get; }
        public PenaltyLogDAO Penalties { get; }
        public GeneralLogDAO GeneralLogs { get; }
        public DefinitionDaoScope Definitions { get; }
        public PlayerDaoScope Players { get; }

        public TradeCommitService Trade { get; }
        public BazaarPriceChangeService BazaarPriceChanges { get; }
        public BazaarPurchaseService BazaarPurchases { get; }
        public BazaarRecollectService BazaarRecollections { get; }
        public BazaarAuditService BazaarAudit { get; }
        public GmCaseService Cases { get; }
        public GmSanctionService Sanctions { get; }
        public ItemTraceService ItemTrace { get; }
        public GmCommandAuditService CommandAudit { get; }

        public RuntimePersistenceScope(Func<NosGmContext> createContext)
        {
            _createContext = createContext ?? throw new ArgumentNullException(nameof(createContext));
            WorldEntryIdentity = new WorldEntryIdentityReader(CreateContext);
            WorldCharacterBootstrap = new WorldCharacterBootstrapReader(CreateContext);
            CharacterCreation = new WorldCharacterCreationService(CreateContext);
            WorldPositionCheckpoint = new WorldPositionCheckpointWriter(CreateContext);
            WorldEntities = new WorldEntityReader(CreateContext);
            Accounts = new AccountDAO(CreateContext);
            Characters = new CharacterDAO(CreateContext);
            Inventory = new ItemInstanceDAO(CreateContext);
            CharacterSkills = new CharacterSkillDAO(CreateContext);
            Quicklist = new QuicklistEntryDAO(CreateContext);
            Penalties = new PenaltyLogDAO(CreateContext);
            GeneralLogs = new GeneralLogDAO(CreateContext);
            Definitions = new DefinitionDaoScope(CreateContext);
            Players = new PlayerDaoScope(CreateContext);
            _staff = new StaffDaoScope(CreateContext);

            Trade = new TradeCommitService(new TradeCommitDAO(CreateContext));
            BazaarPriceChanges = new BazaarPriceChangeService(Players.BazaarPriceChanges);
            BazaarPurchases = new BazaarPurchaseService(Players.BazaarPurchases);
            BazaarRecollections = new BazaarRecollectService(Players.BazaarRecollections);
            BazaarAudit = new BazaarAuditService(Players.BazaarAudit);
            Cases = new GmCaseService(_staff.Cases);
            Sanctions = new GmSanctionService(_staff.Sanctions);
            ItemTrace = new ItemTraceService(_staff.ItemTrace);
            CommandAudit = new GmCommandAuditService(_staff.CommandAudit);
        }

        private NosGmContext CreateContext()
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            return _createContext() ?? throw new InvalidOperationException("The runtime context factory returned null.");
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            _staff.Dispose();
            Players.Dispose();
            Definitions.Dispose();
        }
    }
}

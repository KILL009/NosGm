using System;
using System.Threading;
using NosGm.DAL.EF;

namespace NosGm.DAL.DAO
{
    /// <summary>
    /// Owns the modern definition DAOs for one fixed database. Share one scope within
    /// that database's runtime; explicitly invalidate affected caches after external
    /// writers. This is not a global DAOFactory or a production server cutover.
    /// </summary>
    public sealed class DefinitionDaoScope : IDisposable
    {
        private readonly Func<NosGmContext> _createContext;
        private int _disposed;

        public MapDAO Maps { get; }
        public ItemDAO Items { get; }
        public SkillDAO Skills { get; }
        public CardDAO Cards { get; }
        public BCardDAO BCards { get; }
        public NpcMonsterDAO NpcMonsters { get; }
        public MapMonsterDAO MapMonsters { get; }
        public MapNpcDAO MapNpcs { get; }
        public PortalDAO Portals { get; }
        public DropDAO Drops { get; }
        public NpcMonsterSkillDAO NpcMonsterSkills { get; }
        public MapTypeDAO MapTypes { get; }
        public MapTypeMapDAO MapTypeMaps { get; }
        public TeleporterDAO Teleporters { get; }
        public RespawnDAO Respawns { get; }
        public RespawnMapTypeDAO RespawnMapTypes { get; }
        public ShopDAO Shops { get; }
        public ShopItemDAO ShopItems { get; }
        public ShopSkillDAO ShopSkills { get; }
        public RecipeDAO Recipes { get; }
        public RecipeItemDAO RecipeItems { get; }
        public RecipeListDAO RecipeLists { get; }

        public DefinitionDaoScope(Func<NosGmContext> createContext)
        {
            _createContext = createContext ?? throw new ArgumentNullException(nameof(createContext));
            Maps = new MapDAO(CreateContext);
            Items = new ItemDAO(CreateContext);
            Skills = new SkillDAO(CreateContext);
            Cards = new CardDAO(CreateContext);
            BCards = new BCardDAO(CreateContext);
            NpcMonsters = new NpcMonsterDAO(CreateContext);
            MapMonsters = new MapMonsterDAO(CreateContext);
            MapNpcs = new MapNpcDAO(CreateContext);
            Portals = new PortalDAO(CreateContext);
            Drops = new DropDAO(CreateContext);
            NpcMonsterSkills = new NpcMonsterSkillDAO(CreateContext);
            MapTypes = new MapTypeDAO(CreateContext);
            MapTypeMaps = new MapTypeMapDAO(CreateContext);
            Teleporters = new TeleporterDAO(CreateContext);
            Respawns = new RespawnDAO(CreateContext);
            RespawnMapTypes = new RespawnMapTypeDAO(CreateContext);
            Shops = new ShopDAO(CreateContext);
            ShopItems = new ShopItemDAO(CreateContext);
            ShopSkills = new ShopSkillDAO(CreateContext);
            Recipes = new RecipeDAO(CreateContext);
            RecipeItems = new RecipeItemDAO(CreateContext);
            RecipeLists = new RecipeListDAO(CreateContext);
        }

        private NosGmContext CreateContext()
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            return _createContext();
        }

        // Call after an external definition import; this is not a cross-table snapshot.
        public void InvalidateCaches()
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            Maps.InvalidateCache();
            Items.InvalidateCache();
            Skills.InvalidateCache();
            Cards.InvalidateCache();
            NpcMonsters.InvalidateCache();
            Recipes.InvalidateCache();
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            Maps.Dispose();
            Items.Dispose();
            Skills.Dispose();
            Cards.Dispose();
            NpcMonsters.Dispose();
            Recipes.Dispose();
        }
    }
}

using Autofac;
using ChickenAPI.Events;
using ChickenAPI.Plugins;
using ChickenAPI.Plugins.Exceptions;
using ChickenAPI.Plugins.Modules;
using Game.Configuration;
using log4net;
using NosGm.Configuration;
using NosGm.Packets.Packets.ClientPackets;
using NosGm.Packets.Packets.CommandPackets;
using NosGm.Packets.Packets.ServerPackets;
using NosGm.Core;
using NosGm.DAL.EF.Helpers;
using NosGm.GameObject;
using NosGm.GameObject._BCards;
using NosGm.GameObject._Event;
using NosGm.GameObject._Guri;
using NosGm.GameObject.Characters.Events;
using NosGm.GameObject.Extension.Message;
using NosGm.GameObject.Helpers;
using NosGm.GameObject.Networking;
using NosGm.GameObject.NosGm.Thread.System;
using NosGm.Handler.PacketHandler.Command;
using NosGm.Master.Library.Client;
using NosGm.Master.Library.Data;
using Plugins.BasicImplementations.Algorithm;
using Plugins.BasicImplementations.Event;
using Plugins.BasicImplementations.Guri;
using System;
using System.Collections.Generic;
using System.Configuration;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using NosGm.Domain;

namespace NosGm.World
{
    public static class Program
    {
        #region Delegates

        public delegate bool EventHandler(CtrlType sig);

        #endregion

        #region Enums

        public enum CtrlType
        {
            CTRL_C_EVENT = 0,
            CTRL_BREAK_EVENT = 1,
            CTRL_CLOSE_EVENT = 2,
            CTRL_LOGOFF_EVENT = 5,
            CTRL_SHUTDOWN_EVENT = 6
        }

        #endregion

        #region Classes

        public static class NativeMethods
        {
            #region Methods

            [DllImport("Kernel32")]
            internal static extern bool SetConsoleCtrlHandler(EventHandler handler, bool add);

            #endregion
        }

        #endregion

        #region Members

        private static readonly ManualResetEvent _run = new ManualResetEvent(true);

        private static EventHandler _exitHandler;

        private static bool _ignoreTelemetry;
        private static bool _isDebug = false;
        private static int _port;
        private static int _fatalExceptionHandling;
        private static DiscordGmBridge _discordGmBridge;

        #endregion

        #region Methods

      
        private static void PrintHeader()
        {
            Console.Title = $"NosGm - World Server";
            const string text = @"

 ______ _____   ____   _____ _________      ________ _____ _   _ 
|  ____|  __ \ / __ \ / ____|__   __\ \    / /  ____|_   _| \ | |
| |__  | |__) | |  | | (___    | |   \ \  / /| |__    | | |  \| |
|  __| |  _  /| |  | |\___ \   | |    \ \/ / |  __|   | | | . ` |
| |    | | \ \| |__| |____) |  | |     \  /  | |____ _| |_| |\  |
|_|    |_|  \_\\____/|_____/   |_|      \/   |______|_____|_| \_|
                                                                                           
";
            string separator = new string('=', Console.WindowWidth);
            string logo = text.Split('\n').Select(s => string.Format("{0," + (Console.WindowWidth / 2 + s.Length / 2) + "}\n", s)).Aggregate("", (current, i) => current + i);
            Console.ForegroundColor = ConsoleColor.White;
            Console.WriteLine(separator + logo + separator);
            Console.ForegroundColor = ConsoleColor.White;
        }

        public static async Task Main(string[] args)
        {

            // initialize Logger
            Logger.InitializeLogger(LogManager.GetLogger(typeof(Program)));

            var coreContainer = BuildCoreContainer();
            var gameBuilder = new ContainerBuilder();
            gameBuilder.RegisterInstance(coreContainer).As<IContainer>();
            gameBuilder.RegisterModule(new CoreContainerModule(coreContainer));
            //gameBuilder.Register(s => new GamePacketHandlersGamePlugin(coreContainer.Resolve<IPacketHandlerContainer<IGamePacketHandler>>(), coreContainer)).As<IGamePlugin>();
            //gameBuilder.Register(s => new CharScreenPacketHandlerGamePlugin(coreContainer.Resolve<IPacketHandlerContainer<ICharacterScreenPacketHandler>>(), coreContainer)).As<IGamePlugin>();
            //gameBuilder.Register(s => new CommandHandler(new SerilogLogger(), coreContainer)).As<ICommandContainer>().SingleInstance();
            //gameBuilder.Register(s => new CommandGlobalExecutorWrapper(s.Resolve<ICommandContainer>())).As<IGlobalCommandExecutor>().SingleInstance();
            //gameBuilder.Register(s => new EssentialsPlugin(s.Resolve<ICommandContainer>(), ServerManager.Instance)).As<IGamePlugin>().SingleInstance();
            gameBuilder.Register(s => new BasicEventPipelineAsync()).As<IEventPipeline>().SingleInstance();
            gameBuilder.Register(s => new GenericEventPlugin(s.Resolve<IEventPipeline>(), coreContainer)).As<IGamePlugin>().SingleInstance();
            gameBuilder.Register(s => new GuriPlugin(coreContainer.Resolve<IGuriHandlerContainer>(), coreContainer)).As<IGamePlugin>();
            var gameContainer = gameBuilder.Build();
            var plugins = gameContainer.Resolve<IEnumerable<IGamePlugin>>();
            if (plugins != null)
            {
                foreach (var gamePlugin in plugins)
                {
                    gamePlugin.OnEnable();
                }
            }

            PrintHeader();

            CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.GetCultureInfo("en-US");
            var ignoreStartupMessages = false;
            _port = Convert.ToInt32(WorldPolicyConfiguration.WorldPort); /*GlacernonServerPort dann solte act 4 auch gehen */
            var portArgIndex = Array.FindIndex(args, s => s == "--port");
            var hasExplicitPort = portArgIndex != -1
                && args.Length >= portArgIndex + 1
                && int.TryParse(args[portArgIndex + 1], out _port);
            if (hasExplicitPort)
            {
                Console.WriteLine("Port override: " + _port);
            }

            foreach (var arg in args)
            {
                switch (arg)
                {
                    case "--nomsg":
                        ignoreStartupMessages = true;
                        break;

                    case "--notelemetry":
                        _ignoreTelemetry = true;
                        break;
                }
            }

            // initialize api
            string authKey = ServerConfiguration.MasterAuthKey;
            if (CommunicationServiceClient.Instance.Authenticate(authKey))
            {
                Logger.Info("Master Server API Communication has been initialized");
            }

            // initialize DB
            if (!DataAccessHelper.Initialize())
            {
                Console.ReadKey();
                return;
            }

            EventEntity.InitializeEventPipeline(gameContainer.Resolve<IEventPipeline>());

            // initialilize maps
            EventServiceHandler.Initialize();

            // TODO: initialize ClientLinkManager initialize PacketSerialization
            PacketFactory.Initialize<WalkPacket>();
            PacketFactory.Initialize<NosGmEntryPointPacket>();
            PacketFactory.Initialize<UseSkillPacket>();
            PacketFactory.Initialize<CBuyPacket>();
            PacketFactory.Initialize<CreateFamilyPacket>();
            PacketFactory.Initialize<BIPacket>();
            PacketFactory.Initialize<SuctlPacket>();
            PacketFactory.Initialize<AddObjPacket>();
            PacketFactory.Initialize<BuyPacket>();
            PacketFactory.Initialize<EscapePacket>();
            PacketFactory.Initialize<CClosePacket>();
            PacketFactory.Initialize<HelpPacket>();

            PluginFacility.InitializeAll();
            AuditSpecialistData();

            try
            {
                AppDomain.CurrentDomain.UnhandledException += UnhandledExceptionHandler;
                _exitHandler += ExitHandler;
                NativeMethods.SetConsoleCtrlHandler(_exitHandler, true);
            }
            catch (Exception ex)
            {
                Logger.Error("General Error", ex);
            }

            NetworkManager<WorldCryptography> networkManager = null;

            string ipAddress = ServerConfiguration.IPAddress;
            bool labTcp = Environment.GetEnvironmentVariable("NOSGM_LAB_WORLD_TRANSPORT") == "modern-loopback";
            if (labTcp && (ipAddress != "127.0.0.1" || ServerConfiguration.SessionLimit < 1 ||
                ServerConfiguration.SessionLimit > 128))
                throw new InvalidOperationException("Local TCP requires 127.0.0.1 and a session limit of 1 to 128.");

        portloop:
            try
            {
                if (labTcp)
                {
                    networkManager = NetworkManager<WorldCryptography>.StartLoopbackWorld(_port, typeof(Act4Handler));
                    Logger.Info("World listening on local TCP with original packet handlers.");
                }
                else
                {
                    networkManager = new NetworkManager<WorldCryptography>(ipAddress, _port, typeof(Act4Handler), typeof(LoginCryptography), true);
                }
            }
            catch (SocketException ex)
            {
                if (ex.ErrorCode == 10048)
                {
                    if (hasExplicitPort)
                    {
                        Logger.Error($"World port {_port} is already in use. Explicit --port values never auto-increment.", ex);
                        Environment.Exit(ex.ErrorCode);
                        return;
                    }

                    _port++;
                    Logger.Info("Port already in use! Incrementing...");
                    goto portloop;
                }

                Logger.Error("General Error", ex);
                Environment.Exit(ex.ErrorCode);
            }

            ServerManager.Instance.ServerGroup = WorldPolicyConfiguration.ServerGroup;
            Logger.Info($"[WORLD_POLICY] Group={WorldPolicyConfiguration.ServerGroup} Mode={WorldPolicyConfiguration.WorldMode} " +
                        $"NormalEXP={!WorldPolicyConfiguration.DisableNormalExperience} " +
                        $"HeroEXP={!WorldPolicyConfiguration.DisableHeroExperience} Port={_port}");
            int sessionLimit = ServerConfiguration.SessionLimit;
            var newChannelId = CommunicationServiceClient.Instance.RegisterWorldServer(new SerializableWorldServer(ServerManager.Instance.WorldId, ipAddress, _port, sessionLimit,ServerManager.Instance.ServerGroup));
            if (newChannelId.HasValue)
            {
                ServerManager.Instance.ChannelId = newChannelId.Value;
                MailServiceClient.Instance.Authenticate(authKey, ServerManager.Instance.WorldId);
                ConfigurationServiceClient.Instance.Authenticate(authKey, ServerManager.Instance.WorldId);
                ServerManager.Instance.Configuration = ConfigurationServiceClient.Instance.GetConfigurationObject();
                ServerManager.Instance.MallApi = new MallAPIHelper(ServerConfiguration.MallBaseURL);
                ServerManager.Instance.SynchronizeSheduling();
                _discordGmBridge = DiscordGmBridge.StartFromEnvironment();
                AntiSpamModule.Instance.RunBlacklistTask();
                if (ServerConfiguration.StartGlacernonAutomaticly)
                {
                    if (!ServerManager.Instance.IsAct4Online())
                    {
                        Process.Start("NosGm.World.exe", $"--nomsg --port 5100");
                    }
                }
                if (ServerConfiguration.StartAllChannelsAutomaticly)
                {
                   
                }
            }
            else
            {
                Logger.Log.Error("Could not retrieve ChannelId from Web API.", new Exception());
                Console.ReadKey();
            }


          

            Console.Title = $"NosGm - World Server [Channel {ServerManager.Instance.ChannelId} | {PlayerCountThread.PlayerCount} Players online]";
        }



        private static void AuditSpecialistData()
        {
            // Partner specialist cards use the same equipment slot, but Class == 0
            // and their skills are not CharacterSkill rows. Excluding them prevents
            // false "morph without skills" warnings.
            var specialistCards = ServerManager.Items
                .Where(item => item != null &&
                               item.EquipmentSlot == EquipmentType.Sp &&
                               item.Morph > 0 &&
                               item.Class != 0)
                .ToList();

            var specialistMorphs = new HashSet<int>(
                specialistCards.Select(item => (int)item.Morph));

            var specialistSkills = ServerManager.GetAllSkill()
                .Where(skill => skill != null &&
                                specialistMorphs.Contains(skill.UpgradeType) &&
                                skill.SkillType == (byte)SkillType.CharacterSKill)
                .ToList();

            var morphsWithoutSkills = specialistMorphs
                .Where(morph => !specialistSkills.Any(skill => skill.UpgradeType == morph))
                .OrderBy(morph => morph)
                .ToList();

            var usedBCardTypes = specialistSkills
                .SelectMany(skill => skill.BCards ?? new List<BCard>())
                .Concat(specialistCards.SelectMany(item => item.BCards ?? new List<BCard>()))
                .Where(bcard => bcard != null)
                .Select(bcard => (BCardType.CardType)bcard.Type)
                .Distinct()
                .OrderBy(type => (byte)type)
                .ToList();

            var typesWithoutPluginHandlers = usedBCardTypes
                .Where(type => !PluginFacility.HasBCardHandler(type))
                .ToList();

            var modernSpecialistMechanics = new HashSet<BCardType.CardType>
            {
                BCardType.CardType.PinpointSkill,
                BCardType.CardType.WhenHeatingActive,
                BCardType.CardType.UseResourcePoints,
                BCardType.CardType.ConditionalResourceEffects,
                BCardType.CardType.ResourcePointEffects,
                BCardType.CardType.PetTrainerSkills,
                BCardType.CardType.TokenGauge,
                BCardType.CardType.TokenSpecialistEffects,
                BCardType.CardType.DimensionalSynchronization
            };

            var unimplementedModernMechanics = usedBCardTypes
                .Where(modernSpecialistMechanics.Contains)
                .Where(type => !PluginFacility.HasBCardHandler(type))
                .ToList();

            short[] plus20BuffIds = { 942, 943, 944, 945, 946 };
            var missingPlus20BuffIds = plus20BuffIds
                .Where(cardId => ServerManager.GetCard(cardId) == null)
                .ToList();

            Logger.Info($"[SP_AUDIT] PlayerCards={specialistCards.Count} Morphs={specialistMorphs.Count} " +
                        $"Skills={specialistSkills.Count} BCardTypes={usedBCardTypes.Count} " +
                        $"RegisteredHandlers={PluginFacility.RegisteredBCardTypes.Count}");

            // Report every loaded player morph, without assuming that
            // client data, handler registration or a switch case proves
            // complete official gameplay support.
            foreach (int morph in specialistMorphs.OrderBy(value => value))
            {
                var cards = specialistCards.Where(item => item.Morph == morph).ToList();
                var skills = specialistSkills.Where(skill => skill.UpgradeType == morph).ToList();
                var effects = skills.SelectMany(skill => skill.BCards ?? new List<BCard>())
                    .Concat(cards.SelectMany(item => item.BCards ?? new List<BCard>()))
                    .Where(effect => effect != null).ToList();
                var modernEffects = effects.Where(effect =>
                    modernSpecialistMechanics.Contains((BCardType.CardType)effect.Type))
                    .GroupBy(effect => new { effect.Type, effect.SubType })
                    .OrderBy(group => group.Key.Type).ThenBy(group => group.Key.SubType).ToList();

                Logger.Info($"[SP_MORPH_AUDIT] Morph={morph} Cards={cards.Count} Skills={skills.Count} " +
                            $"BCards={effects.Count} ModernSubtypes={modernEffects.Count}");
                // Capture exact static data for the six unresolved families.
                // This is startup-only and contains no account/character state.
                foreach (var effect in effects.Where(row => row.Type >= 118 && row.Type <= 123)
                    .OrderBy(row => row.Type).ThenBy(row => row.SubType)
                    .ThenBy(row => row.SkillVNum).ThenBy(row => row.ItemVNum)
                    .ThenBy(row => row.CardId).ThenBy(row => row.BCardId))
                {
                    Logger.Info($"[SP_MODERN_EVIDENCE] Morph={morph} SkillVNum={effect.SkillVNum} " +
                                $"ItemVNum={effect.ItemVNum} CardId={effect.CardId} BCardId={effect.BCardId} " +
                                $"Type={effect.Type} Subtype={effect.SubType} CastType={effect.CastType} " +
                                $"FirstData={effect.FirstData} SecondData={effect.SecondData} ThirdData={effect.ThirdData} " +
                                $"Scaled={effect.IsLevelScaled} Divided={effect.IsLevelDivided}");
                }

                foreach (var group in modernEffects)
                {
                    var type = (BCardType.CardType)group.Key.Type;
                    bool registered = PluginFacility.HasBCardHandler(type);
                    string coverage = !registered ? "MissingHandler"
                        : ModernSpecialistRules.HasHandledSubtype(type, group.Key.SubType)
                            ? "KnownHandlerCase" : "SubtypeUnverified";
                    string message = $"[SP_SUBTYPE_AUDIT] Morph={morph} Type={group.Key.Type} " +
                                     $"Subtype={group.Key.SubType} Rows={group.Count()} Coverage={coverage}";
                    if (coverage == "KnownHandlerCase") Logger.Info(message);
                    else Logger.Warn(message);
                }
            }

            var expectedSp12 = new Dictionary<int, string>
            {
                { 55, "Achilles" },
                { 56, "Admiral Yi" },
                { 57, "Merlin" },
                { 58, "Thor" }
            };

            foreach (var specialist in expectedSp12)
            {
                var cards = specialistCards
                    .Where(card => card.Morph == specialist.Key)
                    .ToList();
                int skillCount = specialistSkills.Count(skill => skill.UpgradeType == specialist.Key);
                int bcardCount = specialistSkills
                    .Where(skill => skill.UpgradeType == specialist.Key)
                    .SelectMany(skill => skill.BCards ?? new List<BCard>())
                    .Count();

                if (cards.Count == 0 || skillCount < 11)
                {
                    Logger.Warn($"[SP_AUDIT] SP12 {specialist.Value} incomplete: " +
                                $"Morph={specialist.Key} Cards={cards.Count} Skills={skillCount} BCards={bcardCount}");
                }
                else
                {
                    Logger.Info($"[SP_AUDIT] SP12 {specialist.Value}: " +
                                $"Morph={specialist.Key} Cards={cards.Count} Skills={skillCount} BCards={bcardCount}");
                }
            }

            if (morphsWithoutSkills.Count > 0)
            {
                Logger.Warn($"[SP_AUDIT] Player specialist morphs without skills: {string.Join(",", morphsWithoutSkills)}");
            }

            if (typesWithoutPluginHandlers.Count > 0)
            {
                Logger.Warn("[SP_AUDIT] Specialist BCard types without active plugin handlers " +
                            "(some may be passive effects evaluated by combat code): " +
                            string.Join(", ", typesWithoutPluginHandlers.Select(type => $"{(byte)type}:{type}")));
            }

            if (unimplementedModernMechanics.Count > 0)
            {
                Logger.Warn("[SP_MECHANIC_UNIMPLEMENTED] Modern specialist resource/token mechanics: " +
                            string.Join(", ", unimplementedModernMechanics.Select(type => $"{(byte)type}:{type}")));
            }

            if (missingPlus20BuffIds.Count > 0)
            {
                Logger.Warn("[SP_AUDIT] Missing +20 elemental buff cards: " +
                            string.Join(",", missingPlus20BuffIds));
            }
        }

        private static IContainer BuildCoreContainer()
        {
            var pluginBuilder = new ContainerBuilder();
            /*pluginBuilder.RegisterType<SerilogLogger>().AsImplementedInterfaces();
            pluginBuilder.RegisterType<DatabasePlugin>().AsImplementedInterfaces().AsSelf();
            pluginBuilder.RegisterType<RedisMultilanguagePlugin>().AsImplementedInterfaces().AsSelf();
            pluginBuilder.RegisterType<GamePacketHandlersCorePlugin>().AsImplementedInterfaces().AsSelf();
            pluginBuilder.RegisterType<CharScreenPacketHandlerCorePlugin>().AsImplementedInterfaces().AsSelf();*/
            pluginBuilder.RegisterType<GenericEventPluginCore>().AsImplementedInterfaces().AsSelf();
            pluginBuilder.RegisterType<GuriPluginCore>().AsImplementedInterfaces().AsSelf();
            pluginBuilder.RegisterType<AlgorithmPluginCore>().AsImplementedInterfaces().AsSelf();
            var container = pluginBuilder.Build();

            var coreBuilder = new ContainerBuilder();
            foreach (var plugin in container.Resolve<IEnumerable<ICorePlugin>>())
            {
                try
                {
                    plugin.OnLoad(coreBuilder);
                }
                catch (PluginException e)
                {
                }
            }

            return coreBuilder.Build();
        }

        /// <summary>
        ///     List of all connected clients.
        /// </summary>
        private static readonly ThreadSafeSortedList<long, ClientSession> _sessions;

        public static IEnumerable<ClientSession> Sessions =>
            _sessions.Where(s => s.HasSelectedCharacter && !s.IsDisposing && s.IsConnected);

        private static bool ExitHandler(CtrlType sig)
        {
            foreach (var clients in ServerManager.Instance.Sessions)
            {
                MessageExtension.SendModal(clients, GameConfiguration.CrashReportMessage);
                clients.Character.Event.EmitEvent(new CharacterSaveEvent());
            }
            if (ServerManager.Instance.Sessions.Count() != 0)
            {
                ServerManager.Instance.SaveAll();
            }
            //Call Bazaar to remove outdated things

            //TODO: Review Unregister process since it mainly caused the crash
            CommunicationServiceClient.Instance.UnregisterWorldServer(ServerManager.Instance.WorldId);
            _discordGmBridge?.Dispose();
            Thread.Sleep(30000);
            return false;
        }

        private static void UnhandledExceptionHandler(object sender, UnhandledExceptionEventArgs e)
        {
            if (Interlocked.Exchange(ref _fatalExceptionHandling, 1) != 0)
            {
                return;
            }

            ServerManager.Instance.InShutdown = true;
            try
            {
                Exception exception = e?.ExceptionObject as Exception;
                if (exception != null)
                {
                    LoggerService.LogServer.Logger.LogAsync($"World Server {ServerManager.Instance.WorldId} has been shut down. Reason: " + exception, LogType.ERROR);
                    LoggerService.LogServer.Logger.LogAsync(exception.ToString() + " | " + exception.StackTrace, LogType.ERROR);
                }

                foreach (var clients in ServerManager.Instance.Sessions)
                {
                    MessageExtension.SendModal(clients, GameConfiguration.CrashReportMessage);
                    clients.Character.Event.EmitEvent(new CharacterSaveEvent());
                }

                CommunicationServiceClient.Instance.UnregisterWorldServer(ServerManager.Instance.WorldId);
                ServerManager.Instance.SaveAll();
            }
            catch (Exception cleanupException)
            {
                Logger.Error("World fatal-error cleanup failed", cleanupException);
            }
            finally
            {
                Environment.Exit(1);
            }
        }

        #endregion
    }
}

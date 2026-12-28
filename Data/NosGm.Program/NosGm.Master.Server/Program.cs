using log4net;
using NosGm.Authentication.Client.Configuration;
using NosGm.Configuration;
using NosGm.Core;
using NosGm.DAL.EF.Helpers;
using NosGm.Master.Library.Interface;
using NosGm.SCS.Communication.Scs.Communication.EndPoints.Tcp;
using NosGm.SCS.Communication.ScsServices.Service;
using System;
using System.Linq;
using System.IO;
using System.Text;
using System.Threading;

namespace NosGm.Master.Server
{
    internal static class Program
    {
        private static LauncherAuthBridge _launcherAuthBridge;

        private static void PrintHeader()
        {
            Console.Title = "NosGm - Master Server";
            const string text = @"

 ______ _____   ____   _____ _________      ________ _____ _   _ 
|  ____|  __ \ / __ \ / ____|__   __\ \    / /  ____|_   _| \ | |
| |__  | |__) | |  | | (___    | |   \ \  / /| |__    | | |  \| |
|  __| |  _  /| |  | |\___ \   | |    \ \/ / |  __|   | | | . ` |
| |    | | \ \| |__| |____) |  | |     \  /  | |____ _| |_| |\  |
|_|    |_|  \_\\____/|_____/   |_|      \/   |______|_____|_| \_|
                                                                                             
";
            string separator = new string('=', Math.Max(1, Console.WindowWidth));
            string logo = text.Split('\n')
                .Select(line => string.Format("{0," + (Console.WindowWidth / 2 + line.Length / 2) + "}\n", line))
                .Aggregate("", (current, line) => current + line);
            Console.ForegroundColor = ConsoleColor.White;
            Console.WriteLine(separator + logo + separator);
        }

        public static void Main(string[] args)
        {
            try
            {
                PrintHeader();
                Logger.InitializeLogger(LogManager.GetLogger(typeof(Program)));

                int port = Convert.ToInt32(ServerConfiguration.MasterServerPort);
                if (!DataAccessHelper.Initialize())
                {
                    Console.ReadLine();
                    return;
                }

                Logger.Info("Master Server Config has been loaded");

                // Configuration is no longer hosted by the legacy Master SCS
                // endpoint. Master guarantees that the authenticated gRPC
                // authority has a snapshot before World can consume it. An
                // existing live snapshot is preserved across Master restarts.
                EnsureConfigurationGrpcAuthority();

                StartCommunicationCallbackMirror();

                string ipAddress = ServerConfiguration.IPAddress;
                var server = ScsServiceBuilder.CreateService(new ScsTcpEndPoint(ipAddress, port));
                server.AddService<ICommunicationService, MirroredCommunicationService>(new MirroredCommunicationService());
                server.AddService<IMailService, MailService>(new MailService());
                server.AddService<IMallService, MallService>(new MallService());
                server.AddService<IAuthentificationService, AuthentificationService>(new AuthentificationService());
                server.ClientConnected += OnClientConnected;
                server.ClientDisconnected += OnClientDisconnected;
                server.Start();
                var directory = Environment.GetEnvironmentVariable("NOSGM_MANAGEMENT_STATUS_DIR");
                if (!string.IsNullOrWhiteSpace(directory) && Directory.Exists(directory))
                    _statusTimer = new Timer(PublishStatus, directory, 0, 10000);

                StartLauncherAuthBridge();
                AppDomain.CurrentDomain.ProcessExit += (_, __) => StopInfrastructure();
                Console.CancelKeyPress += (_, eventArgs) =>
                {
                    eventArgs.Cancel = true;
                    StopInfrastructure();
                    Environment.Exit(0);
                };

                Console.Clear();
                PrintHeader();
                Console.ForegroundColor = ConsoleColor.Blue;
                Console.WriteLine($"[{DateTime.Now}][INFO] Master Server started successfully");
            }
            catch (Exception ex)
            {
                Logger.Error("General Error", ex);
                StopInfrastructure();
                Console.ReadKey();
            }
        }

        private static void EnsureConfigurationGrpcAuthority()
        {
            var source = MSManager.Instance.ConfigurationObject;
            var snapshot = new ConfigurationTransportSnapshot
            {
                MaxGold = source.MaxGold,
                TimeExpBuffUnixTimeMilliseconds =
                    ToUnixTimeMilliseconds(source.TimeExpBuff),
                TimeGoldBuffUnixTimeMilliseconds =
                    ToUnixTimeMilliseconds(source.TimeGoldBuff)
            };

            var options = ConfigurationRuntimeControllerIdentityOptions.Load();
            using (var client = new ConfigurationMasterSeedClient(options))
            using (var cancellation = new CancellationTokenSource(
                       TimeSpan.FromMilliseconds(
                           options.DeadlineMilliseconds + 1000)))
            {
                ConfigurationTransportResult result = client
                    .EnsureSeededAsync(snapshot, cancellation.Token)
                    .GetAwaiter()
                    .GetResult();
                if (result == null ||
                    result.Result != ConfigurationTransportResultCode.Success ||
                    result.Generation == 0 ||
                    string.IsNullOrWhiteSpace(result.RuntimeGenerationId))
                {
                    string resultName = result == null
                        ? "no-response"
                        : result.Result.ToString();
                    throw new InvalidOperationException(
                        "Master could not establish the authoritative Configuration " +
                        "snapshot over gRPC. Result=" + resultName +
                        ". Startup is fail-closed and no SCS fallback exists.");
                }

                Logger.Info(
                    "[CONFIG_GRPC] Master confirmed authoritative Configuration " +
                    "generation " + result.Generation +
                    " using the dedicated Master mTLS identity.");
            }
        }

        private static long ToUnixTimeMilliseconds(DateTime value)
        {
            if (value.Kind == DateTimeKind.Unspecified)
            {
                TimeSpan localOffset = TimeZoneInfo.Local.GetUtcOffset(value);
                return new DateTimeOffset(value, localOffset)
                    .ToUnixTimeMilliseconds();
            }

            return new DateTimeOffset(value).ToUnixTimeMilliseconds();
        }

        private static void StartCommunicationCallbackMirror()
        {
            MasterCommunicationCallbackMirror.Instance.Start();
        }

        private static void StartLauncherAuthBridge()
        {
            if (!ServerConfiguration.EnableLauncherAuthBridge)
            {
                return;
            }

            if (!ServerConfiguration.EnableGameforgeTokenLogin)
            {
                throw new InvalidOperationException(
                    "EnableGameforgeTokenLogin must be true before the launcher authentication bridge can start.");
            }

            _launcherAuthBridge = new LauncherAuthBridge();
            _launcherAuthBridge.Start();
        }

        private static Timer _statusTimer;
        private static int _publishing;
        private static void PublishStatus(object state)
        {
            if (Interlocked.Exchange(ref _publishing, 1) != 0) return;
            string temp = null;
            try
            {
                var target = Path.Combine((string)state, "master.status");
                temp = target + "." + Guid.NewGuid().ToString("N");
                var manager = MSManager.Instance;
                var worlds = manager.WorldServers.Take(129).ToArray();
                if (worlds.Length > 128) return;
                var report = new StringBuilder();
                report.AppendLine(FormattableString.Invariant($"v1|{DateTime.UtcNow.Ticks}|{Environment.WorkingSet}"));
                foreach (var world in worlds)
                {
                    var group = Convert.ToBase64String(Encoding.UTF8.GetBytes(world.WorldGroup ?? ""));
                    var online = manager.ConnectedAccounts.CountLinq(a => a.ConnectedWorld?.Id == world.Id);
                    report.AppendLine(FormattableString.Invariant($"{group}|{world.ChannelId}|{online}|{world.AccountLimit}"));
                }
                File.WriteAllText(temp, report.ToString());
                if (File.Exists(target)) File.Replace(temp, target, null);
                else File.Move(temp, target);
            }
            catch (Exception)
            {
                Console.Error.WriteLine("Management status sample unavailable.");
            }
            finally
            {
                Interlocked.Exchange(ref _publishing, 0);
                try { if (temp != null) File.Delete(temp); } catch (Exception) { }
            }
        }

        private static void StopInfrastructure()
        {
            _statusTimer?.Dispose();
            MasterCommunicationCallbackMirror.Instance.Stop();
            StopLauncherAuthBridge();
        }

        private static void StopLauncherAuthBridge()
        {
            _launcherAuthBridge?.Dispose();
            _launcherAuthBridge = null;
        }

        private static void OnClientConnected(object sender, ServiceClientEventArgs e)
        {
            if (e.Client.ClientId == 1)
            {
                Console.WriteLine("[CONNECT] World Server successfully connected");
            }

            if (e.Client.ClientId == 2)
            {
                Console.WriteLine("[CONNECT] Login Server successfully connected");
            }
        }

        private static void OnClientDisconnected(object sender, ServiceClientEventArgs e)
        {
            Logger.Info($"ClientID: {e.Client.ClientId} disconnected");
        }
    }
}

using NosGm.Core;
using NosGm.Core.Networking.Modern;
using System.Net;
using NosGm.Domain;
using NosGm.GameObject.Networking;
using NosGm.GameObject.NosGm.Thread.System;
using System;
using System.Collections.Generic;
using System.Linq;
using NosGm.LogServer.MongoDB;
using NosGm.Configuration;

namespace NosGm.GameObject
{
    public class NetworkManager<EncryptorT> : SessionManager where EncryptorT : CryptographyBase
    {
        #region Instantiation

        public NetworkManager(string ipAddress, int port, Type packetHandler, Type fallbackEncryptor,
            bool isWorldServer) : this(ipAddress, port, packetHandler, fallbackEncryptor, isWorldServer, null) { }

        // Resolve once before Master authentication. A port retry must keep the same transport.
        public static Func<int, NetworkManager<EncryptorT>> ConfigureWorldListener(
            string transport, string ipAddress, Type packetHandler, int sessionLimit)
        {
            if (typeof(EncryptorT) != typeof(WorldCryptography) || packetHandler == null)
                throw new ArgumentException("A World encryptor and handler are required.");
            if (string.IsNullOrEmpty(transport))
                return port => new NetworkManager<EncryptorT>(ipAddress, port, packetHandler, typeof(LoginCryptography), true);
            if (transport != "modern-loopback")
                throw new ArgumentException("Set NOSGM_LAB_WORLD_TRANSPORT to modern-loopback or unset it for SCS.");
            if (ipAddress != "127.0.0.1")
                throw new ArgumentException("Local TCP requires 127.0.0.1.", nameof(ipAddress));
            ValidateLoopbackLimit(sessionLimit);
            return port => StartLoopbackWorld(port, packetHandler, sessionLimit);
        }

        private static void ValidateLoopbackLimit(int sessionLimit)
        {
            if (sessionLimit < 1 || sessionLimit > 128)
                throw new ArgumentOutOfRangeException(nameof(sessionLimit), "Expected 1 to 128 local connections.");
        }

        public static NetworkManager<EncryptorT> StartLoopbackWorld(int port, Type packetHandler) =>
            StartLoopbackWorld(port, packetHandler, 128);

        public static NetworkManager<EncryptorT> StartLoopbackWorld(int port, Type packetHandler, int sessionLimit)
        {
            ValidateLoopbackLimit(sessionLimit);
            if (typeof(EncryptorT) != typeof(WorldCryptography) || port < 1 || port > 65535 || packetHandler == null)
                throw new ArgumentException("A World encryptor, handler and valid local port are required.");
            return new NetworkManager<EncryptorT>("127.0.0.1", port, packetHandler, null, true, sessionLimit);
        }

        private NetworkManager(string ipAddress, int port, Type packetHandler, Type fallbackEncryptor,
            bool isWorldServer, int? modernLimit) : base(packetHandler, isWorldServer)
        {
            _listeningPort = port;
            _encryptor = (EncryptorT)Activator.CreateInstance(typeof(EncryptorT));

            if (fallbackEncryptor != null)
                _fallbackEncryptor = (CryptographyBase)Activator.CreateInstance(fallbackEncryptor);

            if (modernLimit.HasValue)
            {
                _modern = new ModernTcpServer(new IPEndPoint(IPAddress.Loopback, port), true,
                    modernLimit.Value, 1024, 1024 * 1024, TimeSpan.FromSeconds(10),
                    connection => new WorldNetworkClient(connection, AddSession, RemoveSession));
                return;
            }

            _stopLegacy = LegacyScsListener.Start<EncryptorT>(ipAddress, port, AddSession, RemoveSession);

            if (!isWorldServer)
            {
                Console.ForegroundColor = ConsoleColor.Blue;
                if (ClientRegionMap.TryResolveLoginPort(port, out byte regionType, out string culture))
                {
                    Console.WriteLine(
                        $"[{DateTime.Now}][INFO] Login listener started | Port={port} RegionType={regionType} Culture={culture}");
                }
                else
                {
                    Console.WriteLine($"[{DateTime.Now}][WARN] Login listener started on unsupported Port={port}");
                }

                Console.ForegroundColor = ConsoleColor.Green;
            }

            if (port == 5100 || isWorldServer)
            {
                if (port == 5100) Console.Title += " | Glacernon";
                Console.ForegroundColor = ConsoleColor.Blue;
                PlayerCountThread.PlayerCount = 0;
                Console.Title = $"NosGm - World Server [Channel {ServerManager.Instance.ChannelId} | Players online: {PlayerCountThread.PlayerCount}]";
                Console.WriteLine($"[{DateTime.Now}][INFO] World Server started successfully");
            }
        }

        #endregion

        #region Properties

        private IDictionary<string, DateTime> ConnectionLog =>
            _connectionLog ?? (_connectionLog = new Dictionary<string, DateTime>());

        #endregion

        #region Members

        private readonly EncryptorT _encryptor;

        private readonly CryptographyBase _fallbackEncryptor;

        private readonly int _listeningPort;

        private readonly ModernTcpServer _modern;
        private readonly Action _stopLegacy;

        private IDictionary<string, DateTime> _connectionLog;

        #endregion

        #region Methods

        // Master registration must use the port that actually bound after any retries.
        public int RegisterWorldOrStop(Func<int, int?> register)
        {
            if (!IsWorldServer) throw new InvalidOperationException("Expected a World listener.");
            try
            {
                int? channel = register(_listeningPort);
                if (!channel.HasValue || channel.Value <= 0)
                    throw new InvalidOperationException("Master refused World registration.");
                return channel.Value;
            }
            catch
            {
                StopServer();
                throw;
            }
        }

        public override void StopServer()
        {
            if (_modern != null)
            {
                _modern.StopAsync().GetAwaiter().GetResult();
                return;
            }
            _stopLegacy();
        }

        protected override ClientSession IntializeNewSession(INetworkClient client)
        {
            if (!CheckGeneralLog(client))
            {
                client.Initialize(_fallbackEncryptor);
                client.SendPacket($"failc {LoginFailType.CantConnect}");
                Logger.Info($"{client.ClientId} has been removed. Reason: LoginFail | Cant connect");
                client.Disconnect();
                return null;
            }

            var session = new ClientSession(client, _listeningPort);
            session.Initialize(_encryptor, _packetHandler, IsWorldServer);

            return session;
        }

        private bool CheckGeneralLog(INetworkClient client)
        {
            if (!client.IpAddress.Contains("127.0.0.1") /*&& ServerManager.Instance.ChannelId != 51*/)
            {
                if (ConnectionLog.Count > 0)
                {
                    foreach (KeyValuePair<string, DateTime> item in ConnectionLog.Where(cl => cl.Key.Contains(client.IpAddress.Split(':')[1]) && (DateTime.UtcNow - cl.Value).TotalSeconds > 2).ToList())
                    {
                        ConnectionLog.Remove(item.Key);
                    }
                }

                if (ConnectionLog.Any(c => c.Key.Contains(client.IpAddress.Split(':')[1])))
                {
                    return false;
                }

                ConnectionLog.Add(client.IpAddress, DateTime.UtcNow);
                return true;
            }

            return true;
        }

        #endregion
    }
}

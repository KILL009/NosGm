using System;
using NosGm.Core.Networking.Communication.Scs.Communication.EndPoints.Tcp;
using NosGm.Core.Networking.Communication.Scs.Server;

namespace NosGm.Core
{
    // Framework only. Keep SCS event types and wire protocol out of GameObject.
    public static class LegacyScsListener
    {
        public static Action Start<T>(string ipAddress, int port,
            Action<INetworkClient> attach, Action<INetworkClient> detach) where T : CryptographyBase
        {
            if (attach == null) throw new ArgumentNullException(nameof(attach));
            if (detach == null) throw new ArgumentNullException(nameof(detach));

            var server = ScsServerFactory.CreateServer(new ScsTcpEndPoint(ipAddress, port));
            void Connected(object sender, ServerClientEventArgs e) => attach((INetworkClient)e.Client);
            void Disconnected(object sender, ServerClientEventArgs e) => detach((INetworkClient)e.Client);

            server.WireProtocolFactory = new WireProtocolFactory<T>();
            server.ClientConnected += Connected;
            server.ClientDisconnected += Disconnected;
            server.Start();

            return () =>
            {
                // Stop first so active clients still reach the original teardown.
                try { server.Stop(); }
                finally
                {
                    server.ClientConnected -= Connected;
                    server.ClientDisconnected -= Disconnected;
                }
            };
        }
    }
}

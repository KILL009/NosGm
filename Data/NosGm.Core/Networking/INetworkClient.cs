using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace NosGm.Core
{
    // The receive queue takes ownership of the array. Transports may not reuse it.
    public sealed class NetworkFrameEventArgs : EventArgs
    {
        public NetworkFrameEventArgs(byte[] data, DateTime receivedTimestamp)
        {
            Data = data ?? throw new ArgumentNullException(nameof(data));
            ReceivedTimestamp = receivedTimestamp;
        }

        public byte[] Data { get; }
        public DateTime ReceivedTimestamp { get; }
    }

    public interface INetworkClient
    {
        #region Events

        event EventHandler<NetworkFrameEventArgs> FrameReceived;

        #endregion

        #region Properties

        long ClientId { get; set; }

        string IpAddress { get; }

        bool IsConnected { get; }

        bool IsDisposing { get; set; }

        #endregion

        #region Methods

        Task ClearLowPriorityQueueAsync();

        void Disconnect();

        void Initialize(CryptographyBase encryptor);

        void SendPacket(string packet, byte priority = 10);

        void SendPacketFormat(string packet, params object[] param);

        void SendPackets(IEnumerable<string> packets, byte priority = 10);

        void SetClientSession(object clientSession);

        #endregion
    }
}
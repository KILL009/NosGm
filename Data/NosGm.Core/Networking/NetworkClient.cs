using NosGm.Core.Diagnostics;
using NosGm.Core.Networking.Communication.Scs.Communication;
using NosGm.Core.Networking.Communication.Scs.Communication.Channels;
using NosGm.Core.Networking.Communication.Scs.Communication.Messages;
using NosGm.Core.Networking.Communication.Scs.Server;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace NosGm.Core
{
    public class NetworkClient : ScsServerClient, INetworkClient
    {
        #region Instantiation

        public NetworkClient(ICommunicationChannel communicationChannel) : base(communicationChannel)
        {
            MessageReceived += RecordReceivedMessage;
            MessageSent += RecordSentMessage;
        }

        #endregion

        #region Members

        private const int MaximumInitialCustomParameterBytes = InitialWorldFrameBuffer.MaximumInitialCustomParameterBytes;

        [ThreadStatic]
        private static ScsRawDataMessage _movementRawMessage;

        private CryptographyBase _encryptor;
        private object _session;
        private readonly InitialWorldFrameBuffer _initialWorldFrame = new InitialWorldFrameBuffer();

        #endregion

        #region Properties

        public event EventHandler<NetworkFrameEventArgs> FrameReceived;

        public string IpAddress => RemoteEndPoint.ToString();

        public bool IsConnected => CommunicationState == CommunicationStates.Connected;

        public bool IsDisposing { get; set; }

        #endregion

        #region Methods

        public void Initialize(CryptographyBase encryptor)
        {
            _encryptor = encryptor;
        }

        public void SendPacket(string packet, byte priority = 10)
        {
            if (!IsDisposing && packet != null && packet != "")
            {
                bool isMovement = packet.StartsWith("mv ", StringComparison.Ordinal);
                if (!isMovement)
                {
                    packet = OutboundPacketRules.NormalizeOfficialPacketLayout(packet);
                }
                priority = OutboundPacketRules.NormalizePacketPriority(isMovement, priority);
                byte[] encryptedPacket = _encryptor.Encrypt(packet);

                if (isMovement)
                {
                    ScsRawDataMessage movementMessage = _movementRawMessage ??
                        (_movementRawMessage = new ScsRawDataMessage());
                    movementMessage.MessageData = encryptedPacket;
                    SendMessage(movementMessage, priority);
                    return;
                }

                SendMessage(new ScsRawDataMessage(encryptedPacket), priority);
            }
        }

        public async Task SendPacketAsync(string packet, byte priority = 10)
        {
            bool isMovement = packet != null && packet.StartsWith("mv ", StringComparison.Ordinal);
            if (!isMovement)
            {
                packet = OutboundPacketRules.NormalizeOfficialPacketLayout(packet);
            }
            priority = OutboundPacketRules.NormalizePacketPriority(isMovement, priority);
            ScsRawDataMessage rawDataMessage = new ScsRawDataMessage(_encryptor.Encrypt(packet));
            await SendMessageAsync(rawDataMessage, priority).ConfigureAwait(false);
        }

        public void SendPacketFormat(string packet, params object[] param)
        {
            SendPacket(string.Format(packet, param));
        }

        public void SendPackets(IEnumerable<string> packets, byte priority = 10)
        {
            foreach (var packet in packets) SendPacket(packet, priority);
        }

        public async Task SendPacketsAsync(IEnumerable<string> packets, byte priority = 10)
        {
            foreach (string packet in packets)
            {
                await SendPacketAsync(packet, priority);
            }
        }

        public void SetClientSession(object clientSession)
        {
            _session = clientSession;
        }

        /// <summary>
        /// The current Steam/Gameforge client may coalesce the initial World custom
        /// parameter and the first encrypted packets in one transport message. Split
        /// at the protocol terminator and raise both logical messages in order so the
        /// session parser cannot discard the encrypted tail.
        /// </summary>
        protected override IEnumerable<IScsMessage> TransformReceivedMessages(IScsMessage message)
        {
            if (!(message is ScsRawDataMessage rawMessage) ||
                _encryptor?.HasCustomParameter != true ||
                rawMessage.MessageData == null)
            {
                yield return message;
                yield break;
            }

            InitialWorldFrameResult result = _initialWorldFrame.Append(rawMessage.MessageData);

            switch (result.Status)
            {
                case InitialWorldFrameStatus.PassThrough:
                    yield return message;
                    yield break;
                case InitialWorldFrameStatus.Rejected:
                    Logger.Warn(
                        $"[WORLD_HANDSHAKE] Stage=REJECTED Code=INITIAL_FRAME_TOO_LARGE ClientId={ClientId} " +
                        $"LimitBytes={MaximumInitialCustomParameterBytes} Fragments={result.Fragments}");
                    Disconnect();
                    yield break;
                case InitialWorldFrameStatus.Buffered:
                    Logger.Info(
                        $"[WORLD_HANDSHAKE] Stage=INITIAL_FRAME_BUFFERED ClientId={ClientId} " +
                        $"PendingBytes={result.PendingBytes} Fragments={result.Fragments}");
                    yield break;
            }

            Logger.Info(
                $"[WORLD_HANDSHAKE] Stage=INITIAL_FRAME_SPLIT ClientId={ClientId} " +
                $"CustomBytes={result.Frame.Length} TailBytes={result.Remainder.Length} " +
                $"Fragments={result.Fragments}");
            yield return new ScsRawDataMessage(result.Frame);
            if (result.Remainder.Length > 0)
            {
                yield return new ScsRawDataMessage(result.Remainder);
            }
        }

        // Keep the legacy reflection regression entry point; the modern and
        // legacy transports now call the same splitter.
        private static bool TrySplitInitialCustomParameterFrame(
            byte[] data, out byte[] customParameterFrame, out byte[] remainder) =>
            InitialWorldFrameBuffer.TrySplit(data, out customParameterFrame, out remainder);

        private void RecordReceivedMessage(object sender, MessageEventArgs eventArgs)
        {
            if (eventArgs?.Message is ScsRawDataMessage rawMessage)
            {
                if (rawMessage.MessageData != null)
                    FrameReceived?.Invoke(this, new NetworkFrameEventArgs(rawMessage.MessageData, eventArgs.ReceivedTimestamp));
                ServerPerformanceMonitor.Instance.RecordReceived(rawMessage.MessageData?.Length ?? 0);
            }
        }

        private static void RecordSentMessage(object sender, MessageEventArgs eventArgs)
        {
            if (eventArgs?.Message is ScsRawDataMessage rawMessage)
            {
                ServerPerformanceMonitor.Instance.RecordSent(rawMessage.MessageData?.Length ?? 0);
            }
        }

        #endregion
    }

    internal static class OutboundPacketRules
    {
        private static readonly HashSet<string> ModernFourArgumentWopenTypes =
            new HashSet<string>(StringComparer.Ordinal)
            {
                "8",
                "9",
                "27",
                "93"
            };

        /// <summary>
        /// Keeps high-priority capacity available for critical World state while
        /// movement fan-out is under pressure. Movement is transient visual state,
        /// so packets using the normal priority are routed through the existing
        /// low-priority queue. Explicit non-default priorities remain untouched.
        /// </summary>
        internal static byte NormalizePacketPriority(bool isMovement, byte priority)
        {
            return priority == 10 && isMovement
                ? (byte)5
                : priority;
        }

        /// <summary>
        /// Normalizes the current official layout for the window packets observed in
        /// the live client captures. Older handlers still emit two or three payload
        /// values for these window types, while the current client emits four.
        /// Unknown and payload-bearing window types are deliberately left untouched.
        /// </summary>
        internal static string NormalizeOfficialPacketLayout(string packet)
        {
            if (string.IsNullOrWhiteSpace(packet) ||
                !packet.StartsWith("wopen ", StringComparison.Ordinal))
            {
                return packet;
            }

            string[] fields = packet.Split(
                new[] { ' ' },
                StringSplitOptions.RemoveEmptyEntries);

            if (fields.Length < 2 ||
                fields.Length >= 5 ||
                !ModernFourArgumentWopenTypes.Contains(fields[1]))
            {
                return packet;
            }

            switch (fields.Length)
            {
                case 2:
                    return $"wopen {fields[1]} 0 0 0";
                case 3:
                    return $"wopen {fields[1]} {fields[2]} 0 0";
                case 4:
                    return $"wopen {fields[1]} {fields[2]} {fields[3]} 0";
                default:
                    return packet;
            }
        }
    }
}

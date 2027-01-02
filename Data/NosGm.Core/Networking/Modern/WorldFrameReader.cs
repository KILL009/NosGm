using System;

namespace NosGm.Core.Networking.Modern
{
    // Shared by both session hosts. No account authentication or dispatch here.
    internal sealed class WorldFrameReader
    {
        internal const int Limit = 4096;
        private readonly byte[] _pending = new byte[Limit];
        private int _count;
        private byte _terminator;

        internal bool Start(byte[] parameter, WorldCryptography crypto, out ushort initialId, out int sessionId)
        {
            initialId = 0;
            sessionId = 0;
            string[] parts = crypto.DecryptCustomParameter(parameter).Split(' ');
            if (parts.Length < 2 || !ushort.TryParse(parts[0], out initialId) ||
                !int.TryParse(parts[1].Split('\\')[0], out sessionId) || sessionId <= 0) return false;
            _terminator = WorldCryptography.GetInboundFrameTerminator(sessionId);
            return true;
        }

        internal bool Append(byte next, out byte[] frame)
        {
            frame = null;
            _pending[_count++] = next;
            if (next != _terminator) return _count < Limit;
            frame = new byte[_count];
            Buffer.BlockCopy(_pending, 0, frame, 0, _count);
            _count = 0;
            return true;
        }

        internal void Clear()
        {
            Array.Clear(_pending, 0, _pending.Length);
            _count = 0;
            _terminator = 0;
        }
    }
}

using System;

namespace NosGm.Core
{
    /// <summary>
    /// Shared World packet ordering. The ordered session owns the initial value
    /// and calls this once for each complete packet (including ignored packets).
    /// A malformed, replayed or skipped identifier never advances the sequence.
    /// </summary>
    public static class WorldPacketSequence
    {
        public static bool TryAdvance(ref int lastPacketId, string rawPacketId,
            out int packetId, out int expectedPacketId)
        {
            packetId = 0;
            expectedPacketId = lastPacketId >= ushort.MaxValue ? 0 : lastPacketId + 1;
            if (!ushort.TryParse(rawPacketId, out ushort parsedPacketId))
                return false;
            packetId = parsedPacketId;
            if (packetId != expectedPacketId)
                return false;
            lastPacketId = packetId;
            return true;
        }
    }
}

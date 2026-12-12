using System;
using System.Collections.Generic;
using System.Linq;

namespace NosGm.Master.Server
{
    // Pure packet formatting seam shared by Master and the offline TestKit.
    // Authentication, database access and live occupancy remain in Master.
    internal static class WorldChannelList
    {
        private const int NsTeSTPadding = 56;

        internal static string Build<T>(IEnumerable<T> worlds,
            Func<T, int> channelId, Func<T, string> group, Func<T, string> host,
            Func<T, int> port, Func<T, int> accountLimit, Func<T, int> connectedAccounts,
            Func<byte> characterCount, string username, byte regionType, int sessionId,
            out byte worldCount, out int visibleCount)
        {
            var visibleWorlds = worlds.Where(w => channelId(w) != 51)
                .OrderBy(group).ThenBy(channelId).ToList();
            worldCount = 0;
            visibleCount = visibleWorlds.Count;
            if (visibleCount == 0) return null;

            var lastGroup = "";
            var international = "-99 0 -99 0 -99 0 -99 0 ";
            switch (characterCount())
            {
                case 1: international = "1 1 -99 0 -99 0 -99 0 "; break;
                case 2: international = "1 1 -99 1 -99 0 -99 0 "; break;
                case 3: international = "1 1 -99 1 -99 1 -99 0 "; break;
                case 4: international = "1 1 -99 1 -99 1 -99 1 "; break;
            }

            var otherServers = string.Concat(Enumerable.Repeat("-99 0 ", NsTeSTPadding));
            var channelPacket = $"NsTeST {regionType} {username} {international}{otherServers}{sessionId} ";
            foreach (var world in visibleWorlds)
            {
                var worldGroup = group(world);
                if (lastGroup != worldGroup) worldCount++;
                lastGroup = worldGroup;
                var channelcolor = (int)Math.Round((double)connectedAccounts(world) / accountLimit(world) * 20) + 1;
                channelPacket += $"{host(world)}:{port(world)}:{channelcolor}:{worldCount}.{channelId(world)}.{worldGroup} ";
            }
            channelPacket += "-1:-1:-1:10000.10000.1";
            return channelPacket;
        }
    }
}

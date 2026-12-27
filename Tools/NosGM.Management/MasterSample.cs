namespace NosGM.Management;

internal sealed record ChannelSample(string Group, int Channel, int Online, int Capacity);
internal sealed record MasterSample(DateTime Utc, long WorkingBytes, List<ChannelSample> Channels)
{
    internal static MasterSample Load(string directory, DateTime now)
    {
        if (string.IsNullOrWhiteSpace(directory)) return null;
        try
        {
            using var file = new FileStream(Path.Combine(directory, "master.status"), FileMode.Open,
                FileAccess.Read, FileShare.Read | FileShare.Delete);
            if (file.Length > 65536) return null;
            using var input = new StreamReader(file);
            var header = input.ReadLine()?.Split('|');
            if (header?.Length != 3 || header[0] != "v1" || !long.TryParse(header[1], out long ticks) ||
                ticks < now.AddSeconds(-30).Ticks || ticks > now.Ticks ||
                !long.TryParse(header[2], out long bytes) || bytes < 0) return null;
            var channels = new List<ChannelSample>();
            while (input.ReadLine() is string line)
            {
                var row = line.Split('|');
                if (channels.Count >= 128 || row.Length != 4 || row[0].Length > 512 ||
                    !int.TryParse(row[1], out int id) || id < 0 ||
                    !int.TryParse(row[2], out int online) || online < 0 ||
                    !int.TryParse(row[3], out int limit) || limit < 0) return null;
                string group = System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(row[0]));
                if (channels.Any(c => c.Group == group && c.Channel == id)) return null;
                channels.Add(new ChannelSample(group, id, online, limit));
            }
            return new MasterSample(new DateTime(ticks, DateTimeKind.Utc), bytes, channels);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or FormatException or ArgumentException)
        {
            return null;
        }
    }
}

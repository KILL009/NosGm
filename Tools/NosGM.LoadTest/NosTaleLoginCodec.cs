using System.Globalization;
using System.Security.Cryptography;

namespace NosGM.LoadTest;

internal sealed record LoadAccount(string Username, string Password, byte Slot = 0);

internal static class LoadAccountReader
{
    public static IReadOnlyList<LoadAccount> Read(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        var accounts = new List<LoadAccount>();
        foreach (string rawLine in File.ReadLines(path))
        {
            string line = rawLine.Trim();
            if (line.Length == 0 || line[0] == '#')
            {
                continue;
            }

            string[] fields = line.Split(',', 3, StringSplitOptions.TrimEntries);
            if (fields.Length is < 2 or > 3)
            {
                throw new FormatException(
                    $"Invalid account row '{line}'. Expected username,password[,slot].");
            }

            if (string.Equals(fields[0], "username", StringComparison.OrdinalIgnoreCase) &&
                string.Equals(fields[1], "password", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (string.IsNullOrWhiteSpace(fields[0]) || string.IsNullOrEmpty(fields[1]))
            {
                throw new FormatException("Load-test accounts cannot have an empty username or password.");
            }

            byte slot = 0;
            if (fields.Length == 3 &&
                (!byte.TryParse(fields[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out slot) || slot > 3))
            {
                throw new FormatException(
                    $"Invalid character slot '{fields[2]}' for account '{fields[0]}'. Expected 0..3.");
            }

            accounts.Add(new LoadAccount(fields[0], fields[1], slot));
        }

        if (accounts.Count == 0)
        {
            throw new InvalidOperationException("The account CSV does not contain any accounts.");
        }

        if (accounts.Select(account => account.Username)
            .Distinct(StringComparer.Ordinal)
            .Count() != accounts.Count)
        {
            throw new InvalidOperationException("Every load-test account username must be unique.");
        }

        return accounts;
    }
}

internal static partial class NosTaleLoginCodec
{
    public static string BuildLegacyPacket(
        LoadTestOptions options,
        LoadAccount account,
        int clientIndex)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(account);

        return options.LoginPacketTemplate
            .Replace("{index}", clientIndex.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("{username}", account.Username, StringComparison.Ordinal)
            .Replace("{password}", account.Password, StringComparison.Ordinal)
            .Replace("{gameforgeId}", options.GameforgeId, StringComparison.Ordinal)
            .Replace("{clientDataOld}", options.ClientDataOld, StringComparison.Ordinal)
            .Replace("{region}", options.Region.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("{clientData}", options.ClientData, StringComparison.Ordinal)
            .Replace("{clientVersion}", options.ClientVersion, StringComparison.Ordinal);
    }

    public static string BuildModernPacket(
        LoadTestOptions options,
        ModernLoginTicket ticket,
        Guid installationId)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(ticket);
        if (installationId == Guid.Empty)
        {
            throw new ArgumentException("Modern Login requires a non-empty InstallationId.", nameof(installationId));
        }

        string randomHex = CreateRandomHex(4);
        return string.Concat(
            options.ModernLoginHeader,
            " ",
            ticket.AuthorizationCode,
            "  ",
            installationId.ToString("D"),
            " ",
            randomHex,
            " ",
            options.Region.ToString(CultureInfo.InvariantCulture),
            "\v",
            options.ClientVersion,
            " 0 ",
            options.GameforgeClientMd5.ToUpperInvariant());
    }

    public static void RunSelfTest()
    {
        const string response =
            "NsTeST  5 load001 2 -99 0 -99 0 -99 0 -99 0 -99 0 424242 127.0.0.1:1337:1:1.1.Sumeria -1:-1:-1:10000.10000.1";
        if (!TryParseWorldTicket(response, out int sessionId, out string? host, out int port) ||
            sessionId != 424242 ||
            !string.Equals(host, "127.0.0.1", StringComparison.Ordinal) ||
            port != 1337)
        {
            throw new InvalidOperationException("Login -> World ticket parser self-test failed.");
        }

        var options = new LoadTestOptions
        {
            LoginMode = LoginMode.Modern,
            Region = 5,
            ClientVersion = "0.9.3.3256",
            ModernLoginHeader = "NoS0577",
            GameforgeClientMd5 = "0123456789ABCDEF0123456789ABCDEF"
        };
        var ticket = new ModernLoginTicket(
            "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee",
            "load001",
            120);
        Guid installationId = Guid.Parse("11111111-2222-3333-4444-555555555555");
        string modernPacket = BuildModernPacket(options, ticket, installationId);
        string expectedPrefix =
            "NoS0577 aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee  11111111-2222-3333-4444-555555555555 ";
        if (!modernPacket.StartsWith(expectedPrefix, StringComparison.Ordinal) ||
            !modernPacket.Contains(" 5\v0.9.3.3256 0 0123456789ABCDEF0123456789ABCDEF", StringComparison.Ordinal) ||
            modernPacket.Contains("load001", StringComparison.Ordinal) ||
            modernPacket.Contains("password", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Modern NoS0577 packet builder self-test failed.");
        }

        string[] modernTail = modernPacket[(expectedPrefix.Length)..]
            .Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (modernTail.Length != 4 || modernTail[0].Length != 8 || !IsHex(modernTail[0]))
        {
            throw new InvalidOperationException("Modern NoS0577 random-hex field self-test failed.");
        }
    }

    private static string CreateRandomHex(int byteCount)
    {
        byte[] bytes = new byte[byteCount];
        RandomNumberGenerator.Fill(bytes);
        return Convert.ToHexString(bytes);
    }

    private static bool IsHex(string value)
    {
        foreach (char character in value)
        {
            bool isHex = character is >= '0' and <= '9' or >= 'A' and <= 'F';
            if (!isHex)
            {
                return false;
            }
        }

        return value.Length > 0;
    }
}

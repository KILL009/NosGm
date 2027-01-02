#nullable enable
using System.Globalization;
using System.Text;
using System.Security.Cryptography;

namespace NosGM.LoadTest;

// Shared verbatim by the load client and isolated TCP Login probes.
internal static partial class NosTaleLoginCodec
{
    private const byte LoginXorKey = 195;
    private const int LoginOffset = 15;
    private const byte ServerPacketTerminator = 25;

    public static string BuildModernRequest(string header, string code, Guid installationId,
        string region, string version, string clientMd5)
    {
        if (installationId == Guid.Empty)
            throw new ArgumentException("Modern Login requires a non-empty InstallationId.", nameof(installationId));

        string randomHex = Convert.ToHexString(RandomNumberGenerator.GetBytes(4));
        return $"{header} {code}  {installationId:D} {randomHex} {region}\v{version} 0 {clientMd5.ToUpperInvariant()}";
    }

    public static byte[] EncodeClientPacket(string packet)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packet);

        byte[] clear = Encoding.ASCII.GetBytes(packet);
        var encrypted = new byte[clear.Length];
        for (int index = 0; index < clear.Length; index++)
        {
            int transformed = (clear[index] ^ LoginXorKey) + LoginOffset;
            encrypted[index] = unchecked((byte)transformed);
        }

        return encrypted;
    }

    public static string DecodeServerPacket(ReadOnlySpan<byte> encrypted)
    {
        if (encrypted.Length == 0)
        {
            return string.Empty;
        }

        var builder = new StringBuilder(encrypted.Length);
        foreach (byte value in encrypted)
        {
            if (value == ServerPacketTerminator)
            {
                break;
            }

            builder.Append((char)unchecked((byte)(value - LoginOffset)));
        }

        return builder.ToString();
    }

    public static bool LooksAccepted(string response) =>
        !string.IsNullOrWhiteSpace(response) &&
        !response.StartsWith("failc", StringComparison.OrdinalIgnoreCase) &&
        (response.Contains("NsTeST", StringComparison.OrdinalIgnoreCase) ||
         response.Contains(':'));

    public static bool TryParseWorldTicket(
        string response,
        out int sessionId,
        out string? advertisedHost,
        out int advertisedPort)
    {
        sessionId = 0;
        advertisedHost = null;
        advertisedPort = 0;
        if (string.IsNullOrWhiteSpace(response))
        {
            return false;
        }

        string[] tokens = response.Split(
            (char[]?)null,
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        int nsTestIndex = Array.FindIndex(
            tokens,
            token => string.Equals(token, "NsTeST", StringComparison.OrdinalIgnoreCase));
        if (nsTestIndex < 0)
        {
            return false;
        }

        for (int index = nsTestIndex + 2; index < tokens.Length; index++)
        {
            if (!TryParseAdvertisedEndpoint(tokens[index], out string? host, out int port))
            {
                continue;
            }

            if (index <= nsTestIndex + 1 ||
                !int.TryParse(tokens[index - 1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsedSessionId) ||
                parsedSessionId <= 0)
            {
                return false;
            }

            sessionId = parsedSessionId;
            advertisedHost = host;
            advertisedPort = port;
            return true;
        }

        return false;
    }

    private static bool TryParseAdvertisedEndpoint(string token, out string? host, out int port)
    {
        host = null;
        port = 0;
        if (string.IsNullOrWhiteSpace(token) || token.StartsWith("-1:", StringComparison.Ordinal))
        {
            return false;
        }

        string[] parts = token.Split(':');
        if (parts.Length < 4 || string.IsNullOrWhiteSpace(parts[0]) ||
            !int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out port) ||
            port is < 1 or > 65535)
        {
            port = 0;
            return false;
        }

        host = parts[0];
        return true;
    }
}

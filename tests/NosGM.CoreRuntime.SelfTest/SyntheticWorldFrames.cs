using System;
using System.Collections.Generic;
using System.Linq;
using NosGm.Core;

internal static class SyntheticWorldFrames
{
    // Test fixtures only: build synthetic numeric parameters using the existing
    // DecryptCustomParameter nibble mapping, not any captured client identity.
    internal static byte[] ParameterFrame(string value)
    {
        int Symbol(char c) => c == ' ' ? 1 : c - '0' + 4;
        if (value.Length % 2 != 0) value += " ";
        var bytes = new List<byte> { 0x41 };
        for (int i = 0; i < value.Length; i += 2)
            bytes.Add((byte)((Symbol(value[i]) << 4) + Symbol(value[i + 1]) + 0x0F));
        bytes.Add(0x0E);
        return bytes.ToArray();
    }

    internal static byte[] PacketFrame(string value, int sessionId)
    {
        // Use the production outbound compressor for a synthetic ASCII body,
        // then apply the inverse of the documented inbound byte transform.
        byte offset = unchecked((byte)((sessionId & 255) + 64));
        // Decrypt2's literal-block branch accepts lengths through 0x7A.
        // Keep large synthetic frames within that existing decoder boundary.
        var crypto = new WorldCryptography();
        var compressed = new List<byte>();
        foreach (char[] block in value.Chunk(0x7A))
        {
            byte[] encoded = crypto.Encrypt(new string(block));
            compressed.AddRange(encoded[..^1]);
        }
        compressed.Add(0xFF);
        byte[] bytes = compressed.ToArray();
        for (int i = 0; i < bytes.Length; i++)
            bytes[i] = ((sessionId >> 6) & 3) switch
            {
                0 => unchecked((byte)(bytes[i] + offset)),
                1 => unchecked((byte)(bytes[i] - offset)),
                2 => unchecked((byte)((bytes[i] ^ 195) + offset)),
                _ => unchecked((byte)((bytes[i] ^ 195) - offset))
            };
        if (new WorldCryptography().Decrypt(bytes, sessionId) != value)
            throw new InvalidOperationException("Synthetic fixture does not match the real decoder.");
        return bytes;
    }

}

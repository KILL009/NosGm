using System;
using System.Threading;

namespace NosGm.Core
{
    public enum InitialWorldFrameStatus
    {
        Buffered,
        Split,
        PassThrough,
        Rejected
    }

    public readonly struct InitialWorldFrameResult
    {
        internal InitialWorldFrameResult(InitialWorldFrameStatus status, int fragments,
            int pendingBytes, byte[] frame = null, byte[] remainder = null)
        {
            Status = status;
            Fragments = fragments;
            PendingBytes = pendingBytes;
            Frame = frame;
            Remainder = remainder;
        }

        public InitialWorldFrameStatus Status { get; }
        public int Fragments { get; }
        public int PendingBytes { get; }
        public byte[] Frame { get; }
        public byte[] Remainder { get; }
    }

    /// <summary>
    /// Per-connection initial World custom-parameter boundary. Call only for
    /// the ordered raw input of a World connection, after transport rate checks.
    /// The legacy 4096-byte cap and terminator search are unchanged. No SCS,
    /// network scheduling or session authentication belongs in this buffer.
    /// </summary>
    public sealed class InitialWorldFrameBuffer
    {
        public const int MaximumInitialCustomParameterBytes = 4096;
        private readonly object _sync = new object();
        private byte[] _pendingInitialCustomParameterBytes = Array.Empty<byte>();
        private int _fragments;
        private int _completed;
        private bool _rejected;

        public InitialWorldFrameResult Append(byte[] data)
        {
            if (data == null) throw new ArgumentNullException(nameof(data));
            // The steady-state path avoids a lock and heap allocation after the handshake.
            if (Volatile.Read(ref _completed) != 0)
                return new InitialWorldFrameResult(InitialWorldFrameStatus.PassThrough, _fragments, 0);
            lock (_sync)
            {
                if (_rejected)
                    return new InitialWorldFrameResult(InitialWorldFrameStatus.Rejected, _fragments, 0);
                if (_completed != 0)
                    return new InitialWorldFrameResult(InitialWorldFrameStatus.PassThrough, _fragments, 0);

                _fragments++;
                int pendingLength = _pendingInitialCustomParameterBytes.Length;
                if (data.Length > MaximumInitialCustomParameterBytes - pendingLength)
                {
                    _pendingInitialCustomParameterBytes = Array.Empty<byte>();
                    _rejected = true;
                    return new InitialWorldFrameResult(InitialWorldFrameStatus.Rejected, _fragments, 0);
                }

                // Empty reads do not change the pending bytes. A rejected connection
                // stays rejected even if another read is already queued.
                if (data.Length == 0)
                    return new InitialWorldFrameResult(InitialWorldFrameStatus.Buffered, _fragments, pendingLength);

                var candidate = new byte[pendingLength + data.Length];
                Buffer.BlockCopy(_pendingInitialCustomParameterBytes, 0, candidate, 0, pendingLength);
                Buffer.BlockCopy(data, 0, candidate, pendingLength, data.Length);

                if (!TrySplit(candidate, out byte[] frame, out byte[] remainder))
                {
                    _pendingInitialCustomParameterBytes = candidate;
                    return new InitialWorldFrameResult(InitialWorldFrameStatus.Buffered, _fragments, candidate.Length);
                }

                _pendingInitialCustomParameterBytes = Array.Empty<byte>();
                Volatile.Write(ref _completed, 1);
                return new InitialWorldFrameResult(InitialWorldFrameStatus.Split, _fragments, 0, frame, remainder);
            }
        }

        internal static bool TrySplit(
            byte[] data,
            out byte[] customParameterFrame,
            out byte[] remainder)
        {
            customParameterFrame = null;
            remainder = null;
            if (data == null || data.Length < 2)
            {
                return false;
            }

            int terminatorIndex = Array.IndexOf(data, (byte)0x0E, 1);
            if (terminatorIndex < 1)
            {
                return false;
            }

            int customLength = terminatorIndex + 1;
            customParameterFrame = new byte[customLength];
            Buffer.BlockCopy(data, 0, customParameterFrame, 0, customLength);

            int remainingLength = data.Length - customLength;
            remainder = new byte[remainingLength];
            if (remainingLength > 0)
            {
                Buffer.BlockCopy(data, customLength, remainder, 0, remainingLength);
            }
            return true;
        }
    }
}

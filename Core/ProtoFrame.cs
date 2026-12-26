using System;
using System.Buffers;
using Google.Protobuf;

namespace GKME.Core;

/// <summary>
/// Serialises one protobuf message into a pooled buffer with its wire framing,
/// so the hot downlink paths do not allocate a payload array and a second
/// framed copy for every frame. The caller owns the rented buffer and must
/// return it to <see cref="ArrayPool{T}.Shared"/> once the send has completed.
/// </summary>
internal static class ProtoFrame
{
    /// <summary>Rents a UDP/WebSocket frame: <c>[1-byte type][protobuf]</c>.</summary>
    public static byte[] RentDatagram(byte type, IMessage message, out int length)
    {
        int payloadSize = message.CalculateSize();
        length = 1 + payloadSize;
        byte[] buffer = ArrayPool<byte>.Shared.Rent(length);
        try
        {
            WriteMessageAtStart(message, buffer, payloadSize);
            if (payloadSize > 0) Array.Copy(buffer, 0, buffer, 1, payloadSize);
            buffer[0] = type;
            return buffer;
        }
        catch
        {
            ArrayPool<byte>.Shared.Return(buffer);
            throw;
        }
    }

    /// <summary>Rents a stream frame: <c>[4-byte big-endian length][1-byte type][protobuf]</c>
    /// where the length counts the type byte plus the payload.</summary>
    public static byte[] RentStream(byte type, IMessage message, out int length)
    {
        int payloadSize = message.CalculateSize();
        int frameLength = 1 + payloadSize;
        length = 4 + frameLength;
        byte[] buffer = ArrayPool<byte>.Shared.Rent(length);
        try
        {
            WriteMessageAtStart(message, buffer, payloadSize);
            if (payloadSize > 0) Array.Copy(buffer, 0, buffer, 5, payloadSize);
            buffer[0] = (byte)(frameLength >> 24);
            buffer[1] = (byte)(frameLength >> 16);
            buffer[2] = (byte)(frameLength >> 8);
            buffer[3] = (byte)frameLength;
            buffer[4] = type;
            return buffer;
        }
        catch
        {
            ArrayPool<byte>.Shared.Return(buffer);
            throw;
        }
    }

    private static void WriteMessageAtStart(IMessage message, byte[] buffer, int size)
    {
        if (size <= 0) return;
        // Google.Protobuf only exposes the flat-array CodedOutputStream
        // constructor without an offset, so write at index 0 and shift the
        // payload right to make room for the wire prefix.
        using var output = new CodedOutputStream(buffer);
        message.WriteTo(output);
    }
}

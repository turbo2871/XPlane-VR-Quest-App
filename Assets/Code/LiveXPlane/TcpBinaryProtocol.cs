using System;
using System.IO;
using System.Net.Sockets;

/// <summary>
/// Binary TCP protocol matching the X-Plane plugin wire format.
/// Each message: [1-byte type][4-byte big-endian payload length][payload bytes]
/// </summary>
internal static class TcpBinaryProtocol
{
    public const int HeaderSize = 5;
    private const int MaxPayloadBytes = 50 * 1024 * 1024; // 50 MB safety limit

    public enum MessageType : byte
    {
        GetCamera = 1,
        CameraResponse = 2,
        UploadImage = 3,
        SendFov = 4,
        FovAck = 5,
        TestGet = 6,
        TestAck = 7,
    }

    public struct Message
    {
        public MessageType Type;
        public byte[] Payload;
    }

    /// <summary>
    /// Returns true if the first byte looks like a known binary message type
    /// rather than an ASCII HTTP verb (G, P, H, D, O).
    /// </summary>
    public static bool LooksLikeBinaryProtocol(byte firstByte)
    {
        return firstByte >= 1 && firstByte <= 7;
    }

    public static bool TryReadMessage(NetworkStream stream, byte[] headerBuf, out Message msg, int timeoutMs = 5000)
    {
        msg = default;
        stream.ReadTimeout = timeoutMs;

        if (!ReadExact(stream, headerBuf, 0, HeaderSize))
            return false;

        msg.Type = (MessageType)headerBuf[0];
        uint payloadLen = DecodeBigEndian32(headerBuf, 1);

        if (payloadLen > MaxPayloadBytes)
            return false;

        if (payloadLen == 0)
        {
            msg.Payload = Array.Empty<byte>();
            return true;
        }

        msg.Payload = new byte[payloadLen];
        return ReadExact(stream, msg.Payload, 0, (int)payloadLen);
    }

    public static bool TryReadMessageWithFirstByte(NetworkStream stream, byte firstByte, byte[] headerBuf, out Message msg, int timeoutMs = 5000)
    {
        msg = default;
        stream.ReadTimeout = timeoutMs;

        // We already read the first byte, read remaining 4 bytes of header.
        if (!ReadExact(stream, headerBuf, 0, 4))
            return false;

        msg.Type = (MessageType)firstByte;
        uint payloadLen = DecodeBigEndian32(headerBuf, 0);

        if (payloadLen > MaxPayloadBytes)
            return false;

        if (payloadLen == 0)
        {
            msg.Payload = Array.Empty<byte>();
            return true;
        }

        msg.Payload = new byte[payloadLen];
        return ReadExact(stream, msg.Payload, 0, (int)payloadLen);
    }

    public static void WriteMessage(NetworkStream stream, MessageType type, byte[] payload)
    {
        int payloadLen = payload?.Length ?? 0;
        byte[] header = new byte[HeaderSize];
        header[0] = (byte)type;
        EncodeBigEndian32(header, 1, (uint)payloadLen);

        stream.Write(header, 0, HeaderSize);
        if (payloadLen > 0)
            stream.Write(payload, 0, payloadLen);
        stream.Flush();
    }

    public static void WriteMessage(NetworkStream stream, MessageType type, string text)
    {
        byte[] payload = string.IsNullOrEmpty(text) ? Array.Empty<byte>() : System.Text.Encoding.UTF8.GetBytes(text);
        WriteMessage(stream, type, payload);
    }

    private static bool ReadExact(NetworkStream stream, byte[] buffer, int offset, int count)
    {
        int totalRead = 0;
        while (totalRead < count)
        {
            int read;
            try
            {
                read = stream.Read(buffer, offset + totalRead, count - totalRead);
            }
            catch (IOException)
            {
                return false;
            }

            if (read <= 0)
                return false;

            totalRead += read;
        }
        return true;
    }

    private static uint DecodeBigEndian32(byte[] buf, int offset)
    {
        return ((uint)buf[offset] << 24) |
               ((uint)buf[offset + 1] << 16) |
               ((uint)buf[offset + 2] << 8) |
               (uint)buf[offset + 3];
    }

    private static void EncodeBigEndian32(byte[] buf, int offset, uint value)
    {
        buf[offset] = (byte)((value >> 24) & 0xFF);
        buf[offset + 1] = (byte)((value >> 16) & 0xFF);
        buf[offset + 2] = (byte)((value >> 8) & 0xFF);
        buf[offset + 3] = (byte)(value & 0xFF);
    }
}

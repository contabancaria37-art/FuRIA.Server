using System.Buffers.Binary;
using System.Text;

namespace FuRIA.Shared.Protocol;

public enum BinaryPacketType : byte
{
    VoiceAudio = 0x01,
    ScreenFrame = 0x02,
    StreamAudio = 0x03
}

public readonly record struct BinaryPacketHeader(
    BinaryPacketType Type,
    string SenderId,
    string ChannelId,
    uint Sequence,
    ushort Width,
    ushort Height);

public static class BinaryPacketCodec
{
    public static byte[] EncodeAudio(
        BinaryPacketType type,
        string senderId,
        string channelId,
        uint sequence,
        ReadOnlySpan<byte> opusPayload)
    {
        if (type != BinaryPacketType.VoiceAudio && type != BinaryPacketType.StreamAudio)
            throw new ArgumentOutOfRangeException(nameof(type));

        int senderByteCount = Encoding.UTF8.GetByteCount(senderId);
        int channelByteCount = Encoding.UTF8.GetByteCount(channelId);
        int totalLen = 1 + 2 + senderByteCount + 2 + channelByteCount + 4 + opusPayload.Length;

        byte[] buffer = new byte[totalLen];
        Span<byte> span = buffer;
        int offset = 0;

        span[offset++] = (byte)type;

        BinaryPrimitives.WriteUInt16LittleEndian(span[offset..], (ushort)senderByteCount);
        offset += 2;
        Encoding.UTF8.GetBytes(senderId, span[offset..(offset + senderByteCount)]);
        offset += senderByteCount;

        BinaryPrimitives.WriteUInt16LittleEndian(span[offset..], (ushort)channelByteCount);
        offset += 2;
        Encoding.UTF8.GetBytes(channelId, span[offset..(offset + channelByteCount)]);
        offset += channelByteCount;

        BinaryPrimitives.WriteUInt32LittleEndian(span[offset..], sequence);
        offset += 4;

        opusPayload.CopyTo(span[offset..]);
        return buffer;
    }

    public static byte[] EncodeScreenFrame(
        string senderId,
        string channelId,
        uint sequence,
        ushort width,
        ushort height,
        ReadOnlySpan<byte> jpegPayload)
    {
        int senderByteCount = Encoding.UTF8.GetByteCount(senderId);
        int channelByteCount = Encoding.UTF8.GetByteCount(channelId);
        int totalLen = 1 + 2 + senderByteCount + 2 + channelByteCount + 4 + 2 + 2 + jpegPayload.Length;

        byte[] buffer = new byte[totalLen];
        Span<byte> span = buffer;
        int offset = 0;

        span[offset++] = (byte)BinaryPacketType.ScreenFrame;

        BinaryPrimitives.WriteUInt16LittleEndian(span[offset..], (ushort)senderByteCount);
        offset += 2;
        Encoding.UTF8.GetBytes(senderId, span[offset..(offset + senderByteCount)]);
        offset += senderByteCount;

        BinaryPrimitives.WriteUInt16LittleEndian(span[offset..], (ushort)channelByteCount);
        offset += 2;
        Encoding.UTF8.GetBytes(channelId, span[offset..(offset + channelByteCount)]);
        offset += channelByteCount;

        BinaryPrimitives.WriteUInt32LittleEndian(span[offset..], sequence);
        offset += 4;

        BinaryPrimitives.WriteUInt16LittleEndian(span[offset..], width);
        offset += 2;

        BinaryPrimitives.WriteUInt16LittleEndian(span[offset..], height);
        offset += 2;

        jpegPayload.CopyTo(span[offset..]);
        return buffer;
    }

    public static bool TryDecode(
        ReadOnlySpan<byte> packet,
        out BinaryPacketHeader header,
        out ReadOnlySpan<byte> payload)
    {
        header = default;
        payload = default;

        if (packet.Length < 1 + 2 + 2 + 4)
            return false;

        int offset = 0;
        var type = (BinaryPacketType)packet[offset++];
        if (type is not (BinaryPacketType.VoiceAudio or BinaryPacketType.ScreenFrame or BinaryPacketType.StreamAudio))
            return false;

        ushort senderLen = BinaryPrimitives.ReadUInt16LittleEndian(packet[offset..]);
        offset += 2;
        if (packet.Length < offset + senderLen + 2 + 4)
            return false;
        string senderId = Encoding.UTF8.GetString(packet.Slice(offset, senderLen));
        offset += senderLen;

        ushort channelLen = BinaryPrimitives.ReadUInt16LittleEndian(packet[offset..]);
        offset += 2;
        if (packet.Length < offset + channelLen + 4)
            return false;
        string channelId = Encoding.UTF8.GetString(packet.Slice(offset, channelLen));
        offset += channelLen;

        uint seq = BinaryPrimitives.ReadUInt32LittleEndian(packet[offset..]);
        offset += 4;

        ushort width = 0;
        ushort height = 0;
        if (type == BinaryPacketType.ScreenFrame)
        {
            if (packet.Length < offset + 4)
                return false;
            width = BinaryPrimitives.ReadUInt16LittleEndian(packet[offset..]);
            offset += 2;
            height = BinaryPrimitives.ReadUInt16LittleEndian(packet[offset..]);
            offset += 2;
        }

        header = new BinaryPacketHeader(type, senderId, channelId, seq, width, height);
        payload = packet[offset..];
        return true;
    }

    public static byte[] RewriteEnvelope(
        BinaryPacketHeader header,
        string authoritativeSenderId,
        string authoritativeChannelId,
        ReadOnlySpan<byte> payload)
    {
        return header.Type == BinaryPacketType.ScreenFrame
            ? EncodeScreenFrame(authoritativeSenderId, authoritativeChannelId, header.Sequence, header.Width, header.Height, payload)
            : EncodeAudio(header.Type, authoritativeSenderId, authoritativeChannelId, header.Sequence, payload);
    }
}

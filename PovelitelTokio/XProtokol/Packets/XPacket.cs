using System.IO;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;

namespace XProtocol;

public class XPacket
{
    public byte PacketType { get; private set; }
    public byte PacketSubtype { get; private set; }
    public List<XPacketField> Fields { get; set; } = new();
    public bool Protected { get; set; }
    private bool ChangeHeaders { get; set; }

    private XPacket() { }

    public XPacketField? GetField(byte id) => Fields.FirstOrDefault(f => f.FieldID == id);

    public bool HasField(byte id) => GetField(id) != null;

    private static T ByteArrayToFixedObject<T>(byte[] bytes) where T : struct
    {
        var handle = GCHandle.Alloc(bytes, GCHandleType.Pinned);
        try
        {
            return Marshal.PtrToStructure<T>(handle.AddrOfPinnedObject());
        }
        finally
        {
            handle.Free();
        }
    }

    public static byte[] FixedObjectToByteArray(object value)
    {
        int rawSize = Marshal.SizeOf(value);
        byte[] rawData = new byte[rawSize];
        var handle = GCHandle.Alloc(rawData, GCHandleType.Pinned);
        try
        {
            Marshal.StructureToPtr(value, handle.AddrOfPinnedObject(), false);
        }
        finally
        {
            handle.Free();
        }
        return rawData;
    }

    public T GetValue<T>(byte id) where T : struct
    {
        var field = GetField(id) ?? throw new KeyNotFoundException($"Field with ID {id} wasn't found.");
        int neededSize = Marshal.SizeOf<T>();
        if (field.FieldSize != neededSize)
        {
            throw new InvalidOperationException(
                $"Can't convert field to type {typeof(T).FullName}. Have {field.FieldSize} bytes, need {neededSize}.");
        }
        return ByteArrayToFixedObject<T>(field.Contents);
    }

    public void SetValue(byte id, object structure)
    {
        if (!structure.GetType().IsValueType)
            throw new ArgumentException("Only value types are available.", nameof(structure));

        byte[] bytes = FixedObjectToByteArray(structure);
        SetValueRaw(id, bytes);
    }

    public byte[] GetValueRaw(byte id)
    {
        var field = GetField(id) ?? throw new KeyNotFoundException($"Field with ID {id} wasn't found.");
        return field.Contents;
    }

    public void SetValueRaw(byte id, byte[] rawData)
    {
        var field = GetField(id);
        if (field == null)
        {
            field = new XPacketField { FieldID = id };
            Fields.Add(field);
        }

        field.Contents = rawData ?? Array.Empty<byte>();
        field.FieldSize = field.Contents.Length;
    }

    public void SetString(byte id, string? value)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(value ?? string.Empty);
        SetValueRaw(id, bytes);
    }

    public string GetString(byte id)
    {
        byte[] bytes = GetValueRaw(id);
        return Encoding.UTF8.GetString(bytes);
    }

    public static XPacket Create(XPacketType type)
    {
        var t = XPacketTypeManager.GetType(type);
        return Create(t.Item1, t.Item2);
    }

    public static XPacket Create(byte type, byte subtype)
    {
        return new XPacket
        {
            PacketType = type,
            PacketSubtype = subtype
        };
    }

    public byte[] ToPacket()
    {
        using var packet = new MemoryStream();

        byte[] header = ChangeHeaders
            ? new byte[] { 0x95, 0xAA, 0xFF, PacketType, PacketSubtype }
            : new byte[] { 0xAF, 0xAA, 0xAF, PacketType, PacketSubtype };
        packet.Write(header, 0, header.Length);

        foreach (var field in Fields.OrderBy(f => f.FieldID))
        {
            packet.WriteByte(field.FieldID);
            byte[] sizeBytes = BitConverter.GetBytes(field.Contents.Length);
            packet.Write(sizeBytes, 0, sizeBytes.Length);
            if (field.Contents.Length > 0)
                packet.Write(field.Contents, 0, field.Contents.Length);
        }

        packet.Write(new byte[] { 0xFF, 0x00 }, 0, 2);
        return packet.ToArray();
    }

    public static XPacket? Parse(byte[] packet, bool markAsEncrypted = false)
    {
        if (packet == null || packet.Length < 7)
            return null;

        bool encrypted = false;
        if (packet[0] != 0xAF || packet[1] != 0xAA || packet[2] != 0xAF)
        {
            if (packet[0] == 0x95 && packet[1] == 0xAA && packet[2] == 0xFF)
                encrypted = true;
            else
                return null;
        }

        int mIndex = packet.Length - 1;
        if (packet[mIndex - 1] != 0xFF || packet[mIndex] != 0x00)
            return null;

        byte type = packet[3];
        byte subtype = packet[4];

        var xpacket = new XPacket
        {
            PacketType = type,
            PacketSubtype = subtype,
            Protected = markAsEncrypted
        };

        int offset = 5;
        int endOffset = packet.Length - 2;

        while (offset < endOffset)
        {
            if (offset + 5 > endOffset)
                return null;

            byte id = packet[offset];
            int size = BitConverter.ToInt32(packet, offset + 1);
            offset += 5;

            if (size < 0 || offset + size > endOffset)
                return null;

            byte[] contents = size > 0 ? packet[offset..(offset + size)] : Array.Empty<byte>();
            offset += size;

            xpacket.Fields.Add(new XPacketField
            {
                FieldID = id,
                FieldSize = size,
                Contents = contents
            });
        }

        if (offset != endOffset)
            return null;

        return encrypted ? DecryptPacket(xpacket) : xpacket;
    }

    public static XPacket EncryptPacket(XPacket packet)
    {
        byte[] rawBytes = packet.ToPacket();
        byte[] encrypted = XProtocolEncryptor.Encrypt(rawBytes);

        var p = Create(0, 0);
        p.SetValueRaw(0, encrypted);
        p.ChangeHeaders = true;
        return p;
    }

    public XPacket Encrypt() => EncryptPacket(this);

    public XPacket Decrypt() => DecryptPacket(this);

    private static XPacket? DecryptPacket(XPacket packet)
    {
        if (!packet.HasField(0))
            return null;

        byte[] rawData = packet.GetValueRaw(0);
        byte[] decrypted = XProtocolEncryptor.Decrypt(rawData);
        return Parse(decrypted, true);
    }

    public static async Task WriteToStreamAsync(
        NetworkStream stream,
        XPacket packet,
        bool encrypt = true,
        CancellationToken ct = default)
    {
        byte[] raw = encrypt ? packet.Encrypt().ToPacket() : packet.ToPacket();
        byte[] lengthPrefix = BitConverter.GetBytes(raw.Length);

        // ConfigureAwait(false): библиотечный код не цепляется к контексту вызова,
        // поэтому шифрование (PBKDF2 + AES) и запись в сокет могут безопасно
        // выполняться вне UI-потока клиента
        await stream.WriteAsync(lengthPrefix, ct).ConfigureAwait(false);
        await stream.WriteAsync(raw, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
    }

    public static async Task<XPacket?> ReadFromStreamAsync(
        NetworkStream stream,
        CancellationToken ct = default)
    {
        byte[] lengthBuffer = new byte[4];
        int readLen = await ReadExactAsync(stream, lengthBuffer, ct);
        if (readLen == 0)
            return null;

        int packetLength = BitConverter.ToInt32(lengthBuffer, 0);
        if (packetLength <= 0 || packetLength > 10 * 1024 * 1024)
            throw new InvalidDataException($"Invalid packet length: {packetLength}");

        byte[] packetBuffer = new byte[packetLength];
        int readBody = await ReadExactAsync(stream, packetBuffer, ct);
        if (readBody < packetLength)
            return null;

        return Parse(packetBuffer);
    }

    private static async Task<int> ReadExactAsync(
        NetworkStream stream,
        byte[] buffer,
        CancellationToken ct)
    {
        int totalRead = 0;
        while (totalRead < buffer.Length)
        {
            int bytesRead = await stream.ReadAsync(
                buffer.AsMemory(totalRead, buffer.Length - totalRead), ct).ConfigureAwait(false);
            if (bytesRead == 0)
                return totalRead;

            totalRead += bytesRead;
        }
        return totalRead;
    }
}
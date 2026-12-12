namespace XProtocol;

public static class XPacketTypeManager
{
    private static readonly Dictionary<XPacketType, Tuple<byte, byte>> TypeDictionary = new();

    static XPacketTypeManager()
    {
        RegisterType(XPacketType.Handshake, 1, 0);
        RegisterType(XPacketType.Join, 2, 0);
        RegisterType(XPacketType.GameState, 3, 0);
        RegisterType(XPacketType.PlayerAction, 4, 0);
        RegisterType(XPacketType.GameOver, 5, 0);
    }

    public static void RegisterType(XPacketType type, byte btype, byte bsubtype)
    {
        if (TypeDictionary.ContainsKey(type))
            throw new InvalidOperationException($"Packet type {type:G} is already registered.");

        TypeDictionary.Add(type, Tuple.Create(btype, bsubtype));
    }

    public static Tuple<byte, byte> GetType(XPacketType type)
    {
        if (!TypeDictionary.TryGetValue(type, out var pair))
            throw new KeyNotFoundException($"Packet type {type:G} is not registered.");

        return pair;
    }

    public static XPacketType GetTypeFromPacket(XPacket packet)
    {
        foreach (var pair in TypeDictionary)
        {
            if (pair.Value.Item1 == packet.PacketType && pair.Value.Item2 == packet.PacketSubtype)
                return pair.Key;
        }

        return XPacketType.Unknown;
    }
}
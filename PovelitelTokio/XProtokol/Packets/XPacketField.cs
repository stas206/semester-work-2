namespace XProtocol;

public class XPacketField
{
    public byte FieldID { get; set; }
    public int FieldSize { get; set; }
    public byte[] Contents { get; set; } = Array.Empty<byte>();
}
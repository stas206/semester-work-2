namespace XProtocol;

public static class XProtocolEncryptor
{
    private const string Key = "KingOfTokyoSecretKey2026!";

    public static byte[] Encrypt(byte[] data) => AesHandler.Encrypt(data, Key);

    public static byte[] Decrypt(byte[] data) => AesHandler.Decrypt(data, Key);
}
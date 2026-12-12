using System.Security.Cryptography;

namespace XProtocol;

public static class AesHandler
{
    private const int KeySizeBytes = 32; // AES-256
    private const int IvSizeBytes = 16;  // Block size for AES
    private const int SaltSizeBytes = 16;
    private const int Iterations = 10_000;

    public static byte[] Encrypt(byte[] plainBytes, string passPhrase)
    {
        byte[] salt = RandomNumberGenerator.GetBytes(SaltSizeBytes);
        byte[] key = Rfc2898DeriveBytes.Pbkdf2(
            passPhrase, salt, Iterations, HashAlgorithmName.SHA256, KeySizeBytes);

        using var aes = Aes.Create();
        aes.Key = key;
        aes.GenerateIV();
        aes.Mode = CipherMode.CBC;
        aes.Padding = PaddingMode.PKCS7;

        using var encryptor = aes.CreateEncryptor();
        byte[] cipherBytes = encryptor.TransformFinalBlock(plainBytes, 0, plainBytes.Length);

        byte[] result = new byte[SaltSizeBytes + IvSizeBytes + cipherBytes.Length];
        Buffer.BlockCopy(salt, 0, result, 0, SaltSizeBytes);
        Buffer.BlockCopy(aes.IV, 0, result, SaltSizeBytes, IvSizeBytes);
        Buffer.BlockCopy(cipherBytes, 0, result, SaltSizeBytes + IvSizeBytes, cipherBytes.Length);
        return result;
    }

    public static byte[] Decrypt(byte[] encryptedBytes, string passPhrase)
    {
        int headerSize = SaltSizeBytes + IvSizeBytes;
        if (encryptedBytes.Length <= headerSize)
            throw new CryptographicException("Invalid encrypted packet length.");

        byte[] salt = encryptedBytes[..SaltSizeBytes];
        byte[] iv = encryptedBytes[SaltSizeBytes..headerSize];
        byte[] cipherBytes = encryptedBytes[headerSize..];

        byte[] key = Rfc2898DeriveBytes.Pbkdf2(
            passPhrase, salt, Iterations, HashAlgorithmName.SHA256, KeySizeBytes);

        using var aes = Aes.Create();
        aes.Key = key;
        aes.IV = iv;
        aes.Mode = CipherMode.CBC;
        aes.Padding = PaddingMode.PKCS7;

        using var decryptor = aes.CreateDecryptor();
        return decryptor.TransformFinalBlock(cipherBytes, 0, cipherBytes.Length);
    }
}
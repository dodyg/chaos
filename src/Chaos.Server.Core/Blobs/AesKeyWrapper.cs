using System.Security.Cryptography;

namespace Chaos.Server.Blobs;

/// <summary>Wraps data keys with AES-256-GCM under a 32-byte master key (nonce, wrapped key, tag). The one format every host reads.</summary>
public class AesKeyWrapper : IKeyWrapper
{
    private readonly byte[] _master;

    public AesKeyWrapper(byte[] master)
    {
        if (master.Length != BlobCrypto.KeySize)
        {
            throw new InvalidOperationException("The master key must hold exactly 32 bytes.");
        }

        _master = master;
    }

    public byte[] Wrap(byte[] dataKey)
    {
        var result = new byte[BlobCrypto.NonceSize + dataKey.Length + BlobCrypto.TagSize];
        RandomNumberGenerator.Fill(result.AsSpan(0, BlobCrypto.NonceSize));
        using var aes = new AesGcm(_master, BlobCrypto.TagSize);
        aes.Encrypt(result.AsSpan(0, BlobCrypto.NonceSize), dataKey, result.AsSpan(BlobCrypto.NonceSize, dataKey.Length), result.AsSpan(BlobCrypto.NonceSize + dataKey.Length, BlobCrypto.TagSize));
        return result;
    }

    public byte[] Unwrap(byte[] wrappedKey)
    {
        var length = wrappedKey.Length - BlobCrypto.NonceSize - BlobCrypto.TagSize;
        if (length <= 0)
        {
            throw new CryptographicException("The wrapped key is too short.");
        }

        var key = new byte[length];
        using var aes = new AesGcm(_master, BlobCrypto.TagSize);
        aes.Decrypt(wrappedKey.AsSpan(0, BlobCrypto.NonceSize), wrappedKey.AsSpan(BlobCrypto.NonceSize, length), wrappedKey.AsSpan(BlobCrypto.NonceSize + length, BlobCrypto.TagSize), key);
        return key;
    }
}

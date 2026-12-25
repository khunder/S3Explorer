using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Konscious.Security.Cryptography;

namespace S3Explorer.Plugin.Minio;

/// <summary>
/// The encryption MinIO's admin API uses for bodies that carry secrets:
/// salt (32) | algorithm (1) | nonce (8) | 16 KiB AEAD chunks, keyed by Argon2id of the secret key.
/// </summary>
public static class AdminCrypto
{
    private const int Chunk = 16 * 1024, Tag = 16, Header = 41;
    private const byte AesGcmId = 0, ChaChaId = 1;

    public static byte[] Encrypt(string secret, byte[] data)
    {
        var salt = RandomNumberGenerator.GetBytes(32);
        var nonce = RandomNumberGenerator.GetBytes(8);
        using var cipher = new Aead(AesGcmId, DeriveKey(secret, salt));
        using var output = new MemoryStream();
        output.Write(salt);
        output.WriteByte(AesGcmId);
        output.Write(nonce);
        var ad = AssociatedData(cipher, nonce);
        uint sequence = 1;
        for (var offset = 0; ; offset += Chunk)
        {
            var length = Math.Min(Chunk, data.Length - offset);
            var last = offset + length >= data.Length;
            if (last) ad[0] = 0x80;
            output.Write(cipher.Seal(Nonce(nonce, sequence++), data.AsSpan(offset, length), ad));
            if (last) return output.ToArray();
        }
    }

    public static byte[] Decrypt(string secret, byte[] data)
    {
        if (data.Length < Header + Tag) throw new CryptographicException("The admin response is too short.");
        using var cipher = new Aead(data[32], DeriveKey(secret, data[..32]));
        var nonce = data[33..Header];
        using var output = new MemoryStream();
        var ad = AssociatedData(cipher, nonce);
        uint sequence = 1;
        for (var offset = Header; ; offset += Chunk + Tag)
        {
            var length = Math.Min(Chunk + Tag, data.Length - offset);
            var last = offset + length >= data.Length;
            if (last) ad[0] = 0x80;
            output.Write(cipher.Open(Nonce(nonce, sequence++), data.AsSpan(offset, length), ad));
            if (last) return output.ToArray();
        }
    }

    private static byte[] DeriveKey(string secret, byte[] salt)
    {
        using var argon = new Argon2id(Encoding.UTF8.GetBytes(secret))
            { Salt = salt, Iterations = 1, MemorySize = 64 * 1024, DegreeOfParallelism = 4 };
        return argon.GetBytes(32);
    }

    private static byte[] AssociatedData(Aead cipher, byte[] nonce) => [0, .. cipher.Seal(Nonce(nonce, 0), [], [])];

    private static byte[] Nonce(byte[] prefix, uint sequence)
    {
        var n = new byte[12];
        prefix.CopyTo(n, 0);
        BinaryPrimitives.WriteUInt32LittleEndian(n.AsSpan(8), sequence);
        return n;
    }

    private sealed class Aead : IDisposable
    {
        private readonly AesGcm? _aes;
        private readonly ChaCha20Poly1305? _chacha;

        public Aead(byte id, byte[] key)
        {
            if (id == AesGcmId) _aes = new AesGcm(key, Tag);
            else if (id == ChaChaId) _chacha = new ChaCha20Poly1305(key);
            else throw new NotSupportedException($"Unsupported admin API encryption ({id}).");
        }

        public byte[] Seal(byte[] nonce, ReadOnlySpan<byte> plain, ReadOnlySpan<byte> ad)
        {
            var result = new byte[plain.Length + Tag];
            var cipher = result.AsSpan(0, plain.Length);
            var tag = result.AsSpan(plain.Length);
            if (_aes is not null) _aes.Encrypt(nonce, plain, cipher, tag, ad);
            else _chacha!.Encrypt(nonce, plain, cipher, tag, ad);
            return result;
        }

        public byte[] Open(byte[] nonce, ReadOnlySpan<byte> data, ReadOnlySpan<byte> ad)
        {
            if (data.Length < Tag) throw new CryptographicException("The admin response is truncated.");
            var plain = new byte[data.Length - Tag];
            if (_aes is not null) _aes.Decrypt(nonce, data[..^Tag], data[^Tag..], plain, ad);
            else _chacha!.Decrypt(nonce, data[..^Tag], data[^Tag..], plain, ad);
            return plain;
        }

        public void Dispose() { _aes?.Dispose(); _chacha?.Dispose(); }
    }
}

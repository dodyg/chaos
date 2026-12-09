using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Chaos.Server.Blobs;

namespace S1;

public static class S3Cases
{
    static string Q(string s) => "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", " ") + "\"";
    static byte[] Pattern(int n) { var b = new byte[n]; for (var i = 0; i < n; i++) b[i] = (byte)((i * 31) & 0xFF); return b; }
    static readonly byte[] Msg = Encoding.UTF8.GetBytes("chaos-s3-message");
    static string Hex(byte[] b) => Convert.ToHexString(b).ToLowerInvariant();
    static string Pem(string s) => s.Replace("|", "\n");
    static string F(double v) => v.ToString("F1", CultureInfo.InvariantCulture);

    static async Task<string> Check(string name, Func<Task<string?>> body)
    {
        var t0 = Stopwatch.GetTimestamp();
        try
        {
            var note = await body();
            return Q(name) + ":{\"pass\":true,\"ms\":" + F(Stopwatch.GetElapsedTime(t0).TotalMilliseconds) + (note is null ? "" : ",\"note\":" + Q(note)) + "}";
        }
        catch (Exception e)
        {
            return Q(name) + ":{\"pass\":false,\"ms\":" + F(Stopwatch.GetElapsedTime(t0).TotalMilliseconds) + ",\"error\":" + Q(e.GetType().FullName + ": " + e.Message) + "}";
        }
    }

    static void Ensure(bool ok, string what) { if (!ok) throw new InvalidOperationException("check failed: " + what); }

    static Task<string?> Done(string? note = null) => Task.FromResult(note);

    public static async Task<string> Run()
    {
        var results = new List<string>
        {
            await Check("1_sha256_1MiB", () =>
            {
                Ensure(Hex(SHA256.HashData(Pattern(1 << 20))) == S3Fixture.Sha256Pattern1MiB, "digest");
                return Done();
            }),
            await Check("2_hmac_rfc4231_case2", () =>
            {
                var mac = HMACSHA256.HashData(Encoding.ASCII.GetBytes("Jefe"), Encoding.ASCII.GetBytes("what do ya want for nothing?"));
                Ensure(Hex(mac) == "5bdcc146bf60754e6a042426089575c75a003f089d2739839dec58b964ec3843", "mac");
                return Done();
            }),
            await Check("3_random", () =>
            {
                var a = RandomNumberGenerator.GetBytes(32);
                var b = RandomNumberGenerator.GetBytes(32);
                Ensure(!a.AsSpan().SequenceEqual(b), "two draws differ");
                Ensure(a.Any(x => x != 0), "not all zero");
                var seen = new HashSet<int>();
                for (var i = 0; i < 50; i++) seen.Add(RandomNumberGenerator.GetInt32(1000));
                Ensure(seen.Count > 10, "GetInt32 varies");
                return Done("GetInt32 distinct=" + seen.Count);
            }),
            await Check("4a_aesgcm_roundtrip_1MiB", () =>
            {
                var key = RandomNumberGenerator.GetBytes(32);
                var nonce = RandomNumberGenerator.GetBytes(12);
                var plain = Pattern(1 << 20);
                var ct = new byte[plain.Length];
                var tag = new byte[16];
                var back = new byte[plain.Length];
                using var aes = new AesGcm(key, 16);
                var t = Stopwatch.GetTimestamp();
                aes.Encrypt(nonce, plain, ct, tag);
                var encMs = Stopwatch.GetElapsedTime(t).TotalMilliseconds;
                t = Stopwatch.GetTimestamp();
                aes.Decrypt(nonce, ct, tag, back);
                var decMs = Stopwatch.GetElapsedTime(t).TotalMilliseconds;
                Ensure(back.AsSpan().SequenceEqual(plain), "roundtrip");
                return Done("encrypt " + F(encMs) + " ms, decrypt " + F(decMs) + " ms");
            }),
            await Check("4b_decrypt_net11_BlobCrypto_ciphertext", async () =>
            {
                var cipher = Convert.FromBase64String(S3Fixture.BlobCipher3000Base64);
                using var outp = new MemoryStream();
                await BlobCrypto.DecryptRangeAsync(off => Task.FromResult<Stream?>(new MemoryStream(cipher, (int)off, cipher.Length - (int)off)),
                    Convert.FromHexString(S3Fixture.BlobKeyHex), 3000, 0, 2999, outp, default);
                Ensure(outp.ToArray().AsSpan().SequenceEqual(Pattern(3000)), "plaintext equal");
                return null;
            }),
            await Check("4c_tampered_tag_throws", () =>
            {
                var key = RandomNumberGenerator.GetBytes(32);
                var nonce = RandomNumberGenerator.GetBytes(12);
                var plain = Pattern(100);
                var ct = new byte[100];
                var tag = new byte[16];
                using var aes = new AesGcm(key, 16);
                aes.Encrypt(nonce, plain, ct, tag);
                tag[0] ^= 1;
                try { aes.Decrypt(nonce, ct, tag, new byte[100]); }
                catch (CryptographicException) { return Done(); }
                throw new InvalidOperationException("tampered tag did not throw");
            }),
            await Check("4d_blobcrypto_multichunk_roundtrip_2.5MiB", async () =>
            {
                var plain = Pattern((int)(2.5 * (1 << 20)));
                var key = Convert.FromHexString(S3Fixture.BlobKeyHex);
                using var enc = new MemoryStream();
                await BlobCrypto.EncryptAsync(new MemoryStream(plain), enc, key, default);
                var cipher = enc.ToArray();
                Ensure(cipher.Length == BlobCrypto.EncryptedSize(plain.Length), "stored size");
                using var outp = new MemoryStream();
                await BlobCrypto.DecryptRangeAsync(off => Task.FromResult<Stream?>(new MemoryStream(cipher, (int)off, cipher.Length - (int)off)), key, plain.Length, 1000, plain.Length - 1, outp, default);
                Ensure(outp.ToArray().AsSpan().SequenceEqual(plain.AsSpan(1000)), "range plaintext");
                return null;
            }),
            await Check("5_ecdsa_p256_es256", () =>
            {
                using var priv = ECDsa.Create();
                priv.ImportFromPem(Pem(S3Fixture.EcPrivatePem));
                using var pub = ECDsa.Create();
                pub.ImportFromPem(Pem(S3Fixture.EcPublicPem));
                Ensure(pub.VerifyData(Msg, Convert.FromBase64String(S3Fixture.EcSigBase64), HashAlgorithmName.SHA256), "verify net11 signature");
                var sig = priv.SignData(Msg, HashAlgorithmName.SHA256);
                Ensure(pub.VerifyData(Msg, sig, HashAlgorithmName.SHA256), "verify own signature");
                Ensure(!pub.VerifyData(Encoding.UTF8.GetBytes("other"), sig, HashAlgorithmName.SHA256), "reject other message");
                using var gen = ECDsa.Create(ECCurve.NamedCurves.nistP256);
                var s2 = gen.SignData(Msg, HashAlgorithmName.SHA256);
                Ensure(gen.VerifyData(Msg, s2, HashAlgorithmName.SHA256), "generated key");
                return Done("sig bytes " + sig.Length);
            }),
            await Check("6_rsa2048_rs256", () =>
            {
                using var priv = RSA.Create();
                priv.ImportFromPem(Pem(S3Fixture.RsaPrivatePem));
                using var pub = RSA.Create();
                pub.ImportFromPem(Pem(S3Fixture.RsaPublicPem));
                Ensure(pub.VerifyData(Msg, Convert.FromBase64String(S3Fixture.RsaSigBase64), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1), "verify net11 signature");
                var sig = priv.SignData(Msg, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
                Ensure(pub.VerifyData(Msg, sig, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1), "verify own signature");
                return Done();
            }),
            // 7: HKDF.DeriveKey does not compile on net11.0-netwasm (CS0103: The name 'HKDF' does not exist in the current context). Chaos does not use HKDF.
        };
        return "{" + string.Join(",", results) + "}";
    }

    /// <summary>Encrypts a deterministic plaintext with the real BlobCrypto so a net11.0 process can decrypt it (the reverse direction of 4b).</summary>
    public static async Task<byte[]> Blob(int plainLength)
    {
        using var enc = new MemoryStream();
        await BlobCrypto.EncryptAsync(new MemoryStream(Pattern(plainLength)), enc, Convert.FromHexString(S3Fixture.BlobKeyHex), default);
        return enc.ToArray();
    }
}

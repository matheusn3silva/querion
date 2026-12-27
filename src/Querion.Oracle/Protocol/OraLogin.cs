using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace Querion.Oracle.Protocol;

/// <summary>
/// Login por desafio e resposta (O5LOGON). A senha nunca vai aberta: ela cifra uma chave que os dois lados montam
/// juntos, e o servidor também precisa provar que a conhece.
/// </summary>
internal sealed class OraLogin
{
    private const int Verifier12 = 0x4815;
    private const int BlockLength = 16;

    private static readonly byte[] ServerProof = Encoding.ASCII.GetBytes("SERVER_TO_CLIENT");

    private readonly byte[] sessionKey;

    /// <param name="password">Senha em UTF-8. Quem chama apaga depois.</param>
    /// <param name="verifier">Tipo do resumo da senha que o servidor guarda.</param>
    /// <param name="challenge">Valores enviados pelo servidor.</param>
    /// <param name="random">Os testes trocam, para repetir um login conhecido.</param>
    public OraLogin(byte[] password, int verifier, IReadOnlyDictionary<string, string> challenge, Func<int, byte[]>? random = null)
    {
        random ??= Random;
        var salt = FromHex(Get(challenge, "AUTH_VFR_DATA"));
        byte[] passwordHash;
        byte[]? passwordKey = null;
        switch (verifier)
        {
            case Verifier12:
                passwordKey = Derive(password, [.. salt, .. Encoding.ASCII.GetBytes("AUTH_PBKDF2_SPEEDY_KEY")], 64, GetCount(challenge, "AUTH_PBKDF2_VGEN_COUNT"));
                using (var sha512 = SHA512.Create()) passwordHash = sha512.ComputeHash([.. passwordKey, .. salt]).Take(32).ToArray();
                break;
            case 0xB152 or 0x1B25:
                // Oracle 11: SHA-1, completado com zeros até o tamanho da chave.
                using (var sha1 = SHA1.Create()) passwordHash = [.. sha1.ComputeHash([.. password, .. salt]), 0, 0, 0, 0];
                break;
            default:
                throw new OraConnectionException(
                    OraProblem.UnsupportedLogin, "O servidor guarda esta senha em um formato antigo (tipo 0x" + verifier.ToString("X", CultureInfo.InvariantCulture) + ").");
        }

        var serverPart = Decrypt(passwordHash, FromHex(Get(challenge, "AUTH_SESSKEY")));
        var clientPart = random(serverPart.Length);
        var encryptedPart = ToHex(Encrypt(passwordHash, clientPart));
        if (serverPart.Length == 48)
        {
            SessionKeyPart = encryptedPart.Substring(0, 96);
            var mixed = new byte[24];
            for (var i = 0; i < mixed.Length; i++) mixed[i] = (byte)(serverPart[i + 16] ^ clientPart[i + 16]);
            using var md5 = MD5.Create();
            sessionKey = [.. md5.ComputeHash(mixed, 0, 16), .. md5.ComputeHash(mixed, 16, 8)];
            sessionKey = sessionKey.Take(passwordHash.Length).ToArray();
        }
        else
        {
            SessionKeyPart = encryptedPart.Substring(0, 64);
            var size = passwordHash.Length;
            var mixed = ToHex([.. clientPart.Take(size), .. serverPart.Take(size)]);
            sessionKey = Derive(
                Encoding.ASCII.GetBytes(mixed), FromHex(Get(challenge, "AUTH_PBKDF2_CSK_SALT")), size, GetCount(challenge, "AUTH_PBKDF2_SDER_COUNT"));
        }

        if (passwordKey is not null) SpeedyKey = ToHex(Encrypt(sessionKey, [.. random(BlockLength), .. passwordKey])).Substring(0, 160);
        EncryptedPassword = ToHex(Encrypt(sessionKey, [.. random(BlockLength), .. password]));
    }

    /// <summary>A parte da chave que o programa sorteou, cifrada.</summary>
    public string SessionKeyPart { get; }

    /// <summary>Só do Oracle 12 em diante.</summary>
    public string? SpeedyKey { get; }

    public string EncryptedPassword { get; }

    /// <summary>Confere a prova de que o servidor conhece a senha.</summary>
    public void Verify(IReadOnlyDictionary<string, string> answer)
    {
        var proof = answer.TryGetValue("AUTH_SVR_RESPONSE", out var text) ? Decrypt(sessionKey, FromHex(text)) : [];
        if (proof.Length < 32 || !proof.Skip(16).Take(16).SequenceEqual(ServerProof))
        {
            throw new OraConnectionException(OraProblem.WrongProof, "O servidor aceitou o login sem provar que conhece a senha.");
        }
    }

    /// <summary>PBKDF2 com SHA-512. O .NET 4.6.2 só tem com SHA-1.</summary>
    internal static byte[] Derive(byte[] password, byte[] salt, int length, int iterations)
    {
        using var hmac = new HMACSHA512(password);
        var result = new byte[length];
        for (int start = 0, block = 1; start < length; start += 64, block++)
        {
            var current = hmac.ComputeHash([.. salt, (byte)(block >> 24), (byte)(block >> 16), (byte)(block >> 8), (byte)block]);
            var sum = (byte[])current.Clone();
            for (var i = 1; i < iterations; i++)
            {
                current = hmac.ComputeHash(current);
                for (var j = 0; j < sum.Length; j++) sum[j] ^= current[j];
            }

            Buffer.BlockCopy(sum, 0, result, start, Math.Min(sum.Length, length - start));
        }

        return result;
    }

    internal static byte[] FromHex(string text)
    {
        if (text.Length % 2 != 0) throw OraConnectionException.NotOracle();
        var result = new byte[text.Length / 2];
        for (var i = 0; i < result.Length; i++)
        {
            if (!byte.TryParse(text.Substring(i * 2, 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out result[i])) throw OraConnectionException.NotOracle();
        }

        return result;
    }

    internal static string ToHex(byte[] value) => string.Concat(value.Select(b => b.ToString("X2", CultureInfo.InvariantCulture)));

    private static byte[] Random(int length)
    {
        using var generator = RandomNumberGenerator.Create();
        var result = new byte[length];
        generator.GetBytes(result);
        return result;
    }

    private static string Get(IReadOnlyDictionary<string, string> values, string name) =>
        values.TryGetValue(name, out var value) ? value : throw OraConnectionException.NotOracle();

    private static int GetCount(IReadOnlyDictionary<string, string> values, string name) =>
        int.TryParse(Get(values, name), NumberStyles.None, CultureInfo.InvariantCulture, out var count) && count is > 0 and <= 10_000_000
            ? count
            : throw OraConnectionException.NotOracle();

    private static byte[] Encrypt(byte[] key, byte[] value)
    {
        using var aes = CreateAes(key, PaddingMode.PKCS7);
        using var encryptor = aes.CreateEncryptor();
        return encryptor.TransformFinalBlock(value, 0, value.Length);
    }

    private static byte[] Decrypt(byte[] key, byte[] value)
    {
        if (value.Length == 0 || value.Length % BlockLength != 0) throw OraConnectionException.NotOracle();
        using var aes = CreateAes(key, PaddingMode.None);
        using var decryptor = aes.CreateDecryptor();
        return decryptor.TransformFinalBlock(value, 0, value.Length);
    }

    private static Aes CreateAes(byte[] key, PaddingMode padding)
    {
        var aes = Aes.Create();
        aes.Mode = CipherMode.CBC;
        aes.Padding = padding;
        aes.Key = key;
        aes.IV = new byte[BlockLength];
        return aes;
    }
}

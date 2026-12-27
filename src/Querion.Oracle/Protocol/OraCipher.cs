using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;

namespace Querion.Oracle.Protocol;

internal enum OraEncryption : byte
{
    None = 0,
    Aes128 = 15,
    Aes192 = 16,
    Aes256 = 17,
}

internal enum OraIntegrity : byte
{
    None = 0,
    Sha1 = 3,
    Sha512 = 4,
    Sha256 = 5,
    Sha384 = 6,
}

/// <summary>
/// Criptografia nativa da Oracle, aplicada a cada pacote de dados: primeiro a prova de que ninguém mexeu no conteúdo,
/// depois o AES por cima de tudo.
/// </summary>
/// <remarks>O formato é o da Oracle. O AES recomeça do zero em cada pacote, porque é assim que o servidor lê.</remarks>
internal sealed class OraCipher : IDisposable
{
    private const int BlockLength = 16;

    /// <summary>Com menos de 1024 bits, dá para descobrir o segredo a partir da conversa gravada.</summary>
    private const int SafeLength = 128;

    private readonly Aes? aes;
    private readonly HashAlgorithm? hash;
    private readonly MaskMaker? maker;
    private readonly bool isServer;
    private IMask? sending;
    private IMask? receiving;

    /// <param name="secret">Segredo que os dois lados calcularam sem que ele passasse pela rede.</param>
    /// <param name="seed">Valor inicial enviado pelo servidor.</param>
    /// <param name="isServer">Faz o outro lado da conversa. Só os testes usam.</param>
    public OraCipher(OraEncryption encryption, OraIntegrity integrity, byte[] secret, byte[] seed, bool isServer = false)
    {
        this.isServer = isServer;
        HasShortKey = secret.Length < SafeLength;
        if (encryption != OraEncryption.None)
        {
            aes = CreateAes(secret.Take(encryption switch { OraEncryption.Aes128 => 16, OraEncryption.Aes192 => 24, _ => 32 }).ToArray(), new byte[BlockLength]);
        }

        hash = integrity switch
        {
            OraIntegrity.None => null,
            OraIntegrity.Sha1 => SHA1.Create(),
            OraIntegrity.Sha256 => SHA256.Create(),
            OraIntegrity.Sha384 => SHA384.Create(),
            _ => SHA512.Create(),
        };
        if (hash is null) return;

        var length = hash.HashSize / 8;
        maker = integrity == OraIntegrity.Sha1 ? new Rc4Maker(secret, seed, length) : new AesMaker(secret, seed, length);
        Restart();
    }

    /// <summary>O conteúdo vai cifrado, e não só com a prova de que não mudou.</summary>
    public bool Encrypts => aes is not null;

    /// <summary>O segredo saiu de números curtos, como no Oracle 11. Por mais forte que seja o AES, a proteção é fraca.</summary>
    public bool HasShortKey { get; }

    /// <summary>Quanto o conteúdo pode crescer.</summary>
    public int Overhead => ((hash?.HashSize ?? 0) / 8) + BlockLength + 1;

    /// <summary>Depois de um cancelamento, os dois lados trocam as chaves da prova.</summary>
    public void Restart()
    {
        const byte fromClient = 90;
        const byte fromServer = 180;

        if (maker is null) return;
        maker.Advance();
        sending = maker.Create(isServer ? fromServer : fromClient, sending);
        receiving = maker.Create(isServer ? fromClient : fromServer, receiving);
    }

    public byte[] Protect(byte[] content, int start, int size)
    {
        var proof = hash is null ? [] : Prove(content, start, size, sending!);
        var length = size + proof.Length;
        var padding = aes is null ? 0 : (BlockLength - (length % BlockLength)) % BlockLength;
        var plain = new byte[length + padding];
        Buffer.BlockCopy(content, start, plain, 0, size);
        proof.CopyTo(plain, size);
        if (aes is null) return [.. plain, 0];

        try
        {
            using var encryptor = aes.CreateEncryptor();
            return [.. encryptor.TransformFinalBlock(plain, 0, plain.Length), (byte)(padding + 1), 0];
        }
        finally
        {
            Array.Clear(plain, 0, plain.Length);
        }
    }

    /// <summary>Abre o conteúdo no próprio lugar.</summary>
    /// <returns>O tamanho dele aberto.</returns>
    public int Unprotect(byte[] content, int start, int size)
    {
        // O último byte diz se a chave mudou no meio da conversa. Aqui, nunca muda.
        size--;
        if (aes is not null)
        {
            size--;
            var padding = size >= 0 ? content[start + size] - 1 : -1;
            if (size < BlockLength || size % BlockLength != 0 || padding is < 0 or >= BlockLength) throw Changed();
            using var decryptor = aes.CreateDecryptor();
            var plain = decryptor.TransformFinalBlock(content, start, size);
            size -= padding;
            Buffer.BlockCopy(plain, 0, content, start, size);
        }

        if (hash is null) return size;
        size -= hash.HashSize / 8;
        if (size < 0) throw Changed();

        var difference = 0;
        var expected = Prove(content, start, size, receiving!);
        for (var i = 0; i < expected.Length; i++) difference |= expected[i] ^ content[start + size + i];
        return difference == 0 ? size : throw Changed();
    }

    public void Dispose()
    {
        aes?.Dispose();
        hash?.Dispose();
    }

    private byte[] Prove(byte[] content, int start, int size, IMask mask)
    {
        hash!.Initialize();
        hash.TransformBlock(content, start, size, null, 0);
        var secret = mask.Next();
        hash.TransformFinalBlock(secret, 0, secret.Length);
        return hash.Hash!;
    }

    private static IOException Changed() => new("Os dados chegaram alterados no caminho.");

    private static Aes CreateAes(byte[] key, byte[] start)
    {
        var aes = Aes.Create();
        aes.Mode = CipherMode.CBC;
        aes.Padding = PaddingMode.None;
        aes.Key = key;
        aes.IV = start;
        return aes;
    }

    /// <summary>Valores secretos, um para cada pacote. Sem eles, ninguém refaz a prova.</summary>
    private interface IMask
    {
        byte[] Next();
    }

    private abstract class MaskMaker
    {
        /// <summary>Passa para as próximas chaves.</summary>
        public abstract void Advance();

        /// <param name="direction">Um valor para enviar e outro para receber.</param>
        public abstract IMask Create(byte direction, IMask? previous);
    }

    /// <summary>Do Oracle 12 em diante.</summary>
    private sealed class AesMaker : MaskMaker
    {
        private readonly int length;
        private byte[] key = new byte[BlockLength];
        private byte[] start;
        private byte[] current = new byte[2 * BlockLength];

        public AesMaker(byte[] secret, byte[] seed, int length)
        {
            this.length = length;
            Buffer.BlockCopy(secret, 0, key, 0, 5);
            key[5] = 0xFF;
            start = seed.Take(BlockLength).ToArray();
        }

        public override void Advance()
        {
            using (var aes = CreateAes(key, start))
            using (var encryptor = aes.CreateEncryptor())
            {
                current = encryptor.TransformFinalBlock(current, 0, current.Length);
            }

            key = current.Take(BlockLength).ToArray();
            start = current.Skip(BlockLength).ToArray();
        }

        public override IMask Create(byte direction, IMask? previous)
        {
            var own = (byte[])key.Clone();
            own[5] = direction;
            return new AesMask(own, start, (previous as AesMask)?.Current ?? new byte[length]);
        }
    }

    private sealed class AesMask(byte[] key, byte[] start, byte[] current) : IMask
    {
        private readonly ICryptoTransform encryptor = CreateAes(key, start).CreateEncryptor();

        public byte[] Current { get; } = current;

        public byte[] Next()
        {
            // Cada valor continua do anterior.
            var next = new byte[Current.Length];
            encryptor.TransformBlock(Current, 0, Current.Length, next, 0);
            next.CopyTo(Current, 0);
            return next;
        }
    }

    /// <summary>Do Oracle 11, junto com o SHA-1.</summary>
    private sealed class Rc4Maker(byte[] secret, byte[] seed, int length) : MaskMaker
    {
        private readonly Rc4 source = new([.. secret.Skip(secret.Length - 5), 0xFF, .. seed]);
        private byte[] key = [];

        public override void Advance() => key = source.Next(5);

        public override IMask Create(byte direction, IMask? previous) => new Rc4Mask(new Rc4([.. key, direction]), length);
    }

    private sealed class Rc4Mask(Rc4 source, int length) : IMask
    {
        public byte[] Next() => source.Next(length);
    }

    /// <summary>O .NET não tem. Aqui só gera os valores da prova do Oracle 11; os dados nunca são cifrados com ele.</summary>
    internal sealed class Rc4
    {
        private readonly byte[] state = Enumerable.Range(0, 256).Select(i => (byte)i).ToArray();
        private byte first;
        private byte second;

        public Rc4(byte[] key)
        {
            byte other = 0;
            for (var i = 0; i < state.Length; i++)
            {
                other += (byte)(state[i] + key[i % key.Length]);
                Swap(i, other);
            }
        }

        public byte[] Next(int count)
        {
            var result = new byte[count];
            for (var i = 0; i < count; i++)
            {
                second += state[++first];
                Swap(first, second);
                result[i] = state[(byte)(state[first] + state[second])];
            }

            return result;
        }

        private void Swap(int left, int right)
        {
            var kept = state[left];
            state[left] = state[right];
            state[right] = kept;
        }
    }
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Security.Cryptography;

namespace Querion.Oracle.Protocol;

/// <summary>
/// Combina com o servidor a criptografia nativa da Oracle. Acontece antes de qualquer outra mensagem, e por isso o login
/// já passa protegido.
/// </summary>
internal static class OraNegotiation
{
    private const uint Signature = 0xDEADBEEF;

    /// <summary>Versão das regras que o programa segue: 11.2.</summary>
    private const uint Version = 0x0B200200;

    private const int Authentication = 1;
    private const int Encryption = 2;
    private const int Integrity = 3;
    private const int Supervisor = 4;

    // Tipo de cada campo.
    private const int Bytes = 1;
    private const int Byte = 2;
    private const int Int16Field = 3;
    private const int VersionField = 5;
    private const int Status = 6;

    /// <summary>Tamanho do número secreto. Mais do que isso só deixa a conexão mais lenta.</summary>
    private const int PrivateLength = 48;

    /// <summary>Só AES. O zero no fim diz que, sem isso, a conversa pode seguir aberta: quem decide é o usuário, na tela.</summary>
    private static readonly byte[] Encryptions = [(byte)OraEncryption.Aes256, (byte)OraEncryption.Aes192, (byte)OraEncryption.Aes128, 0];

    private static readonly byte[] Integrities =
        [(byte)OraIntegrity.Sha256, (byte)OraIntegrity.Sha512, (byte)OraIntegrity.Sha384, (byte)OraIntegrity.Sha1, 0];

    /// <returns>A proteção combinada, ou nulo se o servidor não quis nenhuma.</returns>
    public static OraCipher? Run(OraStream stream)
    {
        stream.WriteRaw(Message(
            Service(Supervisor, Field(VersionField, Int32(Version)), Field(Bytes, [0, 0, 16, 28, 102, 236, 40, 234]), Field(Bytes, List(4, 1, 2, 3))),
            Service(Authentication, Field(VersionField, Int32(Version)), Field(Int16Field, Int16(0xE0E1)), Field(Status, Int16(0xFCFF))),
            Service(Encryption, Field(VersionField, Int32(Version)), Field(Bytes, Encryptions), Field(Byte, [1])),
            Service(Integrity, Field(VersionField, Int32(Version)), Field(Bytes, Integrities)))).Send();

        stream.ReadPacket();
        var answers = Read(stream);
        var encryption = Choice(answers, Encryption, Encryptions);
        var integrity = Choice(answers, Integrity, Integrities);
        if (answers[Integrity].Count < 8) return encryption == 0 && integrity == 0 ? null : throw OraConnectionException.NotOracle();

        // Diffie-Hellman: cada lado manda uma parte, e o segredo sai da conta sem passar pela rede.
        var fields = answers[Integrity];
        var generator = Number(fields[4]);
        var prime = Number(fields[5]);
        var other = Number(fields[6]);
        var length = fields[5].Length;
        if (length < 64 || fields[6].Length != length || other <= 1 || other >= prime - 1) throw OraConnectionException.NotOracle();

        var secret = Number(Random(PrivateLength));
        stream.WriteRaw(Message(Service(Integrity, Field(Bytes, ToBytes(BigInteger.ModPow(generator, secret, prime), length))))).Send();
        if (encryption == 0 && integrity == 0) return null;
        return new OraCipher((OraEncryption)encryption, (OraIntegrity)integrity, ToBytes(BigInteger.ModPow(other, secret, prime), length), fields[7]);
    }

    /// <summary>Mensagem com um ou mais serviços.</summary>
    internal static byte[] Message(params byte[][] services)
    {
        var body = services.SelectMany(service => service).ToArray();
        return [.. Int32(Signature), .. Int16(13 + body.Length), .. Int32(Version), .. Int16(services.Length), 0, .. body];
    }

    internal static byte[] Service(int kind, params byte[][] fields) =>
        [.. Int16(kind), .. Int16(fields.Length), .. Int32(0), .. fields.SelectMany(field => field)];

    internal static byte[] Field(int kind, byte[] value) => [.. Int16(value.Length), .. Int16(kind), .. value];

    /// <summary>Lê os campos de cada serviço.</summary>
    internal static Dictionary<int, IReadOnlyList<byte[]>> Read(OraStream stream)
    {
        if (stream.Packet != OraPacket.Data || stream.ReadInt32() != Signature) throw OraConnectionException.NotOracle();
        stream.Skip(6);
        var answers = new Dictionary<int, IReadOnlyList<byte[]>>();
        var count = stream.ReadInt16();
        stream.Skip(1);
        for (; count > 0; count--)
        {
            var kind = stream.ReadInt16();
            var fields = new List<byte[]>();
            var remaining = stream.ReadInt16();
            var error = (int)stream.ReadInt32();
            if (error != 0)
            {
                throw new OraConnectionException(OraProblem.IncompatibleEncryption, "ORA-" + error.ToString("00000", CultureInfo.InvariantCulture), error);
            }

            for (; remaining > 0; remaining--)
            {
                var length = stream.ReadInt16();
                stream.Skip(2);
                fields.Add(stream.ReadRaw(length));
            }

            answers[kind] = fields;
        }

        return answers;
    }

    internal static BigInteger Number(byte[] value) => new([.. Enumerable.Reverse(value), 0]);

    internal static byte[] ToBytes(BigInteger value, int length)
    {
        var result = new byte[length];
        var bytes = value.ToByteArray();
        for (var i = 0; i < bytes.Length && i < length; i++) result[length - 1 - i] = bytes[i];
        return result;
    }

    internal static byte[] Random(int length)
    {
        using var generator = RandomNumberGenerator.Create();
        var result = new byte[length];
        generator.GetBytes(result);
        return result;
    }

    /// <summary>O que o servidor escolheu. Precisa ser algo que o programa ofereceu.</summary>
    private static byte Choice(Dictionary<int, IReadOnlyList<byte[]>> answers, int kind, byte[] offered)
    {
        if (!answers.TryGetValue(kind, out var fields) || fields.Count < 2 || fields[1].Length != 1) throw OraConnectionException.NotOracle();
        return offered.Contains(fields[1][0]) ? fields[1][0] : throw OraConnectionException.NotOracle();
    }

    private static byte[] List(params int[] values) => [.. Int32(Signature), .. Int16(3), .. Int32((uint)values.Length), .. values.SelectMany(Int16)];

    private static byte[] Int16(int value) => [(byte)(value >> 8), (byte)value];

    private static byte[] Int32(uint value) => [(byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value];
}

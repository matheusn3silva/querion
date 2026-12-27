#pragma warning disable SYSLIB0057 // A forma nova de ler o certificado não existe no .NET Framework.

using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Numerics;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading.Tasks;
using Querion.Oracle.Protocol;

namespace Querion.Oracle.Tests;

/// <summary>Faz só o começo da conversa do Oracle, com uma criptografia escolhida, e guarda o que passou pela rede.</summary>
internal sealed class FakeOracle : IDisposable
{
    /// <summary>Primo público de 2048 bits (grupo 14 da RFC 3526).</summary>
    private const string Prime =
        "FFFFFFFFFFFFFFFFC90FDAA22168C234C4C6628B80DC1CD129024E088A67CC74020BBEA63B139B22514A08798E3404DDEF9519B3CD3A431B302B0A6DF25F1437"
        + "4FE1356D6D51C245E485B576625E7EC6F44C42E9A637ED6B0BFF5CB6F406B7EDEE386BFB5A899FA5AE9F24117C4B1FE649286651ECE45B3DC2007CB8A163BF05"
        + "98DA48361C55D39A69163FA8FD24CF5F83655D23DCA3AD961C62F356208552BB9ED529077096966D670C354E4ABC9804F1746C08CA18217C32905E462E36CE3B"
        + "E39E772C180E86039B2783A2EC07A28FB5C55DF06F4C52C9DE2BCBF6955817183995497CEA956AE515D2261898FA051015728E5A8AACAA68FFFFFFFFFFFFFFFF";

    private readonly TcpListener listener = new(IPAddress.Loopback, 0);
    private readonly X509Certificate2 certificate = CreateCertificate();
    private readonly MemoryStream network = new();

    public FakeOracle()
    {
        listener.Start();
        _ = Task.Run(AcceptAsync);
    }

    public int Port => ((IPEndPoint)listener.LocalEndpoint).Port;

    public bool HasTls { get; set; }

    /// <summary>Pede outro TLS no meio, como o ouvinte faz ao passar a conexão para o processo do banco.</summary>
    public bool RestartsTls { get; set; }

    /// <summary>O servidor nem aceita conversar sobre criptografia.</summary>
    public bool RefusesNegotiation { get; set; }

    public OraEncryption Encryption { get; set; }

    public OraIntegrity Integrity { get; set; }

    /// <summary>Usa números de 512 bits, como o Oracle 11.</summary>
    public bool HasShortKey { get; set; }

    /// <summary>Erro devolvido na negociação, como 12660.</summary>
    public int Error { get; set; }

    /// <summary>Estraga a resposta no caminho.</summary>
    public bool Tampers { get; set; }

    /// <summary>A primeira mensagem depois da negociação, já aberta.</summary>
    public string? Greeting { get; private set; }

    /// <summary>Tudo o que o programa mandou, do jeito que passou pela rede.</summary>
    public string Network
    {
        get
        {
            lock (network) return Encoding.ASCII.GetString(network.ToArray());
        }
    }

    public void Dispose()
    {
        listener.Stop();
        certificate.Dispose();
    }

    private static X509Certificate2 CreateCertificate()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=servidor-exemplo", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var created = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));

        // O Windows só usa a chave no servidor TLS depois de exportada e importada.
        return new X509Certificate2(created.Export(X509ContentType.Pfx, "teste"), "teste");
    }

    private async Task AcceptAsync()
    {
        while (true)
        {
            Socket client;
            try
            {
                client = await listener.AcceptSocketAsync();
            }
            catch (Exception error) when (error is ObjectDisposedException or SocketException or InvalidOperationException)
            {
                return;
            }

            _ = Task.Run(() =>
            {
                using (client)
                {
                    try
                    {
                        if (HasTls && !StartsTls(client)) return;
                        Talk(new Recorder(new NetworkStream(client), network));
                    }
                    catch (Exception error) when (error is IOException or SocketException or AuthenticationException or ObjectDisposedException)
                    {
                        // O programa desistiu.
                    }
                }
            });
        }
    }

    /// <summary>Uma porta TCPS de verdade desliga na hora quando a conversa começa aberta.</summary>
    private static bool StartsTls(Socket client)
    {
        const byte handshake = 0x16;

        var first = new byte[1];
        return client.Receive(first, SocketFlags.Peek) == 1 && first[0] == handshake;
    }

    private void Talk(Stream connection)
    {
        const byte refuses = 0x04;
        const byte wants = 0x01;

        var stream = Open(connection);
        stream.ReadPacket();
        if (RestartsTls)
        {
            stream.WriteByte(0).Send(OraPacket.Resend, 0x08);
            stream = Open(connection);
            stream.ReadPacket();
        }

        var security = HasTls || RefusesNegotiation ? refuses : wants;
        stream.WriteInt16(317).WriteInt16(0).WriteInt16(8192).WriteInt16(8192).WriteInt16(1).WriteInt16(0).WriteInt16(0)
            .WriteByte(security).WriteByte(security).WriteRaw(new byte[8]).WriteInt32(8192).WriteInt32(8192).Send(OraPacket.Accept);
        stream.HasLongHeaders = true;
        if (security == wants) stream.Cipher = Negotiate(stream);

        stream.ReadPacket();
        var greeting = stream.ReadRaw(11);
        Greeting = Encoding.ASCII.GetString(greeting, 3, 7);
        if (Tampers) Damage(stream, connection);
    }

    private OraStream Open(Stream connection)
    {
        if (!HasTls) return new OraStream(connection);
        var secure = new SslStream(connection, leaveInnerStreamOpen: true);
        secure.AuthenticateAsServer(certificate, false, SslProtocols.Tls12, false);
        return new OraStream(secure);
    }

    private OraCipher? Negotiate(OraStream stream)
    {
        stream.ReadPacket();
        OraNegotiation.Read(stream);
        var version = OraNegotiation.Field(5, [11, 32, 2, 0]);
        if (Error != 0)
        {
            byte[] failed = [0, 2, 0, 0, 0, 0, (byte)(Error >> 8), (byte)Error];
            stream.WriteRaw(OraNegotiation.Message(failed)).Send();
            return null;
        }

        var chosen = OraNegotiation.Service(2, version, OraNegotiation.Field(2, [(byte)Encryption]));
        if (Encryption == 0 && Integrity == 0)
        {
            stream.WriteRaw(OraNegotiation.Message(chosen, OraNegotiation.Service(3, version, OraNegotiation.Field(2, [0])))).Send();
            return null;
        }

        var primeBytes = OraLogin.FromHex(HasShortKey ? Prime.Substring(0, 128) : Prime);
        var prime = OraNegotiation.Number(primeBytes);
        var secret = OraNegotiation.Number(OraNegotiation.Random(48));
        var seed = OraNegotiation.Random(32);
        byte[] bits = [8, 0];
        stream.WriteRaw(OraNegotiation.Message(chosen, OraNegotiation.Service(
            3,
            version,
            OraNegotiation.Field(2, [(byte)Integrity]),
            OraNegotiation.Field(3, bits),
            OraNegotiation.Field(3, bits),
            OraNegotiation.Field(1, [2]),
            OraNegotiation.Field(1, primeBytes),
            OraNegotiation.Field(1, OraNegotiation.ToBytes(BigInteger.ModPow(2, secret, prime), primeBytes.Length)),
            OraNegotiation.Field(1, seed)))).Send();
        stream.ReadPacket();
        IReadOnlyList<byte[]> answer = OraNegotiation.Read(stream)[3];
        var shared = BigInteger.ModPow(OraNegotiation.Number(answer[0]), secret, prime);
        return new OraCipher(Encryption, Integrity, OraNegotiation.ToBytes(shared, primeBytes.Length), seed, isServer: true);
    }

    /// <summary>Manda uma resposta protegida com um bit trocado.</summary>
    private static void Damage(OraStream stream, Stream connection)
    {
        var content = stream.Cipher!.Protect(new byte[40], 0, 40);
        content[5] ^= 1;
        var length = content.Length + 10;
        byte[] packet = [0, 0, (byte)(length >> 8), (byte)length, 6, 0, 0, 0, 0, 0, .. content];
        connection.Write(packet, 0, packet.Length);
        connection.ReadByte();
    }

    /// <summary>Guarda o que o programa envia.</summary>
    private sealed class Recorder(Stream inner, MemoryStream record) : Stream
    {
        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            var read = inner.Read(buffer, offset, count);
            lock (record) record.Write(buffer, offset, read);
            return read;
        }

        public override void Write(byte[] buffer, int offset, int count) => inner.Write(buffer, offset, count);

        public override void Flush() => inner.Flush();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();
    }
}

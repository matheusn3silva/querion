using System;
using System.IO;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;

namespace Querion.SqlServer.Tests;

/// <summary>
/// Faz só o começo da conversa do SQL Server (pré-login e criptografia), com um certificado que
/// nenhum Windows reconhece, e registra se o cliente chegou a enviar o login.
/// </summary>
internal sealed class FakeSqlServer : IDisposable
{
    private const byte PreLogin = 0x12;
    private const byte Response = 0x04;
    private const byte Login = 0x10;
    private const int HeaderSize = 8;

    private readonly TcpListener listener = new(IPAddress.Loopback, 0);
    private readonly X509Certificate2 certificate = CreateCertificate();

    public FakeSqlServer()
    {
        listener.Start();
        _ = Task.Run(AcceptAsync);
    }

    public string Address => $"127.0.0.1,{((IPEndPoint)listener.LocalEndpoint).Port}";

    /// <summary>Conexões que terminaram de negociar a criptografia.</summary>
    public int Handshakes;

    /// <summary>Conexões que enviaram usuário e senha.</summary>
    public int Logins;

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
            TcpClient client;
            try
            {
                client = await listener.AcceptTcpClientAsync();
            }
            catch (Exception error) when (error is ObjectDisposedException or SocketException or InvalidOperationException)
            {
                return;
            }

            _ = Task.Run(() => Talk(client));
        }
    }

    private void Talk(TcpClient client)
    {
        using (client)
        {
            try
            {
                var network = client.GetStream();
                ReadPacket(network);
                byte[] answer =
                [
                    0x00, 0, 11, 0, 6, // versão: posição 11, 6 bytes
                    0x01, 0, 17, 0, 1, // criptografia: posição 17, 1 byte
                    0xFF,
                    16, 0, 0, 0, 0, 0,
                    1, // ligada
                ];
                WritePacket(network, Response, answer, 0, answer.Length);

                var wrapped = new HandshakeStream(network);
                using var secure = new SslStream(wrapped, leaveInnerStreamOpen: true);
                secure.AuthenticateAsServer(certificate, false, SslProtocols.Tls12, false);
                wrapped.IsHandshaking = false;
                Interlocked.Increment(ref Handshakes);
                if (secure.ReadByte() == Login) Interlocked.Increment(ref Logins);
            }
            catch (Exception error) when (error is IOException or AuthenticationException or ObjectDisposedException)
            {
                // O cliente desistiu, que é o esperado quando ele não aceita o certificado.
            }
        }
    }

    private static byte[] ReadPacket(Stream stream)
    {
        var header = ReadExactly(stream, HeaderSize);
        return ReadExactly(stream, ((header[2] << 8) | header[3]) - HeaderSize);
    }

    private static byte[] ReadExactly(Stream stream, int count)
    {
        var data = new byte[count];
        for (var offset = 0; offset < count;)
        {
            var read = stream.Read(data, offset, count - offset);
            if (read == 0) throw new EndOfStreamException();
            offset += read;
        }

        return data;
    }

    private static void WritePacket(Stream stream, byte type, byte[] data, int offset, int count)
    {
        var length = count + HeaderSize;
        var packet = new byte[length];
        packet[0] = type;
        packet[1] = 1; // último pacote da mensagem
        packet[2] = (byte)(length >> 8);
        packet[3] = (byte)length;
        Buffer.BlockCopy(data, offset, packet, HeaderSize, count);
        stream.Write(packet, 0, length);
    }

    /// <summary>No SQL Server, a negociação TLS viaja dentro de pacotes de pré-login.</summary>
    private sealed class HandshakeStream(Stream inner) : Stream
    {
        private byte[] pending = [];
        private int position;

        public bool IsHandshaking { get; set; } = true;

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
            if (position == pending.Length)
            {
                if (!IsHandshaking) return inner.Read(buffer, offset, count);
                pending = ReadPacket(inner);
                position = 0;
            }

            var copied = Math.Min(count, pending.Length - position);
            Buffer.BlockCopy(pending, position, buffer, offset, copied);
            position += copied;
            return copied;
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            if (IsHandshaking) WritePacket(inner, PreLogin, buffer, offset, count);
            else inner.Write(buffer, offset, count);
        }

        public override void Flush() => inner.Flush();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();
    }
}

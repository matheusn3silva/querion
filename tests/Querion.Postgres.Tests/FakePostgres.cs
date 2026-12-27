#pragma warning disable SYSLIB0057 // A forma nova de ler o certificado não existe no .NET Framework.

using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading.Tasks;

namespace Querion.Postgres.Tests;

/// <summary>Faz só o começo da conversa do PostgreSQL, e guarda o que o programa enviou.</summary>
internal sealed class FakePostgres : IDisposable
{
    private readonly TcpListener listener = new(IPAddress.Loopback, 0);
    private readonly bool hasTls;
    private readonly byte[][] answers;
    private readonly X509Certificate2 certificate = CreateCertificate();

    /// <param name="hasTls">Aceita criptografia, com um certificado que nenhum computador reconhece.</param>
    /// <param name="answers">O que responder a cada mensagem do programa, na ordem.</param>
    public FakePostgres(bool hasTls, params byte[][] answers)
    {
        this.hasTls = hasTls;
        this.answers = answers;
        listener.Start();
        _ = Task.Run(AcceptAsync);
    }

    public string Address => $"127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}";

    /// <summary>Mensagens recebidas depois do pedido de criptografia.</summary>
    public List<string> Received { get; } = [];

    /// <summary>Pedido de login de um tipo.</summary>
    public static byte[] Authentication(int kind, string rest = "") => Message('R', [0, 0, 0, (byte)kind, .. Encoding.UTF8.GetBytes(rest)]);

    public static byte[] Message(char type, byte[] body)
    {
        var length = body.Length + 4;
        return [(byte)type, (byte)(length >> 24), (byte)(length >> 16), (byte)(length >> 8), (byte)length, .. body];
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
            TcpClient client;
            try
            {
                client = await listener.AcceptTcpClientAsync();
            }
            catch (Exception error) when (error is ObjectDisposedException or SocketException or InvalidOperationException)
            {
                return;
            }

            _ = Task.Run(() => TalkAsync(client));
        }
    }

    private async Task TalkAsync(TcpClient client)
    {
        using (client)
        {
            try
            {
                Stream stream = client.GetStream();
                await ReadAsync(stream, 8);
                await stream.WriteAsync([(byte)(hasTls ? 'S' : 'N')], 0, 1);
                if (hasTls)
                {
                    var secure = new SslStream(stream);
                    await secure.AuthenticateAsServerAsync(certificate, false, SslProtocols.Tls12, false);
                    stream = secure;
                }

                for (var i = 0; ; i++)
                {
                    // Só a primeira mensagem não tem tipo.
                    var type = i == 0 ? "" : ((char)(await ReadAsync(stream, 1))[0]).ToString();
                    var size = await ReadAsync(stream, 4);
                    var body = await ReadAsync(stream, ((size[0] << 24) | (size[1] << 16) | (size[2] << 8) | size[3]) - 4);
                    lock (Received) Received.Add(type + Encoding.UTF8.GetString(body));
                    if (i < answers.Length) await stream.WriteAsync(answers[i], 0, answers[i].Length);
                }
            }
            catch (Exception error) when (error is IOException or AuthenticationException or ObjectDisposedException)
            {
                // O programa desistiu.
            }
        }
    }

    private static async Task<byte[]> ReadAsync(Stream stream, int count)
    {
        var data = new byte[count];
        for (var done = 0; done < count;)
        {
            var read = await stream.ReadAsync(data, done, count - done);
            if (read == 0) throw new EndOfStreamException();
            done += read;
        }

        return data;
    }
}

using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;

namespace Querion.Postgres.Protocol;

/// <summary>Conexão de rede, com criptografia sempre que o servidor tiver.</summary>
internal sealed class PgSocket : IDisposable
{
    private readonly Socket socket;

    private PgSocket(Socket socket, IPEndPoint address)
    {
        this.socket = socket;
        Address = address;
        Stream = new NetworkStream(socket, ownsSocket: true);
    }

    public Stream Stream { get; private set; }

    /// <summary>Endereço que respondeu. O cancelamento usa o mesmo.</summary>
    public IPEndPoint Address { get; }

    public bool IsEncrypted { get; private set; }

    /// <summary>Os testes desligam, para um servidor falso neste computador valer como um da rede.</summary>
    internal static bool TrustsThisComputer { get; set; } = true;

    /// <summary>O servidor está neste computador, então nada passa pela rede.</summary>
    public bool IsLocal => TrustsThisComputer && IPAddress.IsLoopback(Address.Address);

    /// <summary>Acha o servidor pelo nome e conecta no primeiro endereço que responder.</summary>
    public static async Task<PgSocket> OpenAsync(PgOptions options, CancellationToken token)
    {
        var addresses = IPAddress.TryParse(options.Host, out var fixedAddress)
            ? [fixedAddress]
            : await Dns.GetHostAddressesAsync(options.Host).ConfigureAwait(false);
        SocketException? failure = null;

        // O IPv4 vem antes: um servidor que não escuta no IPv6 faria o Windows insistir por dois segundos.
        foreach (var address in addresses.OrderBy(a => a.AddressFamily == AddressFamily.InterNetwork ? 0 : 1))
        {
            token.ThrowIfCancellationRequested();
            try
            {
                return await OpenAsync(new IPEndPoint(address, options.Port), options, token).ConfigureAwait(false);
            }
            catch (SocketException error)
            {
                failure ??= error;
            }
        }

        throw failure ?? new SocketException((int)SocketError.HostNotFound);
    }

    public static async Task<PgSocket> OpenAsync(IPEndPoint address, PgOptions options, CancellationToken token)
    {
        var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        PgSocket? opened = null;

        // Nem conectar nem negociar a criptografia aceitam cancelamento. Fechar interrompe os dois.
        using var registration = token.Register(socket.Dispose);
        try
        {
            await Task.Factory.FromAsync(socket.BeginConnect(address, null, null), socket.EndConnect).ConfigureAwait(false);
            KeepAlive(socket);
            opened = new PgSocket(socket, address);
            await opened.EncryptAsync(options).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            return opened;
        }
        catch (Exception)
        {
            opened?.Dispose();
            socket.Dispose();
            token.ThrowIfCancellationRequested();
            throw;
        }
    }

    public void Dispose()
    {
        // Fechar o socket primeiro: assim, uma leitura parada termina e o TLS não espera a rede.
        socket.Dispose();
        try
        {
            Stream.Dispose();
        }
        catch (Exception error) when (error is IOException or ObjectDisposedException or InvalidOperationException)
        {
            // A conexão já estava fechada.
        }
    }

    /// <summary>Percebe uma conexão morta em cerca de 40 segundos, em vez de duas horas.</summary>
    private static void KeepAlive(Socket socket)
    {
        socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true);
        if (Environment.OSVersion.Platform != PlatformID.Win32NT) return;

        var values = new byte[12];
        BitConverter.GetBytes(1).CopyTo(values, 0);
        BitConverter.GetBytes(30_000).CopyTo(values, 4);
        BitConverter.GetBytes(1_000).CopyTo(values, 8);
        socket.IOControl(IOControlCode.KeepAliveValues, values, null);
    }

    private async Task EncryptAsync(PgOptions options)
    {
        // Pedido de TLS: tamanho 8 e código 80877103.
        byte[] request = [0, 0, 0, 8, 4, 210, 22, 47];
        await Stream.WriteAsync(request, 0, request.Length).ConfigureAwait(false);

        // Lê um byte só. O que viesse junto dele não estaria protegido e não pode ser aproveitado.
        var answer = new byte[1];
        if (await Stream.ReadAsync(answer, 0, 1).ConfigureAwait(false) == 0) throw new EndOfStreamException("O servidor encerrou a conexão.");
        switch ((char)answer[0])
        {
            case 'S':
                await StartTlsAsync(options).ConfigureAwait(false);
                return;
            case 'N' when options.AllowsUnencrypted || IsLocal:
                return;
            case 'N':
                throw new PgConnectionException(PgProblem.Unencrypted, "O servidor recusou a criptografia (SSL desligado).");
            default:
                throw new PgConnectionException(PgProblem.NotPostgres, "A resposta do servidor não segue o protocolo do PostgreSQL.");
        }
    }

    private async Task StartTlsAsync(PgOptions options)
    {
        string? distrust = null;
        var secure = new SslStream(Stream, leaveInnerStreamOpen: false, (_, _, chain, errors) =>
        {
            if (errors == SslPolicyErrors.None || options.TrustsAnyCertificate || IsLocal) return true;
            distrust = Describe(errors, chain);
            return false;
        });
        Stream = secure;
        try
        {
            // No .NET 4.6.2 não existe a opção de deixar o Windows escolher a versão.
            await secure.AuthenticateAsClientAsync(options.Host, null, SslProtocols.Tls12, checkCertificateRevocation: false).ConfigureAwait(false);
        }
        catch (AuthenticationException) when (distrust is not null)
        {
            throw new PgConnectionException(PgProblem.UntrustedCertificate, distrust);
        }

        IsEncrypted = true;
    }

    private static string Describe(SslPolicyErrors errors, X509Chain? chain)
    {
        var reasons = (chain?.ChainStatus ?? []).Select(status => status.StatusInformation.Trim()).Where(text => text.Length > 0).ToList();
        if ((errors & SslPolicyErrors.RemoteCertificateNameMismatch) != 0) reasons.Insert(0, "O nome no certificado não é o do servidor informado.");
        return reasons.Count > 0 ? string.Join(Environment.NewLine, reasons.Distinct()) : errors.ToString();
    }
}

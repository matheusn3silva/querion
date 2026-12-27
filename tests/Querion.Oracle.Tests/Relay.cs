using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace Querion.Oracle.Tests;

/// <summary>
/// Fica entre o driver e o banco de teste. Guarda os últimos pacotes, para explicar uma falha, e encerra a conversa que
/// parou, para um driver que espera demais virar um erro em vez de travar os testes.
/// </summary>
internal sealed class Relay : IDisposable
{
    private const int MaximumMessages = 20;
    private const int MaximumShown = 1200;

    private static readonly TimeSpan IdleLimit = TimeSpan.FromSeconds(20);

    private readonly TcpListener listener = new(IPAddress.Loopback, 0);
    private readonly List<Socket> sockets = [];
    private readonly Queue<string> messages = new();
    private readonly string host;
    private readonly int port;
    private readonly Timer watchdog;
    private DateTime lastTraffic = DateTime.UtcNow;

    public Relay(string host, int port)
    {
        this.host = host;
        this.port = port;
        listener.Start();
        watchdog = new Timer(_ => CloseIfIdle(), null, 1000, 1000);
        new Thread(Accept) { IsBackground = true }.Start();
    }

    public int Port => ((IPEndPoint)listener.LocalEndpoint).Port;

    /// <summary>As últimas mensagens, em hexadecimal.</summary>
    public string Trace()
    {
        lock (messages) return string.Join("\n", messages);
    }

    public void Dispose()
    {
        watchdog.Dispose();
        listener.Stop();
        CloseAll();
    }

    private void Accept()
    {
        try
        {
            while (true)
            {
                var client = listener.AcceptSocket();
                var server = new Socket(SocketType.Stream, ProtocolType.Tcp);
                lock (sockets) sockets.AddRange([client, server]);
                lastTraffic = DateTime.UtcNow;
                server.Connect(host, port);
                client.NoDelay = server.NoDelay = true;
                new Thread(() => Copy(client, server, "programa")) { IsBackground = true }.Start();
                new Thread(() => Copy(server, client, "servidor")) { IsBackground = true }.Start();
            }
        }
        catch (Exception error) when (error is SocketException or InvalidOperationException)
        {
            Record($"intermediário encerrado: {error.Message}");
        }
    }

    private void Copy(Socket from, Socket to, string name)
    {
        var buffer = new byte[64 * 1024];
        try
        {
            while (true)
            {
                var count = from.Receive(buffer);
                if (count == 0) break;
                lastTraffic = DateTime.UtcNow;
                Record($"{name} {count}: {Show(buffer, count)}");
                to.Send(buffer, count, SocketFlags.None);
            }

            Record(name + " encerrou");
            to.Shutdown(SocketShutdown.Send);
        }
        catch (Exception error) when (error is SocketException or ObjectDisposedException)
        {
            // A queda de um lado chega ao outro, como em uma conexão direta.
            Record($"{name} caiu: {error.Message}");
            to.Dispose();
        }
    }

    private static string Show(byte[] buffer, int count)
    {
        var shown = Math.Min(count, MaximumShown);
        var text = new StringBuilder(shown * 2);
        for (var i = 0; i < shown; i++) text.Append(buffer[i].ToString("x2"));
        return text.ToString();
    }

    private void Record(string message)
    {
        lock (messages)
        {
            messages.Enqueue(message);
            if (messages.Count > MaximumMessages) messages.Dequeue();
        }
    }

    private void CloseIfIdle()
    {
        if (DateTime.UtcNow - lastTraffic < IdleLimit) return;
        lastTraffic = DateTime.UtcNow;
        Record("parado há tempo demais");
        CloseAll();
    }

    private void CloseAll()
    {
        lock (sockets)
        {
            foreach (var socket in sockets) socket.Dispose();
            sockets.Clear();
        }
    }
}

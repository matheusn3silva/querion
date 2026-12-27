using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;

namespace Querion.Core.Drivers;

/// <summary>O que os drivers próprios têm em comum ao conectar.</summary>
internal static class Network
{
    /// <summary>Os testes desligam, para um servidor falso neste computador valer como um da rede.</summary>
    internal static bool TrustsThisComputer { get; set; } = true;

    /// <summary>O servidor está neste computador, então nada passa pela rede.</summary>
    public static bool IsLocal(IPAddress address) => TrustsThisComputer && IPAddress.IsLoopback(address);

    /// <summary>O IPv4 vem antes: um servidor que não escuta no IPv6 faria o Windows insistir por dois segundos.</summary>
    public static IEnumerable<IPAddress> Sort(IEnumerable<IPAddress> addresses) =>
        addresses.OrderBy(address => address.AddressFamily == AddressFamily.InterNetwork ? 0 : 1);

    /// <summary>Percebe uma conexão morta em cerca de 40 segundos, em vez de duas horas.</summary>
    public static void KeepAlive(Socket socket)
    {
        socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true);
        if (Environment.OSVersion.Platform != PlatformID.Win32NT) return;

        var values = new byte[12];
        BitConverter.GetBytes(1).CopyTo(values, 0);
        BitConverter.GetBytes(30_000).CopyTo(values, 4);
        BitConverter.GetBytes(1_000).CopyTo(values, 8);
        socket.IOControl(IOControlCode.KeepAliveValues, values, null);
    }
}

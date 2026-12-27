using System;
using System.Globalization;
using System.Linq;
using System.Security;
using Querion.Core;

namespace Querion.Oracle.Protocol;

/// <summary>Para onde e como conectar.</summary>
internal sealed class OraOptions(
    string host, int port, string service, string user, SecureString? password, bool trustsAnyCertificate, bool allowsUnencrypted)
{
    private const int DefaultPort = 1521;

    public string Host { get; } = host;

    public int Port { get; } = port;

    /// <summary>Nome do serviço, como ORCL ou XEPDB1.</summary>
    public string Service { get; } = service;

    public string User { get; } = user;

    public SecureString? Password { get; } = password;

    public bool TrustsAnyCertificate { get; } = trustsAnyCertificate;

    public bool AllowsUnencrypted { get; } = allowsUnencrypted;

    /// <summary>O serviço vem do campo próprio ou, se ele estiver vazio, do endereço, depois da barra.</summary>
    public static OraOptions Create(ConnectionSettings settings)
    {
        ParseServer(settings.Server, out var host, out var port, out var service);
        return new OraOptions(
            host, port, string.IsNullOrWhiteSpace(settings.Database) ? service : settings.Database!.Trim(), settings.User ?? "", settings.Password,
            settings.TrustsAnyCertificate, settings.AllowsUnencrypted);
    }

    /// <summary>Entende "servidor", "servidor:1521", "servidor:1521/servico" e "[::1]:1521/servico".</summary>
    public static void ParseServer(string server, out string host, out int port, out string service)
    {
        host = server.Trim();
        if (host.StartsWith("//", StringComparison.Ordinal)) host = host.Substring(2);
        port = DefaultPort;
        service = "";
        var slash = host.IndexOf('/');
        if (slash >= 0)
        {
            service = host.Substring(slash + 1).Trim();
            host = host.Substring(0, slash).Trim();
        }

        var bracket = host.StartsWith("[", StringComparison.Ordinal) ? host.IndexOf(']') : -1;
        var separator = host.LastIndexOfAny([':', ',']);

        // Mais de um ":" sem colchetes é um endereço IPv6, e não uma porta.
        var hasPort = separator > bracket && (bracket >= 0 || host[separator] == ',' || host.IndexOf(':') == separator);
        if (hasPort && ushort.TryParse(host.Substring(separator + 1).Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number > 0)
        {
            port = number;
            host = host.Substring(0, separator).Trim();
        }

        if (bracket > 0) host = host.Substring(1, bracket - 1);
    }

    /// <summary>
    /// Pedido de conexão no formato da Oracle. Um parêntese no nome mudaria o sentido do pedido, então é recusado.
    /// </summary>
    public string Describe()
    {
        if (Service.Length == 0) throw new OraConnectionException(OraProblem.InvalidService, "O nome do serviço não foi informado.");
        if (new[] { Host, Service }.Any(text => text.Any(c => c is '(' or ')' or '=' or '\'' or '"' or '\\' || char.IsControl(c))))
        {
            throw new OraConnectionException(OraProblem.InvalidService, "O servidor ou o serviço tem um caractere que não é aceito.");
        }

        return $"(DESCRIPTION=(ADDRESS=(PROTOCOL=tcp)(HOST={Host})(PORT={Port.ToString(CultureInfo.InvariantCulture)}))"
            + $"(CONNECT_DATA=(SERVICE_NAME={Service})(CID=(PROGRAM=Querion)(HOST={Clean(Environment.MachineName)})(USER={Clean(Environment.UserName)}))))";
    }

    /// <summary>Nome do computador ou da conta, só para o administrador do banco reconhecer.</summary>
    private static string Clean(string text) => new(text.Where(c => char.IsLetterOrDigit(c) || c is '-' or '_' or '.').ToArray());
}

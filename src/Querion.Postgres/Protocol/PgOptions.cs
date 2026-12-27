using System;
using System.Globalization;
using System.Security;
using Querion.Core;

namespace Querion.Postgres.Protocol;

/// <summary>Para onde e como conectar.</summary>
internal sealed class PgOptions(
    string host, int port, string database, string user, SecureString? password, bool trustsAnyCertificate, bool allowsUnencrypted)
{
    private const int DefaultPort = 5432;

    /// <summary>Banco que toda instalação tem. Dele dá para listar os outros.</summary>
    private const string DefaultDatabase = "postgres";

    public string Host { get; } = host;

    public int Port { get; } = port;

    public string Database { get; } = database;

    public string User { get; } = user;

    public SecureString? Password { get; } = password;

    public bool TrustsAnyCertificate { get; } = trustsAnyCertificate;

    public bool AllowsUnencrypted { get; } = allowsUnencrypted;

    public static PgOptions Create(ConnectionSettings settings, string? database)
    {
        ParseServer(settings.Server, out var host, out var port);
        return new PgOptions(
            host, port, database ?? DefaultDatabase, settings.User ?? "", settings.Password, settings.TrustsAnyCertificate, settings.AllowsUnencrypted);
    }

    public PgOptions WithDatabase(string database) => new(Host, Port, database, User, Password, TrustsAnyCertificate, AllowsUnencrypted);

    /// <summary>Entende "servidor", "servidor:5433", "servidor,5433" e "[::1]:5433".</summary>
    public static void ParseServer(string server, out string host, out int port)
    {
        host = server.Trim();
        port = DefaultPort;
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
}

using System.Security;

namespace Querion.Core;

/// <summary>Dados de uma conexão. Ficam só na memória.</summary>
internal sealed class ConnectionSettings(
    string server,
    string? database = null,
    string? user = null,
    SecureString? password = null,
    bool trustsAnyCertificate = false,
    bool allowsUnencrypted = false)
{
    public string Server { get; } = server;

    /// <summary>Banco inicial, ou nulo para usar o padrão do usuário.</summary>
    public string? Database { get; } = database;

    /// <summary>Usuário do banco, ou nulo para entrar com a conta do Windows.</summary>
    public string? User { get; } = user;

    public SecureString? Password { get; } = password;

    /// <summary>O usuário escolheu "Conectar mesmo assim" no aviso de identidade do servidor.</summary>
    public bool TrustsAnyCertificate { get; } = trustsAnyCertificate;

    /// <summary>O usuário escolheu "Conectar mesmo assim" no aviso de servidor sem criptografia.</summary>
    public bool AllowsUnencrypted { get; } = allowsUnencrypted;

    public ConnectionSettings TrustingAnyCertificate() => new(Server, Database, User, Password, true, AllowsUnencrypted);

    public ConnectionSettings AllowingUnencrypted() => new(Server, Database, User, Password, TrustsAnyCertificate, true);
}

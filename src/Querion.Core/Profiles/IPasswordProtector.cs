using System.Security;

namespace Querion.Core.Profiles;

/// <summary>Protege a senha com a conta do Windows.</summary>
internal interface IPasswordProtector
{
    /// <summary>
    /// Protege a senha para um servidor e um usuário. Se alguém trocar o servidor no arquivo, a senha
    /// deixa de valer, em vez de ser enviada a outro lugar.
    /// </summary>
    string Protect(SecureString password, string server, string user);

    /// <returns>Nulo quando a senha é de outra conta, de outro computador ou de outro servidor.</returns>
    SecureString? Unprotect(string protectedPassword, string server, string user);
}

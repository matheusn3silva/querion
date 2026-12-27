using System;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.Cryptography;
using System.Text;
using Querion.Core.Profiles;

namespace Querion.UI;

/// <summary>Usa a proteção de dados do Windows: só a mesma conta, no mesmo computador, abre a senha.</summary>
internal sealed class DpapiPasswordProtector : IPasswordProtector
{
    public string Protect(SecureString password, string server, string user)
    {
        var pointer = IntPtr.Zero;
        var plain = new byte[password.Length * 2];
        try
        {
            pointer = Marshal.SecureStringToGlobalAllocUnicode(password);
            Marshal.Copy(pointer, plain, 0, plain.Length);
            return Convert.ToBase64String(ProtectedData.Protect(plain, GetEntropy(server, user), DataProtectionScope.CurrentUser));
        }
        finally
        {
            Array.Clear(plain, 0, plain.Length);
            if (pointer != IntPtr.Zero) Marshal.ZeroFreeGlobalAllocUnicode(pointer);
        }
    }

    public SecureString? Unprotect(string protectedPassword, string server, string user)
    {
        byte[] plain;
        try
        {
            plain = ProtectedData.Unprotect(Convert.FromBase64String(protectedPassword), GetEntropy(server, user), DataProtectionScope.CurrentUser);
        }
        catch (Exception error) when (error is CryptographicException or FormatException)
        {
            return null;
        }

        var password = new SecureString();
        for (var i = 0; i + 1 < plain.Length; i += 2) password.AppendChar((char)(plain[i] | (plain[i + 1] << 8)));
        Array.Clear(plain, 0, plain.Length);
        password.MakeReadOnly();
        return password;
    }

    /// <summary>Amarra a senha ao servidor e ao usuário.</summary>
    private static byte[] GetEntropy(string server, string user) =>
        Encoding.UTF8.GetBytes("Querion\n" + server.ToUpperInvariant() + "\n" + user);
}

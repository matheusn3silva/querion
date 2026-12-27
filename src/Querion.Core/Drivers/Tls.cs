using System;
using System.IO;
using System.Linq;
using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Threading.Tasks;

namespace Querion.Core.Drivers;

/// <summary>O Windows não confia no certificado do servidor. A mensagem diz o motivo.</summary>
internal sealed class UntrustedCertificateException(string reason) : Exception(reason);

/// <summary>Criptografia do Windows, com as mesmas regras em todos os drivers próprios.</summary>
internal static class Tls
{
    /// <param name="inner">Conexão aberta. Continua sendo de quem chama.</param>
    /// <param name="host">Nome que precisa estar no certificado.</param>
    /// <param name="trustsAnyCertificate">O usuário aceitou o aviso, ou o servidor está neste computador.</param>
    public static async Task<SslStream> OpenAsync(Stream inner, string host, bool trustsAnyCertificate)
    {
        string? distrust = null;
        var secure = new SslStream(inner, leaveInnerStreamOpen: true, (_, _, chain, errors) =>
        {
            if (errors == SslPolicyErrors.None || trustsAnyCertificate) return true;
            distrust = Describe(errors, chain);
            return false;
        });
        try
        {
            // No .NET 4.6.2 não existe a opção de deixar o Windows escolher a versão.
            await secure.AuthenticateAsClientAsync(host, null, SslProtocols.Tls12, checkCertificateRevocation: false).ConfigureAwait(false);
            return secure;
        }
        catch (Exception error)
        {
            secure.Dispose();
            if (error is AuthenticationException && distrust is not null) throw new UntrustedCertificateException(distrust);
            throw;
        }
    }

    private static string Describe(SslPolicyErrors errors, X509Chain? chain)
    {
        var reasons = (chain?.ChainStatus ?? []).Select(status => status.StatusInformation.Trim()).Where(text => text.Length > 0).ToList();
        if ((errors & SslPolicyErrors.RemoteCertificateNameMismatch) != 0) reasons.Insert(0, "O nome no certificado não é o do servidor informado.");
        return reasons.Count > 0 ? string.Join(Environment.NewLine, reasons.Distinct()) : errors.ToString();
    }
}

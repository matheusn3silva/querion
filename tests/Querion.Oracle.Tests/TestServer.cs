using System;
using System.Security;
using System.Threading;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Querion.Core;
using Querion.Oracle.Protocol;

namespace Querion.Oracle.Tests;

/// <summary>
/// Oracle de verdade, informado em QUERION_ORACLE (servidor:porta/serviço) e QUERION_ORACLE_SENHA. O usuário é o
/// system. No GitHub Actions, sempre existe.
/// </summary>
internal static class TestServer
{
    public const string User = "system";

    public static string Address => Environment.GetEnvironmentVariable("QUERION_ORACLE") ?? "";

    public static string Password => Environment.GetEnvironmentVariable("QUERION_ORACLE_SENHA") ?? "";

    public static void Require()
    {
        if (Address.Length > 0) return;

        // No GitHub, a falta do servidor não pode passar despercebida.
        if (Environment.GetEnvironmentVariable("QUERION_EXIGE_ORACLE") == "true") Assert.Fail("QUERION_ORACLE não foi definido.");
        Assert.Inconclusive("Defina QUERION_ORACLE para testar com um banco de verdade.");
    }

    public static OraSession Open(string? user = null, string? password = null, string? service = null) =>
        OraSession.Open(
            OraOptions.Create(new ConnectionSettings(Address, service, user ?? User, ToSecureString(password ?? Password)), service), _ => { }, CancellationToken.None);

    public static SecureString ToSecureString(string text)
    {
        var secure = new SecureString();
        foreach (var character in text) secure.AppendChar(character);
        secure.MakeReadOnly();
        return secure;
    }
}

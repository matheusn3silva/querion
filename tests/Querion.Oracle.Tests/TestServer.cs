using System;
using System.Globalization;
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

    /// <summary>Os registros são grandes, e os primeiros bastam para achar a causa.</summary>
    private const int MaximumTraces = 12;

    private static Relay? relay;
    private static int shownTraces;

    public static string Address => Environment.GetEnvironmentVariable("QUERION_ORACLE") ?? "";

    public static string Password => Environment.GetEnvironmentVariable("QUERION_ORACLE_SENHA") ?? "";

    public static void Require()
    {
        if (Address.Length > 0) return;

        // No GitHub, a falta do servidor não pode passar despercebida.
        if (Environment.GetEnvironmentVariable("QUERION_EXIGE_ORACLE") == "true") Assert.Fail("QUERION_ORACLE não foi definido.");
        Assert.Inconclusive("Defina QUERION_ORACLE para testar com um banco de verdade.");
    }

    /// <summary>Começa a registrar a conversa de um teste.</summary>
    public static void StartRelay()
    {
        var (server, _) = Split();
        var colon = server.LastIndexOf(':');
        relay = new Relay(server.Substring(0, colon), int.Parse(server.Substring(colon + 1), CultureInfo.InvariantCulture));
    }

    /// <summary>Encerra o registro. Se o teste falhou, mostra os últimos pacotes.</summary>
    public static void StopRelay(TestContext context)
    {
        if (relay is null) return;
        if (context.CurrentTestOutcome != UnitTestOutcome.Passed && shownTraces++ < MaximumTraces) context.WriteLine(relay.Trace());
        relay.Dispose();
        relay = null;
    }

    public static OraSession Open(string? user = null, string? password = null, string? service = null)
    {
        var address = relay is null ? Address : $"127.0.0.1:{relay.Port}/{Split().Service}";
        var settings = new ConnectionSettings(address, service, user ?? User, ToSecureString(password ?? Password));
        return OraSession.Open(OraOptions.Create(settings, service), _ => { }, CancellationToken.None);
    }

    private static (string Server, string Service) Split()
    {
        var slash = Address.IndexOf('/');
        return (Address.Substring(0, slash), Address.Substring(slash + 1));
    }

    public static SecureString ToSecureString(string text)
    {
        var secure = new SecureString();
        foreach (var character in text) secure.AppendChar(character);
        secure.MakeReadOnly();
        return secure;
    }
}

using System;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Querion.Core;
using Querion.Core.Drivers;

namespace Querion.Oracle.Tests;

/// <summary>
/// A criptografia com um Oracle de verdade. Quem confirma é o servidor. QUERION_ORACLE_REDE diz como ele foi
/// configurado; sem ela, é como o Oracle vem de fábrica.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class NetworkTests : OracleTest
{
    private const string Protection =
        "SELECT LISTAGG(network_service_banner, '; ') WITHIN GROUP (ORDER BY network_service_banner) FROM v$session_connect_info "
        + "WHERE sid = SYS_CONTEXT('USERENV', 'SID')";

    protected override void Prepare() => Network.TrustsThisComputer = false;

    [TestMethod]
    public async Task O_servidor_confirma_a_criptografia()
    {
        var settings = TestServer.Settings();
        switch (Environment.GetEnvironmentVariable("QUERION_ORACLE_REDE"))
        {
            case "recusada":
                Assert.AreEqual("Esta conexão não usa criptografia", await TestServer.FailToConnectAsync(settings));
                await CheckAsync(settings.AllowingUnencrypted(), "tcp", isNative: false);
                break;
            case "tcps":
                Assert.AreEqual("Não foi possível confirmar a identidade deste servidor", await TestServer.FailToConnectAsync(settings));
                await CheckAsync(settings.TrustingAnyCertificate(), "tcps", isNative: false);

                var withoutPrefix = new ConnectionSettings(settings.Server.Replace("tcps://", ""), null, settings.User, settings.Password);
                Assert.AreEqual("A resposta não parece ser de um Oracle", await TestServer.FailToConnectAsync(withoutPrefix));
                break;
            case "carteira":
                Assert.AreEqual("Não foi possível criar uma conexão segura", await TestServer.FailToConnectAsync(settings.TrustingAnyCertificate()));
                break;
            default:
                await CheckAsync(settings, "tcp", isNative: true);
                break;
        }
    }

    private async Task CheckAsync(ConnectionSettings settings, string protocol, bool isNative)
    {
        using var session = await TestServer.ConnectAsync(settings);
        var services = await TestServer.ReadAsync(session, Protection) ?? "";
        var network = await TestServer.ReadAsync(session, "SELECT SYS_CONTEXT('USERENV', 'NETWORK_PROTOCOL') FROM dual");
        TestContext.WriteLine($"{network}: {services}");
        Assert.AreEqual(protocol, network);
        Assert.AreEqual(isNative, services.IndexOf("AES256 encryption", StringComparison.OrdinalIgnoreCase) >= 0, services);
        Assert.AreEqual(isNative, Regex.IsMatch(services, "SHA(1|256) crypto-checksumming", RegexOptions.IgnoreCase), services);
    }
}

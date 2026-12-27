using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Querion.Core;
using Querion.Core.Drivers;
using Querion.Oracle.Protocol;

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
                Assert.AreEqual("O servidor fechou a conexão sem responder", await TestServer.FailToConnectAsync(withoutPrefix));
                break;
            case "carteira":
                Assert.AreEqual("Não foi possível criar uma conexão segura", await TestServer.FailToConnectAsync(settings.TrustingAnyCertificate()));
                break;
            case "atualizada":
                Assert.AreEqual("Este servidor exige uma criptografia que o Querion não tem", await TestServer.FailToConnectAsync(settings));
                break;
            default:
                // O Oracle 11 combina a chave com números curtos, e a tela avisa.
                var isWeak = ReadKeyBits(settings.AllowingUnencrypted()) < 1024;
                if (isWeak) Assert.AreEqual("A criptografia deste servidor é fraca", await TestServer.FailToConnectAsync(settings));
                await CheckAsync(isWeak ? settings.AllowingUnencrypted() : settings, "tcp", isNative: true);
                break;
        }
    }

    /// <summary>Lê, na resposta do servidor, o tamanho dos números que combinam a chave.</summary>
    private int ReadKeyBits(ConnectionSettings settings)
    {
        using (TestServer.Open(settings))
        {
            var answer = Regex.Match(TestServer.Trace(), "servidor [0-9]+: ([0-9a-f]*deadbeef[0-9a-f]*)").Groups[1].Value;
            var packet = Enumerable.Range(0, answer.Length / 2).Select(i => Convert.ToByte(answer.Substring(i * 2, 2), 16)).ToArray();
            var stream = new OraStream(new MemoryStream(packet)) { HasLongHeaders = packet[0] == 0 && packet[1] == 0 };
            stream.ReadPacket();
            var bits = OraNegotiation.Read(stream)[3][5].Length * 8;
            TestContext.WriteLine($"Chave combinada com {bits} bits");
            return bits;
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

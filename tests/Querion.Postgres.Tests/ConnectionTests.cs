using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Querion.Core;
using Querion.Core.Execution;
using Querion.Core.Drivers;
using Querion.Postgres.Protocol;

namespace Querion.Postgres.Tests;

/// <summary>A senha e os dados só saem quando a conexão merece.</summary>
[TestClass]
[DoNotParallelize]
public sealed class ConnectionTests
{
    private const int OpenPassword = 3;
    private const int Md5 = 5;
    private const int Sspi = 9;
    private const int Sasl = 10;

    private readonly PostgresProvider provider = new();

    [TestInitialize]
    public void Trata_o_servidor_falso_como_um_da_rede() => Network.TrustsThisComputer = false;

    [TestCleanup]
    public void Volta_ao_normal() => Network.TrustsThisComputer = true;

    [TestMethod]
    public async Task Certificado_desconhecido_impede_qualquer_envio()
    {
        using var server = new FakePostgres(hasTls: true);
        var error = await FailToConnectAsync(CreateSettings(server));
        Assert.AreEqual(DatabaseErrorKind.UntrustedCertificate, error.Kind, error.Original);
        Assert.IsEmpty(server.Received);
    }

    [TestMethod]
    public async Task Servidor_sem_criptografia_impede_qualquer_envio()
    {
        using var server = new FakePostgres(hasTls: false);
        var error = await FailToConnectAsync(CreateSettings(server));
        Assert.AreEqual(DatabaseErrorKind.Unencrypted, error.Kind, error.Original);
        Assert.AreEqual("Este servidor não usa criptografia", error.Title);
        Assert.IsEmpty(server.Received);
    }

    /// <summary>Aceitar um risco não aceita o outro.</summary>
    [TestMethod]
    public async Task Cada_aviso_vale_so_para_o_seu_risco()
    {
        using var open = new FakePostgres(hasTls: false);
        Assert.AreEqual(DatabaseErrorKind.Unencrypted, (await FailToConnectAsync(CreateSettings(open).TrustingAnyCertificate())).Kind);
        using var secure = new FakePostgres(hasTls: true);
        Assert.AreEqual(DatabaseErrorKind.UntrustedCertificate, (await FailToConnectAsync(CreateSettings(secure).AllowingUnencrypted())).Kind);
        Assert.IsEmpty(open.Received.Concat(secure.Received).ToList());
    }

    [TestMethod]
    public async Task A_senha_aberta_nunca_vai_sem_criptografia()
    {
        using var server = new FakePostgres(hasTls: false, FakePostgres.Authentication(OpenPassword));
        var error = await FailToConnectAsync(CreateSettings(server).AllowingUnencrypted());
        Assert.AreEqual("Este servidor pede a senha sem nenhuma proteção", error.Title);
        Assert.HasCount(1, server.Received);
        StringAssert.Contains(server.Received[0], "application_name\0Querion");
        AssertNoPassword(server);
    }

    [TestMethod]
    public async Task A_senha_aberta_so_vai_dentro_da_criptografia()
    {
        using var server = new FakePostgres(hasTls: true, FakePostgres.Authentication(OpenPassword), FakePostgres.Message('E', [0]));
        await FailToConnectAsync(CreateSettings(server).TrustingAnyCertificate());
        Assert.AreEqual("psenha-de-teste\0", server.Received[1]);
    }

    [TestMethod]
    public async Task O_MD5_nao_envia_a_senha()
    {
        using var server = new FakePostgres(hasTls: false, FakePostgres.Authentication(Md5, "sal!"), FakePostgres.Message('E', [0]));
        await FailToConnectAsync(CreateSettings(server).AllowingUnencrypted());
        StringAssert.StartsWith(server.Received[1], "pmd5");
        AssertNoPassword(server);
    }

    [TestMethod]
    public async Task Servidor_que_aceita_sem_provar_a_senha_e_recusado()
    {
        using var server = new FakePostgres(hasTls: false, FakePostgres.Authentication(Sasl, "SCRAM-SHA-256\0\0"), FakePostgres.Authentication(0));
        var error = await FailToConnectAsync(CreateSettings(server).AllowingUnencrypted());
        Assert.AreEqual("Este servidor não provou que é o verdadeiro", error.Title);
        AssertNoPassword(server);
    }

    [TestMethod]
    [DataRow(Sspi, "")]
    [DataRow(Sasl, "OUTRO\0\0")]
    public async Task Login_desconhecido_e_explicado(int kind, string rest)
    {
        using var server = new FakePostgres(hasTls: false, FakePostgres.Authentication(kind, rest));
        var error = await FailToConnectAsync(CreateSettings(server).AllowingUnencrypted());
        StringAssert.StartsWith(error.Title, "Este servidor não aceita login por senha");
        AssertNoPassword(server);
    }

    /// <summary>Uma resposta enorme de outro programa não pode encher a memória.</summary>
    [TestMethod]
    public async Task Resposta_de_outro_programa_e_recusada()
    {
        using var server = new FakePostgres(hasTls: false, "HTTP/1.1 400 Bad Request"u8.ToArray());
        var error = await FailToConnectAsync(CreateSettings(server).AllowingUnencrypted());
        Assert.AreEqual("A resposta não parece ser de um PostgreSQL", error.Title);
    }

    [TestMethod]
    public async Task Porta_fechada_e_explicada()
    {
        var error = await FailToConnectAsync(new ConnectionSettings("127.0.0.1:1", null, "usuario-exemplo"));
        Assert.AreEqual("O servidor não aceitou a conexão", error.Title);
    }

    [TestMethod]
    public async Task Cancelar_interrompe_um_servidor_que_nao_responde()
    {
        using var server = new FakePostgres(hasTls: false);
        using var cancellation = new CancellationTokenSource(300);
        await Assert.ThrowsExactlyAsync<OperationCanceledException>(
            () => PgSession.OpenAsync(PgOptions.Create(CreateSettings(server).AllowingUnencrypted(), null), _ => { }, cancellation.Token));
    }

    private static void AssertNoPassword(FakePostgres server) =>
        Assert.IsFalse(server.Received.Any(message => message.Contains("senha-de-teste")), "A senha foi enviada aberta.");

    private static ConnectionSettings CreateSettings(FakePostgres server) =>
        new(server.Address, null, "usuario-exemplo", TestServer.ToSecureString("senha-de-teste"));

    private async Task<DatabaseError> FailToConnectAsync(ConnectionSettings settings)
    {
        try
        {
            using var session = await DatabaseSession.ConnectAsync(provider, settings, CancellationToken.None);
        }
        catch (Exception error)
        {
            return provider.Describe(error, null);
        }

        throw new AssertFailedException("A conexão deveria falhar.");
    }
}

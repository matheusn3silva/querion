using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Querion.Core;
using Querion.Core.Drivers;
using Querion.Oracle.Protocol;

namespace Querion.Oracle.Tests;

/// <summary>A criptografia da conexão, com um servidor falso que mostra o que passou pela rede.</summary>
[TestClass]
[DoNotParallelize]
public sealed class EncryptionTests
{
    [TestInitialize]
    public void Vale_como_servidor_da_rede() => Network.TrustsThisComputer = false;

    [TestCleanup]
    public void Volta_ao_normal() => Network.TrustsThisComputer = true;

    /// <summary>Exemplos públicos do RC4: a RFC 6229 e o da palavra "Key".</summary>
    [TestMethod]
    [DataRow("0102030405", "B2396305F03DC027CCC3524A0A1118A8")]
    [DataRow("4B6579", "EB9F7781B734CA72A719")]
    public void Gera_a_sequencia_do_RC4(string key, string expected) =>
        Assert.AreEqual(expected, OraLogin.ToHex(new OraCipher.Rc4(OraLogin.FromHex(key)).Next(expected.Length / 2)));

    [TestMethod]
    [DataRow((int)OraEncryption.Aes256, (int)OraIntegrity.Sha256)]
    [DataRow((int)OraEncryption.Aes192, (int)OraIntegrity.Sha384)]
    [DataRow((int)OraEncryption.Aes128, (int)OraIntegrity.Sha512)]
    [DataRow((int)OraEncryption.Aes256, (int)OraIntegrity.Sha1)]
    [DataRow((int)OraEncryption.Aes256, (int)OraIntegrity.None)]
    [DataRow((int)OraEncryption.None, (int)OraIntegrity.Sha256)]
    public void Protege_e_abre_qualquer_tamanho(int encryption, int integrity)
    {
        var secret = OraNegotiation.Random(256);
        var seed = OraNegotiation.Random(32);
        using var client = new OraCipher((OraEncryption)encryption, (OraIntegrity)integrity, secret, seed);
        using var server = new OraCipher((OraEncryption)encryption, (OraIntegrity)integrity, secret, seed, isServer: true);
        for (var size = 1; size < 70; size++)
        {
            // Os dois lados trocam as chaves da prova depois de um cancelamento.
            if (size % 20 == 0)
            {
                client.Restart();
                server.Restart();
            }

            foreach (var (from, to) in new[] { (client, server), (server, client) })
            {
                var plain = OraNegotiation.Random(size);
                var sent = from.Protect([9, .. plain], 1, size);
                Assert.IsLessThanOrEqualTo(size + from.Overhead, sent.Length);
                byte[] received = [7, 7, .. sent];
                Assert.AreEqual(size, to.Unprotect(received, 2, sent.Length));
                CollectionAssert.AreEqual(plain, received.Skip(2).Take(size).ToArray());
            }
        }
    }

    [TestMethod]
    public void Percebe_dados_alterados_ou_repetidos()
    {
        var secret = OraNegotiation.Random(256);
        var seed = OraNegotiation.Random(32);
        using var client = new OraCipher(OraEncryption.Aes256, OraIntegrity.Sha256, secret, seed);
        using var server = new OraCipher(OraEncryption.Aes256, OraIntegrity.Sha256, secret, seed, isServer: true);
        var sent = client.Protect(new byte[50], 0, 50);
        Assert.AreEqual(50, server.Unprotect((byte[])sent.Clone(), 0, sent.Length));
        Assert.ThrowsExactly<IOException>(() => server.Unprotect((byte[])sent.Clone(), 0, sent.Length), "O mesmo pacote não vale duas vezes.");
        foreach (var size in new[] { 1, 2, 5, 18, sent.Length - 1 })
        {
            Assert.ThrowsExactly<IOException>(() => server.Unprotect((byte[])sent.Clone(), 0, size));
        }
    }

    [TestMethod]
    [DataRow((int)OraEncryption.Aes256, (int)OraIntegrity.Sha256)]
    [DataRow((int)OraEncryption.Aes128, (int)OraIntegrity.Sha1)]
    [DataRow((int)OraEncryption.Aes256, (int)OraIntegrity.None)]
    public void Combina_a_criptografia_do_Oracle_sem_perguntar(int encryption, int integrity)
    {
        using var server = new FakeOracle { Encryption = (OraEncryption)encryption, Integrity = (OraIntegrity)integrity };
        Assert.IsNotInstanceOfType<OraConnectionException>(Fail(server), "Não deveria avisar nada.");
        Assert.AreEqual("Querion", server.Greeting, "O servidor não conseguiu abrir a mensagem.");
        Assert.DoesNotContain("\u0001\u0006\0Querion", server.Network, "A mensagem passou aberta.");
    }

    [TestMethod]
    [DataRow(false, (int)OraIntegrity.None)]
    [DataRow(false, (int)OraIntegrity.Sha256)]
    [DataRow(true, (int)OraIntegrity.None)]
    public void Sem_criptografia_avisa_antes_do_login(bool refusesNegotiation, int integrity)
    {
        using var server = new FakeOracle { RefusesNegotiation = refusesNegotiation, Integrity = (OraIntegrity)integrity };
        Assert.AreEqual(OraProblem.Unencrypted, ((OraConnectionException)Fail(server)).Problem);
        Assert.IsNull(server.Greeting);

        Assert.IsNotInstanceOfType<OraConnectionException>(Fail(server, settings => settings.AllowingUnencrypted()));
        Assert.AreEqual("Querion", server.Greeting);
    }

    [TestMethod]
    public void Com_chave_curta_avisa_e_ainda_assim_usa_a_criptografia()
    {
        using var server = new FakeOracle { Encryption = OraEncryption.Aes256, Integrity = OraIntegrity.Sha1, HasShortKey = true };
        var refused = Fail(server);
        var described = new OracleProvider().Describe(refused, null);
        Assert.AreEqual("A criptografia deste servidor é fraca", described.Title);
        Assert.AreEqual(DatabaseErrorKind.Unencrypted, described.Kind);
        Assert.IsNull(server.Greeting);

        Assert.IsNotInstanceOfType<OraConnectionException>(Fail(server, settings => settings.AllowingUnencrypted()));
        Assert.AreEqual("Querion", server.Greeting);
        Assert.DoesNotContain("\u0001\u0006\0Querion", server.Network, "A mensagem passou aberta.");
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void No_TCPS_confere_o_certificado(bool restartsTls)
    {
        using var server = new FakeOracle { HasTls = true, RestartsTls = restartsTls };
        var refused = (OraConnectionException)Fail(server);
        Assert.AreEqual(OraProblem.UntrustedCertificate, refused.Problem);
        Assert.AreEqual(DatabaseErrorKind.UntrustedCertificate, new OracleProvider().Describe(refused, null).Kind);
        Assert.IsNull(server.Greeting);

        Assert.IsNotInstanceOfType<OraConnectionException>(Fail(server, settings => settings.TrustingAnyCertificate()));
        Assert.AreEqual("Querion", server.Greeting);
        Assert.DoesNotContain("SERVICE_NAME", server.Network, "Nem o nome do serviço pode passar aberto.");
    }

    [TestMethod]
    public void Sugere_o_TCPS_quando_o_servidor_desliga_sem_responder()
    {
        using var server = new FakeOracle { HasTls = true };
        var described = new OracleProvider().Describe(Fail(server, settings => new ConnectionSettings(settings.Server.Replace("tcps://", ""), settings.Database, settings.User, settings.Password)), null);
        Assert.AreEqual("O servidor fechou a conexão sem responder", described.Title);
        StringAssert.Contains(described.Advice, "tcps://");
    }

    [TestMethod]
    public void Percebe_uma_resposta_alterada_no_caminho()
    {
        using var server = new FakeOracle { Encryption = OraEncryption.Aes256, Integrity = OraIntegrity.Sha256, Tampers = true };
        StringAssert.Contains(((IOException)Fail(server)).Message, "alterados no caminho");
    }

    [TestMethod]
    public void Explica_a_criptografia_incompativel()
    {
        using var server = new FakeOracle { Error = 12660 };
        var described = new OracleProvider().Describe(Fail(server), null);
        Assert.AreEqual("Este servidor exige uma criptografia que o Querion não tem", described.Title);
        Assert.AreEqual("ORA-12660", described.Original);
    }

    /// <summary>Conecta e devolve o erro. O servidor falso sempre desliga depois da primeira mensagem.</summary>
    private static Exception Fail(FakeOracle server, Func<ConnectionSettings, ConnectionSettings>? change = null)
    {
        var settings = new ConnectionSettings(
            $"{(server.HasTls ? "tcps://" : "")}127.0.0.1:{server.Port}", "EXEMPLO", "usuario", TestServer.ToSecureString("senha-de-teste"));
        try
        {
            using var session = OraSession.Open(OraOptions.Create(change?.Invoke(settings) ?? settings), _ => { }, CancellationToken.None);
        }
        catch (Exception error)
        {
            Assert.DoesNotContain("senha-de-teste", server.Network);
            return error;
        }

        throw new AssertFailedException("O servidor falso não completa um login.");
    }
}

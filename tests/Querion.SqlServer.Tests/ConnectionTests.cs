using System;
using System.Data.SqlClient;
using System.Security;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Querion.Core;
using Querion.Core.Execution;

namespace Querion.SqlServer.Tests;

[TestClass]
public sealed class ConnectionTests
{
    private readonly SqlServerProvider provider = new();

    [TestMethod]
    public async Task Certificado_desconhecido_impede_o_envio_da_senha()
    {
        using var server = new FakeSqlServer();
        var error = await FailToConnectAsync(CreateSettings(server.Address));
        Assert.AreEqual(DatabaseErrorKind.UntrustedCertificate, error.Kind, error.Original);
        Assert.AreEqual("Não foi possível confirmar a identidade deste servidor", error.Title);
        Assert.AreEqual(0, server.Logins);
    }

    [TestMethod]
    public async Task Conectar_mesmo_assim_continua_com_criptografia()
    {
        using var server = new FakeSqlServer();
        var error = await FailToConnectAsync(CreateSettings(server.Address).TrustingAnyCertificate());

        // O servidor falso desliga depois do login, então a conexão falha, mas por outro motivo.
        Assert.AreEqual(DatabaseErrorKind.Other, error.Kind);
        Assert.IsGreaterThan(0, server.Handshakes);
        Assert.IsGreaterThan(0, server.Logins);
    }

    [TestMethod]
    public void A_senha_nao_entra_na_string_de_conexao()
    {
        using var connection = SqlServerProvider.CreateConnection(CreateSettings("servidor-exemplo"), "Vendas");
        var text = connection.ConnectionString;
        Assert.DoesNotContain("senha-de-teste", text);

        var parsed = new SqlConnectionStringBuilder(text);
        Assert.IsTrue(parsed.Encrypt);
        Assert.IsFalse(parsed.TrustServerCertificate);
        Assert.IsFalse(parsed.Pooling);
        Assert.AreEqual("Querion", parsed.ApplicationName);
    }

    [TestMethod]
    [DataRow(@"(localdb)\MSSQLLocalDB", false)]
    [DataRow(@"servidor-exemplo\(localdb)\x", true)]
    [DataRow("(localdb)", true)]
    [DataRow("(local)", true)]
    [DataRow("localhost", true)]
    [DataRow(".", true)]
    public void So_o_LocalDB_fica_sem_criptografia(string server, bool encrypted)
    {
        using var connection = SqlServerProvider.CreateConnection(new ConnectionSettings(server), null);
        Assert.AreEqual(encrypted, new SqlConnectionStringBuilder(connection.ConnectionString).Encrypt);
    }

    [TestMethod]
    public void O_nome_do_servidor_nao_muda_as_opcoes_de_seguranca()
    {
        const string name = "x;TrustServerCertificate=true;Encrypt=false";
        using var connection = SqlServerProvider.CreateConnection(CreateSettings(name), null);
        var parsed = new SqlConnectionStringBuilder(connection.ConnectionString);
        Assert.AreEqual(name, parsed.DataSource);
        Assert.IsTrue(parsed.Encrypt);
        Assert.IsFalse(parsed.TrustServerCertificate);
    }

    private static ConnectionSettings CreateSettings(string server)
    {
        var password = new SecureString();
        foreach (var character in "senha-de-teste") password.AppendChar(character);
        password.MakeReadOnly();
        return new ConnectionSettings(server, null, "usuario-exemplo", password);
    }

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

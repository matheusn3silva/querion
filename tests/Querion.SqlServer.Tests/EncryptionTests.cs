using System;
using System.Data.SqlClient;
using System.Linq;
using System.Security;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Querion.Core;
using Querion.Core.Execution;
using Querion.Core.Sql;

namespace Querion.SqlServer.Tests;

/// <summary>
/// Conexão com criptografia em um SQL Server recente. Só roda no fluxo "Servidores recentes", que instala o servidor
/// e diz em QUERION_CENARIO como ele foi configurado.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class EncryptionTests
{
    private const string Server = "tcp:localhost,1433";

    private static readonly string Scenario = Environment.GetEnvironmentVariable("QUERION_CENARIO") ?? "";

    public TestContext TestContext { get; set; } = null!;

    [ClassInitialize]
    public static void ExigeServidor(TestContext context)
    {
        if (Scenario.Length == 0) Assert.Inconclusive("Só roda no fluxo Servidores recentes.");
    }

    /// <summary>É o caso mais comum em servidor interno: a criptografia vale, mas ninguém garante quem é o servidor.</summary>
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task Certificado_proprio_pede_autorizacao_e_conecta_criptografado(bool withPassword)
    {
        RequireScenario("proprio", "exigida");
        var settings = CreateSettings(withPassword);
        var error = await FailAsync(settings);
        Assert.AreEqual(DatabaseErrorKind.UntrustedCertificate, error.Kind, error.Original);

        await AssertWorksAsync(settings.TrustingAnyCertificate());
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task Certificado_confiavel_conecta_sem_pergunta(bool withPassword)
    {
        RequireScenario("confiavel");
        await AssertWorksAsync(CreateSettings(withPassword));
    }

    [TestMethod]
    public async Task Senha_errada_tem_mensagem_propria()
    {
        RequireScenario("confiavel");
        var error = await FailAsync(new ConnectionSettings(Server, null, "sa", ToSecure("senha-errada")));
        Assert.AreEqual("Usuário ou senha incorretos", error.Title);
    }

    /// <summary>O driver do Windows não tem esse modo. O usuário precisa entender o motivo.</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Servidor_que_so_aceita_Strict_explica_o_motivo(bool trustsAnyCertificate)
    {
        RequireScenario("strict");
        var settings = CreateSettings(withPassword: true);
        var error = await FailAsync(trustsAnyCertificate ? settings.TrustingAnyCertificate() : settings);
        Assert.AreEqual("O servidor encerrou a conexão antes do login", error.Title);
        StringAssert.Contains(error.Advice, "“Strict”");
    }

    /// <summary>Confere a criptografia pelo lado do servidor, e o fluxo inteiro de uma alteração.</summary>
    private async Task AssertWorksAsync(ConnectionSettings settings)
    {
        using var session = await DatabaseSession.ConnectAsync(new SqlServerProvider(), settings, CancellationToken.None);
        var about = (await RunAsync(session, """
            SELECT c.encrypt_option, c.net_transport, CONVERT(varchar(20), SERVERPROPERTY('ProductVersion')), SUSER_SNAME()
            FROM sys.dm_exec_connections c WHERE c.session_id = @@SPID
            """)).Results[0];
        TestContext.WriteLine(string.Join(" | ", Enumerable.Range(0, 3).Select(i => about.GetValue(0, i))));
        Assert.AreEqual("TRUE", about.GetValue(0, 0));
        Assert.AreEqual("TCP", about.GetValue(0, 1));

        await RunAsync(session, "SELECT 1 AS Id INTO #x");
        var change = await RunAsync(session, "BEGIN TRAN UPDATE msdb.dbo.sysoperators SET enabled = 1 WHERE id = -1 COMMIT");
        Assert.AreEqual("Nenhuma linha foi alterada", change.Note?.Title, change.Note?.Original);

        if (!((string)about.GetValue(0, 2)!).StartsWith("17.")) return;

        // Tipos novos do 2025.
        var types = await RunAsync(session, """SELECT CAST('[1, 2.5]' AS vector(2)) AS v, CAST('{"a":1}' AS json) AS j""");
        Assert.AreEqual(QueryOutcome.Completed, types.Outcome, types.Note?.Original);
        for (var i = 0; i < 2; i++)
        {
            var column = types.Results[0].Columns[i];
            TestContext.WriteLine($"{column.Name}: {column.TypeName} = {CellText.FormatFull(types.Results[0].GetValue(0, i)!, column.TypeName)}");
        }
    }

    private async Task<DatabaseError> FailAsync(ConnectionSettings settings)
    {
        try
        {
            using var session = await DatabaseSession.ConnectAsync(new SqlServerProvider(), settings, CancellationToken.None);
        }
        catch (Exception error)
        {
            var native = (error.InnerException as System.ComponentModel.Win32Exception)?.NativeErrorCode;
            TestContext.WriteLine($"{error.GetType().Name} número {(error as SqlException)?.Number} nativo {native}: {error.Message}");
            return new SqlServerProvider().Describe(error, null);
        }

        Assert.Fail("Conectou, e não deveria.");
        return null!;
    }

    private static async Task<QueryRun> RunAsync(DatabaseSession session, string script)
    {
        var plan = TSqlDialect.Instance.CreatePlan(script, 1);
        Assert.IsNull(plan.Problem, plan.Problem?.Title);
        plan.Authorize();
        var run = session.Start(plan, 1000);
        await run.Completion;
        Assert.AreEqual(QueryOutcome.Completed, run.Outcome, run.Note?.Original);
        return run;
    }

    private static ConnectionSettings CreateSettings(bool withPassword) => withPassword
        ? new ConnectionSettings(Server, null, "sa", ToSecure(Environment.GetEnvironmentVariable("QUERION_SENHA")!))
        : new ConnectionSettings(Server);

    private static SecureString ToSecure(string text)
    {
        var secure = new SecureString();
        foreach (var letter in text) secure.AppendChar(letter);
        secure.MakeReadOnly();
        return secure;
    }

    private static void RequireScenario(params string[] scenarios)
    {
        if (!scenarios.Contains(Scenario)) Assert.Inconclusive($"Não se aplica ao cenário {Scenario}.");
    }
}

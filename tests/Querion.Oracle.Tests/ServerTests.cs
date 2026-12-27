using System;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Querion.Core;
using Querion.Core.Drivers;
using Querion.Core.Execution;
using Querion.Oracle.Protocol;
using Querion.Oracle.Sql;

namespace Querion.Oracle.Tests;

/// <summary>O programa conversando com um Oracle de verdade.</summary>
[TestClass]
[DoNotParallelize]
public sealed class ServerTests : OracleTest
{
    private const string GetId = "SELECT SYS_CONTEXT('USERENV', 'SESSIONID') FROM dual";

    [TestMethod]
    [DataRow("DATE '2026-12-27'", "27/12/2026 00:00:00")]
    [DataRow("TIMESTAMP '2026-12-27 10:42:20.5'", "27/12/2026 10:42:20,5")]
    [DataRow("TIMESTAMP '2026-12-27 10:42:20 -03:00'", "27/12/2026 10:42:20 -03:00")]
    [DataRow("DATE '-0044-03-15'", "-0044-03-15 00:00:00")]
    [DataRow("1234567.890", "1234567,89")]
    [DataRow("CAST(0.1 AS BINARY_DOUBLE)", "0,1")]
    [DataRow("'ação € 😀'", "ação € 😀")]
    [DataRow("HEXTORAW('DEADBEEF')", "0xDEADBEEF")]
    public async Task Mostra_cada_tipo(string expression, string shown)
    {
        using var session = await TestServer.ConnectAsync();
        var run = await TestServer.RunAsync(session, $"SELECT {expression}, NULL FROM dual");
        Assert.AreEqual(QueryOutcome.Completed, run.Outcome, run.Note?.Original);
        var result = run.Results[0];
        Assert.IsNull(result.GetValue(0, 1));
        var previous = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = new CultureInfo("pt-BR", useUserOverride: false);
        try
        {
            Assert.AreEqual(shown, CellText.FormatFull(result.GetValue(0, 0)!, result.Columns[0].TypeName));
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [TestMethod]
    public async Task Resultados_sem_linhas_ou_com_nomes_repetidos()
    {
        using var session = await TestServer.ConnectAsync();
        var run = await TestServer.RunAsync(session, "SELECT 1 AS n FROM dual WHERE 1 = 0; SELECT 1 AS n, 2 AS n FROM dual");
        Assert.AreEqual(QueryOutcome.Completed, run.Outcome, run.Note?.Original);
        Assert.AreEqual(0, run.Results[0].RowCount);
        Assert.AreEqual("N,N", string.Join(",", run.Results[1].Columns.Select(c => c.Name)));
    }

    [TestMethod]
    public async Task Cancela_consulta_longa_em_ate_um_segundo_e_mantem_a_conexao()
    {
        using var session = await TestServer.ConnectAsync();
        var before = await TestServer.ReadAsync(session, GetId);
        var run = TestServer.Start(session, TestServer.Endless);
        await Task.Delay(1000);
        Assert.AreEqual(QueryOutcome.Running, run.Outcome);
        var clock = Stopwatch.StartNew();
        await session.StopAsync();
        TestContext.WriteLine($"Cancelou em {clock.ElapsedMilliseconds} ms");
        Assert.IsLessThan(1000, clock.ElapsedMilliseconds);
        Assert.AreEqual(QueryOutcome.Cancelled, run.Outcome);
        Assert.AreEqual(before, await TestServer.ReadAsync(session, GetId));
    }

    [TestMethod]
    public async Task Parar_no_limite_nao_espera_o_resto_nem_perde_a_conexao()
    {
        using var session = await TestServer.ConnectAsync();
        var before = await TestServer.ReadAsync(session, GetId);
        var clock = Stopwatch.StartNew();
        var run = await TestServer.RunAsync(session, "SELECT LEVEL, RPAD('x', 200, 'x') FROM dual CONNECT BY LEVEL <= 100000000; SELECT 'depois' FROM dual");
        TestContext.WriteLine($"Parou em {clock.ElapsedMilliseconds} ms");
        Assert.IsLessThan(5000, clock.ElapsedMilliseconds);
        Assert.AreEqual(QueryOutcome.Completed, run.Outcome, run.Note?.Original);
        Assert.AreEqual(1000, run.Results[0].RowCount);
        Assert.IsTrue(run.Results[0].IsPartial);
        Assert.AreEqual("depois", run.Results[1].GetValue(0, 0));
        Assert.AreEqual(before, await TestServer.ReadAsync(session, GetId));
    }

    [TestMethod]
    public async Task O_erro_mostra_a_linha_do_editor_e_o_texto_original()
    {
        using var session = await TestServer.ConnectAsync();
        var run = await TestServer.RunAsync(session, "SELECT 1 FROM dual;\r\n\r\n-- comentário\r\nSELECT 1,\r\n  '😀'\r\nFROM tabela_que_nao_existe;");
        Assert.AreEqual(QueryOutcome.Failed, run.Outcome);
        Assert.AreEqual(6, run.Note!.Line);
        StringAssert.StartsWith(run.Note.Title, "A tabela ");
        StringAssert.Contains(run.Note.Advice, "SYSTEM");
        StringAssert.Contains(run.Note.Original!, "ORA-00942");
    }

    [TestMethod]
    [DataRow("SELECT nome_errado FROM dual", "A coluna “NOME_ERRADO” não existe", 1)]
    [DataRow("SELECT 1 / 0 FROM dual", "O comando tentou dividir por zero", 1)]
    [DataRow("SELECT TO_NUMBER('x') FROM dual", "Um valor não pôde ser convertido", 1)]
    [DataRow("SELECT TO_DATE('2026-13-01', 'YYYY-MM-DD') FROM dual", "Uma data está em um formato que o servidor não reconhece", 1)]
    [DataRow("SELECT (1\nFROM dual", "O comando tem um erro de escrita", 2)]
    [DataRow("SELECT username, COUNT(*) FROM all_users", "Uma coluna precisa estar no GROUP BY", 1)]
    [DataRow("SELECT :codigo FROM dual", "O comando tem um parâmetro sem valor", 1)]
    [DataRow("BEGIN\n  NULL;\n  x := 1;\nEND;", "O bloco tem um erro de escrita", 3)]
    [DataRow("BEGIN\n  NULL;\n  RAISE_APPLICATION_ERROR(-20001, 'não pode');\nEND;", "Uma regra do sistema recusou a operação", 3)]
    public async Task Explica_os_erros_comuns(string sql, string title, int line)
    {
        using var session = await TestServer.ConnectAsync();
        var run = await TestServer.RunAsync(session, sql);
        Assert.AreEqual(title, run.Note?.Title, run.Note?.Original);
        Assert.AreEqual(line, run.Note?.Line, run.Note?.Original);
    }

    [TestMethod]
    [DataRow("select sysdate from dual")]
    [DataRow("SELECT SYSTIMESTAMP FROM dual;")]
    [DataRow("SELECT CURRENT_DATE FROM dual")]
    [DataRow("SELECT CURRENT_TIMESTAMP FROM dual")]
    [DataRow("SELECT LOCALTIMESTAMP FROM dual")]
    public async Task Mostra_a_data_do_servidor(string sql)
    {
        using var session = await TestServer.ConnectAsync();
        var run = await TestServer.RunAsync(session, sql);
        Assert.AreEqual(QueryOutcome.Completed, run.Outcome, run.Note?.Original);
        var shown = run.Results[0].GetValue(0, 0) is DateTimeOffset zoned ? zoned.UtcDateTime : (DateTime)run.Results[0].GetValue(0, 0)!;

        // O fuso do servidor pode ser outro.
        Assert.IsLessThan(26, Math.Abs((shown - DateTime.UtcNow).TotalHours), $"{shown}");
    }

    /// <summary>Só o Oracle 23 aceita um SELECT sem FROM.</summary>
    [TestMethod]
    public async Task Explica_a_falta_do_FROM()
    {
        using var session = await TestServer.ConnectAsync();
        var run = await TestServer.RunAsync(session, "select sysdate");
        if (run.Outcome == QueryOutcome.Completed)
        {
            Assert.AreEqual(1, run.Results[0].RowCount);
            return;
        }

        Assert.AreEqual("Falta o FROM, ou há um erro antes dele", run.Note?.Title, run.Note?.Original);
        StringAssert.Contains(run.Note!.Advice, "SELECT SYSDATE FROM dual");
    }

    /// <summary>Se a separação dos comandos errasse, o servidor recusaria em vez de executar os dois.</summary>
    [TestMethod]
    [DataRow("SELECT 1 FROM dual; SELECT 2 FROM dual")]
    [DataRow("DELETE FROM dual WHERE 1 = 0; DELETE FROM dual WHERE 1 = 0")]
    public void O_servidor_recusa_dois_comandos_no_mesmo_envio(string sql)
    {
        using var session = TestServer.Open();
        var error = Assert.ThrowsExactly<OraException>(() => session.Execute(sql));
        TestContext.WriteLine(error.Message);
        Assert.AreEqual("1", session.ReadOne("SELECT 1 FROM dual"));
    }

    [TestMethod]
    public async Task Cada_aba_tem_a_sua_conexao_e_a_parada_volta_sozinha()
    {
        using var first = await TestServer.ConnectAsync();
        using var second = first.Clone();
        var firstId = await TestServer.ReadAsync(first, GetId);
        Assert.AreNotEqual(firstId, await TestServer.ReadAsync(second, GetId));
        first.CloseIfIdle(TimeSpan.FromMinutes(10));
        Assert.AreEqual(firstId, await TestServer.ReadAsync(first, GetId));
        first.CloseIfIdle(TimeSpan.Zero);
        Assert.AreNotEqual(firstId, await TestServer.ReadAsync(first, GetId));
    }

    [TestMethod]
    public async Task Troca_de_esquema_pela_lista_e_pelo_script()
    {
        const string read = "SELECT SYS_CONTEXT('USERENV', 'CURRENT_SCHEMA') FROM dual";
        TestServer.Drop("USER querion_vendas CASCADE");
        TestServer.Execute("CREATE USER querion_vendas IDENTIFIED BY \"exemplo\"");
        using (var session = await TestServer.ConnectAsync())
        {
            Assert.AreEqual("SYSTEM", session.Database);
            Assert.Contains("QUERION_VENDAS", session.Databases);
            Assert.Contains("SYSTEM", session.Databases);
            Assert.DoesNotContain("SYS", session.Databases);
            await session.ChangeDatabaseAsync("QUERION_VENDAS", CancellationToken.None);
            Assert.AreEqual("QUERION_VENDAS", await TestServer.ReadAsync(session, read));

            // O esquema volta sozinho quando a conexão é refeita.
            session.CloseIfIdle(TimeSpan.Zero);
            Assert.AreEqual("QUERION_VENDAS", await TestServer.ReadAsync(session, read));

            await TestServer.RunAsync(session, "ALTER SESSION SET CURRENT_SCHEMA = system");
            Assert.AreEqual("SYSTEM", session.Database);
            await Assert.ThrowsExactlyAsync<OraException>(() => session.ChangeDatabaseAsync("NAO_EXISTE", CancellationToken.None));
            Assert.AreEqual("SYSTEM", await TestServer.ReadAsync(session, read));
        }

        TestServer.Execute("DROP USER querion_vendas CASCADE");
    }

    /// <summary>Com outro formato, a mesma data em texto seria outro dia, e um UPDATE atingiria outras linhas.</summary>
    [TestMethod]
    public async Task O_formato_de_data_nao_se_perde_em_silencio()
    {
        const string read = "SELECT TO_DATE('01/02/2026') FROM dual";
        using var session = await TestServer.ConnectAsync();
        await TestServer.RunAsync(session, "ALTER SESSION SET NLS_DATE_FORMAT = 'DD/MM/YYYY'");
        Assert.AreEqual("2026-02-01 00:00:00", await TestServer.ReadAsync(session, read));
        session.CloseIfIdle(TimeSpan.Zero);
        Assert.AreEqual("2026-02-01 00:00:00", await TestServer.ReadAsync(session, read));

        var id = await TestServer.ReadAsync(session, "SELECT SYS_CONTEXT('USERENV', 'SID') FROM dual");
        TestServer.Execute($"ALTER SYSTEM KILL SESSION '{TestServer.Read($"SELECT sid || ',' || serial# FROM v$session WHERE sid = {id}")}' IMMEDIATE");
        Assert.AreEqual(QueryOutcome.Failed, (await TestServer.RunAsync(session, read)).Outcome);
        var refused = await TestServer.RunAsync(session, read);
        Assert.AreEqual(QueryOutcome.Blocked, refused.Outcome, refused.Note?.Original);
        Assert.AreEqual("O ALTER SESSION SET NLS_DATE_FORMAT não vale mais", refused.Note!.Title);
    }

    [TestMethod]
    public async Task Entra_com_senha_que_tem_acentos_e_simbolos()
    {
        const string password = "s'enha çã€ \\ de teste";
        TestServer.Drop("USER \"Usuário Exemplo\" CASCADE");
        TestServer.Execute($"CREATE USER \"Usuário Exemplo\" IDENTIFIED BY \"{password}\"");
        Assert.AreEqual("Este usuário não tem permissão para conectar", await FailToConnectAsync(TestServer.Settings("\"Usuário Exemplo\"", password)));
        TestServer.Execute("GRANT CREATE SESSION TO \"Usuário Exemplo\"");
        using (var session = await TestServer.ConnectAsync(TestServer.Settings("\"Usuário Exemplo\"", password)))
        {
            Assert.AreEqual("Usuário Exemplo", session.Database);
            var denied = await TestServer.RunAsync(session, "DELETE FROM system.help");
            Assert.AreEqual(QueryOutcome.Failed, denied.Outcome);
            TestContext.WriteLine($"{denied.Note!.Title}: {denied.Note.Original}");
        }

        Assert.AreEqual("Usuário ou senha incorretos", await FailToConnectAsync(TestServer.Settings("\"Usuário Exemplo\"", "errada")));
        TestServer.Execute("ALTER USER \"Usuário Exemplo\" ACCOUNT LOCK");
        Assert.AreEqual("Este usuário está bloqueado", await FailToConnectAsync(TestServer.Settings("\"Usuário Exemplo\"", password)));
        TestServer.Execute("DROP USER \"Usuário Exemplo\" CASCADE");
    }

    [TestMethod]
    public async Task Servico_desconhecido_e_explicado() =>
        Assert.AreEqual("O servidor não conhece esse serviço", await FailToConnectAsync(TestServer.Settings(service: "nao_existe")));

    /// <summary>
    /// Quem confirma a criptografia é o servidor. QUERION_ORACLE_REDE diz como ele foi configurado: vazio é como o Oracle
    /// vem de fábrica.
    /// </summary>
    [TestMethod]
    public async Task O_servidor_confirma_a_criptografia()
    {
        const string protection = "SELECT LISTAGG(network_service_banner, '; ') WITHIN GROUP (ORDER BY network_service_banner) FROM v$session_connect_info "
            + "WHERE sid = SYS_CONTEXT('USERENV', 'SID')";

        Network.TrustsThisComputer = false;
        var mode = Environment.GetEnvironmentVariable("QUERION_ORACLE_REDE") ?? "";
        var settings = TestServer.Settings();
        if (mode == "recusada")
        {
            Assert.AreEqual("Esta conexão não usa criptografia", await FailToConnectAsync(settings));
            settings = settings.AllowingUnencrypted();
        }
        else if (mode == "tcps")
        {
            Assert.AreEqual("Não foi possível confirmar a identidade deste servidor", await FailToConnectAsync(settings));
            settings = settings.TrustingAnyCertificate();
        }

        using var session = await TestServer.ConnectAsync(settings);
        var services = await TestServer.ReadAsync(session, protection) ?? "";
        var network = await TestServer.ReadAsync(session, "SELECT SYS_CONTEXT('USERENV', 'NETWORK_PROTOCOL') FROM dual");
        TestContext.WriteLine($"{network}: {services}");
        Assert.AreEqual(mode == "tcps" ? "tcps" : "tcp", network);
        Assert.AreEqual(mode is "" or "exigida", services.Contains("AES256 Encryption"), services);
        Assert.AreEqual(mode is "" or "exigida", Regex.IsMatch(services, "SHA(1|256) Crypto-checksumming"), services);
    }

    [TestMethod]
    public async Task Le_muitas_linhas_em_pouco_tempo()
    {
        using var session = await TestServer.ConnectAsync();
        var plan = OracleDialect.Instance.CreatePlan("SELECT LEVEL, 'texto ' || LEVEL, SYSDATE, LEVEL * 1.5 FROM dual CONNECT BY LEVEL <= 100000", 1);
        var clock = Stopwatch.StartNew();
        var run = session.Start(plan, 100_000);
        await run.Completion;
        TestContext.WriteLine($"100 mil linhas em {clock.ElapsedMilliseconds} ms");
        Assert.AreEqual(QueryOutcome.Completed, run.Outcome, run.Note?.Original);
        Assert.AreEqual(100_000, run.Results[0].RowCount);
        Assert.IsLessThan(8000, clock.ElapsedMilliseconds);
    }

    private static async Task<string> FailToConnectAsync(ConnectionSettings settings)
    {
        try
        {
            using var session = await TestServer.ConnectAsync(settings);
        }
        catch (Exception error)
        {
            return new OracleProvider().Describe(error, null).Title;
        }

        throw new AssertFailedException("A conexão deveria falhar.");
    }
}

using System;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Querion.Core.Execution;
using Querion.Oracle.Protocol;
using Querion.Oracle.Sql;

namespace Querion.Oracle.Tests;

/// <summary>
/// Prova, em um Oracle de verdade, que nada é gravado sem confirmação. Quem confere é outra conexão.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class ConfirmationDbTests : OracleTest
{
    private const string Table = "querion_pedidos";

    /// <summary>Soma e quantidade da tabela no começo de cada teste: valores de 1 a 12.</summary>
    private const string Original = "78/12";

    private const string Update = "UPDATE " + Table + " SET valor = 1000 WHERE id <= 12";

    protected override void Prepare()
    {
        TestServer.Drop($"TABLE {Table}");
        TestServer.Drop("TABLE querion_criada");
        TestServer.Execute(
            $"CREATE TABLE {Table} (id NUMBER PRIMARY KEY, valor NUMBER NOT NULL)",
            $"INSERT INTO {Table} SELECT LEVEL, LEVEL FROM dual CONNECT BY LEVEL <= 12",
            Procedure("altera", $"{Update};"),
            Procedure("confirma", $"{Update}; COMMIT;"),
            Procedure("desfaz_e_altera", $"ROLLBACK; {Update}; COMMIT;"),
            Procedure("dinamica", $"{Update}; EXECUTE IMMEDIATE 'COMMIT';"),
            Procedure("cria_tabela", $"{Update}; EXECUTE IMMEDIATE 'CREATE TABLE querion_criada (a NUMBER)';"),
            Procedure("trata_erro", $"BEGIN UPDATE {Table} SET valor = 1 / 0; EXCEPTION WHEN OTHERS THEN INSERT INTO {Table} VALUES (99, 99); END;"),
            $"CREATE OR REPLACE PROCEDURE querion_autonoma IS PRAGMA AUTONOMOUS_TRANSACTION; BEGIN {Update}; COMMIT; END;",
            $"CREATE OR REPLACE FUNCTION querion_grava RETURN NUMBER IS BEGIN {Update}; RETURN 1; END;",
            $"CREATE OR REPLACE FUNCTION querion_grava_autonoma RETURN NUMBER IS PRAGMA AUTONOMOUS_TRANSACTION; BEGIN {Update}; COMMIT; RETURN 1; END;");
        Assert.AreEqual(Original, Read());
    }

    [TestMethod]
    [DataRow(Update)]
    [DataRow("DELETE FROM " + Table)]
    [DataRow("INSERT INTO " + Table + " VALUES (50, 50)")]
    [DataRow("INSERT ALL INTO " + Table + " VALUES (50, 50) INTO " + Table + " VALUES (51, 51) SELECT 1 FROM dual")]
    [DataRow("MERGE INTO " + Table + " t USING (SELECT 1 AS id FROM dual) s ON (t.id = s.id) WHEN MATCHED THEN UPDATE SET t.valor = 1000")]
    [DataRow("BEGIN " + Update + "; END;")]
    [DataRow("BEGIN querion_altera; END;")]
    [DataRow("CALL querion_altera()")]
    [DataRow("BEGIN querion_confirma; END;")]
    [DataRow("CALL querion_confirma()")]
    [DataRow("BEGIN querion_desfaz_e_altera; END;")]
    [DataRow("BEGIN querion_dinamica; END;")]
    [DataRow("BEGIN querion_trata_erro; END;")]
    [DataRow("BEGIN querion_cria_tabela; END;")]
    [DataRow("BEGIN querion_autonoma; END;")]
    [DataRow("BEGIN EXECUTE IMMEDIATE '" + Update + "'; END;")]
    [DataRow("ALTER SESSION SET NLS_DATE_FORMAT = 'DD/MM/YYYY'; " + Update)]
    [DataRow("ALTER SESSION SET CURRENT_SCHEMA = system; " + Update)]
    [DataRow(Update + "; SELECT 1 / 0 FROM dual; DELETE FROM " + Table)]
    [DataRow(Update + "; SELEC 1")]
    [DataRow("SELECT querion_grava FROM dual")]
    [DataRow("SELECT * FROM " + Table + " FOR UPDATE")]
    [DataRow("LOCK TABLE " + Table + " IN EXCLUSIVE MODE")]
    [DataRow("EXPLAIN PLAN FOR " + Update)]
    public async Task Sem_confirmar_nada_e_gravado(string script)
    {
        // Fechando a aba sem decidir.
        using (var session = await TestServer.ConnectAsync())
        {
            await TestServer.RunAsync(session, script);
        }

        AssertUnchanged(script);

        // Desfazendo. A conexão precisa continuar boa para o próximo comando.
        using (var session = await TestServer.ConnectAsync())
        {
            await TestServer.RunAsync(session, script);
            if (session.Pending is not null) Assert.AreEqual(ChangeResult.Undone, (await session.UndoAsync()).Result);
            AssertUnchanged(script);
            await AssertCleanAsync(session);
        }
    }

    [TestMethod]
    [DataRow(Update, 12)]
    [DataRow(Update + "; " + Update + ";", 24)]
    [DataRow("ALTER SESSION SET CURRENT_SCHEMA = system;\n" + Update, 12)]
    [DataRow("BEGIN " + Update + "; END;", null)]
    [DataRow("MERGE INTO " + Table + " t USING " + Table + " s ON (t.id = s.id) WHEN MATCHED THEN UPDATE SET t.valor = 1000", 12)]
    [DataRow("SELECT * FROM " + Table + ";\n" + Update + "\n/\nSELECT 1 FROM dual", 12)]
    public async Task Confirmar_grava(string script, int? rows)
    {
        using var session = await TestServer.ConnectAsync();
        var run = await TestServer.RunAsync(session, script);
        Assert.IsNotNull(session.Pending, run.Note?.Original);
        Assert.AreEqual(rows, session.Pending.Rows);
        Assert.IsFalse(session.Pending.MayHaveSaved);
        AssertUnchanged("antes de confirmar");
        Assert.AreEqual(ChangeResult.Saved, (await session.ConfirmAsync()).Result);
        Assert.AreEqual("12000/12", Read());
        await AssertCleanAsync(session);
    }

    [TestMethod]
    [DataRow("BEGIN querion_confirma; END;")]
    [DataRow("BEGIN querion_dinamica; END;")]
    [DataRow("BEGIN querion_autonoma; END;")]
    [DataRow("BEGIN querion_cria_tabela; END;")]
    public async Task Codigo_com_COMMIT_e_recusado_pelo_servidor(string script)
    {
        using var session = await TestServer.ConnectAsync();
        var run = await TestServer.RunAsync(session, script);
        Assert.AreEqual(QueryOutcome.Failed, run.Outcome);
        Assert.AreEqual("Esse código tenta gravar por conta própria", run.Note!.Title, run.Note.Original);
        AssertUnchanged(script);
    }

    /// <summary>
    /// O servidor só impede o COMMIT dentro de procedures. Em um bloco solto, com o comando montado em uma variável, não dá
    /// para perceber antes. O programa avisa, e aqui não pode dizer depois que nada foi gravado.
    /// </summary>
    [TestMethod]
    [DataRow("DECLARE c VARCHAR2(9) := 'COM' || 'MIT'; BEGIN " + Update + "; EXECUTE IMMEDIATE c; END;")]
    [DataRow("DECLARE c VARCHAR2(9) := 'COM' || 'MIT'; BEGIN " + Update + "; EXECUTE IMMEDIATE c; " + Update + "; END;")]
    [DataRow("DECLARE c VARCHAR2(50) := 'CREATE TABLE querion_criada (a NUMBER)'; BEGIN " + Update + "; EXECUTE IMMEDIATE c; END;")]
    public async Task O_que_grava_sozinho_nunca_e_descrito_como_seguro(string script)
    {
        Assert.IsTrue(OracleDialect.Instance.CreatePlan(script, 1).MayCommitAlone);
        using var session = await TestServer.ConnectAsync();
        var run = await TestServer.RunAsync(session, script);
        var wasSaved = Read() != Original;
        TestContext.WriteLine($"Gravou: {wasSaved}. {run.Note?.Title} {run.Note?.Advice} {run.Note?.Original} Pendente: {session.Pending?.MayHaveSaved}");
        Assert.IsTrue(!wasSaved || run.Note?.Title == "Os dados podem já ter sido gravados" || session.Pending?.MayHaveSaved == true, "Gravou sem dizer.");
        if (session.Pending is not null) await session.UndoAsync();
        await AssertCleanAsync(session);
    }

    [TestMethod]
    public async Task SELECT_que_altera_dados_e_explicado()
    {
        using var session = await TestServer.ConnectAsync();
        var run = await TestServer.RunAsync(session, "SELECT querion_grava FROM dual");
        Assert.AreEqual("Esta consulta chama uma função que altera dados", run.Note!.Title, run.Note.Original);

        run = await TestServer.RunAsync(session, $"SELECT * FROM {Table} FOR UPDATE");
        Assert.AreEqual("Esta consulta altera dados", run.Note!.Title, run.Note.Original);
        Assert.AreEqual(RetryOffer.AsChange, run.Note.Offer);

        var plan = OracleDialect.Instance.CreatePlan($"SELECT * FROM {Table} FOR UPDATE", 1);
        plan.TreatAsChange();
        run = session.Start(plan, 1000);
        await run.Completion;
        Assert.AreEqual(QueryOutcome.Completed, run.Outcome, run.Note?.Original);
        Assert.IsNotNull(session.Pending);
        await session.UndoAsync();
        await AssertCleanAsync(session);
    }

    /// <summary>Sem isto, o erro só apareceria depois de o usuário clicar em Confirmar.</summary>
    [TestMethod]
    public async Task Regra_adiada_e_conferida_antes_da_confirmacao()
    {
        TestServer.Execute($"ALTER TABLE {Table} ADD CONSTRAINT querion_unico UNIQUE (valor) DEFERRABLE INITIALLY DEFERRED");
        using var session = await TestServer.ConnectAsync();
        var run = await TestServer.RunAsync(session, Update);
        Assert.AreEqual(QueryOutcome.Failed, run.Outcome);
        Assert.IsNull(session.Pending);
        StringAssert.StartsWith(run.Note!.Title, "Já existe uma linha com esse valor");
        AssertUnchanged("regra adiada");
        await AssertCleanAsync(session);
    }

    [TestMethod]
    public async Task O_limite_de_leitura_nao_corta_o_que_e_gravado()
    {
        const int size = 3_000_000;
        TestServer.Drop("TABLE querion_grande");
        TestServer.Execute(
            "CREATE TABLE querion_grande (id NUMBER, texto CLOB)",
            $"""
            DECLARE c CLOB;
            BEGIN
              DBMS_LOB.CREATETEMPORARY(c, TRUE);
              FOR i IN 1..{size / 30_000} LOOP DBMS_LOB.WRITEAPPEND(c, 30000, RPAD('a', 30000, 'a')); END LOOP;
              INSERT INTO querion_grande VALUES (1, c);
            END;
            """);
        using var session = await TestServer.ConnectAsync();
        var run = await TestServer.RunAsync(session, "INSERT INTO querion_grande SELECT 2, texto FROM querion_grande; SELECT texto FROM querion_grande WHERE id = 2");
        Assert.AreEqual(QueryOutcome.Completed, run.Outcome, run.Note?.Original);
        Assert.AreEqual(1024 * 1024, ((string)run.Results[0].GetValue(0, 0)!).Length);
        Assert.AreEqual(ChangeResult.Saved, (await session.ConfirmAsync()).Result);
        Assert.AreEqual("2", TestServer.Read($"SELECT COUNT(*) FROM querion_grande WHERE DBMS_LOB.GETLENGTH(texto) = {size}"));
        TestServer.Drop("TABLE querion_grande");
    }

    [TestMethod]
    public async Task Cancelar_no_meio_da_alteracao_desfaz()
    {
        using var session = await TestServer.ConnectAsync();
        var run = TestServer.Start(session, Update + "; " + TestServer.Endless);
        await Task.Delay(1500);
        await session.StopAsync();
        Assert.AreEqual(QueryOutcome.Cancelled, run.Outcome);
        AssertUnchanged("cancelada");
        await AssertCleanAsync(session);
    }

    [TestMethod]
    public async Task O_prazo_desfaz_sozinho()
    {
        using var session = await TestServer.ConnectAsync();
        session.ConfirmationLimit = TimeSpan.FromMilliseconds(500);
        await TestServer.RunAsync(session, Update);
        Assert.IsNotNull(session.Pending);
        for (var i = 0; i < 100 && session.Pending is not null; i++) await Task.Delay(50);
        Assert.AreEqual(ChangeResult.TimedOut, session.LastEnding!.Result);
        AssertUnchanged("prazo");
        await AssertCleanAsync(session);
    }

    [TestMethod]
    public async Task Conexao_derrubada_no_servidor_nao_grava()
    {
        using var session = await TestServer.ConnectAsync();
        var kill = await CreateKillAsync(session);
        await TestServer.RunAsync(session, Update);
        Kill(kill);
        Assert.AreEqual(ChangeResult.Lost, (await session.ConfirmAsync()).Result);
        AssertUnchanged("sessão encerrada");
    }

    [TestMethod]
    public async Task Conexao_derrubada_por_inteiro_nao_faz_a_tela_esperar()
    {
        using var session = await TestServer.ConnectAsync();
        var kill = await CreateKillAsync(session);
        var run = TestServer.Start(session, Update + "; " + TestServer.Endless);
        await Task.Delay(1000);
        Kill(kill);
        Assert.AreEqual(run.Completion, await Task.WhenAny(run.Completion, Task.Delay(10_000)));
        TestContext.WriteLine($"{run.Note!.Title}: {run.Note.Original}");
        Assert.IsTrue(run.Note.Title is "O servidor encerrou a conexão" or "A conexão com o servidor caiu", run.Note.Title);
        AssertUnchanged("queda");
        await AssertCleanAsync(session);
    }

    [TestMethod]
    [DataRow("SELECT * FROM " + Table, true)]
    [DataRow("SELECT LEVEL FROM dual CONNECT BY LEVEL <= 1000000", true)]
    [DataRow("SELECT * FROM " + Table + " FOR UPDATE", true)]
    [DataRow("SELECT * FROM tabela_que_nao_existe", false)]
    [DataRow("SELECT 1 / 0 FROM dual", false)]
    [DataRow("SELECT FROM WHERE", false)]
    [DataRow("SELECT querion_grava FROM dual", false)]
    public async Task SELECT_de_conferencia(string select, bool succeeds)
    {
        using var session = await TestServer.ConnectAsync();
        await TestServer.RunAsync(session, Update);
        var check = await TestServer.RunAsync(session, select);
        Assert.AreEqual(succeeds ? QueryOutcome.Completed : QueryOutcome.Failed, check.Outcome, check.Note?.Original);
        Assert.AreEqual(RetryOffer.None, check.Note?.Offer ?? RetryOffer.None);
        Assert.IsNotNull(session.Pending, "A alteração se perdeu.");

        // Mais de um, para o ponto salvo de um não atrapalhar o próximo.
        Assert.AreEqual("12000", await TestServer.ReadAsync(session, $"SELECT SUM(valor) FROM {Table}"));
        AssertUnchanged("antes de confirmar");
        Assert.AreEqual(ChangeResult.Saved, (await session.ConfirmAsync()).Result);
        Assert.AreEqual("12000/12", Read());
        await AssertCleanAsync(session);
    }

    [TestMethod]
    public async Task Cancelar_o_SELECT_de_conferencia_preserva_a_alteracao()
    {
        using var session = await TestServer.ConnectAsync();
        await TestServer.RunAsync(session, Update);
        var check = TestServer.Start(session, TestServer.Endless);
        await Task.Delay(1000);
        await session.StopAsync();
        Assert.AreEqual(QueryOutcome.Cancelled, check.Outcome);
        Assert.IsNotNull(session.Pending);
        Assert.AreEqual("12000", await TestServer.ReadAsync(session, $"SELECT SUM(valor) FROM {Table}"));
        Assert.AreEqual(ChangeResult.Saved, (await session.ConfirmAsync()).Result);
        Assert.AreEqual("12000/12", Read());
    }

    /// <summary>O cancelamento pode chegar antes mesmo de o primeiro pedido sair.</summary>
    [TestMethod]
    public async Task Cancelar_a_conferencia_logo_no_inicio_preserva_a_alteracao()
    {
        for (var i = 0; i < 12; i++)
        {
            using var session = await TestServer.ConnectAsync();
            await TestServer.RunAsync(session, Update);
            for (var j = 0; j < 5; j++)
            {
                var check = TestServer.Start(session, $"SELECT * FROM {Table}");
                if (i > 0) System.Threading.Thread.SpinWait(i * 2000);
                await session.StopAsync();
                await check.Completion;
                Assert.IsNotNull(session.Pending, $"A alteração se perdeu na volta {i}: {check.Note?.Title} {check.Note?.Original}");
            }

            Assert.AreEqual("12000", await TestServer.ReadAsync(session, $"SELECT SUM(valor) FROM {Table}"));
            Assert.AreEqual(ChangeResult.Undone, (await session.UndoAsync()).Result);
        }

        AssertUnchanged("conferências canceladas");
    }

    [TestMethod]
    public async Task Desfazer_durante_o_SELECT_de_conferencia_desfaz()
    {
        using var session = await TestServer.ConnectAsync();
        await TestServer.RunAsync(session, Update);
        TestServer.Start(session, TestServer.Endless);
        await Task.Delay(300);
        Assert.AreEqual(ChangeResult.Undone, (await session.UndoAsync()).Result);
        AssertUnchanged("desfeita");
        await AssertCleanAsync(session);
    }

    /// <summary>Fechar a aba no meio de um comando não pode deixar a tabela presa no servidor.</summary>
    [TestMethod]
    public async Task Fechar_no_meio_de_um_comando_libera_a_tabela()
    {
        var session = await TestServer.ConnectAsync();
        TestServer.Start(session, Update + "; " + TestServer.Endless);
        await Task.Delay(1000);
        session.Dispose();
        TestServer.Execute($"LOCK TABLE {Table} IN EXCLUSIVE MODE WAIT 10");
        AssertUnchanged("fechada no meio");
    }

    /// <summary>Um cancelamento atrasado não pode atingir o comando seguinte.</summary>
    [TestMethod]
    public async Task Cancelar_muitas_vezes_nao_afeta_o_proximo_comando()
    {
        using var session = await TestServer.ConnectAsync();
        for (var i = 0; i < 40; i++)
        {
            var run = TestServer.Start(session, "SELECT COUNT(*) FROM dual CONNECT BY LEVEL <= 20000");
            await Task.Delay(i % 20);
            await session.StopAsync();
            await run.Completion;
            Assert.AreEqual("1", await TestServer.ReadAsync(session, "SELECT 1 FROM dual"), $"Volta {i}");
        }
    }

    private static string Procedure(string name, string body) => $"CREATE OR REPLACE PROCEDURE querion_{name} IS BEGIN {body} END;";

    private static string? Read() => TestServer.Read($"SELECT SUM(valor) || '/' || COUNT(*) FROM {Table}");

    private static void AssertUnchanged(string script) => Assert.AreEqual(Original, Read(), script);

    private static async Task<string> CreateKillAsync(DatabaseSession session)
    {
        var id = await TestServer.ReadAsync(session, "SELECT SYS_CONTEXT('USERENV', 'SID') FROM dual");
        return $"ALTER SYSTEM KILL SESSION '{TestServer.Read($"SELECT sid || ',' || serial# FROM v$session WHERE sid = {id}")}' IMMEDIATE";
    }

    private static void Kill(string command)
    {
        const int marked = 31;
        try
        {
            TestServer.Execute(command);
        }
        catch (OraException error) when (error.Number == marked)
        {
            // Ela estava ocupada e vai cair em seguida.
        }
    }

    /// <summary>Depois da decisão, a conexão volta ao normal: sem transação aberta e só lendo.</summary>
    private static async Task AssertCleanAsync(DatabaseSession session)
    {
        Assert.IsNull(session.Pending);
        var id = await TestServer.ReadAsync(session, "SELECT SYS_CONTEXT('USERENV', 'SID') FROM dual");
        Assert.AreEqual("livre", TestServer.Read($"SELECT CASE WHEN taddr IS NULL THEN 'livre' ELSE 'em transação' END FROM v$session WHERE sid = {id}"));
        var locking = await TestServer.RunAsync(session, $"SELECT * FROM {Table} FOR UPDATE");
        Assert.AreEqual(QueryOutcome.Failed, locking.Outcome, "A conexão deveria estar só lendo.");
    }
}

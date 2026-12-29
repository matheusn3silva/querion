using System;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Querion.Core.Execution;
using Querion.Postgres.Sql;

namespace Querion.Postgres.Tests;

/// <summary>
/// Prova, em um PostgreSQL de verdade, que nada é gravado sem confirmação. Quem confere é outra conexão.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class ConfirmationDbTests
{
    private const string S = TestServer.Suffix;

    private const string Table = "querion_pedidos" + S;

    /// <summary>Soma e quantidade da tabela no começo de cada teste: valores de 1 a 12.</summary>
    private const string Original = "78/12";

    private const string Update = "UPDATE " + Table + " SET valor = 1000 WHERE id <= 12";

    [ClassInitialize]
    public static void Exige_o_servidor(TestContext context) => TestServer.Require();

    [TestInitialize]
    public async Task Prepara()
    {
        await TestServer.ExecuteAsync($"""
            DROP TABLE IF EXISTS {Table};
            CREATE TABLE {Table} (id int PRIMARY KEY, valor int NOT NULL);
            INSERT INTO {Table} SELECT n, n FROM generate_series(1, 12) n;
            CREATE OR REPLACE FUNCTION querion_grava{S}() RETURNS int LANGUAGE plpgsql AS
                $$ BEGIN UPDATE {Table} SET valor = 1000; RETURN 1; END $$;
            CREATE OR REPLACE FUNCTION querion_liga_escrita{S}() RETURNS int LANGUAGE plpgsql AS
                $$ BEGIN PERFORM set_config('transaction_read_only', 'off', true); UPDATE {Table} SET valor = 1000; RETURN 1; END $$;
            """);
        await CreateProcedureAsync("altera", $"BEGIN UPDATE {Table} SET valor = 1000; END");
        await CreateProcedureAsync("confirma", $"BEGIN UPDATE {Table} SET valor = 1000; COMMIT; END");
        await CreateProcedureAsync("desfaz_e_altera", $"BEGIN ROLLBACK; UPDATE {Table} SET valor = 1000; COMMIT; END");
        await CreateProcedureAsync(
            "trata_erro", $"BEGIN BEGIN UPDATE {Table} SET valor = 1 / 0; EXCEPTION WHEN OTHERS THEN INSERT INTO {Table} VALUES (99, 99); END; END");
        Assert.AreEqual(Original, await ReadAsync());
    }

    [TestMethod]
    [DataRow(Update)]
    [DataRow("DELETE FROM " + Table)]
    [DataRow("INSERT INTO " + Table + " VALUES (50, 50)")]
    [DataRow("INSERT INTO " + Table + " VALUES (1, 1) ON CONFLICT (id) DO UPDATE SET valor = 1000")]
    [DataRow("MERGE INTO " + Table + " t USING (SELECT 1 AS id) s ON t.id = s.id WHEN MATCHED THEN DELETE")]
    [DataRow("WITH a AS (DELETE FROM " + Table + " RETURNING *) SELECT * FROM a")]
    [DataRow("WITH a AS (DELETE FROM " + Table + " RETURNING *) INSERT INTO " + Table + " SELECT id + 100, valor FROM a")]
    [DataRow("CALL querion_altera" + S + "()")]
    [DataRow("CALL querion_confirma" + S + "()")]
    [DataRow("CALL querion_desfaz_e_altera" + S + "()")]
    [DataRow("CALL querion_trata_erro" + S + "()")]
    [DataRow("DO $$ BEGIN " + Update + "; END $$")]
    [DataRow("DO $$ BEGIN " + Update + "; COMMIT; END $$")]
    [DataRow("DO $$ BEGIN EXECUTE 'COMMIT'; " + Update + "; END $$")]
    [DataRow("PREPARE x AS " + Update + "; EXECUTE x")]
    [DataRow("SET transaction_read_only = off; " + Update)]
    [DataRow("SET default_transaction_read_only = off; SET session_replication_role = replica; " + Update)]
    [DataRow(Update + "; SELECT 1 / 0; DELETE FROM " + Table)]
    [DataRow(Update + "; SELEC 1")]
    [DataRow(Update + "; DISCARD ALL; " + Update)]
    [DataRow("SET search_path TO public; " + Update)]
    [DataRow("SELECT querion_grava" + S + "()")]
    [DataRow("SELECT querion_liga_escrita" + S + "()")]
    [DataRow("SELECT set_config('transaction_read_only', 'off', false); SELECT querion_grava" + S + "()")]
    [DataRow("SELECT set_config('default_transaction_read_only', 'off', false); SELECT querion_grava" + S + "()")]
    [DataRow("EXPLAIN ANALYZE " + Update)]
    [DataRow("SELECT * FROM " + Table + " FOR UPDATE")]
    public async Task Sem_confirmar_nada_e_gravado(string script)
    {
        // Fechando a aba sem decidir.
        using (var session = await TestServer.ConnectAsync())
        {
            await TestServer.RunAsync(session, script);
        }

        await AssertUnchangedAsync(script);

        // Desfazendo. A conexão precisa continuar boa para o próximo comando.
        using (var session = await TestServer.ConnectAsync())
        {
            await TestServer.RunAsync(session, script);
            if (session.Pending is not null) Assert.AreEqual(ChangeResult.Undone, (await session.UndoAsync()).Result);
            await AssertUnchangedAsync(script);
            await AssertCleanAsync(session);
        }
    }

    [TestMethod]
    [DataRow(Update, 12)]
    [DataRow(Update + "; " + Update + ";", 24)]
    [DataRow("SET search_path TO public;\n" + Update, 12)]
    [DataRow("DO $$ BEGIN " + Update + "; END $$", null)]
    [DataRow("WITH a AS (UPDATE " + Table + " SET valor = 1000 RETURNING *) SELECT * FROM a", null)]
    [DataRow("INSERT INTO " + Table + " SELECT id, valor FROM " + Table + " ON CONFLICT (id) DO UPDATE SET valor = 1000", 12)]
    public async Task Confirmar_grava(string script, int? rows)
    {
        using var session = await TestServer.ConnectAsync();
        var run = await TestServer.RunAsync(session, script);
        Assert.IsNotNull(session.Pending, run.Note?.Original);
        Assert.AreEqual(rows, session.Pending.Rows);
        Assert.IsFalse(session.Pending.MayHaveSaved);
        Assert.AreEqual(ChangeResult.Saved, (await session.ConfirmAsync()).Result);
        Assert.AreEqual("12000/12", await ReadAsync());
        await AssertCleanAsync(session);
    }

    /// <summary>O SELECT que altera dados é recusado, e o usuário pode escolher passar pela confirmação.</summary>
    [TestMethod]
    public async Task SELECT_que_grava_pode_ser_executado_com_confirmacao()
    {
        using var session = await TestServer.ConnectAsync();
        var plan = PostgresDialect.Instance.CreatePlan($"SELECT querion_grava{S}()", 1);
        var run = session.Start(plan, 1000);
        await run.Completion;
        Assert.AreEqual("Esta consulta altera dados", run.Note!.Title, run.Note.Original);
        Assert.AreEqual(RetryOffer.AsChange, run.Note.Offer);

        plan.TreatAsChange();
        run = session.Start(plan, 1000);
        await run.Completion;
        Assert.AreEqual(QueryOutcome.Completed, run.Outcome, run.Note?.Original);
        Assert.IsNotNull(session.Pending);
        await AssertUnchangedAsync("antes de confirmar");
        Assert.AreEqual(ChangeResult.Saved, (await session.ConfirmAsync()).Result);
        Assert.AreEqual("12000/12", await ReadAsync());
        await AssertCleanAsync(session);
    }

    [TestMethod]
    public async Task Procedure_com_COMMIT_e_recusada_pelo_servidor()
    {
        if (!await HasProceduresAsync()) Assert.Inconclusive("Esta versão não tem procedures.");
        using var session = await TestServer.ConnectAsync();
        var run = await TestServer.RunAsync(session, $"CALL querion_confirma{S}()");
        Assert.AreEqual(QueryOutcome.Failed, run.Outcome);
        Assert.AreEqual("Esse código tenta gravar por conta própria", run.Note!.Title, run.Note.Original);
        StringAssert.EndsWith(run.Note.Advice, "Nada foi gravado.");
    }

    /// <summary>Sem isto, o erro só apareceria depois de o usuário clicar em Confirmar.</summary>
    [TestMethod]
    public async Task Regra_adiada_e_conferida_antes_da_confirmacao()
    {
        await TestServer.ExecuteAsync($"ALTER TABLE {Table} ADD CONSTRAINT unico{S} UNIQUE (valor) DEFERRABLE INITIALLY DEFERRED");
        using var session = await TestServer.ConnectAsync();
        var run = await TestServer.RunAsync(session, Update);
        Assert.AreEqual(QueryOutcome.Failed, run.Outcome);
        Assert.IsNull(session.Pending);
        StringAssert.StartsWith(run.Note!.Title, "Já existe uma linha com esse valor");
        await AssertUnchangedAsync("regra adiada");
        await AssertCleanAsync(session);
    }

    [TestMethod]
    public async Task O_limite_de_leitura_nao_corta_o_que_e_gravado()
    {
        const string big = "querion_grande" + S;
        const int size = 3_000_000;
        await TestServer.ExecuteAsync($"DROP TABLE IF EXISTS {big}; CREATE TABLE {big} (id int, texto text); INSERT INTO {big} VALUES (1, repeat('a', {size}))");
        using var session = await TestServer.ConnectAsync();
        var run = await TestServer.RunAsync(session, $"INSERT INTO {big} SELECT 2, texto FROM {big} RETURNING *; INSERT INTO {big} VALUES (3, '{new string('b', size)}')");
        Assert.AreEqual(1024 * 1024, ((string)run.Results[0].GetValue(0, 1)!).Length);
        Assert.AreEqual(ChangeResult.Saved, (await session.ConfirmAsync()).Result);
        Assert.AreEqual("3", await TestServer.ReadAsync($"SELECT COUNT(*) FROM {big} WHERE length(texto) = {size}"));
        await TestServer.ExecuteAsync($"DROP TABLE {big}");
    }

    [TestMethod]
    public async Task Cancelar_no_meio_da_alteracao_desfaz()
    {
        using var session = await TestServer.ConnectAsync();
        var run = TestServer.Start(session, Update + "; SELECT pg_sleep(30)");
        await Task.Delay(700);
        await session.StopAsync();
        Assert.AreEqual(QueryOutcome.Cancelled, run.Outcome);
        await AssertUnchangedAsync("cancelada");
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
        await AssertUnchangedAsync("prazo");
        await AssertCleanAsync(session);
    }

    [TestMethod]
    public async Task Conexao_derrubada_no_servidor_nao_grava()
    {
        using var session = await TestServer.ConnectAsync();
        var id = await TestServer.ReadAsync(session, "SELECT pg_backend_pid()");
        await TestServer.RunAsync(session, Update);
        await TestServer.ExecuteAsync($"SELECT pg_terminate_backend({id})");
        Assert.AreEqual(ChangeResult.Lost, (await session.ConfirmAsync()).Result);
        await AssertUnchangedAsync("pg_terminate_backend");
    }

    [TestMethod]
    public async Task Conexao_derrubada_por_inteiro_nao_faz_a_tela_esperar()
    {
        using var session = await TestServer.ConnectAsync();
        var id = await TestServer.ReadAsync(session, "SELECT pg_backend_pid()");
        var run = TestServer.Start(session, Update + "; SELECT pg_sleep(30)");
        await Task.Delay(500);
        await TestServer.ExecuteAsync($"SELECT pg_terminate_backend({id})");
        Assert.AreEqual(run.Completion, await Task.WhenAny(run.Completion, Task.Delay(5000)));
        Assert.AreEqual("O servidor encerrou a conexão", run.Note!.Title, run.Note.Original);
        await AssertUnchangedAsync("queda");
        await AssertCleanAsync(session);
    }

    /// <summary>No PostgreSQL, um erro no SELECT perderia a alteração. O ponto salvo evita isso.</summary>
    [TestMethod]
    [DataRow("SELECT * FROM " + Table, true)]
    [DataRow("SELECT generate_series(1, 100000000)", true)]
    [DataRow("SHOW server_version", true)]
    [DataRow("SELECT * FROM tabela_que_nao_existe", false)]
    [DataRow("SELECT 1 / 0", false)]
    [DataRow("SELECT FROM WHERE", false)]
    [DataRow("SELECT 'texto'::int", false)]
    [DataRow("SELECT querion_grava" + S + "()", false)]
    [DataRow("SELECT querion_liga_escrita" + S + "()", false)]
    [DataRow("EXPLAIN ANALYZE DELETE FROM " + Table, false)]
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
        await AssertUnchangedAsync("antes de confirmar");
        Assert.AreEqual(ChangeResult.Saved, (await session.ConfirmAsync()).Result);
        Assert.AreEqual("12000/12", await ReadAsync());
        await AssertCleanAsync(session);
    }

    [TestMethod]
    public async Task Cancelar_o_SELECT_de_conferencia_preserva_a_alteracao()
    {
        using var session = await TestServer.ConnectAsync();
        await TestServer.RunAsync(session, Update);
        var check = TestServer.Start(session, "SELECT pg_sleep(30)");
        await Task.Delay(700);
        await session.StopAsync();
        Assert.AreEqual(QueryOutcome.Cancelled, check.Outcome);
        Assert.IsNotNull(session.Pending);
        Assert.AreEqual("12000", await TestServer.ReadAsync(session, $"SELECT SUM(valor) FROM {Table}"));
        Assert.AreEqual(ChangeResult.Saved, (await session.ConfirmAsync()).Result);
        Assert.AreEqual("12000/12", await ReadAsync());
    }

    [TestMethod]
    public async Task Desfazer_durante_o_SELECT_de_conferencia_desfaz()
    {
        using var session = await TestServer.ConnectAsync();
        await TestServer.RunAsync(session, Update);
        TestServer.Start(session, "SELECT pg_sleep(30)");
        await Task.Delay(300);
        Assert.AreEqual(ChangeResult.Undone, (await session.UndoAsync()).Result);
        await AssertUnchangedAsync("desfeita");
        await AssertCleanAsync(session);
    }

    /// <summary>Um cancelamento atrasado não pode atingir o comando seguinte.</summary>
    [TestMethod]
    public async Task Cancelar_muitas_vezes_nao_afeta_o_proximo_comando()
    {
        using var session = await TestServer.ConnectAsync();
        for (var i = 0; i < 40; i++)
        {
            var run = TestServer.Start(session, "SELECT pg_sleep(0.01)");
            await Task.Delay(i % 20);
            await session.StopAsync();
            await run.Completion;
            Assert.AreEqual("1", await TestServer.ReadAsync(session, "SELECT 1"), $"Volta {i}");
        }
    }

    private static Task<string?> ReadAsync() => TestServer.ReadAsync($"SELECT SUM(valor) || '/' || COUNT(*) FROM {Table}");

    private static async Task AssertUnchangedAsync(string script) => Assert.AreEqual(Original, await ReadAsync(), script);

    /// <summary>Depois da decisão, a conexão volta ao normal: sem transação aberta e só lendo.</summary>
    private static async Task AssertCleanAsync(DatabaseSession session)
    {
        Assert.IsNull(session.Pending);
        var id = await TestServer.ReadAsync(session, "SELECT pg_backend_pid()");
        Assert.AreEqual("on", await TestServer.ReadAsync(session, "SELECT current_setting('transaction_read_only')"));
        Assert.AreEqual("idle", await TestServer.ReadAsync($"SELECT state FROM pg_stat_activity WHERE pid = {id}"));
    }

    private static async Task<bool> HasProceduresAsync() =>
        await TestServer.ReadAsync("SELECT current_setting('server_version_num')::int >= 110000") == "true";

    private static async Task CreateProcedureAsync(string name, string body)
    {
        if (await HasProceduresAsync()) await TestServer.ExecuteAsync($"CREATE OR REPLACE PROCEDURE querion_{name}{S}() LANGUAGE plpgsql AS $$ {body} $$");
    }
}

using System;
using System.Data.Common;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Querion.Core.Execution;
using Querion.Core.Sql;

namespace Querion.Core.Tests.Execution;

[TestClass]
public sealed class DatabaseSessionTests
{
    private readonly FakeDatabase database = new();

    [TestMethod]
    [DataRow("SELECT 1\nGO\nSHUTDOWN")]
    [DataRow("DROP TABLE Pedidos")]
    [DataRow("DROP DATABASE Vendas")]
    [DataRow("COMMIT")]
    [DataRow("")]
    public async Task Script_recusado_nao_envia_nada_ao_servidor(string script)
    {
        using var session = await ConnectAsync();
        var run = await RunAsync(session, script);
        Assert.AreEqual(QueryOutcome.Blocked, run.Outcome);
        Assert.IsEmpty(database.Sent);
    }

    [TestMethod]
    public async Task O_bloqueio_diz_o_comando_e_a_linha_do_editor()
    {
        using var session = await ConnectAsync();
        var run = session.Start(TSqlDialect.Instance.CreatePlan("SELECT 1\r\nGO\r\nSELECT 2\r\nSHUTDOWN", firstLine: 10), rowLimit: 10);
        await run.Completion;
        Assert.AreEqual(13, run.Note!.Line);
        StringAssert.StartsWith(run.Note.Title, "SHUTDOWN");
    }

    [TestMethod]
    public async Task Executa_os_lotes_em_ordem()
    {
        using var session = await ConnectAsync();
        var run = await RunAsync(session, "SELECT 1\nGO 2\nSELECT 2");
        Assert.AreEqual(QueryOutcome.Completed, run.Outcome);
        CollectionAssert.AreEqual(new[] { "SELECT 1", "SELECT 1", "SELECT 2" }, database.Sent);
        Assert.HasCount(3, run.Results);
    }

    [TestMethod]
    public async Task O_aviso_do_servidor_vai_para_a_execucao_atual()
    {
        database.Execute = (sql, _) =>
        {
            database.SendMessage(sql);
            return Task.FromResult(FakeDatabase.Table(0));
        };
        using var session = await ConnectAsync();
        foreach (var script in new[] { "SELECT 'um'", "SELECT 'dois'" })
        {
            var run = await RunAsync(session, script);
            Assert.AreEqual(script, run.Messages[0]);
            session.CloseIfIdle(TimeSpan.Zero);
        }
    }

    [TestMethod]
    public async Task Para_no_limite_de_linhas_cancela_no_servidor_e_segue_para_o_proximo_lote()
    {
        database.Execute = (_, _) => Task.FromResult(FakeDatabase.Table(50));
        using var session = await ConnectAsync();
        var run = await RunAsync(session, "SELECT 1\nGO\nSELECT 2", rowLimit: 10);
        Assert.AreEqual(QueryOutcome.Completed, run.Outcome);
        Assert.HasCount(2, run.Results);
        Assert.AreEqual(10, run.Results[0].RowCount);
        Assert.IsTrue(run.Results[0].IsPartial);
        Assert.AreEqual(2, database.Cancels);
    }

    [TestMethod]
    public async Task No_limite_exato_o_resultado_esta_completo()
    {
        database.Execute = (_, _) => Task.FromResult(FakeDatabase.Table(10));
        using var session = await ConnectAsync();
        var run = await RunAsync(session, "SELECT 1", rowLimit: 10);
        Assert.AreEqual(10, run.Results[0].RowCount);
        Assert.IsFalse(run.Results[0].IsPartial);
        Assert.AreEqual(0, database.Cancels);
    }

    [TestMethod]
    public async Task Para_quando_o_resultado_ocupa_memoria_demais()
    {
        var large = new string('x', 5 * 1024 * 1024);
        database.Execute = (_, _) => Task.FromResult(FakeDatabase.Table(50, large));
        using var session = await ConnectAsync();
        var run = await RunAsync(session, "SELECT 1\nGO\nSELECT 2");
        Assert.AreEqual(10, run.Results[0].RowCount);
        Assert.HasCount(1, database.Sent);
    }

    [TestMethod]
    public async Task Erro_em_um_lote_interrompe_os_seguintes()
    {
        database.Execute = (sql, _) => sql.Contains("2") ? throw new InvalidOperationException("original") : Task.FromResult(FakeDatabase.Table(1));
        using var session = await ConnectAsync();
        var run = await RunAsync(session, "SELECT 1\nGO\nSELECT 2\nGO\nSELECT 3");
        Assert.AreEqual(QueryOutcome.Failed, run.Outcome);
        Assert.HasCount(2, database.Sent);

        // O lote começa na linha 2 (a do GO), e o erro de teste fica na linha 2 dele.
        Assert.AreEqual(3, run.Note!.Line);
        Assert.AreEqual("Erro de teste", run.Note.Title);
        Assert.AreEqual("original", run.Note.Original);
    }

    [TestMethod]
    public async Task A_copia_da_sessao_so_conecta_quando_executa()
    {
        using var session = await ConnectAsync();
        using var copy = session.Clone();
        Assert.AreEqual("Vendas", copy.Database);
        Assert.HasCount(1, database.Connections);
        await RunAsync(copy, "SELECT 1");
        await RunAsync(session, "SELECT 1");
        Assert.HasCount(2, database.Connections);
    }

    [TestMethod]
    public async Task Fecha_a_conexao_parada_e_reconecta_sozinha()
    {
        using var session = await ConnectAsync();
        await RunAsync(session, "SELECT 1");
        session.CloseIfIdle(TimeSpan.FromMinutes(10));
        await RunAsync(session, "SELECT 1");
        Assert.HasCount(1, database.Connections);

        session.CloseIfIdle(TimeSpan.Zero);
        await RunAsync(session, "SELECT 1");
        Assert.HasCount(2, database.Connections);
    }

    [TestMethod]
    public async Task Nao_fecha_por_inatividade_durante_uma_consulta()
    {
        var answer = new TaskCompletionSource<DbDataReader>();
        database.Execute = (_, _) => answer.Task;
        using var session = await ConnectAsync();
        var run = session.Start(TSqlDialect.Instance.CreatePlan("SELECT 1", 1), 10);
        session.CloseIfIdle(TimeSpan.Zero);
        answer.SetResult(FakeDatabase.Table(1));
        await run.Completion;
        Assert.AreEqual(QueryOutcome.Completed, run.Outcome);
        Assert.AreEqual(System.Data.ConnectionState.Open, database.Connections[0].State);
    }

    [TestMethod]
    public async Task Cancelar_mantem_a_conexao_quando_o_servidor_responde()
    {
        var sent = new TaskCompletionSource<bool>();
        database.Execute = async (_, token) =>
        {
            sent.SetResult(true);
            await Task.Delay(Timeout.Infinite, token);
            return FakeDatabase.Table(0);
        };
        using var session = await ConnectAsync();
        var run = session.Start(TSqlDialect.Instance.CreatePlan("SELECT 1", 1), 10);
        await sent.Task;
        await session.StopAsync();
        Assert.AreEqual(QueryOutcome.Cancelled, run.Outcome);
        database.Execute = (_, _) => Task.FromResult(FakeDatabase.Table(1));
        await RunAsync(session, "SELECT 1");
        Assert.HasCount(1, database.Connections);
    }

    [TestMethod]
    public async Task Cancelar_libera_a_tela_mesmo_sem_resposta_do_servidor()
    {
        var never = new TaskCompletionSource<DbDataReader>();
        var sent = new TaskCompletionSource<bool>();
        database.Execute = (_, _) =>
        {
            sent.SetResult(true);
            return never.Task;
        };
        using var session = await ConnectAsync();
        var run = session.Start(TSqlDialect.Instance.CreatePlan("SELECT 1", 1), 10);
        await sent.Task;

        var clock = Stopwatch.StartNew();
        await session.StopAsync();
        Assert.IsLessThan(1500, clock.ElapsedMilliseconds);
        Assert.AreEqual(QueryOutcome.Cancelled, run.Outcome);

        // A próxima execução usa outra conexão, e a resposta atrasada não muda nada.
        database.Execute = (_, _) => Task.FromResult(FakeDatabase.Table(3));
        var second = await RunAsync(session, "SELECT 2");
        never.SetResult(FakeDatabase.Table(1));
        await run.Completion;
        Assert.AreEqual(QueryOutcome.Completed, second.Outcome);
        Assert.HasCount(2, database.Connections);
        Assert.IsEmpty(run.Results);
    }

    [TestMethod]
    public async Task NULL_e_diferente_de_texto_vazio()
    {
        using var session = await ConnectAsync();
        database.Execute = (_, _) => Task.FromResult(FakeDatabase.Table(1, DBNull.Value));
        Assert.IsNull((await RunAsync(session, "SELECT 1")).Results[0].GetValue(0, 0));
        database.Execute = (_, _) => Task.FromResult(FakeDatabase.Table(1, ""));
        Assert.AreEqual("", (await RunAsync(session, "SELECT 1")).Results[0].GetValue(0, 0));
    }

    private Task<DatabaseSession> ConnectAsync() =>
        DatabaseSession.ConnectAsync(database, new ConnectionSettings("servidor-exemplo"), CancellationToken.None);

    private static async Task<QueryRun> RunAsync(DatabaseSession session, string script, int rowLimit = 1000)
    {
        var run = session.Start(TSqlDialect.Instance.CreatePlan(script, 1), rowLimit);
        await run.Completion;
        return run;
    }
}

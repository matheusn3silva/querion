using System;
using System.Data.Common;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Querion.Core.Execution;
using Querion.Core.Sql;

namespace Querion.Core.Tests.Execution;

/// <summary>Nada é gravado sem o usuário confirmar.</summary>
[TestClass]
public sealed class ConfirmationTests
{
    private const string Update = "UPDATE Pedidos SET Status = 'X' WHERE Id = 1";

    private readonly FakeDatabase database = new();

    [TestMethod]
    public async Task Alteracao_espera_a_confirmacao()
    {
        using var session = await ConnectAsync();
        var run = await ChangeAsync(session, rows: 12);
        Assert.AreEqual(QueryOutcome.Completed, run.Outcome);
        Assert.AreEqual("12 linhas alteradas em Pedidos", run.Note!.Title);
        Assert.IsFalse(run.Note.IsProblem);
        CollectionAssert.AreEqual(new[] { "[ABRE]", Update }, database.Sent);

        var change = session.Pending!;
        Assert.AreEqual(12, change.Rows);
        Assert.AreEqual("Vendas", change.Database);
        Assert.IsTrue(change.CanConfirm);
        Assert.IsFalse(change.MayHaveSaved);
        Assert.IsGreaterThan(115, change.Remaining.TotalSeconds);

        var ending = await session.ConfirmAsync();
        Assert.AreEqual(ChangeResult.Saved, ending.Result);
        Assert.IsNull(session.Pending);
        Assert.AreEqual("[GRAVA]", database.Sent.Last());
    }

    [TestMethod]
    public async Task Desfazer_nao_grava()
    {
        using var session = await ConnectAsync();
        await ChangeAsync(session);
        var ending = await session.UndoAsync();
        Assert.AreEqual(ChangeResult.Undone, ending.Result);
        Assert.IsNull(session.Pending);
        AssertNeverSaved();
        Assert.AreEqual("[DESFAZ]", database.Sent.Last());

        // Quem confirma depois recebe a resposta verdadeira: já foi desfeita.
        Assert.AreEqual(ChangeResult.Undone, (await session.ConfirmAsync()).Result);
        AssertNeverSaved();
    }

    [TestMethod]
    public async Task Desfaz_sozinha_no_fim_do_prazo()
    {
        using var session = await ConnectAsync();
        session.ConfirmationLimit = TimeSpan.FromMilliseconds(150);
        await ChangeAsync(session);
        Assert.IsNotNull(session.Pending);
        await WaitAsync(() => session.Pending is null);
        Assert.AreEqual(ChangeResult.TimedOut, session.LastEnding!.Result);
        AssertNeverSaved();
    }

    [TestMethod]
    public async Task O_prazo_cancela_o_SELECT_em_andamento_antes_de_desfazer()
    {
        using var session = await ConnectAsync();
        session.ConfirmationLimit = TimeSpan.FromMilliseconds(300);
        await ChangeAsync(session);
        database.Execute = (_, token) => Task.FromResult<DbDataReader>(new FakeReader(FakeDatabase.Table(1), endless: token));
        var check = Start(session, "SELECT * FROM Pedidos");
        await WaitAsync(() => session.Pending is null);
        Assert.AreEqual(QueryOutcome.Cancelled, check.Outcome);
        Assert.AreEqual(ChangeResult.TimedOut, session.LastEnding!.Result);
        AssertNeverSaved();
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task Decidir_durante_um_SELECT_cancela_o_SELECT_antes(bool confirm)
    {
        using var session = await ConnectAsync();
        await ChangeAsync(session);
        database.Execute = (_, token) => Task.FromResult<DbDataReader>(new FakeReader(FakeDatabase.Table(1), endless: token));
        var check = Start(session, "SELECT * FROM Pedidos");
        await WaitAsync(() => check.Results.Count == 1);
        var ending = await (confirm ? session.ConfirmAsync() : session.UndoAsync());
        Assert.AreEqual(QueryOutcome.Cancelled, check.Outcome);
        Assert.AreEqual(confirm ? ChangeResult.Saved : ChangeResult.Undone, ending.Result);
        Assert.AreEqual(confirm ? "[GRAVA]" : "[DESFAZ]", database.Sent.Last());
    }

    [TestMethod]
    public async Task Com_alteracao_pendente_so_aceita_SELECT()
    {
        using var session = await ConnectAsync();
        await ChangeAsync(session);
        var sent = database.Sent.Count;
        foreach (var script in new[] { Update, "SELECT 1 DELETE Pedidos WHERE Id = 1", "SELECT * INTO #x FROM Pedidos", "BEGIN TRAN", "USE Outro SELECT 1" })
        {
            var refused = Start(session, script);
            await refused.Completion;
            Assert.AreEqual(QueryOutcome.Blocked, refused.Outcome, script);
            StringAssert.Contains(refused.Note!.Advice, "selecione só o SELECT");
        }

        Assert.HasCount(sent, database.Sent);
        Assert.IsNotNull(session.Pending);

        database.Execute = (_, _) => Task.FromResult(FakeDatabase.Table(3));
        var check = Start(session, "SELECT * FROM Pedidos");
        await check.Completion;
        Assert.AreEqual(QueryOutcome.Completed, check.Outcome);
        CollectionAssert.AreEqual(new[] { "[CONFERE]", "SELECT * FROM Pedidos" }, database.Sent.Skip(sent).ToArray());
        Assert.IsNotNull(session.Pending);
    }

    [TestMethod]
    public async Task Avisa_quando_o_SELECT_de_conferencia_derruba_a_alteracao()
    {
        using var session = await ConnectAsync();
        await ChangeAsync(session);
        database.Execute = (_, _) =>
        {
            database.Connections[0].HasTransaction = false;
            throw new InvalidOperationException("original");
        };
        var check = Start(session, "SELECT CAST('x' AS int)");
        await check.Completion;
        Assert.IsNull(session.Pending);
        Assert.AreEqual(ChangeResult.Lost, session.LastEnding!.Result);
        Assert.AreEqual("A consulta falhou e o servidor desfez a alteração", check.Note!.Title);
        Assert.AreEqual("original", check.Note.Original);
        Assert.AreNotEqual(ChangeResult.Saved, (await session.ConfirmAsync()).Result);
        AssertNeverSaved();
    }

    [TestMethod]
    public async Task Erro_no_SELECT_de_conferencia_mantem_a_alteracao_viva()
    {
        using var session = await ConnectAsync();
        await ChangeAsync(session);
        database.Execute = (_, _) => throw new InvalidOperationException("original");
        var check = Start(session, "SELECT 1 / 0");
        await check.Completion;
        Assert.AreEqual(QueryOutcome.Failed, check.Outcome);
        Assert.AreEqual("Erro de teste", check.Note!.Title);
        Assert.IsTrue(session.Pending!.CanConfirm);

        // Transação condenada: só resta desfazer.
        database.Connections[0].IsDoomed = true;
        await Start(session, "SELECT 1 / 0").Completion;
        Assert.IsFalse(session.Pending!.CanConfirm);
        Assert.AreEqual(ChangeResult.Undone, (await session.ConfirmAsync()).Result);
        AssertNeverSaved();
    }

    [TestMethod]
    public async Task Erro_na_alteracao_desfaz_tudo()
    {
        database.Execute = (sql, _) => sql.Contains("Clientes") ? throw new InvalidOperationException("original") : Task.FromResult(FakeReader.Change(1));
        using var session = await ConnectAsync();
        var run = Start(session, Update + "\nGO\nDELETE Clientes WHERE Id = 1\nGO\nDELETE Pedidos WHERE Id = 1");
        await run.Completion;
        Assert.AreEqual(QueryOutcome.Failed, run.Outcome);
        StringAssert.Contains(run.Note!.Advice, "Nada foi gravado");
        Assert.IsNull(session.Pending);
        CollectionAssert.AreEqual(new[] { "[ABRE]", Update, "DELETE Clientes WHERE Id = 1", "[DESFAZ]" }, database.Sent);
    }

    [TestMethod]
    public async Task Cancelar_a_alteracao_desfaz()
    {
        var sent = new TaskCompletionSource<bool>();
        database.Execute = async (_, token) =>
        {
            sent.SetResult(true);
            await Task.Delay(Timeout.Infinite, token);
            return FakeReader.Change(1);
        };
        using var session = await ConnectAsync();
        var run = Start(session, Update);
        await sent.Task;
        await session.StopAsync();
        Assert.AreEqual(QueryOutcome.Cancelled, run.Outcome);
        Assert.IsNull(session.Pending);
        CollectionAssert.AreEqual(new[] { "[ABRE]", Update, "[DESFAZ]" }, database.Sent);
    }

    [TestMethod]
    public async Task Se_nao_consegue_desfazer_fecha_a_conexao()
    {
        database.RollbackError = new InvalidOperationException("caiu");
        using var session = await ConnectAsync();
        await ChangeAsync(session);
        var ending = await session.UndoAsync();
        Assert.AreEqual(ChangeResult.Undone, ending.Result);
        await WaitAsync(() => database.Connections[0].State == System.Data.ConnectionState.Closed);
        Assert.IsNull(session.Pending);
    }

    [TestMethod]
    public async Task Conexao_que_cai_antes_da_confirmacao_nao_grava_nem_reconecta()
    {
        using var session = await ConnectAsync();
        await ChangeAsync(session);
        database.Connections[0].Close();
        var ending = await session.ConfirmAsync();
        Assert.AreEqual(ChangeResult.Lost, ending.Result);
        Assert.IsNull(session.Pending);
        AssertNeverSaved();

        await ChangeAsync(session);
        database.Connections[1].Close();
        var check = Start(session, "SELECT 1");
        await check.Completion;
        Assert.AreEqual(QueryOutcome.Failed, check.Outcome);
        Assert.IsNull(session.Pending);
        Assert.HasCount(2, database.Connections);
    }

    /// <summary>Gravar outra transação confirmaria algo que o usuário não viu.</summary>
    [TestMethod]
    public async Task Se_a_transacao_nao_e_a_mesma_nao_grava()
    {
        using var session = await ConnectAsync();
        await ChangeAsync(session);
        database.Connections[0].TransactionId += 1;
        Assert.AreEqual(ChangeResult.Lost, (await session.ConfirmAsync()).Result);
        AssertNeverSaved();
        Assert.AreEqual("[DESFAZ]", database.Sent.Last());
    }

    [TestMethod]
    public async Task Avisa_quando_a_transacao_muda_durante_o_SELECT()
    {
        using var session = await ConnectAsync();
        await ChangeAsync(session);
        database.Execute = (_, _) =>
        {
            database.Connections[0].TransactionId += 1;
            return Task.FromResult(FakeReader.Change(0));
        };
        var check = Start(session, "SELECT 1");
        await check.Completion;
        Assert.AreEqual(QueryOutcome.Failed, check.Outcome);
        Assert.IsNull(session.Pending);
        Assert.AreEqual(ChangeResult.Lost, session.LastEnding!.Result);
        AssertNeverSaved();
    }

    [TestMethod]
    public async Task Erro_durante_a_gravacao_nao_inventa_resposta()
    {
        database.CommitError = new InvalidOperationException("caiu");
        using var session = await ConnectAsync();
        await ChangeAsync(session);
        var ending = await session.ConfirmAsync();
        Assert.AreEqual(ChangeResult.Unknown, ending.Result);
        StringAssert.Contains(ending.Title, "Não dá para saber");
        Assert.IsNull(session.Pending);
    }

    [TestMethod]
    public async Task Nenhuma_linha_alterada_nao_pede_confirmacao()
    {
        using var session = await ConnectAsync();
        var run = await ChangeAsync(session, rows: 0);
        Assert.AreEqual("Nenhuma linha foi alterada", run.Note!.Title);
        Assert.IsNull(session.Pending);
        Assert.AreEqual("[DESFAZ]", database.Sent.Last());
    }

    [TestMethod]
    public async Task Sem_a_contagem_do_servidor_ainda_pede_confirmacao()
    {
        using var session = await ConnectAsync();
        await ChangeAsync(session, rows: -1);
        Assert.IsNull(session.Pending!.Rows);

        // Uma procedure com zero linhas também pode ter alterado algo.
        await session.UndoAsync();
        database.Execute = (_, _) => Task.FromResult(FakeReader.Change(0));
        await StartAuthorized(session, "EXEC x").Completion;
        Assert.IsNotNull(session.Pending);
        Assert.IsNull(session.Pending.Rows);
    }

    [TestMethod]
    [DataRow("EXEC x")]
    [DataRow("UPDATE Pedidos SET a = 1")]
    [DataRow("SET ROWCOUNT 10")]
    public async Task Sem_autorizacao_o_script_arriscado_nao_sai_do_programa(string script)
    {
        using var session = await ConnectAsync();
        var run = Start(session, script);
        await run.Completion;
        Assert.AreEqual(QueryOutcome.Blocked, run.Outcome);
        Assert.IsEmpty(database.Sent);
    }

    [TestMethod]
    public async Task Procedure_que_encerra_a_transacao_gera_aviso()
    {
        database.ExecuteOn = (connection, _) =>
        {
            connection.HasTransaction = false;
            return FakeReader.Change(5);
        };
        using var session = await ConnectAsync();
        var run = StartAuthorized(session, "EXEC x");
        await run.Completion;
        Assert.IsNull(session.Pending);
        Assert.IsTrue(run.Note!.IsProblem);
        StringAssert.Contains(run.Note.Title, "podem já ter sido gravados");
    }

    [TestMethod]
    public async Task Procedure_que_troca_a_transacao_avisa_que_parte_pode_ter_sido_gravada()
    {
        database.ExecuteOn = (connection, _) =>
        {
            connection.TransactionId += 100;
            return FakeReader.Change(5);
        };
        using var session = await ConnectAsync();
        await StartAuthorized(session, "EXEC x").Completion;
        Assert.IsTrue(session.Pending!.MayHaveSaved);
        var ending = await session.UndoAsync();
        StringAssert.Contains(ending.Advice, "pode já ter sido gravada");
    }

    [TestMethod]
    public async Task Erro_depois_de_uma_procedure_nao_promete_que_nada_foi_gravado()
    {
        database.Execute = (_, _) => throw new InvalidOperationException("original");
        using var session = await ConnectAsync();
        var run = StartAuthorized(session, "EXEC x");
        await run.Completion;
        Assert.DoesNotContain("Nada foi gravado", run.Note!.Advice);
        StringAssert.Contains(run.Note.Advice, "pode ter gravado");
    }

    [TestMethod]
    public async Task Script_que_desfaz_a_si_mesmo_termina_sem_pendencia()
    {
        database.ExecuteOn = (connection, sql) =>
        {
            if (sql.Contains("ROLLBACK")) connection.HasTransaction = false;
            return FakeReader.Change(5);
        };
        using var session = await ConnectAsync();
        var run = Start(session, "BEGIN TRAN " + Update + " ROLLBACK");
        await run.Completion;
        Assert.IsNull(session.Pending);
        Assert.IsFalse(run.Note!.IsProblem);
        StringAssert.Contains(run.Note.Advice, "Nada foi gravado");
    }

    [TestMethod]
    public async Task Na_alteracao_le_ate_o_fim_sem_cancelar_no_limite()
    {
        database.Execute = (_, _) => Task.FromResult<DbDataReader>(new FakeReader(FakeDatabase.Table(50), 50));
        using var session = await ConnectAsync();
        var run = session.Start(TSqlDialect.Instance.CreatePlan("UPDATE Pedidos SET a = 1 OUTPUT inserted.* WHERE Id > 1", 1), rowLimit: 10);
        await run.Completion;
        Assert.AreEqual(10, run.Results[0].RowCount);
        Assert.IsTrue(run.Results[0].IsPartial);
        Assert.AreEqual(0, database.Cancels);
        Assert.AreEqual(50, session.Pending!.Rows);
    }

    [TestMethod]
    public async Task Soma_as_linhas_de_todos_os_lotes()
    {
        database.Execute = (_, _) => Task.FromResult(FakeReader.Change(3));
        using var session = await ConnectAsync();
        await Start(session, Update + "\nGO 4").Completion;
        Assert.AreEqual(12, session.Pending!.Rows);
    }

    [TestMethod]
    public async Task Fechar_a_aba_com_pendencia_encerra_a_conexao_sem_gravar()
    {
        var session = await ConnectAsync();
        await ChangeAsync(session);
        session.Dispose();
        await WaitAsync(() => database.Connections[0].State == System.Data.ConnectionState.Closed);
        AssertNeverSaved();
    }

    [TestMethod]
    public async Task Pendencia_e_tabela_temporaria_seguram_a_conexao_parada()
    {
        using var session = await ConnectAsync();
        await ChangeAsync(session);
        session.CloseIfIdle(TimeSpan.Zero);
        Assert.AreEqual(ChangeResult.Saved, (await session.ConfirmAsync()).Result);

        database.Execute = (_, _) => Task.FromResult(FakeDatabase.Table(1));
        await Start(session, "SELECT 1 AS a INTO #x").Completion;
        CollectionAssert.DoesNotContain(database.Sent.Skip(3).ToArray(), "[ABRE]");
        session.CloseIfIdle(TimeSpan.Zero);
        await Start(session, "SELECT * FROM #x").Completion;
        Assert.HasCount(1, database.Connections);
    }

    [TestMethod]
    public async Task Com_pendencia_nao_troca_de_banco()
    {
        using var session = await ConnectAsync();
        await ChangeAsync(session);
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => session.ChangeDatabaseAsync("Outro", CancellationToken.None));
    }

    /// <summary>A aba precisa mostrar o banco em uso, mesmo quando o script falha depois do USE.</summary>
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task USE_troca_o_banco_da_aba(bool fails)
    {
        database.ExecuteOn = (connection, _) =>
        {
            connection.CurrentDatabase = "Financeiro";
            return fails ? throw new InvalidOperationException("original") : FakeReader.Change(0);
        };
        using var session = await ConnectAsync();
        var run = Start(session, "USE Financeiro SELECT 1");
        await run.Completion;
        Assert.AreEqual(fails ? QueryOutcome.Failed : QueryOutcome.Completed, run.Outcome);
        Assert.AreEqual("Financeiro", session.Database);
        CollectionAssert.DoesNotContain(database.Sent, "[ABRE]");
    }

    [TestMethod]
    public async Task A_pendencia_cita_o_banco_alterado_e_nao_o_ultimo_USE()
    {
        database.ExecuteOn = (connection, _) =>
        {
            connection.CurrentDatabase = "Financeiro";
            return FakeReader.Change(3);
        };
        using var session = await ConnectAsync();
        await Start(session, Update + " USE Financeiro").Completion;
        Assert.AreEqual("Vendas", session.Pending!.Database);
        Assert.AreEqual("Financeiro", session.Database);
    }

    private static QueryRun Start(DatabaseSession session, string script) => session.Start(TSqlDialect.Instance.CreatePlan(script, 1), 1000);

    private static QueryRun StartAuthorized(DatabaseSession session, string script)
    {
        var plan = TSqlDialect.Instance.CreatePlan(script, 1);
        plan.Authorize();
        return session.Start(plan, 1000);
    }

    private static async Task WaitAsync(Func<bool> condition)
    {
        for (var i = 0; !condition(); i++)
        {
            Assert.IsLessThan(500, i, "O estado esperado não chegou.");
            await Task.Delay(10);
        }
    }

    private void AssertNeverSaved() => CollectionAssert.DoesNotContain(database.Sent, "[GRAVA]");

    private async Task<QueryRun> ChangeAsync(DatabaseSession session, int rows = 1)
    {
        database.Execute = (_, _) => Task.FromResult(FakeReader.Change(rows));
        var run = Start(session, Update);
        await run.Completion;
        return run;
    }

    private Task<DatabaseSession> ConnectAsync() =>
        DatabaseSession.ConnectAsync(database, new ConnectionSettings("servidor-exemplo"), CancellationToken.None);
}

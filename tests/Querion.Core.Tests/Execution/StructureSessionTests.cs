using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Querion.Core.Execution;
using Querion.Core.Sql;

namespace Querion.Core.Tests.Execution;

/// <summary>Estrutura espera a confirmação quando dá para desfazer, e só roda direto quando o usuário autorizou.</summary>
[TestClass]
public sealed class StructureSessionTests
{
    private readonly FakeDatabase database = new();

    [TestMethod]
    public async Task Criar_uma_tabela_espera_a_confirmacao()
    {
        database.Execute = (_, _) => Task.FromResult(FakeReader.Change(-1));
        using var session = await ConnectAsync();
        var run = await RunAsync(session, "CREATE TABLE dbo.Pedidos (Id int)");
        Assert.AreEqual("Executado, e ainda não gravado: CREATE TABLE dbo.Pedidos", run.Note!.Title);
        Assert.IsFalse(run.Note.IsProblem);
        Assert.AreEqual("CREATE TABLE dbo.Pedidos", session.Pending!.Structure);
        Assert.IsNull(session.Pending.Rows);
        CollectionAssert.AreEqual(new[] { "[ABRE]", "CREATE TABLE dbo.Pedidos (Id int)" }, database.Sent);

        var ending = await session.ConfirmAsync();
        Assert.AreEqual("Gravado: CREATE TABLE dbo.Pedidos", ending.Title);
        Assert.AreEqual("[GRAVA]", database.Sent.Last());
    }

    /// <summary>O CREATE TABLE não conta linhas. Um UPDATE sem linhas no mesmo script não quer dizer que nada mudou.</summary>
    [TestMethod]
    public async Task Zero_linhas_nao_desfaz_a_estrutura()
    {
        database.Execute = (_, _) => Task.FromResult(FakeReader.Change(0));
        using var session = await ConnectAsync();
        await RunAsync(session, "CREATE TABLE x (a int) UPDATE x SET a = 1 WHERE a = 2");
        Assert.AreEqual("CREATE TABLE x e mais 1 comando", session.Pending!.Structure);
        Assert.DoesNotContain("[DESFAZ]", database.Sent);
    }

    [TestMethod]
    public async Task O_que_foi_autorizado_vale_na_hora_e_a_lista_de_bancos_muda()
    {
        using var session = await ConnectAsync();
        database.Execute = (_, _) =>
        {
            database.Databases = ["Compras"];
            return Task.FromResult(FakeReader.Change(-1));
        };
        var run = await RunAsync(session, "DROP DATABASE Vendas", isAuthorized: true);
        Assert.AreEqual(QueryOutcome.Completed, run.Outcome);
        Assert.AreEqual("Executado: DROP DATABASE Vendas", run.Note!.Title);
        Assert.IsFalse(run.Note.IsProblem);
        Assert.IsNull(session.Pending);
        CollectionAssert.AreEqual(new[] { "Compras" }, session.Databases.ToArray());

        // O último passo devolve a conexão ao estado em que um SELECT não altera nada.
        CollectionAssert.AreEqual(new[] { "[NA HORA]", "DROP DATABASE Vendas", "[DESFAZ]" }, database.Sent);
    }

    [TestMethod]
    public async Task O_erro_diz_que_os_comandos_anteriores_ja_valem()
    {
        database.Execute = (sql, _) => sql.Contains("b") ? throw new InvalidOperationException("original") : Task.FromResult(FakeReader.Change(-1));
        using var session = await ConnectAsync();
        var run = await RunAsync(session, "CREATE DATABASE A\nGO\nDROP DATABASE b", isAuthorized: true);
        Assert.AreEqual(QueryOutcome.Failed, run.Outcome);
        Assert.AreEqual("O que fazer Os comandos deste script que vieram antes do erro já estão valendo.", run.Note!.Advice);
        Assert.AreEqual("[DESFAZ]", database.Sent.Last());
        Assert.AreEqual(RetryOffer.None, run.Note.Offer);

        run = await RunAsync(session, "DROP DATABASE b", isAuthorized: true);
        Assert.AreEqual("O que fazer", run.Note!.Advice);
    }

    [TestMethod]
    public async Task Com_uma_alteracao_pendente_nada_sem_volta_roda()
    {
        database.Execute = (_, _) => Task.FromResult(FakeReader.Change(3));
        using var session = await ConnectAsync();
        await RunAsync(session, "UPDATE Pedidos SET a = 1 WHERE Id = 1");
        var sent = database.Sent.Count;
        foreach (var script in new[] { "DROP DATABASE Vendas", "CREATE TABLE x (a int)" })
        {
            var run = await RunAsync(session, script, isAuthorized: true);
            Assert.AreEqual(QueryOutcome.Blocked, run.Outcome);
        }

        Assert.HasCount(sent, database.Sent);
        Assert.IsNotNull(session.Pending);
    }

    [TestMethod]
    public async Task Se_o_servidor_recusa_a_transacao_oferece_rodar_sem_ela()
    {
        database.ErrorKind = DatabaseErrorKind.RefusesTransaction;
        database.Execute = (_, _) => throw new InvalidOperationException("não em transação");
        using var session = await ConnectAsync();
        var run = await RunAsync(session, "CREATE INDEX i ON t (a) WITH (RESUMABLE = ON)");
        Assert.AreEqual(QueryOutcome.Failed, run.Outcome);
        Assert.AreEqual(RetryOffer.WithoutTransaction, run.Note!.Offer);
        CollectionAssert.AreEqual(new[] { "[ABRE]", "CREATE INDEX i ON t (a) WITH (RESUMABLE = ON)", "[DESFAZ]" }, database.Sent);

        // Com um UPDATE no meio, rodar sem transação gravaria sem confirmação.
        run = await RunAsync(session, "CREATE INDEX i ON t (a) WITH (RESUMABLE = ON) DELETE Pedidos WHERE Id = 1");
        Assert.AreEqual(RetryOffer.None, run.Note!.Offer);
    }

    [TestMethod]
    public async Task Cancelar_nao_promete_que_nada_mudou()
    {
        var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        database.Execute = async (_, token) =>
        {
            started.TrySetResult(true);
            await Task.Delay(Timeout.Infinite, token);
            return null!;
        };
        using var session = await ConnectAsync();
        var run = session.Start(Plan("BACKUP DATABASE Vendas TO DISK = 'x'", isAuthorized: true), rowLimit: 10);
        await started.Task;
        await session.StopAsync();
        await run.Completion;
        Assert.AreEqual(QueryOutcome.Cancelled, run.Outcome);
        Assert.IsTrue(run.Note!.IsProblem);
        StringAssert.Contains(run.Note.Advice, "continua valendo");
    }

    [TestMethod]
    public async Task Codigo_guardado_com_erro_aponta_a_linha_do_editor()
    {
        database.CodeError = new CodeError(2, "PLS-00201: falta declarar", "Dica.");
        using var session = await ConnectAsync();
        var plan = new CodeDialect().CreatePlan("CREATE\nPROCEDURE p IS\nBEGIN x; END;", firstLine: 10);
        plan.Authorize();
        var run = session.Start(plan, rowLimit: 10);
        await run.Completion;
        Assert.AreEqual(QueryOutcome.Completed, run.Outcome);
        Assert.AreEqual("O código de P tem um erro", run.Note!.Title);
        Assert.IsTrue(run.Note.IsProblem);
        StringAssert.EndsWith(run.Note.Advice, "Dica.");
        Assert.AreEqual("PLS-00201: falta declarar", run.Note.Original);
        Assert.AreEqual(12, run.Note.Line);
    }

    private static ScriptPlan Plan(string script, bool isAuthorized)
    {
        var plan = TSqlDialect.Instance.CreatePlan(script, 1);
        Assert.IsNull(plan.Problem, plan.Problem?.Title);
        if (isAuthorized) plan.Authorize();
        return plan;
    }

    private static async Task<QueryRun> RunAsync(DatabaseSession session, string script, bool isAuthorized = false)
    {
        var run = session.Start(Plan(script, isAuthorized), rowLimit: 1000);
        await run.Completion;
        return run;
    }

    private Task<DatabaseSession> ConnectAsync() =>
        DatabaseSession.ConnectAsync(database, new ConnectionSettings("servidor-exemplo"), CancellationToken.None);

    /// <summary>Um banco que guarda código com erro, como o Oracle.</summary>
    private sealed class CodeDialect : SqlDialect
    {
        public override bool CodeCanCommit => true;

        public override List<SqlToken> Tokenize(string sql) => SqlLexer.Tokenize(sql);

        public override bool IsKeyword(string word) => false;

        public override List<SqlBatch> Split(string script) => [new SqlBatch(script, 1, 1)];

        public override IReadOnlyList<SqlStatement> Classify(string batch) =>
            [new SqlStatement(SqlStatementKind.Permanent, "CREATE PROCEDURE", 0, name: "p") { Code = new CodeReference("PROCEDURE", null, "P", batch.IndexOf("PROCEDURE", StringComparison.Ordinal)) }];

        public override QueryNote? Refuse(SqlStatement statement) => null;
    }
}

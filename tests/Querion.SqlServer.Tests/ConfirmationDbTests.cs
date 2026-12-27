using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Querion.Core;
using Querion.Core.Execution;
using Querion.Core.Sql;

namespace Querion.SqlServer.Tests;

/// <summary>
/// Prova, em um SQL Server de verdade, que nada é gravado sem confirmação. Quem confere é outra conexão.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class ConfirmationDbTests
{
    private const string Table = "tempdb.dbo.QuerionPedidos";

    /// <summary>Soma e quantidade da tabela no começo de cada teste: valores de 1 a 12.</summary>
    private const string Original = "78/12";

    private const string Update = "UPDATE " + Table + " SET Valor = 1000 WHERE Id <= 12";

    [ClassInitialize]
    public static void ExigeLocalDb(TestContext context) => LocalDb.Require();

    [TestInitialize]
    public void Prepara()
    {
        LocalDb.Execute($"""
            IF OBJECT_ID('{Table}') IS NOT NULL DROP TABLE {Table};
            CREATE TABLE {Table} (Id int PRIMARY KEY, Valor int NOT NULL);
            INSERT {Table} SELECT TOP 12 ROW_NUMBER() OVER (ORDER BY object_id), ROW_NUMBER() OVER (ORDER BY object_id) FROM sys.all_objects;
            """);
        Assert.AreEqual(Original, Read());
        CreateProcedure("QuerionConfirmaDeMais", $"UPDATE {Table} SET Valor = 1000; COMMIT;");
        CreateProcedure("QuerionConfirmaTudo", $"UPDATE {Table} SET Valor = 1000; WHILE @@TRANCOUNT > 0 COMMIT;");
        CreateProcedure("QuerionDesfazEAltera", $"IF @@TRANCOUNT > 0 ROLLBACK; UPDATE {Table} SET Valor = 1000;");
        CreateProcedure(
            "QuerionTrataErro",
            $"BEGIN TRY BEGIN TRAN; UPDATE {Table} SET Valor = 1 / 0; COMMIT; END TRY "
                + $"BEGIN CATCH IF @@TRANCOUNT > 0 ROLLBACK; INSERT {Table} VALUES (99, 99); END CATCH");
    }

    [TestMethod]
    [DataRow(Update)]
    [DataRow("DELETE FROM " + Table)]
    [DataRow("INSERT " + Table + " VALUES (50, 50)")]
    [DataRow("MERGE " + Table + " t USING (SELECT 1 AS Id) s ON t.Id = s.Id WHEN MATCHED THEN DELETE;")]
    [DataRow("BEGIN TRAN " + Update + " COMMIT")]
    [DataRow("BEGIN TRAN\nGO\n" + Update + "\nGO\nCOMMIT")]
    [DataRow("BEGIN TRAN " + Update + " COMMIT\nGO 5")]
    [DataRow("IF 1 = 0 BEGIN TRAN " + Update + " COMMIT")]
    [DataRow("IF @@TRANCOUNT = 0 BEGIN TRAN " + Update + " COMMIT\nGO 10")]
    [DataRow(Update + " EXEC('COMMIT')")]
    [DataRow("EXEC tempdb.dbo.QuerionConfirmaDeMais")]
    [DataRow("EXEC tempdb.dbo.QuerionDesfazEAltera")]
    [DataRow("EXEC tempdb.dbo.QuerionTrataErro")]
    [DataRow("SET XACT_ABORT OFF; " + Update + "; SELECT 1 / 0; DELETE " + Table)]
    [DataRow(Update + "\nGO\nSELECT * FROM TabelaQueNaoExiste\nGO\n" + Update)]
    [DataRow(Update + "\nGO\nSELEC 1")]
    [DataRow(Update + " RAISERROR('parou', 16, 1)")]
    [DataRow("SET NOEXEC ON\nGO\n" + Update)]
    [DataRow("SET NOCOUNT ON " + Update)]
    [DataRow("USE tempdb " + Update)]
    [DataRow("USE BancoQueNaoExiste " + Update)]
    [DataRow("USE BancoQueNaoExiste\nGO\n" + Update)]
    [DataRow("DECLARE @id int = 12 UPDATE " + Table + " SET Valor = 1000 WHERE Id <= @id")]
    [DataRow("BEGIN TRAN " + Update + " SELECT * FROM " + Table + " ROLLBACK")]
    [DataRow("SELECT * INTO #x FROM " + Table + " DELETE " + Table + " WHERE Id IN (SELECT Id FROM #x)")]
    public async Task Sem_confirmar_nada_e_gravado(string script)
    {
        // Fechando a aba sem decidir.
        using (var session = await ConnectAsync())
        {
            await RunAsync(session, script);
        }

        AssertUnchanged(script);

        // Desfazendo. A conexão precisa continuar boa para o próximo comando.
        using (var session = await ConnectAsync())
        {
            await RunAsync(session, script);
            if (session.Pending is not null) Assert.AreEqual(ChangeResult.Undone, (await session.UndoAsync()).Result);
            AssertUnchanged(script);
            await AssertCleanAsync(session);
        }
    }

    [TestMethod]
    [DataRow(Update, 12)]
    [DataRow("BEGIN TRAN " + Update + " COMMIT", 12)]
    [DataRow("BEGIN TRAN " + Update, 12)]
    [DataRow(Update + "\nGO 2", 24)]
    [DataRow("SET NOCOUNT ON " + Update, 12)]
    [DataRow("USE tempdb\nGO\nSET NOCOUNT ON\nDECLARE @id int = 12\nUPDATE dbo.QuerionPedidos SET Valor = 1000 WHERE Id <= @id", 12)]
    public async Task Confirmar_grava(string script, int rows)
    {
        using var session = await ConnectAsync();
        var run = await RunAsync(session, script);
        Assert.AreEqual(rows, session.Pending!.Rows, run.Note?.Original);
        Assert.IsFalse(session.Pending.MayHaveSaved);
        Assert.AreEqual(ChangeResult.Saved, (await session.ConfirmAsync()).Result);
        Assert.AreEqual("12000/12", Read());
        await AssertCleanAsync(session);
    }

    [TestMethod]
    public async Task NOCOUNT_de_um_script_anterior_nao_esconde_a_quantidade()
    {
        using var session = await ConnectAsync();
        await RunAsync(session, "SET NOCOUNT, ANSI_NULLS ON");
        await session.UndoAsync();
        await RunAsync(session, Update);
        Assert.AreEqual(12, session.Pending!.Rows);
    }

    /// <summary>O programa pede ao servidor no máximo 1 MB por valor. Isso não pode cortar o que é gravado.</summary>
    [TestMethod]
    public async Task O_limite_de_leitura_nao_corta_o_que_e_gravado()
    {
        const string big = "tempdb.dbo.QuerionGrande";
        const int size = 3_000_000;
        LocalDb.Execute($"""
            IF OBJECT_ID('{big}') IS NOT NULL DROP TABLE {big};
            CREATE TABLE {big} (Id int PRIMARY KEY, Texto varchar(max), Bytes varbinary(max));
            INSERT {big} VALUES (1, REPLICATE(CAST('a' AS varchar(max)), {size}), CAST(REPLICATE(CAST('a' AS varchar(max)), {size}) AS varbinary(max)));
            """);

        using var session = await ConnectAsync();
        await RunAsync(session, $"""
            INSERT {big} SELECT 2, Texto, Bytes FROM {big} WHERE Id = 1;
            INSERT {big} VALUES (3, '', 0x);
            UPDATE {big} SET Texto = (SELECT Texto FROM {big} WHERE Id = 1), Bytes = (SELECT Bytes FROM {big} WHERE Id = 1) WHERE Id = 3;
            DECLARE @texto varchar(max), @bytes varbinary(max);
            SELECT @texto = Texto, @bytes = Bytes FROM {big} WHERE Id = 1;
            INSERT {big} VALUES (4, @texto, @bytes);
            """);
        Assert.AreEqual(ChangeResult.Saved, (await session.ConfirmAsync()).Result);
        Assert.AreEqual(4, LocalDb.Execute($"SELECT COUNT(*) FROM {big} WHERE DATALENGTH(Texto) = {size} AND DATALENGTH(Bytes) = {size}"));
        LocalDb.Execute($"DROP TABLE {big}");
    }

    [TestMethod]
    public async Task Procedure_que_grava_por_conta_propria_nao_passa_despercebida()
    {
        using var session = await ConnectAsync();
        var run = await RunAsync(session, "EXEC tempdb.dbo.QuerionConfirmaTudo");
        Assert.AreEqual("12000/12", Read());
        Assert.IsNull(session.Pending);
        Assert.AreEqual("Os dados podem já ter sido gravados", run.Note!.Title);
        await AssertCleanAsync(session);
    }

    [TestMethod]
    public async Task Procedure_que_desfaz_e_altera_avisa_que_trocou_a_transacao()
    {
        using var session = await ConnectAsync();
        await RunAsync(session, "EXEC tempdb.dbo.QuerionDesfazEAltera");
        Assert.IsTrue(session.Pending!.MayHaveSaved);
        await session.UndoAsync();
        Assert.AreEqual(Original, Read());
    }

    [TestMethod]
    public async Task Cancelar_no_meio_da_alteracao_desfaz()
    {
        using var session = await ConnectAsync();
        var run = Start(session, Update + " WAITFOR DELAY '00:00:30'");
        await Task.Delay(700);
        await session.StopAsync();
        Assert.AreEqual(QueryOutcome.Cancelled, run.Outcome);
        AssertUnchanged("cancelada");
        await AssertCleanAsync(session);
    }

    [TestMethod]
    public async Task O_prazo_desfaz_sozinho()
    {
        using var session = await ConnectAsync();
        session.ConfirmationLimit = TimeSpan.FromMilliseconds(500);
        await RunAsync(session, Update);
        Assert.IsNotNull(session.Pending);
        AssertUnchanged("prazo");
        Assert.AreEqual(ChangeResult.TimedOut, session.LastEnding!.Result);
        await AssertCleanAsync(session);
    }

    [TestMethod]
    public async Task Conexao_derrubada_no_servidor_nao_grava()
    {
        using var session = await ConnectAsync();
        var id = (await RunAsync(session, "SELECT @@SPID")).Results[0].GetValue(0, 0);
        await RunAsync(session, Update);
        LocalDb.Execute($"KILL {id}");
        Assert.AreEqual(ChangeResult.Lost, (await session.ConfirmAsync()).Result);
        AssertUnchanged("KILL");
    }

    /// <summary>A tabela de docs/telas.md: o que um SELECT de conferência faz com a alteração.</summary>
    [TestMethod]
    [DataRow("SELECT * FROM " + Table, true, true)]
    [DataRow("SELECT a.name FROM sys.all_columns a CROSS JOIN sys.all_columns b", true, true)]
    [DataRow("SELECT * FROM TabelaQueNaoExiste", false, true)]
    [DataRow("SELECT ColunaQueNaoExiste FROM " + Table, false, true)]
    [DataRow("SELECT 1 / 0", false, true)]
    [DataRow("SELECT FROM", false, true)]
    [DataRow("SELECT CAST('texto' AS int)", false, false)]
    public async Task SELECT_de_conferencia(string select, bool succeeds, bool preserved)
    {
        using var session = await ConnectAsync();
        await RunAsync(session, Update);
        var check = await RunAsync(session, select);
        Assert.AreEqual(succeeds ? QueryOutcome.Completed : QueryOutcome.Failed, check.Outcome, check.Note?.Original);
        if (preserved)
        {
            Assert.IsNotNull(session.Pending, "A alteração se perdeu.");
            Assert.AreEqual(ChangeResult.Saved, (await session.ConfirmAsync()).Result);
            Assert.AreEqual("12000/12", Read());
        }
        else
        {
            Assert.IsNull(session.Pending);
            Assert.AreEqual("A consulta falhou e o servidor desfez a alteração", check.Note!.Title);
            AssertUnchanged(select);
        }

        await AssertCleanAsync(session);
    }

    [TestMethod]
    public async Task Cancelar_o_SELECT_de_conferencia_preserva_a_alteracao()
    {
        using var session = await ConnectAsync();
        await RunAsync(session, Update);
        var check = Start(
            session, "SELECT COUNT_BIG(*) FROM sys.all_columns a CROSS JOIN sys.all_columns b CROSS JOIN sys.all_columns c WHERE a.name + b.name <> c.name");
        await Task.Delay(700);
        await session.StopAsync();
        Assert.AreEqual(QueryOutcome.Cancelled, check.Outcome);
        Assert.IsNotNull(session.Pending);

        // O SELECT mostra o valor novo; quem está de fora, só depois de confirmar.
        var sum = (await RunAsync(session, $"SELECT SUM(Valor) FROM {Table}")).Results[0].GetValue(0, 0);
        Assert.AreEqual(12_000, sum);
        Assert.AreEqual(ChangeResult.Saved, (await session.ConfirmAsync()).Result);
        Assert.AreEqual("12000/12", Read());
    }

    [TestMethod]
    public async Task A_tabela_temporaria_dura_entre_execucoes()
    {
        using var session = await ConnectAsync();
        await RunAsync(session, $"SELECT * INTO #x FROM {Table}");
        Assert.IsNull(session.Pending);
        await RunAsync(session, "UPDATE #x SET Valor = 5");
        Assert.IsNull(session.Pending);
        Assert.AreEqual(60, (await RunAsync(session, "SELECT SUM(Valor) FROM #x")).Results[0].GetValue(0, 0));
        await AssertCleanAsync(session);
    }

    [TestMethod]
    public async Task Usuario_sem_permissao_especial_tambem_identifica_a_transacao()
    {
        LocalDb.Execute("USE tempdb; IF USER_ID('QuerionLeitura') IS NULL CREATE USER QuerionLeitura WITHOUT LOGIN;");
        var provider = new SqlServerProvider();
        using var connection = LocalDb.Open();
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "USE tempdb; EXECUTE AS USER = 'QuerionLeitura';";
            command.ExecuteNonQuery();
        }

        var started = await provider.BeginTransactionAsync(connection, 0, CancellationToken.None);
        var later = await provider.ReadTransactionAsync(connection, CancellationToken.None);
        Assert.IsTrue(started.IsOpen);
        Assert.IsNotNull(started.Id);
        Assert.AreEqual(started.Id, later.Id);
        await provider.RollbackAsync(connection, CancellationToken.None);
        Assert.IsFalse((await provider.ReadTransactionAsync(connection, CancellationToken.None)).IsOpen);
    }

    private static Task<DatabaseSession> ConnectAsync() => DatabaseSession.ConnectAsync(
        new SqlServerProvider(), new ConnectionSettings(LocalDb.Server), CancellationToken.None);

    private static QueryRun Start(DatabaseSession session, string script)
    {
        var plan = TSqlDialect.Instance.CreatePlan(script, 1);
        Assert.IsNull(plan.Problem, plan.Problem?.Title);
        plan.Authorize();
        return session.Start(plan, 1000);
    }

    private static async Task<QueryRun> RunAsync(DatabaseSession session, string script)
    {
        var run = Start(session, script);
        await run.Completion;
        return run;
    }

    /// <summary>Lê de outra conexão, só o que está gravado. Espera se as linhas estiverem presas.</summary>
    private static string Read() => (string)LocalDb.Execute(
        $"SET LOCK_TIMEOUT 5000; SELECT CONCAT(SUM(Valor), '/', COUNT(*)) FROM {Table} WITH (READCOMMITTEDLOCK)")!;

    private static void AssertUnchanged(string script) => Assert.AreEqual(Original, Read(), script);

    /// <summary>Depois da decisão, a conexão volta ao normal: sem transação nem opções ligadas.</summary>
    private static async Task AssertCleanAsync(DatabaseSession session)
    {
        const int implicitTransactions = 2;
        const int xactAbort = 16384;
        var run = await RunAsync(session, $"SELECT @@TRANCOUNT, @@OPTIONS & {implicitTransactions + xactAbort}");
        Assert.AreEqual(QueryOutcome.Completed, run.Outcome, run.Note?.Original);
        Assert.AreEqual(0, run.Results[0].GetValue(0, 0));
        Assert.AreEqual(0, run.Results[0].GetValue(0, 1));
    }

    private static void CreateProcedure(string name, string body)
    {
        using var connection = LocalDb.Open();
        connection.ChangeDatabase("tempdb");
        using var command = connection.CreateCommand();
        command.CommandText = $"IF OBJECT_ID('{name}') IS NOT NULL DROP PROCEDURE {name}";
        command.ExecuteNonQuery();
        command.CommandText = $"CREATE PROCEDURE {name} AS {body}";
        command.ExecuteNonQuery();
    }
}

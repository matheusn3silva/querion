using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Querion.Core.Sql;

namespace Querion.Core.Tests.Sql;

/// <summary>O que é bloqueado, o que exige aviso e o que passa pela confirmação.</summary>
[TestClass]
public sealed class ScriptPlanTests
{
    [TestMethod]
    [DataRow("SELECT 1")]
    [DataRow("SELECT 1\nGO 3\nSELECT 2")]
    [DataRow("DECLARE @d date = '20260101'\nSELECT * FROM Pedidos WHERE Data > @d")]
    [DataRow("USE Vendas\nGO\nSET NOCOUNT ON\nSELECT * FROM Pedidos")]
    public void Consulta_executa_direto(string script)
    {
        var plan = TSqlDialect.Instance.CreatePlan(script, 1);
        Assert.IsNull(plan.Problem);
        Assert.AreEqual(ScriptMode.ReadOnly, plan.Mode);
        Assert.IsTrue(plan.IsAuthorized);
    }

    [TestMethod]
    [DataRow("SELECT * INTO #x FROM Pedidos\nGO\nSELECT * FROM #x")]
    [DataRow("CREATE TABLE #x (a int) INSERT #x VALUES (1) DROP TABLE #x")]
    [DataRow("DECLARE @t TABLE (a int) INSERT @t SELECT Id FROM Pedidos SELECT * FROM @t")]
    [DataRow("SELECT * FROM Pedidos USE Financeiro")]
    public void Tabela_temporaria_executa_direto(string script)
    {
        var plan = TSqlDialect.Instance.CreatePlan(script, 1);
        Assert.IsNull(plan.Problem);
        Assert.AreEqual(ScriptMode.Direct, plan.Mode);
        Assert.IsTrue(plan.IsAuthorized);
    }

    [TestMethod]
    [DataRow("INSERT Pedidos VALUES (1)")]
    [DataRow("UPDATE Pedidos SET a = 1 WHERE Id = 1")]
    [DataRow("SELECT 1\nGO\nDELETE Pedidos WHERE Id = 1")]
    [DataRow("SELECT * INTO #x FROM Pedidos UPDATE Pedidos SET a = 1 WHERE Id = 1")]
    [DataRow("BEGIN TRAN")]
    [DataRow("BEGIN TRAN UPDATE Pedidos SET a = 1 WHERE Id = 1 COMMIT")]
    [DataRow("BEGIN TRAN UPDATE Pedidos SET a = 1 WHERE Id = 1 SELECT * FROM Pedidos ROLLBACK")]
    [DataRow("BEGIN TRAN\nGO\nUPDATE Pedidos SET a = 1 WHERE Id = 1\nGO\nCOMMIT TRAN")]
    [DataRow("SAVE TRAN p DELETE Pedidos WHERE Id = 1 ROLLBACK TRAN p DELETE Pedidos WHERE Id = 2")]
    [DataRow("BEGIN TRAN DELETE Pedidos WHERE Id = 1 COMMIT\nGO 5")]
    [DataRow("BEGIN TRAN BEGIN TRAN\nGO 2\nCOMMIT\nGO 4")]
    [DataRow("USE Vendas\nGO\nSET NOCOUNT ON\nDECLARE @id int = 1\nUPDATE Pedidos SET a = 1 WHERE Id = @id")]
    public void Alteracao_previsivel_pede_so_a_confirmacao(string script)
    {
        var plan = TSqlDialect.Instance.CreatePlan(script, 1);
        Assert.IsNull(plan.Problem, plan.Problem?.Title);
        Assert.AreEqual(ScriptMode.Transaction, plan.Mode);
        Assert.IsTrue(plan.IsPredictable);
        Assert.IsTrue(plan.IsAuthorized);
    }

    [TestMethod]
    [DataRow("DROP TABLE Pedidos", "DROP TABLE", 1)]
    [DataRow("SELECT 1\nGO\n\nTRUNCATE TABLE Pedidos", "TRUNCATE TABLE", 4)]
    [DataRow("EXEC x\nGRANT CONTROL ON t TO u", "GRANT", 2)]
    [DataRow("SELECT * \nINTO Copia FROM Pedidos", "SELECT INTO", 2)]
    [DataRow("CREATE TABLE #x (a int)\nCREATE TABLE x (a int)", "CREATE TABLE", 2)]
    public void Estrutura_e_bloqueada(string script, string command, int line)
    {
        var plan = TSqlDialect.Instance.CreatePlan(script, 1);
        StringAssert.StartsWith(plan.Problem!.Title, command + " está bloqueado");
        Assert.AreEqual(line, plan.Problem.Line);
    }

    [TestMethod]
    [DataRow("COMMIT")]
    [DataRow("UPDATE Pedidos SET a = 1 WHERE Id = 1 COMMIT")]
    [DataRow("BEGIN TRAN COMMIT COMMIT")]
    [DataRow("BEGIN TRAN\nGO\nCOMMIT\nGO 2")]
    [DataRow("SAVE TRAN p COMMIT")]
    [DataRow("COMMIT BEGIN TRAN")]
    [DataRow("IF @@TRANCOUNT > 0 COMMIT")]
    public void COMMIT_sem_BEGIN_TRAN_gravaria_sem_confirmacao(string script) =>
        StringAssert.StartsWith(TSqlDialect.Instance.CreatePlan(script, 1).Problem!.Title, "COMMIT sem");

    /// <summary>O programa abre um nível de transação para cada um. Contar a menos gravaria sem confirmação.</summary>
    [TestMethod]
    [DataRow("DELETE Pedidos WHERE Id = 1", 0)]
    [DataRow("BEGIN TRAN DELETE Pedidos WHERE Id = 1 COMMIT", 1)]
    [DataRow("IF @@TRANCOUNT = 0 BEGIN TRAN DELETE Pedidos WHERE Id = 1 COMMIT\nGO 10", 10)]
    [DataRow("BEGIN TRAN BEGIN TRAN BEGIN TRAN\nGO\nCOMMIT\nGO 3", 3)]
    [DataRow("BEGIN TRAN\nGO 4\nBEGIN TRAN COMMIT COMMIT\nGO 4\nBEGIN TRAN COMMIT", 9)]
    public void Conta_cada_COMMIT_que_pode_rodar(string script, int commits)
    {
        var plan = TSqlDialect.Instance.CreatePlan(script, 1);
        Assert.IsNull(plan.Problem, plan.Problem?.Title);
        Assert.AreEqual(commits, plan.Commits);
    }

    [TestMethod]
    [DataRow("BEGIN TRAN COMMIT\nGO 2147483647")]
    [DataRow("BEGIN TRAN\nGO 2147483647\nCOMMIT\nGO 2147483647")]
    public void COMMIT_repetido_demais_e_bloqueado(string script) =>
        StringAssert.Contains(TSqlDialect.Instance.CreatePlan(script, 1).Problem!.Title, "vezes demais");

    [TestMethod]
    [DataRow("ROLLBACK UPDATE Pedidos SET a = 1 WHERE Id = 1")]
    [DataRow("BEGIN TRAN DELETE Pedidos WHERE Id = 1 ROLLBACK\nGO\nDELETE Pedidos WHERE Id = 1")]
    [DataRow("BEGIN TRAN t ROLLBACK TRAN t DELETE Pedidos WHERE Id = 1")]
    [DataRow("ROLLBACK BEGIN TRAN DELETE Pedidos WHERE Id = 1 COMMIT")]
    [DataRow("ROLLBACK EXEC x")]
    [DataRow("ROLLBACK SET IMPLICIT_TRANSACTIONS OFF")]
    [DataRow("SAVE TRAN p ROLLBACK TRAN P DELETE Pedidos WHERE Id = 1")]
    [DataRow("DELETE Pedidos WHERE Id = 1 ROLLBACK\nGO 2")]
    public void Alteracao_depois_de_ROLLBACK_seria_gravada_direto(string script) =>
        StringAssert.Contains(TSqlDialect.Instance.CreatePlan(script, 1).Problem!.Title, "depois de um ROLLBACK");

    [TestMethod]
    [DataRow("BEGIN TRAN WHILE 1 = 1 BEGIN DELETE Pedidos WHERE Id = 1 COMMIT END")]
    [DataRow("BEGIN TRAN volta: DELETE Pedidos WHERE Id = 1 COMMIT GOTO volta")]
    [DataRow("WHILE 1 = 1 ROLLBACK")]
    public void Transacao_em_repeticao_e_bloqueada(string script) =>
        StringAssert.Contains(TSqlDialect.Instance.CreatePlan(script, 1).Problem!.Title, "repetição");

    [TestMethod]
    [DataRow("BEGIN TRY BEGIN TRAN DELETE Pedidos WHERE Id = 1 COMMIT END TRY BEGIN CATCH IF @@TRANCOUNT > 0 ROLLBACK; THROW; END CATCH")]
    [DataRow("BEGIN TRAN DELETE Pedidos WHERE Id = 1 IF @@ERROR <> 0 ROLLBACK ELSE COMMIT")]
    [DataRow("BEGIN TRAN DELETE Pedidos WHERE Id = 1 IF @@ROWCOUNT > 1 BEGIN ROLLBACK PRINT 'x' RETURN END COMMIT")]
    public void Scripts_comuns_com_tratamento_de_erro_so_avisam(string script)
    {
        var plan = TSqlDialect.Instance.CreatePlan(script, 1);
        Assert.IsNull(plan.Problem, plan.Problem?.Title);
        Assert.IsFalse(plan.IsAuthorized);
        Assert.IsFalse(plan.IsPredictable);
    }

    [TestMethod]
    public void Falta_de_WHERE_exige_autorizacao()
    {
        var plan = TSqlDialect.Instance.CreatePlan("UPDATE Produtos SET Preco = 1\nDELETE c FROM Clientes c\nDELETE Pedidos WHERE Id = 1", 10);
        Assert.IsFalse(plan.IsAuthorized);
        CollectionAssert.AreEqual(
            new[] { "UPDATE Produtos 10", "DELETE Clientes 11" },
            plan.WithoutWhere.Select(s => $"{s.Command} {s.Table} {s.Line}").ToArray());

        plan.Authorize();
        Assert.IsTrue(plan.IsAuthorized);
    }

    [TestMethod]
    [DataRow("EXEC dbo.Processar", "EXEC")]
    [DataRow("SELECT 1\nSET ROWCOUNT 10", "SET")]
    [DataRow("UPDATE Pedidos SET a = 1 WHERE Id = 1 EXEC x", "EXEC")]
    [DataRow("SELECT * FROM OPENQUERY(Outro, 'x')", "OPENQUERY")]
    [DataRow("SELECT 'sem fim", "'sem fim")]
    public void Efeito_imprevisivel_exige_autorizacao(string script, string command)
    {
        var plan = TSqlDialect.Instance.CreatePlan(script, 1);
        Assert.IsNull(plan.Problem);
        Assert.IsFalse(plan.IsAuthorized);
        Assert.IsFalse(plan.IsPredictable);
        Assert.AreEqual(command, plan.Unpredictable!.Command);
        Assert.AreEqual(ScriptMode.Transaction, plan.Mode);
    }

    [TestMethod]
    [DataRow("UPDATE Pedidos SET a = 1 WHERE Id = 1", "Pedidos")]
    [DataRow("UPDATE Pedidos SET a = 1 WHERE Id = 1 DELETE pedidos WHERE Id = 2", "Pedidos")]
    [DataRow("UPDATE Pedidos SET a = 1 WHERE Id = 1 DELETE Clientes WHERE Id = 2", null)]
    [DataRow("INSERT #x VALUES (1) DELETE Clientes WHERE Id = 2", "Clientes")]
    public void Diz_a_tabela_quando_e_uma_so(string script, string? table) =>
        Assert.AreEqual(table, TSqlDialect.Instance.CreatePlan(script, 1).Table);

    /// <summary>A tela mostra este texto antes de gravar. Citar o banco errado levaria a confirmar no lugar errado.</summary>
    [TestMethod]
    [DataRow("DELETE Pedidos WHERE Id = 1", "Vendas")]
    [DataRow("USE Financeiro DELETE Contas WHERE Id = 1", "Financeiro")]
    [DataRow("USE Financeiro\nGO 2\nDELETE Contas WHERE Id = 1", "Financeiro")]
    [DataRow("DELETE Pedidos WHERE Id = 1 USE Financeiro", "Vendas")]
    [DataRow("DELETE Pedidos WHERE Id = 1 USE Financeiro DELETE Contas WHERE Id = 1", "Vendas e Financeiro")]
    [DataRow("DELETE a WHERE Id = 1 USE B DELETE a WHERE Id = 1 USE C EXEC x USE b DELETE a WHERE Id = 1", "Vendas, B e C")]
    [DataRow("DELETE Financeiro.dbo.Contas WHERE Id = 1", "Financeiro")]
    [DataRow("DELETE [Financeiro 2]..Contas WHERE Id = 1", "Financeiro 2")]
    [DataRow("DELETE Filial.Financeiro.dbo.Contas WHERE Id = 1", "Filial.Financeiro")]
    [DataRow("DELETE dbo.Pedidos WHERE Id = 1", "Vendas")]
    [DataRow("UPDATE c SET a = 1 FROM Financeiro.dbo.Contas c WHERE Id = 1", "Financeiro")]
    [DataRow("IF 1 = 0 USE Financeiro", "Financeiro ou outro que o script escolher")]
    [DataRow("IF @@SERVERNAME = 'x' USE Financeiro DELETE Contas WHERE Id = 1", "Financeiro ou outro que o script escolher")]
    [DataRow("DELETE Contas WHERE Id = 1 USE Financeiro\nGO 2", "Vendas ou outro que o script escolher")]
    public void Diz_em_qual_banco_altera(string script, string place) =>
        Assert.AreEqual(place, TSqlDialect.Instance.CreatePlan(script, 1).DescribeDatabases("Vendas"));

    [TestMethod]
    [DataRow("SET NOCOUNT ON", "SET NOCOUNT OFF")]
    [DataRow("set nocount/* on */on -- once on\nSELECT * FROM a JOIN b ON a.Id = b.Id", "set nocount/* on */OFF -- once on\nSELECT * FROM a JOIN b ON a.Id = b.Id")]
    [DataRow("SET NOCOUNT ON SELECT 1 SET NOCOUNT OFF SELECT 'SET NOCOUNT ON' SET NOCOUNT ON", "SET NOCOUNT OFF SELECT 1 SET NOCOUNT OFF SELECT 'SET NOCOUNT ON' SET NOCOUNT OFF")]
    [DataRow("SET NOCOUNT ON;WITH x AS (SELECT 1 a FROM b JOIN c ON b.i = c.i) DELETE x WHERE a = 1", "SET NOCOUNT OFF;WITH x AS (SELECT 1 a FROM b JOIN c ON b.i = c.i) DELETE x WHERE a = 1")]
    public void SET_NOCOUNT_nao_esconde_as_linhas(string script, string sent) =>
        Assert.AreEqual(sent, TSqlDialect.Instance.CreatePlan(script, 1).Batches.Single().Text);

    [TestMethod]
    [DataRow("")]
    [DataRow("-- só comentário")]
    [DataRow("GO")]
    public void Sem_comando_nao_ha_o_que_executar(string script) =>
        Assert.IsNotNull(TSqlDialect.Instance.CreatePlan(script, 1).Problem);
}

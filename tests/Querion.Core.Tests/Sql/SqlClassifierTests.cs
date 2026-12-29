using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Querion.Core.Sql;

namespace Querion.Core.Tests.Sql;

[TestClass]
public sealed class SqlClassifierTests
{
    [TestMethod]
    [DataRow("SELECT * FROM Pedidos")]
    [DataRow("select top 50 * from Pedidos where Status = 'ABERTO' order by Id desc")]
    [DataRow("SELECT 1; SELECT 2;")]
    [DataRow("SELECT 1 SELECT 2")]
    [DataRow("(SELECT 1) UNION ALL (SELECT 2)")]
    [DataRow("SELECT Id FROM A UNION SELECT Id FROM B EXCEPT SELECT Id FROM C")]
    [DataRow("WITH x AS (SELECT 1 AS n) SELECT * FROM x")]
    [DataRow(";WITH x (n) AS (SELECT 1), y AS (SELECT * FROM x) SELECT * FROM y")]
    [DataRow("SELECT 'DELETE FROM Pedidos'")]
    [DataRow("SELECT N'it''s; DROP TABLE x'")]
    [DataRow("SELECT [delete], \"update\", [a]]; drop] FROM [insert]")]
    [DataRow("SELECT 1 -- DELETE FROM Pedidos")]
    [DataRow("SELECT /* DELETE /* aninhado */ DROP */ 1")]
    [DataRow("SELECT * FROM A INNER MERGE JOIN B ON A.Id = B.Id OPTION (MERGE JOIN, MERGE UNION, USE HINT ('X'))")]
    [DataRow("SELECT * FROM A ORDER BY Id OFFSET 10 ROWS FETCH NEXT 5 ROWS ONLY")]
    [DataRow("SELECT * FROM A WITH (NOLOCK, INDEX(1)) LEFT JOIN B ON A.Id = B.Id")]
    [DataRow("SELECT SUM(v) OVER (PARTITION BY a ORDER BY b ROWS BETWEEN UNBOUNDED PRECEDING AND CURRENT ROW) FROM t")]
    [DataRow("SELECT CASE WHEN a = 1 THEN 'x' ELSE 'y' END FROM t FOR XML PATH('')")]
    [DataRow("SELECT * FROM (VALUES (1), (2)) v(n)")]
    [DataRow("SELECT @@VERSION, updated_at, deleted, insert_date FROM t")]
    [DataRow("SELECT@@VERSION")]
    [DataRow("SELECT 1.5, .5, 1e5, 1.5E-3, 0xFF, $1")]
    public void Consulta_so_le(string sql) => AssertKinds(sql, SqlStatementKind.Select);

    [TestMethod]
    [DataRow("INSERT INTO t (a) VALUES (1)")]
    [DataRow("INSERT t SELECT * FROM u")]
    [DataRow("INSERT t (a) SELECT 1 UNION ALL SELECT 2")]
    [DataRow("UPDATE t SET a = 1 WHERE Id = 1")]
    [DataRow("UPDATE t SET a = (SELECT MAX(b) FROM u) FROM t WHERE Id = 1")]
    [DataRow("DELETE FROM t WHERE Id = 1")]
    [DataRow("/* comentário */ -- outro\r\n DELETE t WHERE Id = 1")]
    [DataRow("/* a /* aninhado */ SELECT */ DELETE t WHERE Id = 1")]
    [DataRow("WITH x AS (SELECT * FROM t) DELETE FROM x WHERE Id = 1")]
    [DataRow("MERGE t USING s ON t.Id = s.Id WHEN MATCHED THEN UPDATE SET a = 1 WHEN NOT MATCHED THEN INSERT (a) VALUES (1) WHEN NOT MATCHED BY SOURCE THEN DELETE;")]
    public void Alteracao_de_dados_com_alcance_definido(string sql)
    {
        var statement = Single(sql);
        Assert.AreEqual(SqlStatementKind.DataChange, statement.Kind);
        Assert.IsFalse(statement.MissingWhere);
    }

    [TestMethod]
    [DataRow("DELETE FROM t")]
    [DataRow("UPDATE t SET a = 1")]
    [DataRow("DELETE FROM t -- WHERE Id = 1")]
    [DataRow("DELETE FROM t /* WHERE Id = 1 */")]
    [DataRow("UPDATE t SET a = 'x WHERE Id = 1'")]
    [DataRow("UPDATE t SET a = 1 FROM [WHERE]")]
    [DataRow("UPDATE t SET a = (SELECT b FROM u WHERE u.Id = 1)")]
    [DataRow("DELETE t FROM t JOIN (SELECT Id FROM u WHERE x = 1) k ON k.Id = t.Id")]
    [DataRow("WITH x AS (SELECT * FROM t WHERE Id = 1) DELETE FROM x")]
    [DataRow("INSERT log SELECT Id FROM (DELETE FROM t OUTPUT deleted.Id) d")]
    public void Alteracao_que_pode_atingir_a_tabela_inteira(string sql)
    {
        var statement = Single(sql);
        Assert.AreEqual(SqlStatementKind.DataChange, statement.Kind);
        Assert.IsTrue(statement.MissingWhere);
    }

    [TestMethod]
    [DataRow("EXEC sp_who")]
    [DataRow("EXEC('DELETE FROM t')")]
    [DataRow("execute dbo.Processar @id = 1")]
    public void Procedure_e_imprevisivel(string sql) => AssertKinds(sql, SqlStatementKind.Execute);

    [TestMethod]
    [DataRow("DROP TABLE t")]
    [DataRow("TRUNCATE TABLE t")]
    [DataRow("ALTER TABLE t ADD c int")]
    [DataRow("CREATE TABLE t (a int)")]
    [DataRow("GRANT CONTROL ON t TO u")]
    [DataRow("DISABLE TRIGGER g ON t")]
    [DataRow("SELECT * INTO copia FROM t")]
    [DataRow("WITH x AS (SELECT 1 AS n) SELECT * INTO copia FROM x")]
    public void Estrutura(string sql) => AssertKinds(sql, SqlStatementKind.Structure);

    [TestMethod]
    [DataRow("DECLARE @x int")]
    [DataRow("DECLARE @x int = 1, @y varchar(10) = 'a';")]
    [DataRow("DECLARE @x int = (SELECT MAX(Id) FROM t)")]
    [DataRow("DECLARE @t TABLE (Id int PRIMARY KEY, D date DEFAULT GETDATE(), CHECK (Id > 0))")]
    [DataRow("USE Vendas")]
    [DataRow("USE [Vendas 2];")]
    [DataRow("SET NOCOUNT ON")]
    [DataRow("set nocount off;")]
    [DataRow("SET @x = 1")]
    [DataRow("SET @x += (SELECT MAX(Id) FROM t);")]
    [DataRow("SET ANSI_NULLS ON")]
    [DataRow("SET QUOTED_IDENTIFIER ON;")]
    public void Preparacao(string sql) => AssertKinds(sql, SqlStatementKind.Setup);

    [TestMethod]
    [DataRow("sp_who")]
    [DataRow("DECLARE @x int = (DELETE FROM t)")]
    [DataRow("DECLARE @x int = NEXT VALUE FOR Sequencia")]
    [DataRow("DECLARE @h uniqueidentifier RECEIVE * FROM Fila")]
    [DataRow("DECLARE @x int DISABLE TRIGGER g ON t")]
    [DataRow("DECLARE @h uniqueidentifier END CONVERSATION @h")]
    [DataRow("DECLARE @x int = (1")]
    [DataRow("DECLARE @x varchar(10) = 'texto sem fim")]
    [DataRow("USE")]
    [DataRow("USE Vendas x")]
    [DataRow("USE 'Vendas'")]
    [DataRow("SET NOCOUNT")]
    [DataRow("SET NOCOUNT ON x")]
    [DataRow("SET NOCOUNT, XACT_ABORT ON")]
    [DataRow("SET XACT_ABORT OFF")]
    [DataRow("SET IMPLICIT_TRANSACTIONS OFF")]
    [DataRow("SET @x.modify('delete /a')")]
    [DataRow("SET @x = NEXT VALUE FOR Sequencia")]
    [DataRow("SET @x = (DELETE FROM t)")]
    [DataRow("SET ANSI_NULLS OFF")]
    [DataRow("SET QUOTED_IDENTIFIER ON x")]
    [DataRow("CREATE PROCEDURE p AS SELECT 'texto sem fim")]
    [DataRow("DROP TABLE x)")]
    [DataRow("BEGIN DISTRIBUTED TRAN")]
    [DataRow("SELECT * INTO #x FROM (DELETE FROM t OUTPUT deleted.Id) d")]
    [DataRow("SELECT NEXT VALUE FOR Sequencia")]
    [DataRow("SELECT * FROM (DELETE FROM t OUTPUT deleted.Id) d")]
    [DataRow("SELECT * FROM (SELECT * INTO x FROM t) d")]
    [DataRow("WITH x AS (DELETE FROM t OUTPUT deleted.Id) SELECT * FROM x")]
    [DataRow("SELECT 'texto sem fim")]
    [DataRow("SELECT 1 /* comentário sem fim")]
    [DataRow("SELECT [nome sem fim")]
    [DataRow("SELECT 1 -- comentário\rDELETE")]
    [DataRow("SELECT 1eDELETE")]
    [DataRow("SELECT {fn NOW()}")]
    [DataRow("SELECT (1")]
    [DataRow("SELECT 1)")]
    [DataRow("WITH x")]
    public void Na_duvida_nao_reconhece(string sql) =>
        Assert.IsTrue(SqlClassifier.Classify(sql).Any(s => s.Kind == SqlStatementKind.Unknown), Describe(sql));

    [TestMethod]
    [DataRow("SELECT 1 DELETE FROM t")]
    [DataRow("SELECT 1; DELETE FROM t")]
    [DataRow("SELECT * FROM t x DELETE FROM t")]
    [DataRow("SELECT 'a'DELETE FROM t")]
    [DataRow("SELECT [a]DELETE FROM t")]
    [DataRow("SELECT 1/**/DELETE/**/FROM t")]
    [DataRow("(SELECT 1) DELETE FROM t")]
    [DataRow("SELECT 1\u00A0DELETE FROM t")]
    [DataRow("IF 1 = 1 DELETE FROM t")]
    [DataRow("BEGIN TRAN DELETE FROM t COMMIT")]
    [DataRow("SELECT CASE WHEN 1 = 1 THEN 1 ELSE 2 END DELETE FROM t")]
    [DataRow("DECLARE @x int = 1 DELETE FROM t")]
    [DataRow("DECLARE @t TABLE (Id int) DELETE FROM t")]
    [DataRow("USE Vendas DELETE FROM t")]
    [DataRow("SET NOCOUNT ON DELETE FROM t")]
    [DataRow("SELECT 1 DELETE#t")]
    public void Acha_alteracao_no_meio_do_lote(string sql) =>
        Assert.IsTrue(SqlClassifier.Classify(sql).Any(s => s.Kind == SqlStatementKind.DataChange && s.MissingWhere), Describe(sql));

    [TestMethod]
    [DataRow("SELECT * FROM OPENQUERY(Outro, 'DELETE FROM t')")]
    [DataRow("SELECT * FROM OPENROWSET('x', 'y', 'EXEC z')")]
    [DataRow("INSERT t SELECT * FROM OPENQUERY(Outro, 'EXEC z')")]
    [DataRow("INSERT t EXEC dbo.Processar")]
    [DataRow("SELECT 1 EXEC sp_who")]
    public void Acha_execucao_escondida(string sql) =>
        Assert.IsTrue(SqlClassifier.Classify(sql).Any(s => s.Kind == SqlStatementKind.Execute), Describe(sql));

    [TestMethod]
    public void Informa_o_comando_e_onde_ele_esta()
    {
        const string sql = "SELECT 1\r\nDROP TABLE t";
        var statement = SqlClassifier.Classify(sql)[1];
        Assert.AreEqual("DROP TABLE", statement.Command);
        Assert.AreEqual(sql.IndexOf("DROP", System.StringComparison.Ordinal), statement.Position);
    }

    [TestMethod]
    [DataRow("CREATE TABLE #x (a int DEFAULT 0, b AS a + 1)")]
    [DataRow("DROP TABLE #x")]
    [DataRow("DROP TABLE IF EXISTS #x, [#y];")]
    [DataRow("TRUNCATE TABLE #x")]
    [DataRow("ALTER TABLE #x ADD c int")]
    [DataRow("CREATE UNIQUE CLUSTERED INDEX i ON #x (a)")]
    [DataRow("DROP INDEX i ON #x")]
    [DataRow("SELECT * INTO #x FROM Pedidos")]
    [DataRow("INSERT INTO #x SELECT * FROM Pedidos")]
    [DataRow("INSERT #x (a) VALUES (1)")]
    [DataRow("UPDATE #x SET a = 1")]
    [DataRow("UPDATE #x SET a = p.Valor FROM #x JOIN Pedidos p ON p.Id = #x.a")]
    [DataRow("DELETE TOP (5) FROM #x")]
    [DataRow("INSERT @x SELECT 1")]
    public void Tabela_temporaria_nao_e_dado_do_cliente(string sql) => AssertKinds(sql, SqlStatementKind.Temporary);

    [TestMethod]
    [DataRow("DROP TABLE #x, Pedidos")]
    [DataRow("DROP TABLE Pedidos, #x")]
    [DataRow("DROP TABLE ##x")]
    [DataRow("DROP TABLE tempdb..#x")]
    [DataRow("DROP TABLE #x.Pedidos")]
    [DataRow("DROP TABLE Pedidos#x")]
    [DataRow("DROP TABLE [Pedidos]")]
    [DataRow("DROP VIEW #x")]
    [DataRow("CREATE PROCEDURE #x AS SELECT 1")]
    [DataRow("CREATE INDEX #i ON Pedidos (a)")]
    [DataRow("DROP INDEX #i ON Pedidos")]
    [DataRow("ALTER TABLE #x SWITCH TO Pedidos")]
    [DataRow("SELECT * INTO Pedidos FROM #x")]
    [DataRow("SELECT * INTO ##x FROM Pedidos")]
    [DataRow("SELECT * INTO #x.Pedidos FROM Pedidos")]
    [DataRow("INSERT INTO Pedidos SELECT * FROM #x")]
    [DataRow("INSERT INTO #x.Pedidos SELECT 1")]
    [DataRow("INSERT #x OUTPUT inserted.a INTO Pedidos VALUES (1)")]
    [DataRow("DELETE #x OUTPUT deleted.a INTO Pedidos")]
    [DataRow("UPDATE #x SET a = 1 FROM Pedidos AS #x")]
    [DataRow("UPDATE #x SET a = 1 FROM Pedidos #x")]
    [DataRow("UPDATE #x SET a = 1 FROM [Pedidos] [#x]")]
    [DataRow("DELETE #x FROM (SELECT * FROM Pedidos) #x")]
    [DataRow("UPDATE x SET a = 1 FROM #y JOIN Pedidos x ON 1 = 1")]
    [DataRow("WITH #x AS (SELECT * FROM Pedidos) DELETE FROM #x")]
    [DataRow("INSERT #x SELECT * FROM (DELETE FROM Pedidos OUTPUT deleted.Id) d")]
    public void Nome_com_cerquilha_nao_libera_tabela_de_verdade(string sql) =>
        Assert.IsFalse(SqlClassifier.Classify(sql).Any(s => s.Kind == SqlStatementKind.Temporary), Describe(sql));

    [TestMethod]
    [DataRow("BEGIN TRAN", "BEGIN TRAN", null)]
    [DataRow("begin transaction Ajuste", "BEGIN TRAN", "Ajuste")]
    [DataRow("COMMIT", "COMMIT", null)]
    [DataRow("COMMIT TRANSACTION Ajuste", "COMMIT", "Ajuste")]
    [DataRow("COMMIT WORK", "COMMIT", null)]
    [DataRow("ROLLBACK", "ROLLBACK", null)]
    [DataRow("ROLLBACK TRAN Ponto", "ROLLBACK", "Ponto")]
    [DataRow("SAVE TRAN Ponto", "SAVE TRAN", "Ponto")]
    public void Reconhece_o_controle_de_transacao(string sql, string command, string? name)
    {
        var statement = Single(sql);
        Assert.AreEqual(SqlStatementKind.Transaction, statement.Kind);
        Assert.AreEqual(command, statement.Command);
        Assert.AreEqual(name, statement.Name);
    }

    [TestMethod]
    [DataRow("UPDATE Pedidos SET a = 1", "Pedidos")]
    [DataRow("UPDATE TOP (10) PERCENT dbo.Pedidos SET a = 1", "Pedidos")]
    [DataRow("DELETE FROM Vendas..[Itens do Pedido] WHERE Id = 1", "Itens do Pedido")]
    [DataRow("DELETE Pedidos", "Pedidos")]
    [DataRow("INSERT INTO Pedidos (a) VALUES (1)", "Pedidos")]
    [DataRow("MERGE INTO Pedidos AS p USING s ON 1 = 1 WHEN MATCHED THEN DELETE;", "Pedidos")]
    [DataRow("UPDATE p SET a = 1 FROM dbo.Pedidos AS p JOIN Clientes c ON c.Id = p.Id", "Pedidos")]
    [DataRow("DELETE c FROM Pedidos p JOIN Clientes c ON c.Id = p.Id", "Clientes")]
    [DataRow("DELETE x FROM (SELECT 1 AS a) x", "x")]
    public void Informa_a_tabela_alterada(string sql, string table) => Assert.AreEqual(table, Single(sql).Name);

    [TestMethod]
    [DataRow("")]
    [DataRow("  \r\n -- só comentário")]
    [DataRow(";;")]
    public void Sem_comando(string sql) => Assert.IsEmpty(SqlClassifier.Classify(sql));

    private static SqlStatement Single(string sql)
    {
        var statements = SqlClassifier.Classify(sql);
        Assert.HasCount(1, statements, Describe(sql));
        return statements[0];
    }

    private static void AssertKinds(string sql, SqlStatementKind expected)
    {
        var statements = SqlClassifier.Classify(sql);
        Assert.IsNotEmpty(statements);
        Assert.IsTrue(statements.All(s => s.Kind == expected), Describe(sql));
    }

    private static string Describe(string sql) =>
        sql + " => " + string.Join(", ", SqlClassifier.Classify(sql).Select(s => $"{s.Kind} ({s.Command})"));
}
